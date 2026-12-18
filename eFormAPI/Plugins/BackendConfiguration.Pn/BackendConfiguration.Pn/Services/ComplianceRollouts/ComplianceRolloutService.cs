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
        // A property out of the rollout is run only to leave its controls out: nothing is made there.
        var inRollout = await InRolloutAsync(id, propertyId, ct).ConfigureAwait(false);
        if (inRollout)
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
            await RunOwnControlAsync(own, control, runId, now, result, ct).ConfigureAwait(false);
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
    private async Task RunOwnControlAsync(ControlTaskLink own, DesiredControl control, int runId, DateTime now,
        ControlPropertyRunResultModel result, CancellationToken ct)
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
    /// the group, applied by its own state (NotStarted at once, Running or Paused waiting for "Anvend"), and a rename of
    /// the main template ("&lt;main&gt; – egne punkter", Danish only, at once as the main's). Its form is its own and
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
    /// "&lt;main&gt; – egne punkter" (renamed as the main is, at once and in Danish only), and their own form.
    /// </summary>
    private static DesiredControl OwnPointsDesired(ControlTaskLink ownPoints, DesiredControl main) => main with
    {
        Part = ControlTaskPart.OwnPoints, CheckListId = ownPoints.WrittenCheckListId,
        DanishName = main.OwnPointsDanishName ?? ownPoints.WrittenName, Names = []
    };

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

    /// <summary>
    /// Runs <paramref name="body"/> under the MariaDB named lock; false, with nothing run, when the lock is not had
    /// within <paramref name="timeoutSeconds"/>. GET_LOCK belongs to the connection, so the connection is held open
    /// from lock to release; a lock taken again inside (the folder lock inside the property lock) shares it.
    /// </summary>
    private async Task<bool> WithNamedLockAsync(string lockName, int timeoutSeconds, Func<Task> body,
        CancellationToken ct)
    {
        await dbContext.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        try
        {
            var taken = (await dbContext.Database
                    .SqlQueryRaw<int?>("SELECT GET_LOCK({0}, {1}) AS `Value`", lockName, timeoutSeconds)
                    .ToListAsync(ct).ConfigureAwait(false))
                .SingleOrDefault();
            if (taken != 1)
            {
                return false;
            }

            try
            {
                await body().ConfigureAwait(false);
            }
            finally
            {
                // Not cancellable: a lock left behind would hold the others until the connection closes.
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

    private async Task<string> DatabaseNameAsync(CancellationToken ct) =>
        (await dbContext.Database.SqlQueryRaw<string>("SELECT DATABASE() AS `Value`")
            .ToListAsync(ct).ConfigureAwait(false))
        .Single();

    /// <summary>MariaDB lock names are at most this long.</summary>
    private const int LockNameMaxLength = 64;

    private const string FolderLockPrefix = "crlog:";

    /// <summary>
    /// "crlog:&lt;database&gt;", or, when that is longer than MariaDB's 64 characters, "crlog:" and the first 32 hex
    /// characters of the SHA-256 of the database name (UTF-8), which is stable for the database.
    /// </summary>
    internal static string FolderLockNameFor(string database) => LockName(FolderLockPrefix, database);

    private const string PropertyLockPrefix = "crprop:";

    /// <summary>
    /// "crprop:&lt;database&gt;:&lt;property id&gt;", hashed as <see cref="FolderLockNameFor"/> when longer than 64
    /// characters: one lock per property of a tenant, so tenants on one server never block each other.
    /// </summary>
    internal static string PropertyLockNameFor(string database, int propertyId) =>
        LockName(PropertyLockPrefix, $"{database}:{propertyId}");

    private static string LockName(string prefix, string key)
    {
        var name = prefix + key;
        if (name.Length <= LockNameMaxLength)
        {
            return name;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return prefix + Convert.ToHexString(hash)[..32].ToLowerInvariant();
    }

    private async Task<ControlRollout> LiveRolloutAsync(int id, CancellationToken ct) =>
        await dbContext.ControlRollouts.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct).ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RolloutNotFound);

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
