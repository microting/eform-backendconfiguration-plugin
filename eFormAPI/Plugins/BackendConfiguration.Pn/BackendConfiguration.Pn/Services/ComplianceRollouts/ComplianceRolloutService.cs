#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using CalendarService = BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <inheritdoc />
internal sealed class ComplianceRolloutService(
    BackendConfigurationPnDbContext dbContext,
    IWorkerTagMembershipService membership,
    ControlDesiredStateBuilder builder,
    ControlTaskCreator creator,
    IBackendConfigurationCalendarService calendarService,
    IBackendConfigurationLocalizationService localization) : IComplianceRolloutService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int NameMaxLength = 250;
    private const double LastStartHour = 23.5;

    /// <summary>The reason a control is skipped because another rollout already made it.</summary>
    internal static string ExistsVia(string rolloutName) => $"findes allerede via {rolloutName}";

    /// <summary>The refusal of a property whose group has no live member there (Q5), as the run reports it.</summary>
    internal const string GroupHasNoMembersText = "Gruppen har ingen medarbejdere på ejendommen";

    /// <summary>The refusal of a property when another request holds the tenant's folder lock for too long.</summary>
    internal const string PropertyBusyText = "Ejendommen behandles af en anden kørsel. Prøv igen om lidt";

    /// <summary>Seconds a request waits for another request's "00. Logbøger" folder resolve on the property.</summary>
    internal const int FolderLockTimeoutSeconds = 30;

    // ------------------------------------------------------------------ rollouts

    public async Task<OperationDataResult<List<ControlRolloutListItemModel>>> ListAsync(CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollouts = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new
            {
                x.Id, x.Name, x.LastRunId,
                SetName = dbContext.ControlSets.Where(s => s.Id == x.ControlSetId).Select(s => s.Name).FirstOrDefault(),
                PropertyCount = dbContext.ControlRolloutProperties
                    .Count(p => p.ControlRolloutId == x.Id && p.WorkflowState != Removed)
            })
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var runIds = rollouts.Where(x => x.LastRunId != null).Select(x => x.LastRunId!.Value).ToList();
        var runs = await dbContext.ControlRolloutRuns.AsNoTracking()
            .Where(x => runIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);

        var items = new List<ControlRolloutListItemModel>();
        foreach (var rollout in rollouts)
        {
            var run = rollout.LastRunId is { } runId ? runs.GetValueOrDefault(runId) : null;
            items.Add(new ControlRolloutListItemModel
            {
                Id = rollout.Id, Name = rollout.Name, SetName = rollout.SetName ?? string.Empty,
                PropertyCount = rollout.PropertyCount,
                LastRun = run == null ? null : RunModel(run, await RunOrderAsync(rollout.Id, ct).ConfigureAwait(false))
            });
        }

        return new OperationDataResult<List<ControlRolloutListItemModel>>(true, items);
    }

    public async Task<OperationDataResult<ControlRolloutModel>> GetAsync(int id, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollout = await LiveRolloutAsync(id, ct).ConfigureAwait(false);
        var properties = await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => x.ControlRolloutId == id && x.WorkflowState != Removed)
            .Join(dbContext.Properties, x => x.PropertyId, p => p.Id,
                (x, p) => new { x.PropertyId, PropertyName = p.Name, x.WorkerTagId })
            .OrderBy(x => x.PropertyName).ThenBy(x => x.PropertyId)
            .ToListAsync(ct).ConfigureAwait(false);

        var model = new ControlRolloutModel
        {
            Id = rollout.Id, ControlSetId = rollout.ControlSetId, Name = rollout.Name,
            DefaultStartDate = rollout.DefaultStartDate, DefaultWorkerTagId = rollout.DefaultWorkerTagId,
            StartHour = rollout.StartHour, Duration = rollout.Duration
        };
        foreach (var property in properties)
        {
            var group = property.WorkerTagId ?? rollout.DefaultWorkerTagId;
            model.Properties.Add(new ControlRolloutPropertyModel
            {
                PropertyId = property.PropertyId, PropertyName = property.PropertyName ?? string.Empty,
                WorkerTagId = property.WorkerTagId,
                GroupHasMembers = await HasMembersAsync(group, property.PropertyId, ct).ConfigureAwait(false)
            });
        }

        return new OperationDataResult<ControlRolloutModel>(true, model);
    }

    public async Task<OperationDataResult<int>> CreateAsync(ControlRolloutModel model, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var properties = await ValidateAsync(model, ct).ConfigureAwait(false);
        var rollout = new ControlRollout();
        Apply(rollout, model);
        await rollout.Create(dbContext).ConfigureAwait(false);
        foreach (var property in properties)
        {
            await new ControlRolloutProperty
            {
                ControlRolloutId = rollout.Id, PropertyId = property.PropertyId, WorkerTagId = property.WorkerTagId
            }.Create(dbContext).ConfigureAwait(false);
        }

        return new OperationDataResult<int>(true, rollout.Id);
    }

    public async Task<OperationResult> UpdateAsync(int id, ControlRolloutModel model, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollout = await dbContext.ControlRollouts
                          .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false)
                      ?? throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RolloutNotFound);
        var properties = await ValidateAsync(model, ct).ConfigureAwait(false);
        Apply(rollout, model);
        await rollout.Update(dbContext).ConfigureAwait(false);

        // The key (rollout, property) is unique in any state: a property that was removed comes back.
        var existing = await dbContext.ControlRolloutProperties.Where(x => x.ControlRolloutId == id)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var property in properties)
        {
            var row = existing.FirstOrDefault(x => x.PropertyId == property.PropertyId);
            if (row == null)
            {
                await new ControlRolloutProperty
                {
                    ControlRolloutId = id, PropertyId = property.PropertyId, WorkerTagId = property.WorkerTagId
                }.Create(dbContext).ConfigureAwait(false);
                continue;
            }

            row.WorkerTagId = property.WorkerTagId;
            row.WorkflowState = Constants.WorkflowStates.Created;
            await row.Update(dbContext).ConfigureAwait(false);
        }

        var kept = properties.Select(x => x.PropertyId).ToHashSet();
        foreach (var row in existing.Where(x => !kept.Contains(x.PropertyId) && x.WorkflowState != Removed))
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    public async Task<OperationDataResult<List<int>>> CheckGroupAsync(int workerTagId, List<int> propertyIds,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var without = new List<int>();
        foreach (var propertyId in (propertyIds ?? []).Distinct())
        {
            if (!await HasMembersAsync(workerTagId, propertyId, ct).ConfigureAwait(false))
            {
                without.Add(propertyId);
            }
        }

        return new OperationDataResult<List<int>>(true, without);
    }

    // ------------------------------------------------------------------ preview and runs

    public async Task<OperationDataResult<List<ControlPreviewRowModel>>> PreviewAsync(int id,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollout = await LiveRolloutAsync(id, ct).ConfigureAwait(false);
        var names = await dbContext.Properties.AsNoTracking()
            .Where(p => dbContext.ControlRolloutProperties.Any(x => x.ControlRolloutId == id
                && x.PropertyId == p.Id && x.WorkflowState != Removed))
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct).ConfigureAwait(false);

        var rows = new List<ControlPreviewRowModel>();
        foreach (var propertyId in await RunOrderAsync(id, ct).ConfigureAwait(false))
        {
            var desired = await builder.BuildAsync(rollout, propertyId, ct).ConfigureAwait(false);
            var existing = await ExistingAsync(propertyId, ct).ConfigureAwait(false);
            foreach (var control in desired)
            {
                var state = existing.Classify(rollout.Id, control);
                rows.Add(new ControlPreviewRowModel
                {
                    PropertyId = propertyId, PropertyName = names.GetValueOrDefault(propertyId) ?? string.Empty,
                    ControlTemplateId = control.ControlTemplateId, Name = control.DanishName,
                    PropertyLocationId = control.PropertyLocationId, Change = state.Change,
                    SkippedReason = state.SkippedReason,
                    Details = control.Rhythm is { } rhythm && state.Change != null
                        ? [ControlRhythmText.Danish(rhythm)]
                        : []
                });
            }
        }

        return new OperationDataResult<List<ControlPreviewRowModel>>(true, rows);
    }

    public async Task<OperationDataResult<ControlRolloutRunModel>> StartRunAsync(int id, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollout = await dbContext.ControlRollouts
                          .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false)
                      ?? throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RolloutNotFound);

        ControlRolloutRun? run = null;
        for (var attempt = 0; run == null; attempt++)
        {
            var number = (await dbContext.ControlRolloutRuns.AsNoTracking()
                .Where(x => x.ControlRolloutId == id)
                .MaxAsync(x => (int?)x.RunNumber, ct).ConfigureAwait(false) ?? 0) + 1;
            var candidate = new ControlRolloutRun { ControlRolloutId = id, RunNumber = number, StartedAt = DateTime.UtcNow };
            try
            {
                await candidate.Create(dbContext).ConfigureAwait(false);
                run = candidate;
            }
            catch (DbUpdateException e) when (attempt == 0 && e.InnerException is MySqlException
                                                  { ErrorCode: MySqlErrorCode.DuplicateKeyEntry })
            {
                // Another request took the number: once more with the next one.
                dbContext.Entry(candidate).State = EntityState.Detached;
            }
        }

        rollout.LastRunId = run.Id;
        await rollout.Update(dbContext).ConfigureAwait(false);
        return new OperationDataResult<ControlRolloutRunModel>(true,
            RunModel(run, await RunOrderAsync(id, ct).ConfigureAwait(false)));
    }

    public async Task<OperationDataResult<ControlPropertyRunResultModel>> RunPropertyAsync(int id, int runId,
        int propertyId, CancellationToken ct = default)
    {
        // Read for every property, so turning the module off between two properties stops at the next one.
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollout = await LiveRolloutAsync(id, ct).ConfigureAwait(false);
        if (!await dbContext.ControlRolloutRuns.AnyAsync(x => x.Id == runId && x.ControlRolloutId == id
                && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RunNotFound);
        }

        var order = await RunOrderAsync(id, ct).ConfigureAwait(false);
        if (!order.Contains(propertyId))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.PropertyNotInRollout);
        }

        var isLast = order[^1] == propertyId;
        var result = new ControlPropertyRunResultModel();
        var ownGroup = await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => x.ControlRolloutId == id && x.PropertyId == propertyId && x.WorkflowState != Removed)
            .Select(x => x.WorkerTagId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (!await HasMembersAsync(ownGroup ?? rollout.DefaultWorkerTagId, propertyId, ct).ConfigureAwait(false))
        {
            result.Failed = 1;
            result.Messages.Add(GroupHasNoMembersText);
            await AddToRunAsync(runId, result, isLast, ct).ConfigureAwait(false);
            return new OperationDataResult<ControlPropertyRunResultModel>(false,
                localization.GetString(ComplianceRolloutErrors.GroupHasNoMembers), result);
        }

        var desired = await builder.BuildAsync(rollout, propertyId, ct).ConfigureAwait(false);
        var existing = await ExistingAsync(propertyId, ct).ConfigureAwait(false);
        if (desired.Any(control => existing.Classify(rollout.Id, control).Change == ControlChange.New)
            && !await ResolveLogbookFolderLockedAsync(propertyId, ct).ConfigureAwait(false))
        {
            result.Failed = 1;
            result.Messages.Add(PropertyBusyText);
            await AddToRunAsync(runId, result, isLast, ct).ConfigureAwait(false);
            return new OperationDataResult<ControlPropertyRunResultModel>(false,
                localization.GetString(ComplianceRolloutErrors.PropertyBusy), result);
        }

        foreach (var control in desired)
        {
            var state = existing.Classify(rollout.Id, control);
            if (state.Change == ControlChange.Unchanged)
            {
                result.Unchanged++;
                continue;
            }

            if (state.Change != ControlChange.New)
            {
                result.Skipped++;
                result.Messages.Add($"{control.DanishName}: {state.SkippedReason}");
                continue;
            }

            var (link, created) = await creator.CreateAsync(rollout, control, runId, state.NextGeneration, ct)
                .ConfigureAwait(false);
            if (!created)
            {
                // Another request made this control at the same moment.
                if (link.ControlRolloutId == rollout.Id)
                {
                    result.Unchanged++;
                }
                else
                {
                    result.Skipped++;
                    result.Messages.Add($"{control.DanishName}: " +
                                        ExistsVia(await RolloutNameAsync(link.ControlRolloutId, ct).ConfigureAwait(false)));
                }
            }
            else if (link.AreaRulePlanningId == 0)
            {
                result.Failed++;
                result.Messages.Add($"{control.DanishName}: {link.PendingChange}");
            }
            else
            {
                result.New++;
            }
        }

        await AddToRunAsync(runId, result, isLast, ct).ConfigureAwait(false);
        return new OperationDataResult<ControlPropertyRunResultModel>(true, result);
    }

    // ------------------------------------------------------------------ helpers

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }

    /// <summary>
    /// Makes sure the property has its "00. Logbøger" folder before any control task is created, under a MariaDB named
    /// lock held only for the resolve. The calendar's resolver is not safe when two requests meet: on one property
    /// both would create the area link, the SDK folder and the seeded rules; on any two properties of a tenant without
    /// the Logbøger area both would seed the area with its fixed id and one fail. So the lock is one per tenant
    /// database (<see cref="FolderLockNameFor"/>): lock names are server-wide and tenants share a server, so a name
    /// per property would also make tenants block each other. Under the lock the second request finds the first one's
    /// folder and area, and so does every create after it. GET_LOCK belongs to the connection, so the connection is
    /// held open from lock to release. False when the lock is not had within <see cref="FolderLockTimeoutSeconds"/>;
    /// nothing is written then.
    /// </summary>
    private async Task<bool> ResolveLogbookFolderLockedAsync(int propertyId, CancellationToken ct)
    {
        await dbContext.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            var database = (await dbContext.Database.SqlQueryRaw<string>("SELECT DATABASE() AS `Value`")
                    .ToListAsync(ct).ConfigureAwait(false))
                .Single();
            var lockName = FolderLockNameFor(database);
            var taken = (await dbContext.Database
                    .SqlQueryRaw<int?>("SELECT GET_LOCK({0}, {1}) AS `Value`", lockName, FolderLockTimeoutSeconds)
                    .ToListAsync(ct).ConfigureAwait(false))
                .SingleOrDefault();
            if (taken != 1)
            {
                return false;
            }

            try
            {
                await ((CalendarService)calendarService).ResolveOrCreateLogbøgerFolderAsync(propertyId)
                    .ConfigureAwait(false);
            }
            finally
            {
                // Not cancellable: a lock left behind would hold the tenant until the connection closes.
                await dbContext.Database.ExecuteSqlRawAsync("SELECT RELEASE_LOCK({0})", [lockName], CancellationToken.None)
                    .ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>MariaDB lock names are at most this long.</summary>
    private const int LockNameMaxLength = 64;

    private const string FolderLockPrefix = "crlog:";

    /// <summary>
    /// "crlog:&lt;database&gt;", or, when that is longer than MariaDB's 64 characters, "crlog:" and the first 32 hex
    /// characters of the SHA-256 of the database name (UTF-8), which is stable for the database.
    /// </summary>
    internal static string FolderLockNameFor(string database)
    {
        var name = FolderLockPrefix + database;
        if (name.Length <= LockNameMaxLength)
        {
            return name;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(database));
        return FolderLockPrefix + Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }

    private async Task<ControlRollout> LiveRolloutAsync(int id, CancellationToken ct) =>
        await dbContext.ControlRollouts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RolloutNotFound);

    private async Task<string> RolloutNameAsync(int id, CancellationToken ct) =>
        await dbContext.ControlRollouts.AsNoTracking().Where(x => x.Id == id).Select(x => x.Name)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? string.Empty;

    /// <summary>The rollout's live properties in the order a run takes them: by name, then id.</summary>
    private async Task<List<int>> RunOrderAsync(int rolloutId, CancellationToken ct) =>
        await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
            .Join(dbContext.Properties, x => x.PropertyId, p => p.Id, (x, p) => new { x.PropertyId, p.Name })
            .OrderBy(x => x.Name).ThenBy(x => x.PropertyId)
            .Select(x => x.PropertyId)
            .ToListAsync(ct).ConfigureAwait(false);

    private async Task<bool> HasMembersAsync(int workerTagId, int propertyId, CancellationToken ct) =>
        workerTagId > 0 &&
        (await membership.GetLiveMemberSiteIdsOnPropertyAsync([workerTagId], propertyId, ct).ConfigureAwait(false))
        .Count > 0;

    /// <summary>Adds the counts in one statement, so requests that run at once never lose each other's numbers.</summary>
    private async Task AddToRunAsync(int runId, ControlPropertyRunResultModel result, bool isLast, CancellationToken ct)
    {
        var (added, unchanged, failed) = (result.New, result.Unchanged, result.Failed);
        var now = DateTime.UtcNow;
        await dbContext.ControlRolloutRuns.Where(x => x.Id == runId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.New, x => x.New + added)
                .SetProperty(x => x.Unchanged, x => x.Unchanged + unchanged)
                .SetProperty(x => x.Failed, x => x.Failed + failed)
                .SetProperty(x => x.FinishedAt, x => isLast ? now : x.FinishedAt)
                .SetProperty(x => x.UpdatedAt, now), ct)
            .ConfigureAwait(false);
    }

    private static ControlRolloutRunModel RunModel(ControlRolloutRun run, List<int> propertyIds) => new()
    {
        RunId = run.Id, RunNumber = run.RunNumber, PropertyIds = propertyIds, StartedAt = run.StartedAt,
        FinishedAt = run.FinishedAt, New = run.New, Changed = run.Changed, Unchanged = run.Unchanged,
        LeftOut = run.LeftOut, Failed = run.Failed
    };

    private static void Apply(ControlRollout rollout, ControlRolloutModel model)
    {
        rollout.ControlSetId = model.ControlSetId;
        rollout.Name = model.Name.Trim();
        rollout.DefaultStartDate = DateTime.SpecifyKind(model.DefaultStartDate.Date, DateTimeKind.Utc);
        rollout.DefaultWorkerTagId = model.DefaultWorkerTagId;
        rollout.StartHour = model.StartHour;
        rollout.Duration = model.Duration;
    }

    /// <summary>The rollout's properties, one row per property, once the model is known to be valid.</summary>
    private async Task<List<ControlRolloutPropertyModel>> ValidateAsync(ControlRolloutModel model, CancellationToken ct)
    {
        var properties = (model.Properties ?? [])
            .GroupBy(x => x.PropertyId).Select(g => g.First()).ToList();
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(model.Name) || model.Name.Trim().Length > NameMaxLength)
        {
            errors.Add(ComplianceRolloutErrors.NameInvalid);
        }

        if (model.DefaultStartDate.Date < DateTime.UtcNow.Date)
        {
            errors.Add(ComplianceRolloutErrors.StartDateInPast);
        }

        if (double.IsNaN(model.StartHour) || model.StartHour < 0 || model.StartHour > LastStartHour)
        {
            errors.Add(ComplianceRolloutErrors.StartHourInvalid);
        }

        if (double.IsNaN(model.Duration) || model.Duration <= 0)
        {
            errors.Add(ComplianceRolloutErrors.DurationInvalid);
        }

        if (properties.Count == 0)
        {
            errors.Add(ComplianceRolloutErrors.PropertiesRequired);
        }
        else if (properties.Any(x => (x.WorkerTagId ?? model.DefaultWorkerTagId) <= 0))
        {
            errors.Add(ComplianceRolloutErrors.GroupRequired);
        }

        if (errors.Count > 0)
        {
            throw ComplianceRequestException.BadRequest(errors);
        }

        if (!await dbContext.ControlSets.AnyAsync(x => x.Id == model.ControlSetId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceControlSetErrors.SetNotFound);
        }

        var ids = properties.Select(x => x.PropertyId).ToList();
        var live = await dbContext.Properties.CountAsync(x => ids.Contains(x.Id) && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);
        if (live != ids.Count)
        {
            throw ComplianceRequestException.BadRequest(ComplianceRolloutErrors.PropertyNotFound);
        }

        return properties;
    }

    private async Task<ExistingLinks> ExistingAsync(int propertyId, CancellationToken ct)
    {
        var links = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId)
            .Select(x => new ExistingLink(x.ControlRolloutId, x.ControlTemplateId, x.LocationKey, x.Part, x.Generation,
                x.State, x.WorkflowState != Removed))
            .ToListAsync(ct).ConfigureAwait(false);
        var rolloutIds = links.Select(x => x.RolloutId).Distinct().ToList();
        var names = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => rolloutIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        return new ExistingLinks(links, names);
    }

    private sealed record ExistingLink(int RolloutId, int TemplateId, int LocationKey, ControlTaskPart Part,
        int Generation, ControlState State, bool Live);

    /// <summary>What a run does with a wanted control. NextGeneration is set for New only.</summary>
    private sealed record KeyState(ControlChange? Change, string? SkippedReason, int NextGeneration);

    /// <summary>The links already on a property (every rollout, every state) and the names of their rollouts.</summary>
    private sealed class ExistingLinks(IReadOnlyList<ExistingLink> links, IReadOnlyDictionary<int, string> rolloutNames)
    {
        /// <summary>
        /// Skipped when the template shows no field; Unchanged when this rollout has a live link on the key (a closed
        /// control stays untouched); Skipped when another rollout has a live link that is not closed (one control per
        /// property, template and place); otherwise New, as the generation after every row the key ever had.
        /// </summary>
        public KeyState Classify(int rolloutId, DesiredControl control)
        {
            if (control.SkipReason != null)
            {
                return new KeyState(null, control.SkipReason, 0);
            }

            var key = links.Where(x => x.TemplateId == control.ControlTemplateId && x.LocationKey == control.LocationKey
                                       && x.Part == control.Part).ToList();
            if (key.Any(x => x.Live && x.RolloutId == rolloutId))
            {
                return new KeyState(ControlChange.Unchanged, null, 0);
            }

            var other = key.FirstOrDefault(x => x.Live && x.State != ControlState.Closed);
            if (other != null)
            {
                return new KeyState(null, ExistsVia(rolloutNames.GetValueOrDefault(other.RolloutId) ?? string.Empty), 0);
            }

            return new KeyState(ControlChange.New, null, key.Count == 0 ? 1 : key.Max(x => x.Generation) + 1);
        }
    }
}
