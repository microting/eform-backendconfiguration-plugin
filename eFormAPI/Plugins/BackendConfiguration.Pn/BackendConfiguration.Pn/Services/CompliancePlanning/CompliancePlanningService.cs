#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Sentry;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <inheritdoc />
internal sealed class CompliancePlanningService(
    BackendConfigurationPnDbContext dbContext,
    ItemsPlanningPnDbContext itemsPlanningDbContext,
    IEFormCoreService coreHelper,
    IWorkerTagMembershipService membership,
    IBackendConfigurationTaskListService taskList,
    IControlTaskUpdateModelSource updateModels,
    IBackendConfigurationCalendarService calendarService,
    ControlDesiredStateBuilder builder,
    ControlTaskCreator creator,
    IBackendConfigurationLocalizationService localization,
    ILogger<CompliancePlanningService> logger) : ICompliancePlanningService
{
    private const string Removed = Constants.WorkflowStates.Removed;

    internal const string GroupHasNoMembersWarning = "Gruppen har ingen medarbejdere på ejendommen";
    internal const string GroupDeletedWarning = "Gruppen findes ikke længere";

    // ------------------------------------------------------------------ the list

    public async Task<OperationDataResult<CompliancePlanningModel>> GetAsync(int propertyId, int? rolloutId = null,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        if (!await dbContext.Properties.AnyAsync(x => x.Id == propertyId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.PropertyNotFound);
        }

        // The newest generation of each key: a control made again replaces its closed one in the list.
        var links = (await dbContext.ControlTaskLinks.AsNoTracking()
                .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => (x.ControlTemplateId, x.LocationKey, x.Part))
            .Select(g => g.OrderByDescending(x => x.Generation).First())
            .Where(x => rolloutId == null || x.ControlRolloutId == rolloutId)
            .OrderBy(x => x.Id)
            .ToList();
        var model = new CompliancePlanningModel();
        if (links.Count == 0)
        {
            return new OperationDataResult<CompliancePlanningModel>(true, model);
        }

        var taskIds = links.Select(x => x.AreaRulePlanningId).Where(x => x != 0).ToList();
        var tasks = await dbContext.AreaRulePlannings.AsNoTracking()
            .Where(x => taskIds.Contains(x.Id) && x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.Status, x.StartDate, x.RepeatType, x.RepeatEvery, x.AreaRuleId })
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var taskTags = (await dbContext.AreaRulePlanningWorkerTags.AsNoTracking()
                .Where(x => taskIds.Contains(x.AreaRulePlanningId) && x.WorkflowState != Removed)
                .Select(x => new { x.AreaRulePlanningId, x.TagId })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.AreaRulePlanningId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.TagId).Min());
        var placeIds = links.Where(x => x.PropertyLocationId != null).Select(x => x.PropertyLocationId!.Value).ToList();
        var places = await dbContext.PropertyLocations.AsNoTracking()
            .Where(x => placeIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Name, ct).ConfigureAwait(false);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await using var sdk = core.DbContextHelper.GetDbContext();
        var danishId = await sdk.Languages.AsNoTracking().Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var ruleIds = tasks.Values.Select(x => x.AreaRuleId).ToList();
        var names = (await dbContext.AreaRuleTranslations.AsNoTracking()
                .Where(x => ruleIds.Contains(x.AreaRuleId) && x.LanguageId == danishId && x.WorkflowState != Removed)
                .Select(x => new { x.AreaRuleId, x.Name })
                .ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.AreaRuleId)
            .ToDictionary(g => g.Key, g => g.First().Name);
        var groupOf = links.ToDictionary(x => x.Id, x => taskTags.TryGetValue(x.AreaRulePlanningId, out var tag)
            ? tag
            : x.WrittenWorkerTagId);
        var groupIds = groupOf.Values.Distinct().ToList();
        var groups = await sdk.Tags.AsNoTracking()
            .Where(x => groupIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => new { x.Name, Live = x.WorkflowState != Removed }, ct)
            .ConfigureAwait(false);
        var withMembers = await membership.GetLiveMemberSiteIdsByTagOnPropertyAsync(propertyId, ct)
            .ConfigureAwait(false);
        var ownPoints = await OwnPointsCountsAsync(propertyId, sdk, ct).ConfigureAwait(false);

        var ownPointLinks = links.Where(x => x.Part == ControlTaskPart.OwnPoints).ToList();
        foreach (var link in links.Where(x => x.Part == ControlTaskPart.Main))
        {
            var task = link.AreaRulePlanningId != 0 ? tasks.GetValueOrDefault(link.AreaRulePlanningId) : null;
            var state = ControlEffectiveStateReader.Read(link.State, task?.Status, link.AreaRulePlanningId != 0);
            if (link.LastChange == ControlChange.LeftOut && state == ControlEffectiveState.Closed)
            {
                // A left-out control once closed has nothing left to do.
                continue;
            }

            var groupId = groupOf[link.Id];
            var group = groups.GetValueOrDefault(groupId);
            var row = new ControlPlanningRowModel
            {
                LinkId = link.Id,
                Name = task != null && names.TryGetValue(task.AreaRuleId, out var name) && !string.IsNullOrEmpty(name)
                    ? name
                    : link.WrittenName,
                PlaceName = link.PropertyLocationId is { } placeId ? places.GetValueOrDefault(placeId) : null,
                RhythmText = ControlRhythmText.Danish(new ControlRhythm(task?.RepeatType ?? link.WrittenRepeatType,
                    task?.RepeatEvery ?? link.WrittenRepeatEvery)),
                StartDate = task?.StartDate,
                WorkerTagId = groupId,
                WorkerTagName = group?.Name ?? string.Empty,
                State = state,
                StateText = ControlEffectiveStateReader.Danish(state),
                LastChange = link.LastChange,
                PendingChangeText = ControlPendingChange.Parse(link.PendingChange)?.Text,
                OwnPointsCount = ownPoints.GetValueOrDefault((link.ControlTemplateId, link.LocationKey)),
                OwnPointsLinkId = ownPointLinks.FirstOrDefault(x => x.ControlTemplateId == link.ControlTemplateId
                    && x.LocationKey == link.LocationKey && x.Generation == link.Generation)?.Id
            };
            if (state is not (ControlEffectiveState.Closed or ControlEffectiveState.DeletedOutside
                or ControlEffectiveState.NotCreated))
            {
                if (group is not { Live: true })
                {
                    row.Warnings.Add(GroupDeletedWarning);
                }
                else if (!withMembers.TryGetValue(groupId, out var members) || members.Count == 0)
                {
                    row.Warnings.Add(GroupHasNoMembersWarning);
                }
            }

            (link.LastChange == ControlChange.LeftOut ? model.LeftOut : model.Controls).Add(row);
        }

        return new OperationDataResult<CompliancePlanningModel>(true, model);
    }

    /// <summary>The live top-level fields of each own-points form on the property, by (main template, place).</summary>
    private async Task<Dictionary<(int TemplateId, int LocationKey), int>> OwnPointsCountsAsync(int propertyId,
        Microting.eForm.Infrastructure.MicrotingDbContext sdk, CancellationToken ct)
    {
        var forms = await (from form in dbContext.ControlOwnPointForms.AsNoTracking()
                           join template in dbContext.ControlTemplates.AsNoTracking()
                               on form.ControlTemplateId equals template.Id
                           where form.PropertyId == propertyId && form.WorkflowState != Removed
                                 && template.WorkflowState != Removed
                           select new { form.ForControlTemplateId, form.LocationKey, template.CheckListId })
            .ToListAsync(ct).ConfigureAwait(false);
        if (forms.Count == 0)
        {
            return [];
        }

        var formIds = forms.Select(x => x.CheckListId).Distinct().ToList();
        var fieldsPerForm = await (from field in sdk.Fields.AsNoTracking()
                                   join page in sdk.CheckLists.AsNoTracking() on field.CheckListId equals page.Id
                                   where page.ParentId != null && formIds.Contains(page.ParentId.Value)
                                         && page.WorkflowState != Removed && field.WorkflowState != Removed
                                         && field.ParentFieldId == null
                                   group field by page.ParentId!.Value into g
                                   select new { FormId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.FormId, x => x.Count, ct).ConfigureAwait(false);
        return forms.GroupBy(x => (x.ForControlTemplateId, x.LocationKey))
            .ToDictionary(g => g.Key, g => g.Sum(x => fieldsPerForm.GetValueOrDefault(x.CheckListId)));
    }

    // ------------------------------------------------------------------ actions

    public async Task<OperationDataResult<List<ControlActionResultModel>>> ApplyAsync(ControlPlanningActionModel model,
        CancellationToken ct = default)
    {
        await RequireOnAsync(ct).ConfigureAwait(false);
        if (!Enum.IsDefined(model.Action))
        {
            throw ComplianceRequestException.BadRequest(CompliancePlanningErrors.ActionInvalid);
        }

        var requested = (model.LinkIds ?? []).Distinct().ToList();
        var done = new HashSet<int>();
        var results = new List<ControlActionResultModel>();
        foreach (var linkId in requested.Where(done.Add))
        {
            var propertyId = model.Action == ControlPlanningAction.ApplyPending
                ? await dbContext.ControlTaskLinks.AsNoTracking().Where(x => x.Id == linkId)
                    .Select(x => (int?)x.PropertyId).FirstOrDefaultAsync(ct).ConfigureAwait(false)
                : null;
            if (propertyId == null)
            {
                await ApplyWithOwnPointsAsync(model, linkId, requested, done, results, ct).ConfigureAwait(false);
                continue;
            }

            // "Anvend" takes the property's lock a rollout run takes, so a run never writes over what it applies.
            var lockName = ComplianceNamedLocks.PropertyLockNameFor(
                await ComplianceNamedLocks.DatabaseNameAsync(dbContext, ct).ConfigureAwait(false), propertyId.Value);
            var applied = new List<ControlActionResultModel>();
            if (await ComplianceNamedLocks.WithNamedLockAsync(dbContext, lockName,
                    ComplianceRolloutService.PropertyLockTimeoutSeconds,
                    () => ApplyWithOwnPointsAsync(model, linkId, requested, done, applied, ct), ct).ConfigureAwait(false))
            {
                results.AddRange(applied);
            }
            else
            {
                results.Add(new ControlActionResultModel
                {
                    LinkId = linkId, Message = localization.GetString(ComplianceRolloutErrors.PropertyBusy)
                });
            }
        }

        return new OperationDataResult<List<ControlActionResultModel>>(true, results);
    }

    /// <summary>One control, then its own points, which follow it main first (spec section 8).</summary>
    private async Task ApplyWithOwnPointsAsync(ControlPlanningActionModel model, int linkId, List<int> requested,
        HashSet<int> done, List<ControlActionResultModel> results, CancellationToken ct)
    {
        var result = await ApplyOneAsync(model, linkId, ct).ConfigureAwait(false);
        results.Add(result);
        if (!result.Success || model.Action == ControlPlanningAction.Recreate)
        {
            return;
        }

        foreach (var follower in await OwnPointsOfAsync(linkId, ct).ConfigureAwait(false))
        {
            if (requested.Contains(follower.Id) || !done.Add(follower.Id)
                || (model.Action == ControlPlanningAction.ApplyPending
                    && ControlPendingChange.Parse(follower.PendingChange) == null))
            {
                continue;
            }

            results.Add(await ApplyOneAsync(model, follower.Id, ct).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// Task 6's <see cref="ComplianceLocations.CloseLinksAtLocation"/>: closes every live control on the place, main
    /// parts first, and returns the ids it closed. A control that cannot be closed stops the place's delete (409).
    /// </summary>
    internal async Task<IReadOnlyList<int>> CloseLinksAtLocationAsync(int propertyLocationId)
    {
        var linkIds = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyLocationId == propertyLocationId && x.WorkflowState != Removed
                        && x.State != ControlState.Closed)
            .OrderBy(x => x.Part).ThenBy(x => x.Id)
            .Select(x => x.Id)
            .ToListAsync().ConfigureAwait(false);
        var close = new ControlPlanningActionModel { Action = ControlPlanningAction.Close };
        foreach (var linkId in linkIds)
        {
            var result = await ApplyOneAsync(close, linkId, CancellationToken.None).ConfigureAwait(false);
            if (!result.Success)
            {
                throw ComplianceRequestException.Conflict(CompliancePlanningErrors.CloseFailed);
            }
        }

        return linkIds;
    }

    /// <summary>
    /// "Luk" of one control, as the tab's action does it (the task made inactive, rounds and reports kept), without
    /// its own points following: "Nulstil" of a setup (E2) closes every control of the setup itself.
    /// </summary>
    internal Task<ControlActionResultModel> CloseOneAsync(int linkId, CancellationToken ct) =>
        ApplyOneAsync(new ControlPlanningActionModel { Action = ControlPlanningAction.Close }, linkId, ct);

    private async Task<List<ControlTaskLink>> OwnPointsOfAsync(int mainLinkId, CancellationToken ct)
    {
        var main = await dbContext.ControlTaskLinks.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == mainLinkId && x.Part == ControlTaskPart.Main, ct).ConfigureAwait(false);
        if (main == null)
        {
            return [];
        }

        return await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == main.PropertyId && x.ControlTemplateId == main.ControlTemplateId
                        && x.LocationKey == main.LocationKey && x.Generation == main.Generation
                        && x.Part == ControlTaskPart.OwnPoints && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>One control: a refusal or a failure of the rail is this control's result, never the request's.</summary>
    private async Task<ControlActionResultModel> ApplyOneAsync(ControlPlanningActionModel model, int linkId,
        CancellationToken ct)
    {
        var result = new ControlActionResultModel { LinkId = linkId };
        try
        {
            result.Message = await ActAsync(model, linkId, ct).ConfigureAwait(false);
            result.Success = true;
        }
        catch (ComplianceRequestException e)
        {
            result.Message = string.Join(" ", e.ErrorKeys.Select(localization.GetString));
        }
        catch (RailRefusal e)
        {
            result.Message = e.Message;
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogError(e, "Planning action {Action} failed for control link {LinkId}", model.Action, linkId);
            result.Message = localization.GetString(ComplianceTemplateErrors.UnexpectedError);
        }

        if (!result.Success)
        {
            // A failed save leaves its rows tracked, and the next control's save would replay them.
            dbContext.ChangeTracker.Clear();
        }

        return result;
    }

    private async Task<string> ActAsync(ControlPlanningActionModel model, int linkId, CancellationToken ct)
    {
        var link = await dbContext.ControlTaskLinks
                       .FirstOrDefaultAsync(x => x.Id == linkId && x.WorkflowState != Removed, ct).ConfigureAwait(false)
                   ?? throw Refuse(CompliancePlanningErrors.ControlNotFound);
        var task = link.AreaRulePlanningId == 0
            ? null
            : await dbContext.AreaRulePlannings.AsNoTracking()
                .FirstOrDefaultAsync(x => x.Id == link.AreaRulePlanningId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false);
        var effective = ControlEffectiveStateReader.Read(link.State, task?.Status, link.AreaRulePlanningId != 0);

        // The task decides: the link follows it before anything else is done.
        var followed = ControlEffectiveStateReader.LinkStateFrom(effective, link.State);
        if (followed != link.State)
        {
            link.State = followed;
            await link.Update(dbContext).ConfigureAwait(false);
        }

        if (link.State == ControlState.Closed && model.Action != ControlPlanningAction.Recreate)
        {
            throw Refuse(CompliancePlanningErrors.ControlClosed);
        }

        // The rollout's create is still running or failed: only "Luk"; "Kør igen" makes (or adopts) the task, so
        // "Opret igen" here could leave a second task beside the one being made.
        if (effective == ControlEffectiveState.NotCreated && model.Action != ControlPlanningAction.Close)
        {
            throw Refuse(CompliancePlanningErrors.TaskNotCreated);
        }

        var message = string.Empty;
        switch (model.Action)
        {
            case ControlPlanningAction.Start:
            {
                RequireState(link, ControlState.NotStarted);
                var existing = RequireTask(task);
                var startDate = model.StartDate?.Date ?? existing.StartDate!.Value.Date;
                RequireNotPast(startDate);
                await RequireMembersAsync(await TaskGroupsAsync(existing.Id, ct).ConfigureAwait(false),
                    link.PropertyId, ct).ConfigureAwait(false);
                if (existing.StartDate?.Date != startDate)
                {
                    Rail(await taskList.ChangeStartDate(new TaskListBatchStartDateModel
                    {
                        TaskIds = [existing.Id], StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc)
                    }).ConfigureAwait(false));
                }

                message = await SetActiveAsync(existing.Id, true).ConfigureAwait(false);
                link.State = ControlState.Running;
                break;
            }
            case ControlPlanningAction.Pause:
                RequireState(link, ControlState.Running);
                message = await SetActiveAsync(RequireTask(task).Id, false).ConfigureAwait(false);
                link.State = ControlState.Paused;
                break;
            case ControlPlanningAction.Resume:
            {
                RequireState(link, ControlState.Paused);
                var existing = RequireTask(task);
                await RequireMembersAsync(await TaskGroupsAsync(existing.Id, ct).ConfigureAwait(false),
                    link.PropertyId, ct).ConfigureAwait(false);
                message = await SetActiveAsync(existing.Id, true).ConfigureAwait(false);
                link.State = ControlState.Running;
                break;
            }
            case ControlPlanningAction.Close:
                if (task is { Status: true })
                {
                    message = await SetActiveAsync(task.Id, false).ConfigureAwait(false);
                }

                link.State = ControlState.Closed;
                link.ClosedAt = DateTime.UtcNow;
                break;
            case ControlPlanningAction.ApplyPending:
            {
                var existing = RequireTask(task);
                var pending = ControlPendingChange.Parse(link.PendingChange)
                              ?? throw Refuse(CompliancePlanningErrors.NoPendingChange);
                // Task 9 writes every key, changed or not: what changed is what differs from what was last written.
                // So a group change never restarts the field cycle, and a rhythm change never resets a group edit.
                var rhythmChanged = pending.RhythmDiffersFrom(link);
                var groupChanged = pending.GroupDiffersFrom(link);
                var nameChanged = pending.NameDiffersFrom(link);
                if (groupChanged)
                {
                    await RequireMembersAsync([pending.WorkerTagId!.Value], link.PropertyId, ct).ConfigureAwait(false);
                }

                if (rhythmChanged)
                {
                    message = await ChangeRepeatFromNextRoundAsync(existing, pending.RepeatType!.Value,
                        pending.RepeatEvery!.Value, ct).ConfigureAwait(false);
                    link.WrittenRepeatType = pending.RepeatType.Value;
                    link.WrittenRepeatEvery = pending.RepeatEvery.Value;
                }

                if (groupChanged)
                {
                    message = await ChangeTaskGroupAsync(existing.Id, pending.WorkerTagId!.Value).ConfigureAwait(false);
                    link.WrittenWorkerTagId = pending.WorkerTagId.Value;
                }

                if (nameChanged)
                {
                    // Last, so a rail that refuses the rhythm or group leaves no half-applied name. The rollout's
                    // rename, as a run gives a NotStarted control: the Danish name only.
                    message = Rail(await ControlTaskRename.RenameDanishAsync(updateModels, calendarService, coreHelper,
                                      existing.Id, pending.Name!, ct).ConfigureAwait(false)
                                  ?? throw Refuse(CompliancePlanningErrors.TaskMissing));
                    link.WrittenName = pending.Name!;
                }

                link.PendingChange = null;
                break;
            }
            case ControlPlanningAction.ChangeGroup:
            {
                var existing = RequireTask(task);
                var group = model.WorkerTagId is > 0
                    ? model.WorkerTagId.Value
                    : throw Refuse(ComplianceRolloutErrors.GroupRequired);
                await RequireMembersAsync([group], link.PropertyId, ct).ConfigureAwait(false);
                // A local edit: what the rollout wrote stays, so a later run does not take it for a template change.
                message = await ChangeTaskGroupAsync(existing.Id, group).ConfigureAwait(false);
                break;
            }
            case ControlPlanningAction.ChangeStartDate:
            {
                var existing = RequireTask(task);
                var startDate = model.StartDate?.Date ?? throw Refuse(CompliancePlanningErrors.StartDateRequired);
                RequireNotPast(startDate);
                message = Rail(await taskList.ChangeStartDate(new TaskListBatchStartDateModel
                {
                    TaskIds = [existing.Id], StartDate = DateTime.SpecifyKind(startDate, DateTimeKind.Utc)
                }).ConfigureAwait(false));
                break;
            }
            case ControlPlanningAction.Recreate:
                if (link.State != ControlState.Closed && effective != ControlEffectiveState.DeletedOutside)
                {
                    throw Refuse(CompliancePlanningErrors.ActionNotAllowed);
                }

                return await RecreateAsync(link, ct).ConfigureAwait(false);
        }

        await link.Update(dbContext).ConfigureAwait(false);
        return message;
    }

    /// <summary>
    /// "Opret igen": the rollout's current wish for the key, made as a new control with the next generation through
    /// the rollout's own create (NotStarted, inactive). A control whose task was deleted outside Compliance is closed
    /// first, so the key has one live control.
    /// </summary>
    private async Task<string> RecreateAsync(ControlTaskLink link, CancellationToken ct)
    {
        var rollout = await dbContext.ControlRollouts.AsNoTracking()
                          .FirstOrDefaultAsync(x => x.Id == link.ControlRolloutId && x.WorkflowState != Removed, ct)
                          .ConfigureAwait(false)
                      ?? throw Refuse(CompliancePlanningErrors.NotInRollout);
        if (!await dbContext.ControlRolloutProperties.AnyAsync(x => x.ControlRolloutId == rollout.Id
                && x.PropertyId == link.PropertyId && x.WorkflowState != Removed, ct).ConfigureAwait(false))
        {
            throw Refuse(CompliancePlanningErrors.NotInRollout);
        }

        var desired = (await builder.BuildAsync(rollout, link.PropertyId, ct).ConfigureAwait(false))
                      .FirstOrDefault(x => x.ControlTemplateId == link.ControlTemplateId
                                           && x.LocationKey == link.LocationKey && x.Part == link.Part)
                      ?? throw Refuse(CompliancePlanningErrors.NotInRollout);
        if (desired.SkipReason != null)
        {
            throw new RailRefusal(desired.SkipReason);
        }

        var key = await dbContext.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == link.PropertyId && x.ControlTemplateId == link.ControlTemplateId
                        && x.LocationKey == link.LocationKey && x.Part == link.Part)
            .Select(x => new { x.Id, x.Generation, x.State, x.ControlRolloutId, Live = x.WorkflowState != Removed })
            .ToListAsync(ct).ConfigureAwait(false);
        var other = key.FirstOrDefault(x => x.Id != link.Id && x.Live && x.State != ControlState.Closed);
        if (other != null)
        {
            var name = await dbContext.ControlRollouts.AsNoTracking().Where(x => x.Id == other.ControlRolloutId)
                .Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            throw new RailRefusal(ComplianceRolloutService.ExistsVia(name ?? string.Empty));
        }

        if (link.State != ControlState.Closed)
        {
            link.State = ControlState.Closed;
            link.ClosedAt = DateTime.UtcNow;
            await link.Update(dbContext).ConfigureAwait(false);
        }

        var (made, _) = await creator.CreateAsync(rollout, desired, rollout.LastRunId ?? link.LastRunId ?? 0,
            key.Max(x => x.Generation) + 1, ct).ConfigureAwait(false);
        if (made.AreaRulePlanningId == 0 && made.PendingChange != null)
        {
            throw new RailRefusal(made.PendingChange);
        }

        return string.Empty;
    }

    // ------------------------------------------------------------------ the task-list rail

    private async Task<string> SetActiveAsync(int taskId, bool active) =>
        Rail(await taskList.SetStatus(new TaskListBatchStatusModel { TaskIds = [taskId], Active = active })
            .ConfigureAwait(false));

    private async Task<string> ChangeTaskGroupAsync(int taskId, int workerTagId)
    {
        var update = await updateModels.BuildUpdateModelAsync(taskId).ConfigureAwait(false)
                     ?? throw Refuse(CompliancePlanningErrors.TaskMissing);
        update.WorkerTagIds = [workerTagId];
        return Rail(await calendarService.UpdateTask(update).ConfigureAwait(false));
    }

    /// <summary>
    /// "Anvend" of a changed rhythm: the task list's "Sæt frekvens" from the next round's date
    /// (<c>Planning.NextExecutionTime</c>, else the task's start date; never before today), which restarts part 1's
    /// field cycle there.
    /// </summary>
    private async Task<string> ChangeRepeatFromNextRoundAsync(AreaRulePlanning task, int repeatType, int repeatEvery,
        CancellationToken ct)
    {
        var next = await itemsPlanningDbContext.Plannings.AsNoTracking()
            .Where(x => x.Id == task.ItemPlanningId)
            .Select(x => x.NextExecutionTime)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var today = DateTime.UtcNow.Date;
        var from = (next ?? task.StartDate ?? today).Date;
        var startDate = DateTime.SpecifyKind(from < today ? today : from, DateTimeKind.Utc);
        return Rail(await taskList.ChangeRepeat(new TaskListBatchRepeatModel
        {
            TaskIds = [task.Id], StartDate = startDate, RepeatType = repeatType, RepeatEvery = repeatEvery,
            // As the rollout writes it: a monthly or yearly rule takes its day from the start date.
            DayOfMonth = repeatType is 3 or 4 ? startDate.Day : null,
            RepeatEndMode = 0
        }).ConfigureAwait(false));
    }

    private static string Rail(OperationResult result) =>
        result.Success ? result.Message ?? string.Empty : throw new RailRefusal(result.Message ?? string.Empty);

    // ------------------------------------------------------------------ rules

    private async Task RequireOnAsync(CancellationToken ct)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceRolloutErrors.ModuleOff);
        }
    }

    private static ComplianceRequestException Refuse(string key) => ComplianceRequestException.BadRequest(key);

    private static void RequireState(ControlTaskLink link, ControlState state)
    {
        if (link.State != state)
        {
            throw Refuse(CompliancePlanningErrors.ActionNotAllowed);
        }
    }

    private static AreaRulePlanning RequireTask(AreaRulePlanning? task) =>
        task is { StartDate: not null } ? task : throw Refuse(CompliancePlanningErrors.TaskMissing);

    private static void RequireNotPast(DateTime startDate)
    {
        if (startDate.Date < DateTime.UtcNow.Date)
        {
            throw Refuse(ComplianceRolloutErrors.StartDateInPast);
        }
    }

    private async Task<List<int>> TaskGroupsAsync(int taskId, CancellationToken ct) =>
        await dbContext.AreaRulePlanningWorkerTags.AsNoTracking()
            .Where(x => x.AreaRulePlanningId == taskId && x.WorkflowState != Removed)
            .Select(x => x.TagId)
            .ToListAsync(ct).ConfigureAwait(false);

    /// <summary>Q5: the group has live members on the property.</summary>
    private async Task RequireMembersAsync(IReadOnlyCollection<int> groups, int propertyId, CancellationToken ct)
    {
        if (groups.Count == 0 ||
            (await membership.GetLiveMemberSiteIdsOnPropertyAsync(groups, propertyId, ct).ConfigureAwait(false))
            .Count == 0)
        {
            throw Refuse(ComplianceRolloutErrors.GroupHasNoMembers);
        }
    }

    /// <summary>A refusal whose text is already the answer: the task list's message, or a reason in Danish.</summary>
    private sealed class RailRefusal(string message) : Exception(message);
}
