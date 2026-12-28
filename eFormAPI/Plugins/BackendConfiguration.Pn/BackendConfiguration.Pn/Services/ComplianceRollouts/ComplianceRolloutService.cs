#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using MySqlConnector;
using Sentry;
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
    IBackendConfigurationLocalizationService localization,
    ControlChangeApplier applier,
    ControlOrphanAdopter adopter,
    IBackendConfigurationTaskWizardService taskWizardService,
    IComplianceControlSetService setService,
    ILogger<ComplianceRolloutService> logger) : IComplianceRolloutService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int NameMaxLength = 250;
    private const double LastStartHour = 23.5;

    /// <summary>The reason a control is skipped because another rollout already made it.</summary>
    internal static string ExistsVia(string rolloutName) => $"findes allerede via {rolloutName}";

    /// <summary>The refusal of a property whose group has no live member there (Q5), as the run reports it.</summary>
    internal const string GroupHasNoMembersText = "Gruppen har ingen medarbejdere på ejendommen";

    /// <summary>The refusal of a property when another request holds its lock or the tenant's folder lock too long.</summary>
    internal const string PropertyBusyText = "Ejendommen behandles af en anden kørsel. Prøv igen om lidt";

    /// <summary>Preview detail of a left-out control that has not started: its task is deleted.</summary>
    internal const string LeftOutDeletedText = "Opgaven slettes";

    /// <summary>Preview detail of a left-out control that runs or is paused: it is never stopped by a rollout.</summary>
    internal const string LeftOutKeptText = "Kører videre, til den lukkes";

    /// <summary>Preview detail of a control a run left out that the rollout wants again.</summary>
    internal const string BackInScopeText = "Med i udrulningen igen";

    /// <summary>Seconds a request waits for another request's "00. Logbøger" folder resolve on the property.</summary>
    internal const int FolderLockTimeoutSeconds = 30;

    /// <summary>
    /// Seconds a request waits for another request on the same property; a property request of about 16 controls is
    /// short, and the folder lock inside it waits <see cref="FolderLockTimeoutSeconds"/>.
    /// </summary>
    internal const int PropertyLockTimeoutSeconds = 60;

    // ------------------------------------------------------------------ rollouts

    public async Task<OperationDataResult<List<ControlRolloutListItemModel>>> ListAsync(CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollouts = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new
            {
                x.Id, x.Name, x.LastRunId, x.ControlSetId,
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
                Id = rollout.Id, Name = rollout.Name, ControlSetId = rollout.ControlSetId,
                SetName = rollout.SetName ?? string.Empty,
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
            StartHour = rollout.StartHour, Duration = rollout.Duration,
            Templates = await PlanRowsAsync(rollout, ct).ConfigureAwait(false),
            RunCount = await dbContext.ControlRolloutRuns.AsNoTracking()
                .Where(x => x.ControlRolloutId == id && x.WorkflowState != Removed)
                .MaxAsync(x => (int?)x.RunNumber, ct).ConfigureAwait(false) ?? 0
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

        await SavePlanAsync(rollout.Id, model.Templates, ct).ConfigureAwait(false);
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

        await SavePlanAsync(id, model.Templates, ct).ConfigureAwait(false);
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

    public async Task<OperationDataResult<ControlRolloutPlanModel>> PlanAsync(ControlRolloutPlanRequestModel model,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var set = await setService.GetAsync(model.ControlSetId, ct).ConfigureAwait(false);
        var rows = await LiveSetRowsAsync(model.ControlSetId, ct).ConfigureAwait(false);
        var propertyIds = (model.PropertyIds ?? []).Distinct().ToList();
        var plan = new ControlRolloutPlanModel();

        var folderPaths = await FolderPathsAsync(rows.Select(x => x.ControlTemplateId).ToList(), ct)
            .ConfigureAwait(false);
        // One control per property, template and place (part 3): a task another setup already has on a property is
        // skipped there. Only the property itself is counted: per-place rows depend on the places of each property.
        var templateIds = rows.Select(x => x.ControlTemplateId).Distinct().ToList();
        var others = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => propertyIds.Contains(x.PropertyId) && templateIds.Contains(x.ControlTemplateId)
                        && x.ControlRolloutId != model.RolloutId && x.WorkflowState != Removed
                        && x.State != ControlState.Closed && x.Part == ControlTaskPart.Main && x.LocationKey == 0)
            .Join(dbContext.ControlRollouts, x => x.ControlRolloutId, r => r.Id,
                (x, r) => new { x.ControlTemplateId, x.PropertyId, r.Name })
            .ToListAsync(ct).ConfigureAwait(false);
        // The set service gives the rows in the same order (SortOrder, then id), with their names and rhythm.
        var facts = set.Model?.Templates ?? [];
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var fact = i < facts.Count && facts[i].ControlTemplateId == row.ControlTemplateId ? facts[i] : null;
            plan.Tasks.Add(new ControlRolloutPlanTaskModel
            {
                ControlSetTemplateId = row.Id, ControlTemplateId = row.ControlTemplateId,
                Name = fact?.TemplateName ?? string.Empty, FieldCount = fact?.FieldCount ?? 0,
                RhythmText = fact?.RhythmText ?? string.Empty,
                FolderPath = folderPaths.GetValueOrDefault(row.ControlTemplateId) ?? string.Empty,
                ExistsVia = row.AppliesTo != ControlAppliesTo.Property
                    ? []
                    : others.Where(x => x.ControlTemplateId == row.ControlTemplateId)
                        .GroupBy(x => x.Name)
                        .Select(g => new ControlRolloutPlanExistsModel
                        {
                            RolloutName = g.Key, PropertyCount = g.Select(x => x.PropertyId).Distinct().Count()
                        })
                        .OrderBy(x => x.RolloutName).ToList()
            });
        }

        // The groups with a live member on at least one chosen property, in two round trips.
        var pairs = new List<(int PropertyId, int TagId)>();
        var tagIds = await membership.GetTagIdsWithLiveMembersAsync(ct).ConfigureAwait(false);
        foreach (var propertyId in propertyIds)
        {
            pairs.AddRange(tagIds.Select(tagId => (propertyId, tagId)));
        }

        var members = await membership.GetLiveMemberSiteIdsByPropertyAndTagAsync(pairs, ct).ConfigureAwait(false);
        var names = await applier.GroupNamesAsync(tagIds, ct).ConfigureAwait(false);
        foreach (var tagId in tagIds)
        {
            var without = propertyIds.Where(p => members.GetValueOrDefault((p, tagId)) is not { Count: > 0 }).ToList();
            if (without.Count == propertyIds.Count)
            {
                continue;
            }

            plan.Groups.Add(new ControlRolloutPlanGroupModel
            {
                Id = tagId, Name = names(tagId) ?? $"#{tagId}", PropertyCount = propertyIds.Count - without.Count,
                PropertyIdsWithout = without
            });
        }

        plan.Groups = plan.Groups.OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id)
            .ToList();
        return new OperationDataResult<ControlRolloutPlanModel>(true, plan);
    }

    /// <summary>"Miljøtilsyn › Kontrolplan" per template, from the root folder down; templates outside a folder are left out.</summary>
    private async Task<Dictionary<int, string>> FolderPathsAsync(List<int> templateIds, CancellationToken ct)
    {
        var folderOf = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => templateIds.Contains(x.Id) && x.ControlFolderId != null)
            .ToDictionaryAsync(x => x.Id, x => x.ControlFolderId!.Value, ct).ConfigureAwait(false);
        if (folderOf.Count == 0)
        {
            return [];
        }

        var folders = await dbContext.ControlFolders.AsNoTracking()
            .ToDictionaryAsync(x => x.Id, x => new { x.Name, x.ParentId }, ct).ConfigureAwait(false);
        return folderOf.ToDictionary(x => x.Key, x =>
        {
            var path = new List<string>();
            for (int? id = x.Value; id is { } folderId && folders.TryGetValue(folderId, out var folder)
                                    && path.Count < folders.Count; id = folder.ParentId)
            {
                path.Insert(0, folder.Name);
            }

            return string.Join(" › ", path);
        });
    }

    /// <summary>The set's live rows, as a run takes them: SortOrder, then id.</summary>
    private Task<List<ControlSetTemplate>> LiveSetRowsAsync(int setId, CancellationToken ct) =>
        dbContext.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .ToListAsync(ct);

    /// <summary>
    /// The plan per task as the run page reads it: the stored rows for every live set row, a set row added since with
    /// the rollout's one start date and group. Null for a rollout saved without a plan (before E2): sent back unchanged
    /// by an editor that knows no plan, it must not switch the rollout to plan mode. Writes nothing.
    /// </summary>
    private async Task<List<ControlRolloutTemplateModel>?> PlanRowsAsync(ControlRollout rollout, CancellationToken ct)
    {
        var stored = await ControlDesiredStateBuilder.PlanOfAsync(dbContext, rollout.Id, ct).ConfigureAwait(false);
        if (stored.Count == 0)
        {
            return null;
        }

        return (await LiveSetRowsAsync(rollout.ControlSetId, ct).ConfigureAwait(false))
            .Select(row =>
            {
                var planned = stored.GetValueOrDefault(row.Id);
                return new ControlRolloutTemplateModel
                {
                    ControlSetTemplateId = row.Id,
                    StartDate = planned != null ? planned.StartDate : rollout.DefaultStartDate.Date,
                    WorkerTagId = planned != null ? planned.WorkerTagId : rollout.DefaultWorkerTagId
                };
            })
            .ToList();
    }

    /// <summary>
    /// Writes the plan per task: one row per task, a removed row revived (the key is unique in any state), and the
    /// rows of tasks no longer sent removed. Null keeps the rollout without a plan.
    /// </summary>
    private async Task SavePlanAsync(int rolloutId, List<ControlRolloutTemplateModel>? templates, CancellationToken ct)
    {
        if (templates == null)
        {
            return;
        }

        var existing = await dbContext.ControlRolloutTemplates.Where(x => x.ControlRolloutId == rolloutId)
            .ToListAsync(ct).ConfigureAwait(false);
        var byRow = existing.ToDictionary(x => x.ControlSetTemplateId);
        foreach (var task in templates)
        {
            var startDate = DateTime.SpecifyKind(task.StartDate!.Value.Date, DateTimeKind.Utc);
            var row = byRow.GetValueOrDefault(task.ControlSetTemplateId);
            if (row == null)
            {
                await new ControlRolloutTemplate
                {
                    ControlRolloutId = rolloutId, ControlSetTemplateId = task.ControlSetTemplateId,
                    StartDate = startDate, WorkerTagId = task.WorkerTagId
                }.Create(dbContext).ConfigureAwait(false);
                continue;
            }

            row.StartDate = startDate;
            row.WorkerTagId = task.WorkerTagId;
            row.WorkflowState = Constants.WorkflowStates.Created;
            await row.Update(dbContext).ConfigureAwait(false);
        }

        var kept = templates.Select(x => x.ControlSetTemplateId).ToHashSet();
        foreach (var row in existing.Where(x => !kept.Contains(x.ControlSetTemplateId) && x.WorkflowState != Removed))
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }
    }

    // ------------------------------------------------------------------ preview and runs

    public async Task<OperationDataResult<List<ControlPreviewRowModel>>> PreviewAsync(int id,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollout = await LiveRolloutAsync(id, ct).ConfigureAwait(false);
        await RequireLiveSetAsync(rollout.ControlSetId, ct).ConfigureAwait(false);
        var order = await RunOrderAsync(id, ct).ConfigureAwait(false);
        var names = await dbContext.Properties.AsNoTracking()
            .Where(p => order.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, ct).ConfigureAwait(false);
        var danishId = await applier.DanishLanguageIdAsync(ct).ConfigureAwait(false);
        var now = DateTime.UtcNow;

        var rows = new List<ControlPreviewRowModel>();
        foreach (var propertyId in order)
        {
            var propertyName = names.GetValueOrDefault(propertyId) ?? string.Empty;
            var desired = await InRolloutAsync(id, propertyId, ct).ConfigureAwait(false)
                ? await builder.BuildAsync(rollout, propertyId, ct).ConfigureAwait(false)
                : [];
            var existing = await ExistingAsync(propertyId, ct).ConfigureAwait(false);
            var groupNames = await applier.GroupNamesAsync(desired.Select(x => x.WorkerTagId)
                .Concat(existing.Of(rollout.Id).Select(x => x.WrittenWorkerTagId)).Distinct().ToList(), ct)
                .ConfigureAwait(false);
            foreach (var control in desired)
            {
                var state = existing.Classify(rollout.Id, control);
                var row = new ControlPreviewRowModel
                {
                    PropertyId = propertyId, PropertyName = propertyName,
                    ControlTemplateId = control.ControlTemplateId, Name = control.DanishName,
                    PropertyLocationId = control.PropertyLocationId, Change = state.Change,
                    SkippedReason = state.SkippedReason,
                    Details = control.Rhythm is { } rhythm && state.Change == ControlChange.New
                        ? [ControlRhythmText.Danish(rhythm)]
                        : []
                };
                if (state.Own is { } own)
                {
                    await PreviewOwnAsync(row, own, control, danishId, now, groupNames, ct).ConfigureAwait(false);
                    // The own points are renamed with the main control: warn when that overwrites their local edit.
                    if (own.AreaRulePlanningId > 0 && existing.OwnPointsOf(own) is { AreaRulePlanningId: > 0 } ownPoints
                        && !row.OverwritesLocalEdit)
                    {
                        row.OverwritesLocalEdit = await applier.OverwritesLocalEditAsync(ownPoints,
                            OwnPointsDesired(ownPoints, control), danishId, ct).ConfigureAwait(false);
                    }
                }

                rows.Add(row);
            }

            foreach (var link in existing.LeftOut(rollout.Id, desired, now).Where(x => x.Part == ControlTaskPart.Main))
            {
                rows.Add(new ControlPreviewRowModel
                {
                    PropertyId = propertyId, PropertyName = propertyName, ControlTemplateId = link.ControlTemplateId,
                    Name = link.WrittenName, PropertyLocationId = link.PropertyLocationId,
                    Change = ControlChange.LeftOut,
                    Details = [link.State == ControlState.NotStarted ? LeftOutDeletedText : LeftOutKeptText]
                });
            }
        }

        return new OperationDataResult<List<ControlPreviewRowModel>>(true, rows);
    }

    /// <summary>What a run does with a control this rollout already has, as the preview shows it.</summary>
    private async Task PreviewOwnAsync(ControlPreviewRowModel row, ControlTaskLink own, DesiredControl control,
        int danishId, DateTime now, Func<int, string?> groupNames, CancellationToken ct)
    {
        row.Change = ControlChange.Unchanged;
        if (own.AreaRulePlanningId == 0)
        {
            if (ControlOrphanAdopter.IsDue(own, now))
            {
                row.Change = ControlChange.New;
                row.Details = control.Rhythm is { } rhythm ? [ControlRhythmText.Danish(rhythm)] : [];
            }

            return;
        }

        var difference = ControlDiff.Compare(own, control);
        var running = own.State is ControlState.Running or ControlState.Paused;
        var backInScope = own.LastChange == ControlChange.LeftOut;
        if ((difference == ControlDifference.None && !(running && own.PendingChange != null) && !backInScope)
            || own.State == ControlState.Closed
            || !await dbContext.AreaRulePlannings.AnyAsync(x => x.Id == own.AreaRulePlanningId
                && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            return;
        }

        // As the applier decides: a Running or Paused control whose only difference is the change already waiting
        // for "Anvend" stays Unchanged; a waiting change the template no longer wants is cleared, which is Changed.
        var waiting = running ? difference & ControlDiff.WaitsForApply : ControlDifference.None;
        var pending = waiting == ControlDifference.None
            ? null
            : ControlChangeApplier.PendingJson(waiting, own, control, groupNames);
        if (difference == waiting && ControlChangeApplier.SamePending(pending, own.PendingChange) && !backInScope)
        {
            return;
        }

        row.Change = ControlChange.Changed;
        row.Details = ControlDiff.Describe(difference, own, control, groupNames).ToList();
        if (backInScope)
        {
            row.Details.Insert(0, BackInScopeText);
        }
        row.OverwritesLocalEdit = await applier.OverwritesLocalEditAsync(own, control, danishId, ct)
            .ConfigureAwait(false);
    }

    public async Task<OperationDataResult<ControlRolloutRunModel>> StartRunAsync(int id, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var rollout = await dbContext.ControlRollouts
                          .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false)
                      ?? throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RolloutNotFound);
        await RequireLiveSetAsync(rollout.ControlSetId, ct).ConfigureAwait(false);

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
        await RequireLiveSetAsync(rollout.ControlSetId, ct).ConfigureAwait(false);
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
        // A property out of the rollout is run only to leave its controls out: nothing is made there.
        var inRollout = await InRolloutAsync(id, propertyId, ct).ConfigureAwait(false);
        // With a plan per task (E2) the builder makes a task whose group has no member here unassigned instead.
        if (inRollout && !await dbContext.ControlRolloutTemplates.AnyAsync(x => x.ControlRolloutId == id
                && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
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
        }

        // One request at a time per property: a second tab, or "Kør igen" while the first run is still going, reads
        // the links the first one wrote, so nothing is made, changed or deleted twice.
        var completed = await WithNamedLockAsync(PropertyLockNameFor(await DatabaseNameAsync(ct).ConfigureAwait(false),
                propertyId), PropertyLockTimeoutSeconds,
            () => RunControlsAsync(rollout, runId, propertyId, inRollout, result, ct), ct).ConfigureAwait(false);
        if (!completed || result.Messages.Contains(PropertyBusyText))
        {
            result.Failed = 1;
            result.Messages.Clear();
            result.Messages.Add(PropertyBusyText);
            (result.New, result.Changed, result.Unchanged, result.LeftOut, result.Skipped) = (0, 0, 0, 0, 0);
            await AddToRunAsync(runId, result, isLast, ct).ConfigureAwait(false);
            return new OperationDataResult<ControlPropertyRunResultModel>(false,
                localization.GetString(ComplianceRolloutErrors.PropertyBusy), result);
        }

        await AddToRunAsync(runId, result, isLast, ct).ConfigureAwait(false);
        return new OperationDataResult<ControlPropertyRunResultModel>(true, result);
    }

    /// <summary>The body of a property request, under the property's lock.</summary>
    private async Task RunControlsAsync(ControlRollout rollout, int runId, int propertyId, bool inRollout,
        ControlPropertyRunResultModel result, CancellationToken ct)
    {
        var desired = inRollout ? await builder.BuildAsync(rollout, propertyId, ct).ConfigureAwait(false) : [];
        // Under the lock and after the rows are read: the set and its rows are deleted together, so a set still live
        // here means the rows read were its own; a deleted one must not drive a run (spec E0, call 5).
        await RequireLiveSetAsync(rollout.ControlSetId, ct).ConfigureAwait(false);

        var existing = await ExistingAsync(propertyId, ct).ConfigureAwait(false);
        var now = DateTime.UtcNow;
        var makesTasks = desired.Any(control => existing.Classify(rollout.Id, control) is var state
                                                && (state.Change == ControlChange.New
                                                    || state.Own is { } own && ControlOrphanAdopter.IsDue(own, now)));
        if (makesTasks && !await ResolveLogbookFolderLockedAsync(propertyId, ct).ConfigureAwait(false))
        {
            // Nothing written: the caller reports the property busy.
            result.Messages.Add(PropertyBusyText);
            return;
        }

        foreach (var control in desired)
        {
            var state = existing.Classify(rollout.Id, control);
            var done = await GuardedAsync(control.DanishName, result,
                () => RunControlAsync(rollout, runId, control, state, now, result, ct), ct).ConfigureAwait(false);
            // A control's own points follow it, main first (spec section 8): its rhythm and group, by its own state.
            if (done && state.Own is { AreaRulePlanningId: > 0 } main && existing.OwnPointsOf(main) is { } ownPoints)
            {
                await GuardedAsync(ownPoints.WrittenName, result,
                    () => FollowMainAsync(ownPoints, control, runId, ct), ct).ConfigureAwait(false);
            }
        }

        foreach (var link in existing.LeftOut(rollout.Id, desired, now))
        {
            await GuardedAsync(link.WrittenName, result, () => LeaveOutAsync(link, runId, result, ct), ct)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One control: skipped, created, its crashed create resolved, or compared with what was last written. An error
    /// in one control is counted Failed with a fixed text (the exception goes only to Sentry and the log), and the
    /// next control still runs.
    /// </summary>
    private async Task<bool> GuardedAsync(string controlName, ControlPropertyRunResultModel result, Func<Task> step,
        CancellationToken ct)
    {
        try
        {
            await step().ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ControlChangeRefusedException e)
        {
            dbContext.ChangeTracker.Clear();
            result.Failed++;
            result.Messages.Add($"{controlName}: {e.Message}");
            return false;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "Rollout control {ControlName} could not be processed", controlName);
            dbContext.ChangeTracker.Clear();
            result.Failed++;
            result.Messages.Add($"{controlName}: {localization.GetString(ComplianceRolloutErrors.ControlNotProcessed)}");
            return false;
        }
    }

    private async Task RunControlAsync(ControlRollout rollout, int runId, DesiredControl control, KeyState state,
        DateTime now, ControlPropertyRunResultModel result, CancellationToken ct)
    {
        if (state.Own is { } own)
        {
            await RunOwnControlAsync(rollout, own, control, runId, now, result, ct).ConfigureAwait(false);
            return;
        }

        if (state.Change != ControlChange.New)
        {
            result.Skipped++;
            result.Messages.Add($"{control.DanishName}: {state.SkippedReason}");
            return;
        }

        var (link, created) = await creator.CreateAsync(rollout, control, runId, state.NextGeneration, ct)
            .ConfigureAwait(false);
        if (created)
        {
            CountCreate(link, control, result);
        }
        else if (link.ControlRolloutId == rollout.Id)
        {
            // Another request made this control at the same moment.
            result.Unchanged++;
        }
        else
        {
            result.Skipped++;
            result.Messages.Add($"{control.DanishName}: " +
                                ExistsVia(await RolloutNameAsync(link.ControlRolloutId, ct).ConfigureAwait(false)));
        }
    }

    /// <summary>A control this rollout already has: its crashed create resolved, or compared and changed.</summary>
    private async Task RunOwnControlAsync(ControlRollout rollout, ControlTaskLink own, DesiredControl control, int runId,
        DateTime now, ControlPropertyRunResultModel result, CancellationToken ct)
    {
        if (own.AreaRulePlanningId == 0)
        {
            if (!ControlOrphanAdopter.IsDue(own, now))
            {
                // Possibly still being made by another request.
                result.Unchanged++;
                return;
            }

            CountCreate(await adopter.ResolveAsync(own, control, runId, ct).ConfigureAwait(false), control, result);
            return;
        }

        if (MustRecreate(own, control))
        {
            await RecreateUnassignedAsync(rollout, own, control, runId, result, ct).ConfigureAwait(false);
            return;
        }

        switch (await applier.ApplyAsync(own, control, runId, ct).ConfigureAwait(false))
        {
            case ControlChange.Changed:
                result.Changed++;
                break;
            case ControlChange.Unchanged:
                result.Unchanged++;
                break;
        }
    }

    /// <summary>
    /// The own-points link of a control (Task 11) follows what the rollout wants for its main control: the rhythm and
    /// the group and a rename of the main template ("&lt;main&gt; – egne punkter", Danish only), each applied by its
    /// own state: NotStarted at once, Running or Paused waiting for "Anvend" like the main. Its form is its own and
    /// stays as written. A link whose task the own points have not made yet is the own points'
    /// to retry (on the next save of the form); the run leaves it alone. Not counted: the main control is.
    /// </summary>
    private async Task FollowMainAsync(ControlTaskLink ownPoints, DesiredControl main, int runId, CancellationToken ct)
    {
        if (ownPoints.AreaRulePlanningId == 0)
        {
            return;
        }

        await applier.ApplyAsync(ownPoints, OwnPointsDesired(ownPoints, main), runId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// What the rollout wants for a control's own points: the main control's rhythm and group, the Danish name
    /// "&lt;main&gt; – egne punkter" (renamed as the main is: Danish only, waiting for "Anvend" on a Running or Paused
    /// control), and their own form.
    /// </summary>
    private static DesiredControl OwnPointsDesired(ControlTaskLink ownPoints, DesiredControl main) => main with
    {
        Part = ControlTaskPart.OwnPoints, CheckListId = ownPoints.WrittenCheckListId,
        DanishName = main.OwnPointsDanishName ?? ownPoints.WrittenName, Names = []
    };

    /// <summary>
    /// Call 2 of the E2 spec: today's rail refuses <c>UpdateTask</c> on a task with no group, so a NotStarted control
    /// that is or becomes unassigned (group 0) and must change its name, form, rhythm or group is made again instead.
    /// It has no rounds. A change of the start date alone is a plain <c>ChangeStartDate</c> and needs no new task.
    /// </summary>
    private static bool MustRecreate(ControlTaskLink own, DesiredControl control)
    {
        if (own.State != ControlState.NotStarted)
        {
            return false;
        }

        var difference = ControlDiff.Compare(own, control) & ~ControlDifference.StartDate;
        return difference != ControlDifference.None
               && (own.WrittenWorkerTagId == 0 || (control.WorkerTagId == 0 && difference.HasFlag(ControlDifference.Group)));
    }

    /// <summary>
    /// Deletes the task of a NotStarted control (as leaving it out does) and makes it again on the same link, with
    /// what the rollout wants now. Counted Changed, or Failed when the new task could not be made (the link then waits
    /// with no task, as any failed create, for the next run to make it).
    /// </summary>
    private async Task RecreateUnassignedAsync(ControlRollout rollout, ControlTaskLink own, DesiredControl control,
        int runId, ControlPropertyRunResultModel result, CancellationToken ct)
    {
        if (!await dbContext.AreaRulePlannings.AnyAsync(x => x.Id == own.AreaRulePlanningId
                && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            // Deleted outside Compliance, as ControlChangeApplier: the link remembers, "Opret igen" makes it again.
            result.Unchanged++;
            return;
        }

        var deleted = await taskWizardService.DeleteTaskDeferredRetraction(own.AreaRulePlanningId)
            .ConfigureAwait(false);
        if (!deleted.Success)
        {
            throw new ControlChangeRefusedException(deleted.Message);
        }

        dbContext.ChangeTracker.Clear();
        var link = await dbContext.ControlTaskLinks.FirstAsync(x => x.Id == own.Id, ct).ConfigureAwait(false);
        link.AreaRulePlanningId = 0;
        link.ItemPlanningId = 0;
        link.PendingChange = null;
        link.LastChange = ControlChange.Changed;
        link = await creator.CreateTaskAsync(rollout, control, link, runId, ct).ConfigureAwait(false);
        if (link.AreaRulePlanningId == 0)
        {
            result.Failed++;
            result.Messages.Add($"{control.DanishName}: {link.PendingChange}");
        }
        else
        {
            result.Changed++;
        }
    }

    private static void CountCreate(ControlTaskLink link, DesiredControl control, ControlPropertyRunResultModel result)
    {
        if (link.AreaRulePlanningId == 0)
        {
            result.Failed++;
            result.Messages.Add($"{control.DanishName}: {link.PendingChange}");
        }
        else
        {
            result.New++;
        }
    }

    /// <summary>
    /// A live control the rollout no longer wants (template out of the set, place deleted, property out of the
    /// rollout). NotStarted: its task has no rounds and is deleted, and the link with it. Running or Paused: never
    /// stopped by a rollout (decision 9); it is listed under "Udeladt" until an administrator closes it.
    /// </summary>
    private async Task LeaveOutAsync(ControlTaskLink leftOut, int runId, ControlPropertyRunResultModel result,
        CancellationToken ct)
    {
        var link = await dbContext.ControlTaskLinks.FirstAsync(x => x.Id == leftOut.Id, ct).ConfigureAwait(false);
        if (link.State != ControlState.NotStarted)
        {
            // Still listed under "Udeladt", and counted on every run; written only the first time.
            if (link.LastChange != ControlChange.LeftOut)
            {
                link.LastChange = ControlChange.LeftOut;
                link.LastRunId = runId;
                await link.Update(dbContext).ConfigureAwait(false);
            }

            CountLeftOut(link, result);
            return;
        }

        var taskId = link.AreaRulePlanningId;
        if (taskId == 0)
        {
            // A crashed create: its task may exist without the link pointing at it. It is deleted with the link
            // rather than stranded, but only when it is the one candidate and was made within ten minutes after the
            // link, when the crashed create could have made it; a later task may be a customer's own and is never
            // deleted. Otherwise the link stays, counted Failed, and nothing is guessed.
            var orphans = await adopter.OrphansAsync(link, [link.WrittenCheckListId], ct).ConfigureAwait(false);
            var ids = string.Join(", ", orphans.Select(x => x.Id));
            var refusal = orphans.Count switch
            {
                > 1 => ControlOrphanAdopter.SeveralCandidates(ids),
                1 when !ControlOrphanAdopter.MadeByTheCrashedCreate(link, orphans[0]) =>
                    ControlOrphanAdopter.NotDeletedMaybeHandMade(ids),
                _ => null
            };
            if (refusal != null)
            {
                link.PendingChange = refusal;
                link.LastRunId = runId;
                await link.Update(dbContext).ConfigureAwait(false);
                throw new ControlChangeRefusedException(refusal);
            }

            taskId = orphans.Count == 1 ? orphans[0].Id : 0;
        }

        if (taskId != 0 && await dbContext.AreaRulePlannings.AnyAsync(x => x.Id == taskId
                && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            var deleted = await taskWizardService.DeleteTaskDeferredRetraction(taskId).ConfigureAwait(false);
            if (!deleted.Success)
            {
                throw new ControlChangeRefusedException(deleted.Message);
            }

            link = await dbContext.ControlTaskLinks.FirstAsync(x => x.Id == leftOut.Id, ct).ConfigureAwait(false);
        }

        link.LastChange = ControlChange.LeftOut;
        link.LastRunId = runId;
        await link.Delete(dbContext).ConfigureAwait(false);
        CountLeftOut(link, result);
    }

    /// <summary>A control's own points are left out with it and counted with it, not on their own.</summary>
    private static void CountLeftOut(ControlTaskLink link, ControlPropertyRunResultModel result)
    {
        if (link.Part == ControlTaskPart.Main)
        {
            result.LeftOut++;
        }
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
    private async Task<bool> ResolveLogbookFolderLockedAsync(int propertyId, CancellationToken ct) =>
        await WithNamedLockAsync(FolderLockNameFor(await DatabaseNameAsync(ct).ConfigureAwait(false)),
            FolderLockTimeoutSeconds,
            async () => await ((CalendarService)calendarService).ResolveOrCreateLogbøgerFolderAsync(propertyId)
                .ConfigureAwait(false), ct).ConfigureAwait(false);

    private Task<bool> WithNamedLockAsync(string lockName, int timeoutSeconds, Func<Task> body, CancellationToken ct) =>
        ComplianceNamedLocks.WithNamedLockAsync(dbContext, lockName, timeoutSeconds, body, ct);

    private Task<string> DatabaseNameAsync(CancellationToken ct) => ComplianceNamedLocks.DatabaseNameAsync(dbContext, ct);

    /// <inheritdoc cref="ComplianceNamedLocks.FolderLockNameFor"/>
    internal static string FolderLockNameFor(string database) => ComplianceNamedLocks.FolderLockNameFor(database);

    /// <inheritdoc cref="ComplianceNamedLocks.PropertyLockNameFor"/>
    internal static string PropertyLockNameFor(string database, int propertyId) =>
        ComplianceNamedLocks.PropertyLockNameFor(database, propertyId);

    private async Task<ControlRollout> LiveRolloutAsync(int id, CancellationToken ct) =>
        await dbContext.ControlRollouts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RolloutNotFound);

    /// <summary>
    /// A set deleted after it ran keeps its rollout for Planlægning, but the rollout is not run again (spec E0, call
    /// 5): its rows are gone, so a run (or its preview) would leave every control out. 404.
    /// </summary>
    private async Task RequireLiveSetAsync(int setId, CancellationToken ct)
    {
        if (!await dbContext.ControlSets.AnyAsync(x => x.Id == setId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceControlSetErrors.SetNotFound);
        }
    }

    private async Task<string> RolloutNameAsync(int id, CancellationToken ct) =>
        await dbContext.ControlRollouts.AsNoTracking().Where(x => x.Id == id).Select(x => x.Name)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? string.Empty;

    /// <summary>
    /// The properties a run takes, in order: the rollout's live properties by name, then id; then, the same way, the
    /// properties taken out of the rollout that still have a live control of it that is not closed, so a run can
    /// leave those out (Task 9).
    /// </summary>
    private async Task<List<int>> RunOrderAsync(int rolloutId, CancellationToken ct)
    {
        var live = await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
            .Join(dbContext.Properties, x => x.PropertyId, p => p.Id, (x, p) => new { x.PropertyId, p.Name })
            .OrderBy(x => x.Name).ThenBy(x => x.PropertyId)
            .Select(x => x.PropertyId)
            .ToListAsync(ct).ConfigureAwait(false);
        var leftOut = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed && x.State != ControlState.Closed
                        && !live.Contains(x.PropertyId))
            .Select(x => x.PropertyId).Distinct()
            .Join(dbContext.Properties, x => x, p => p.Id, (x, p) => new { PropertyId = x, p.Name })
            .OrderBy(x => x.Name).ThenBy(x => x.PropertyId)
            .Select(x => x.PropertyId)
            .ToListAsync(ct).ConfigureAwait(false);
        return [..live, ..leftOut];
    }

    private Task<bool> InRolloutAsync(int rolloutId, int propertyId, CancellationToken ct) =>
        dbContext.ControlRolloutProperties.AnyAsync(x => x.ControlRolloutId == rolloutId
            && x.PropertyId == propertyId && x.WorkflowState != Removed, ct);

    private async Task<bool> HasMembersAsync(int workerTagId, int propertyId, CancellationToken ct) =>
        workerTagId > 0 &&
        (await membership.GetLiveMemberSiteIdsOnPropertyAsync([workerTagId], propertyId, ct).ConfigureAwait(false))
        .Count > 0;

    /// <summary>Adds the counts in one statement, so requests that run at once never lose each other's numbers.</summary>
    private async Task AddToRunAsync(int runId, ControlPropertyRunResultModel result, bool isLast, CancellationToken ct)
    {
        var (added, changed, unchanged, leftOut, failed) =
            (result.New, result.Changed, result.Unchanged, result.LeftOut, result.Failed);
        var now = DateTime.UtcNow;
        await dbContext.ControlRolloutRuns.Where(x => x.Id == runId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(x => x.New, x => x.New + added)
                .SetProperty(x => x.Changed, x => x.Changed + changed)
                .SetProperty(x => x.Unchanged, x => x.Unchanged + unchanged)
                .SetProperty(x => x.LeftOut, x => x.LeftOut + leftOut)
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

        // With a plan per task (E2) the dates and groups are checked per task and the defaults are the first task's.
        var planned = model.Templates != null;
        if (planned)
        {
            ValidatePlan(model, errors);
        }
        else if (model.DefaultStartDate.Date < DateTime.UtcNow.Date)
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
        else if (!planned && properties.Any(x => (x.WorkerTagId ?? model.DefaultWorkerTagId) <= 0))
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

        if (planned)
        {
            var rows = (await LiveSetRowsAsync(model.ControlSetId, ct).ConfigureAwait(false)).Select(x => x.Id).ToHashSet();
            var sent = model.Templates!.Select(x => x.ControlSetTemplateId).ToList();
            if (rows.Count == 0 || sent.Count != sent.Distinct().Count() || !rows.SetEquals(sent))
            {
                throw ComplianceRequestException.BadRequest(ComplianceRolloutErrors.TasksInvalid);
            }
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

    /// <summary>
    /// The plan per task: each task a start date today or later and a group (0 allowed: unassigned where no group fits).
    /// The defaults that older readers use are written from the first task.
    /// </summary>
    private static void ValidatePlan(ControlRolloutModel model, List<string> errors)
    {
        var tasks = model.Templates!;
        if (tasks.Any(x => x.StartDate == null))
        {
            errors.Add(ComplianceRolloutErrors.TaskStartDateRequired);
        }
        else if (tasks.Any(x => x.StartDate!.Value.Date < DateTime.UtcNow.Date))
        {
            errors.Add(ComplianceRolloutErrors.StartDateInPast);
        }

        if (tasks.Any(x => x.WorkerTagId is null or < 0))
        {
            errors.Add(ComplianceRolloutErrors.TaskGroupRequired);
        }

        if (tasks.Count > 0 && errors.Count == 0)
        {
            model.DefaultStartDate = tasks[0].StartDate!.Value;
            model.DefaultWorkerTagId = tasks[0].WorkerTagId!.Value;
        }
    }

    private async Task<ExistingLinks> ExistingAsync(int propertyId, CancellationToken ct)
    {
        var links = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId)
            .ToListAsync(ct).ConfigureAwait(false);
        var rolloutIds = links.Select(x => x.ControlRolloutId).Distinct().ToList();
        var names = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => rolloutIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        return new ExistingLinks(links, names);
    }

    /// <summary>
    /// What a run does with a wanted control. NextGeneration is set for New only; Own is this rollout's live link on
    /// the key, which the run compares, adopts or leaves alone.
    /// </summary>
    private sealed record KeyState(ControlChange? Change, string? SkippedReason, int NextGeneration,
        ControlTaskLink? Own = null);

    /// <summary>The links already on a property (every rollout, every state) and the names of their rollouts.</summary>
    private sealed class ExistingLinks(IReadOnlyList<ControlTaskLink> links, IReadOnlyDictionary<int, string> rolloutNames)
    {
        private static bool IsLive(ControlTaskLink link) => link.WorkflowState != Removed;

        /// <summary>
        /// Skipped when the template shows no field; this rollout's live link when it has one on the key (Unchanged
        /// until compared); Skipped when another rollout has a live link that is not closed (one control per
        /// property, template and place); otherwise New, as the generation after every row the key ever had.
        /// </summary>
        public KeyState Classify(int rolloutId, DesiredControl control)
        {
            if (control.SkipReason != null)
            {
                return new KeyState(null, control.SkipReason, 0);
            }

            var key = links.Where(x => x.ControlTemplateId == control.ControlTemplateId
                                       && x.LocationKey == control.LocationKey && x.Part == control.Part).ToList();
            var own = key.FirstOrDefault(x => IsLive(x) && x.ControlRolloutId == rolloutId);
            if (own != null)
            {
                return new KeyState(ControlChange.Unchanged, null, 0, own);
            }

            var other = key.FirstOrDefault(x => IsLive(x) && x.State != ControlState.Closed);
            if (other != null)
            {
                return new KeyState(null,
                    ExistsVia(rolloutNames.GetValueOrDefault(other.ControlRolloutId) ?? string.Empty), 0);
            }

            return new KeyState(ControlChange.New, null, key.Count == 0 ? 1 : key.Max(x => x.Generation) + 1);
        }

        /// <summary>The live own-points link of a main link (same key and generation); null when it has none.</summary>
        public ControlTaskLink? OwnPointsOf(ControlTaskLink main) =>
            links.FirstOrDefault(x => IsLive(x) && x.Part == ControlTaskPart.OwnPoints
                                      && x.ControlRolloutId == main.ControlRolloutId
                                      && x.ControlTemplateId == main.ControlTemplateId
                                      && x.LocationKey == main.LocationKey && x.Generation == main.Generation);

        /// <summary>This rollout's live links.</summary>
        public IEnumerable<ControlTaskLink> Of(int rolloutId) =>
            links.Where(x => IsLive(x) && x.ControlRolloutId == rolloutId);

        /// <summary>
        /// This rollout's live links that are not closed and whose key is no longer wanted. A template that is still
        /// in the set but now shows no field ("Ingen felter vises") is still wanted: a fields edit never deletes a task.
        /// A link with no task that may still be in the making (<see cref="ControlOrphanAdopter.IsDue"/>) waits.
        /// </summary>
        public IEnumerable<ControlTaskLink> LeftOut(int rolloutId, IReadOnlyList<DesiredControl> desired, DateTime now)
        {
            // A rollout wants main controls only; a control's own points (Task 11) are wanted while their main is.
            var wanted = desired.Select(x => (x.ControlTemplateId, x.LocationKey, x.Part)).ToHashSet();
            return Of(rolloutId).Where(x => x.State != ControlState.Closed
                                            && !wanted.Contains((x.ControlTemplateId, x.LocationKey,
                                                ControlTaskPart.Main))
                                            && (x.AreaRulePlanningId != 0 || ControlOrphanAdopter.IsDue(x, now)))
                .OrderBy(x => x.Id);
        }
    }
}
