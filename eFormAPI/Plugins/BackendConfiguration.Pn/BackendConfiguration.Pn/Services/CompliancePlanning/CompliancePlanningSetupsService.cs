#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <inheritdoc />
internal sealed class CompliancePlanningSetupsService(
    BackendConfigurationPnDbContext dbContext,
    CompliancePlanningService planning,
    NotStartedControlDeleter deleter,
    IBackendConfigurationLocalizationService localization,
    ILogger<CompliancePlanningSetupsService> logger) : ICompliancePlanningSetupsService
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The SourceKey of Microting's locked Miljøtilsyn control (Resources/ComplianceSets/miljoetilsyn.json).</summary>
    internal const string MiljoetilsynKey = "miljoetilsyn";

    /// <summary>The live controls of the rollouts (not closed), with their task's state and group.</summary>
    private sealed record LiveControl(int Id, int RolloutId, int PropertyId, ControlTaskPart Part, string Name,
        ControlEffectiveState State, bool HasGroup, bool HasDate);

    // ------------------------------------------------------------------ the list

    public async Task<OperationDataResult<List<PlanningSetupModel>>> ListAsync(CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        // A deleted setup whose reset left live controls (see ResetAsync) stays listed, so "Slet" can be pressed again.
        var rollouts = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => x.WorkflowState != Removed
                || dbContext.ControlTaskLinks.Any(l => l.ControlRolloutId == x.Id
                    && l.WorkflowState != Removed && l.State != ControlState.Closed))
            .Select(x => new { x.Id, x.Name, x.ControlSetId, SavedAt = x.UpdatedAt ?? x.CreatedAt })
            .ToListAsync(ct).ConfigureAwait(false);
        if (rollouts.Count == 0)
        {
            return new OperationDataResult<List<PlanningSetupModel>>(true, []);
        }

        var rolloutIds = rollouts.Select(x => x.Id).ToList();
        var setIds = rollouts.Select(x => x.ControlSetId).Distinct().ToList();
        var sets = await dbContext.ControlSets.AsNoTracking()
            .Where(x => setIds.Contains(x.Id))
            .Select(x => new { x.Id, x.IsLocked, x.SourceKey, Live = x.WorkflowState != Removed })
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var properties = (await dbContext.ControlRolloutProperties.AsNoTracking()
                .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
                .Join(dbContext.Properties, x => x.PropertyId, p => p.Id,
                    (x, p) => new { x.ControlRolloutId, x.PropertyId, p.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.ControlRolloutId)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Name).ThenBy(x => x.PropertyId)
                .Select(x => new PlanningSetupPropertyModel { PropertyId = x.PropertyId, PropertyName = x.Name ?? "" })
                .ToList());
        var runCounts = await dbContext.ControlRolloutRuns.AsNoTracking()
            .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed)
            .GroupBy(x => x.ControlRolloutId)
            .Select(g => new { RolloutId = g.Key, Count = g.Max(x => x.RunNumber) })
            .ToDictionaryAsync(x => x.RolloutId, x => x.Count, ct).ConfigureAwait(false);
        var controls = (await LiveControlsAsync(rolloutIds, ct).ConfigureAwait(false))
            .ToLookup(x => x.RolloutId);
        // A deleted setup has no properties of its own left: it shows those its live controls are on.
        var leftOver = controls.Where(g => !properties.ContainsKey(g.Key))
            .ToDictionary(g => g.Key, g => g.Select(x => x.PropertyId).Distinct().ToList());
        if (leftOver.Count > 0)
        {
            var ids = leftOver.Values.SelectMany(x => x).Distinct().ToList();
            var names = await dbContext.Properties.AsNoTracking().Where(x => ids.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
            foreach (var (rolloutId, propertyIds) in leftOver)
            {
                properties[rolloutId] = propertyIds
                    .Select(id => new PlanningSetupPropertyModel
                    {
                        PropertyId = id, PropertyName = names.GetValueOrDefault(id) ?? ""
                    })
                    .OrderBy(x => x.PropertyName).ThenBy(x => x.PropertyId).ToList();
            }
        }

        var items = rollouts.Select(rollout =>
            {
                var set = sets.GetValueOrDefault(rollout.ControlSetId);
                var main = controls[rollout.Id].Where(x => x.Part == ControlTaskPart.Main).ToList();
                var setupProperties = (properties.GetValueOrDefault(rollout.Id) ?? [])
                    .Select(property =>
                    {
                        var onProperty = main.Where(x => x.PropertyId == property.PropertyId).ToList();
                        return new PlanningSetupPropertyModel
                        {
                            PropertyId = property.PropertyId,
                            PropertyName = property.PropertyName,
                            TaskCount = onProperty.Count,
                            NotStartedCount = onProperty.Count(x => x.State == ControlEffectiveState.NotStarted),
                            RunningCount = onProperty.Count(IsRunning),
                            PausedCount = onProperty.Count(IsPaused)
                        };
                    })
                    .ToList();

                return new PlanningSetupModel
                {
                    RolloutId = rollout.Id,
                    Name = rollout.Name,
                    ControlSetId = rollout.ControlSetId,
                    IsMiljoetilsyn = set is { IsLocked: true, SourceKey: MiljoetilsynKey },
                    ControlRemoved = set is not { Live: true },
                    Properties = setupProperties,
                    // The live controls the setup made, as the property pages list them (not the set's rows: a setup that
                    // was not run, or only partly, would otherwise promise tasks no property page shows).
                    TaskCount = main.Count,
                    OwnPointsCount = controls[rollout.Id].Count(x => x.Part == ControlTaskPart.OwnPoints),
                    NotStartedCount = main.Count(x => x.State == ControlEffectiveState.NotStarted),
                    PlannedCount = main.Count(IsScheduled),
                    RunningCount = main.Count(IsRunning),
                    PausedCount = main.Count(IsPaused),
                    RunCount = runCounts.GetValueOrDefault(rollout.Id),
                    SavedAt = rollout.SavedAt
                };
            })
            // "Miljøtilsyn står altid øverst."
            .OrderByDescending(x => x.IsMiljoetilsyn).ThenBy(x => x.Name).ThenBy(x => x.RolloutId)
            .ToList();
        return new OperationDataResult<List<PlanningSetupModel>>(true, items);
    }

    private static bool IsRunning(LiveControl control) =>
        control.State is ControlEffectiveState.Running or ControlEffectiveState.RunningOutside;

    private static bool IsPaused(LiveControl control) =>
        control.State is ControlEffectiveState.Paused or ControlEffectiveState.PausedOutside;

    /// <summary>A start date and a group: what the property page counts as planned, in any state.</summary>
    private static bool IsScheduled(LiveControl control) => control is { HasGroup: true, HasDate: true };

    /// <summary>Not started and scheduled: what "Start planlagte" starts.</summary>
    private static bool IsPlanned(LiveControl control) =>
        control.State == ControlEffectiveState.NotStarted && IsScheduled(control);

    /// <summary>One query per table: the links, their tasks and the tasks' groups.</summary>
    private async Task<List<LiveControl>> LiveControlsAsync(List<int> rolloutIds, CancellationToken ct)
    {
        var links = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed
                        && x.State != ControlState.Closed)
            .Select(x => new
            {
                x.Id, x.ControlRolloutId, x.PropertyId, x.Part, x.State, x.AreaRulePlanningId, x.WrittenName
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var taskIds = links.Where(x => x.AreaRulePlanningId != 0).Select(x => x.AreaRulePlanningId).ToList();
        var tasks = await dbContext.AreaRulePlannings.AsNoTracking()
            .Where(x => taskIds.Contains(x.Id) && x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Status, HasDate = x.StartDate != null })
            .ToDictionaryAsync(x => x.Id, x => new { x.Status, x.HasDate }, ct).ConfigureAwait(false);
        var withGroup = (await dbContext.AreaRulePlanningWorkerTags.AsNoTracking()
                .Where(x => taskIds.Contains(x.AreaRulePlanningId) && x.WorkflowState != Removed)
                .Select(x => x.AreaRulePlanningId)
                .Distinct()
                .ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        return links.Select(x => new LiveControl(x.Id, x.ControlRolloutId, x.PropertyId, x.Part, x.WrittenName,
                ControlEffectiveStateReader.Read(x.State,
                    tasks.TryGetValue(x.AreaRulePlanningId, out var task) ? task.Status : null,
                    x.AreaRulePlanningId != 0),
                withGroup.Contains(x.AreaRulePlanningId),
                tasks.TryGetValue(x.AreaRulePlanningId, out var dated) && dated.HasDate))
            .ToList();
    }

    // ------------------------------------------------------------------ Start planlagte

    public async Task<OperationDataResult<PlanningStartPlannedResultModel>> StartPlannedAsync(
        PlanningStartPlannedModel model, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var wanted = model.RolloutIds ?? [];
        var rolloutIds = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => wanted.Contains(x.Id) && x.WorkflowState != Removed)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var main = (await LiveControlsAsync(rolloutIds, ct).ConfigureAwait(false))
            .Where(x => x.Part == ControlTaskPart.Main && IsNotStarted(x.State))
            .ToList();
        var planned = main.Where(IsPlanned).OrderBy(x => x.PropertyId).ThenBy(x => x.Id).ToList();
        var result = new PlanningStartPlannedResultModel { NotPlanned = main.Count - planned.Count };
        if (planned.Count == 0)
        {
            return new OperationDataResult<PlanningStartPlannedResultModel>(true, result);
        }

        // Each control with its task's own (planned) start date; a date that has passed is refused until changed.
        var started = (await planning.ApplyAsync(new ControlPlanningActionModel
            {
                Action = ControlPlanningAction.Start, LinkIds = planned.Select(x => x.Id).ToList()
            }, ct).ConfigureAwait(false)).Model ?? [];
        var byId = planned.ToDictionary(x => x.Id);
        var propertyIds = planned.Select(x => x.PropertyId).Distinct().ToList();
        var propertyNames = await dbContext.Properties.AsNoTracking()
            .Where(x => propertyIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);
        foreach (var one in started.Where(x => byId.ContainsKey(x.LinkId)))
        {
            if (one.Success)
            {
                result.Started++;
                continue;
            }

            var control = byId[one.LinkId];
            result.Failures.Add(
                $"{propertyNames.GetValueOrDefault(control.PropertyId)}: {control.Name}: {one.Message}");
        }

        return new OperationDataResult<PlanningStartPlannedResultModel>(true, result);
    }

    // ------------------------------------------------------------------ Nulstil

    public async Task<OperationResult> ResetAsync(int rolloutId, CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        var setupLive = await dbContext.ControlRollouts
            .AnyAsync(x => x.Id == rolloutId && x.WorkflowState != Removed, ct).ConfigureAwait(false);
        // Every property a run of the setup can touch: its own, and those it still has controls on.
        var linked = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed && x.State != ControlState.Closed)
            .Select(x => x.PropertyId).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        // A deleted setup that still has controls (its last pass failed) may be reset again; otherwise it is gone.
        if (!setupLive && linked.Count == 0)
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.RolloutNotFound);
        }

        var own = await dbContext.ControlRolloutProperties.AsNoTracking()
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
            .Select(x => x.PropertyId)
            .ToListAsync(ct).ConfigureAwait(false);
        var propertyIds = linked.Union(own).Order().ToList();
        var failures = await ResetPropertiesAsync(rolloutId, propertyIds, ct).ConfigureAwait(false);
        if (failures.Count > 0)
        {
            // "Nulstil" can be tried again; what was done is not undone and is not done twice.
            return ResetIncomplete(failures);
        }

        if (!setupLive)
        {
            return new OperationResult(true);
        }

        dbContext.ChangeTracker.Clear();
        var templates = await dbContext.ControlRolloutTemplates
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        var properties = await dbContext.ControlRolloutProperties
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        // Miljøtilsyn's step-1 choices per property (E3) belong to the setup too.
        var elements = await dbContext.ControlSetupElements
            .Where(x => x.ControlRolloutId == rolloutId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var row in templates)
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }

        foreach (var row in elements)
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }

        foreach (var row in properties)
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }

        // Runs are kept for the record; the control's next run makes a new setup, "Kørt 1 gang".
        var rollout = await dbContext.ControlRollouts.FirstAsync(x => x.Id == rolloutId, ct).ConfigureAwait(false);
        await rollout.Delete(dbContext).ConfigureAwait(false);

        // A run of the setup that was waiting for a property's lock may have made controls there after that property
        // was reset. Runs now refuse the removed setup (checked under the lock), so a second pass under the same
        // locks clears what such a run made; usually it finds nothing.
        failures = await ResetPropertiesAsync(rolloutId, propertyIds, ct).ConfigureAwait(false);
        if (failures.Count > 0)
        {
            // The deleted setup keeps those controls until "Nulstil" of it is tried again (see the check above).
            logger.LogWarning("Reset of rollout {RolloutId} left controls after the setup was removed: {Failures}",
                rolloutId, string.Join(" ", failures));
            return ResetIncomplete(failures);
        }

        return new OperationResult(true);
    }

    private OperationResult ResetIncomplete(List<string> failures) => new(false, string.Join(" ",
        [localization.GetString(CompliancePlanningErrors.ResetIncomplete), ..failures]));

    /// <summary>Resets each property under the property's lock a run takes; returns what could not be done.</summary>
    private async Task<List<string>> ResetPropertiesAsync(int rolloutId, List<int> propertyIds, CancellationToken ct)
    {
        var failures = new List<string>();
        if (propertyIds.Count == 0)
        {
            return failures;
        }

        var database = await ComplianceNamedLocks.DatabaseNameAsync(dbContext, ct).ConfigureAwait(false);
        foreach (var propertyId in propertyIds)
        {
            var done = await ComplianceNamedLocks.WithNamedLockAsync(dbContext,
                ComplianceNamedLocks.PropertyLockNameFor(database, propertyId),
                ComplianceRolloutService.PropertyLockTimeoutSeconds,
                () => ResetPropertyAsync(rolloutId, propertyId, failures, ct), ct).ConfigureAwait(false);
            if (!done)
            {
                failures.Add(localization.GetString(ComplianceRolloutErrors.PropertyBusy));
            }
        }

        return failures;
    }

    /// <summary>
    /// Decision E0-reset A: a control that has not started is deleted (no rounds, nothing lost); one that runs or is
    /// paused, or whose task changed outside Compliance, is closed with its rounds, cases and reports kept. Main
    /// parts first, so own points never outlive their control.
    /// </summary>
    private async Task ResetPropertyAsync(int rolloutId, int propertyId, List<string> failures, CancellationToken ct)
    {
        var controls = (await LiveControlsAsync([rolloutId], ct).ConfigureAwait(false))
            .Where(x => x.PropertyId == propertyId)
            .OrderBy(x => x.Part).ThenBy(x => x.Id)
            .ToList();
        foreach (var control in controls)
        {
            try
            {
                if (IsNotStarted(control.State))
                {
                    var link = await dbContext.ControlTaskLinks.FirstAsync(x => x.Id == control.Id, ct)
                        .ConfigureAwait(false);
                    await deleter.DeleteAsync(link, link.LastRunId, link.LastChange, ct).ConfigureAwait(false);
                    continue;
                }

                var closed = await planning.CloseOneAsync(control.Id, ct).ConfigureAwait(false);
                if (!closed.Success)
                {
                    failures.Add($"{control.Name}: {closed.Message}");
                }
            }
            catch (ControlChangeRefusedException e)
            {
                dbContext.ChangeTracker.Clear();
                failures.Add($"{control.Name}: {e.Message}");
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                dbContext.ChangeTracker.Clear();
                SentrySdk.CaptureException(e);
                logger.LogError(e, "Reset of rollout {RolloutId} failed for control link {LinkId}", rolloutId,
                    control.Id);
                failures.Add($"{control.Name}: {localization.GetString(ComplianceTemplateErrors.UnexpectedError)}");
            }
        }
    }

    private static bool IsNotStarted(ControlEffectiveState state) =>
        state is ControlEffectiveState.NotStarted or ControlEffectiveState.NotCreated;

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }
}
