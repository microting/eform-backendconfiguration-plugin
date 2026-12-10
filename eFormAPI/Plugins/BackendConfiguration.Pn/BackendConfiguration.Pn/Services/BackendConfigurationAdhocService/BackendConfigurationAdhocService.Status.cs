#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>
/// Status plumbing shared by the write paths (spec §5): the effective status of a row, the create transition, the
/// completion stamp (D-13) and the auto-start on a recipient's first comment or photo.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    /// <summary>Days a deleted task is kept before the purge job removes it (D-2).</summary>
    private const int PurgeAfterDays = 30;

    /// <summary>
    /// The create row of §5.2. App: always New (the locked case is WS-J). Web (H3): New when the task has recipients
    /// (sites, groups or everyone), otherwise ToDistribute.
    /// </summary>
    private static AdhocTransition CreateTransition(AdhocActor actor, IReadOnlyCollection<int> siteIds,
        IReadOnlyCollection<int> groupIds, int executionRule)
    {
        if (actor.Channel != AdhocChannel.Web)
        {
            return AdhocTransition.CreateApp;
        }

        var hasRecipients = siteIds.Count > 0 || groupIds.Count > 0
                            || executionRule == (int)AdhocExecutionRuleValue.Everyone;
        return hasRecipients ? AdhocTransition.CreateWebWithRecipients : AdhocTransition.CreateWebNoRecipients;
    }

    /// <summary>
    /// The status a create starts in. A web create without recipients goes to ToDistribute, where the panel's Udsend
    /// dispatches it, unless <see cref="AdhocSettings.WebCreateWithoutRecipientsToDistributeName"/> is "false" for the
    /// tenant (rollback: New).
    /// </summary>
    private async Task<AdhocTaskStatus> CreateStatusAsync(AdhocTransition transition)
    {
        if (transition == AdhocTransition.CreateWebNoRecipients
            && !await AdhocSettings.IsWebCreateWithoutRecipientsToDistributeAsync(dbContext))
        {
            return AdhocTaskStatus.New;
        }

        return AdhocTransitions.Next(transition, AdhocTaskStatus.Unspecified, false);
    }

    /// <summary>
    /// Stamps who completed the task (D-13): the chosen performer, else the acting worker's site for the property,
    /// else the web user. Returns the Completed event payload.
    /// </summary>
    private async Task<object> StampCompletionAsync(AdhocTaskEntity task, AdhocAccess access, int? performerSiteId,
        DateTime? capturedAtUtc = null)
    {
        var actor = access.Actor;
        if (performerSiteId.HasValue)
        {
            var performerHasAccess = await propertyAccess.HasAccessAsync(performerSiteId.Value, task.PropertyId);
            if (!performerHasAccess)
            {
                throw new ArgumentException(
                    $"Worker {performerSiteId.Value} has no access to property {task.PropertyId} and cannot be recorded as the performer.",
                    "completedByWorkerId");
            }

            var names = await SiteNamesAsync([performerSiteId.Value]);
            task.CompletedByKind = AdhocActorKind.Worker;
            task.CompletedByWorkerId = performerSiteId.Value;
            task.CompletedByUserId = null;
            task.CompletedByName = names.GetValueOrDefault(performerSiteId.Value, "");
        }
        else
        {
            // A web user without a site on the property stamps a NULL site, never 0 (not a real SDK site).
            var site = access.StampSiteFor(task.PropertyId);
            task.CompletedByKind = site == null && actor.UserId != null ? AdhocActorKind.User : actor.Kind;
            task.CompletedByWorkerId = site;
            task.CompletedByUserId = actor.UserId;
            task.CompletedByName = actor.Name;
        }

        task.CompletedAt = DateTime.UtcNow;
        var performerName = task.CompletedByName ?? "";
        // capturedAt: when the app took the completion location (WS-T S4); only present with one.
        return capturedAtUtc is { } capturedAt
            ? new { performerSiteId = task.CompletedByWorkerId, performerName, capturedAt }
            : new { performerSiteId = task.CompletedByWorkerId, performerName };
    }

    private static void ClearCompletion(AdhocTaskEntity task)
    {
        task.CompletedAt = null;
        task.CompletedByWorkerId = null;
        task.CompletedByUserId = null;
        task.CompletedByName = null;
        task.CompletedByKind = default;
    }

    /// <summary>
    /// Claims a status change on the row: a conditional UPDATE that only matches while Status/Completed/Archived are
    /// still what <paramref name="task"/> was read with. Inside a transaction it holds the row lock, so a concurrent
    /// claim on the same values waits and then matches nothing.
    /// </summary>
    private async Task<bool> ClaimStatusAsync(AdhocTaskEntity task, AdhocTaskStatus to)
    {
        var (status, completed, archived) = (task.Status, task.Completed, task.Archived);
        return await dbContext.AdhocTasks
            .Where(t => t.Id == task.Id && t.Status == status && t.Completed == completed && t.Archived == archived)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, to)) == 1;
    }

    /// <summary>
    /// Auto-start (§5.2): a New task moves to InProgress, with a Started event, on the first comment or photo by a
    /// recipient who is not its creator. A concurrent first comment that loses the claim starts nothing.
    /// </summary>
    private async Task AutoStartAsync(AdhocTaskEntity task, AdhocAccess access, AdhocTaskFacts facts)
    {
        if (AdhocTransitions.EffectiveStatus(task) != AdhocTaskStatus.New
            || !AdhocPolicy.IsRecipient(access, facts) || AdhocPolicy.IsCreator(access, facts))
        {
            return;
        }

        var to = AdhocTransitions.Next(AdhocTransition.AutoStart, AdhocTaskStatus.New, false);
        if (!await ClaimStatusAsync(task, to))
        {
            return;
        }

        AdhocTransitions.ApplyStatus(task, to);
        await task.Update(dbContext);
        await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, AdhocEventType.Started);
    }

    /// <summary>
    /// The Edited payload's field names (§4.4) that <paramref name="model"/> changes on <paramref name="task"/>. Photo
    /// removals are left out: they write their own PhotoRemoved events.
    /// </summary>
    private async Task<List<string>> ChangedFieldsAsync(AdhocTaskEntity task, AdhocTaskCreateModel model,
        DeadlineColumns stored, DeadlineColumns resolved)
    {
        List<(bool Changed, string Name)> fields =
        [
            (task.Title != model.Title, "title"),
            (task.Description != model.Description, "description"),
            (task.Urgent != model.Urgent, "urgent"),
            (task.PropertyId != model.PropertyId, "propertyId"),
            (task.AreaId != model.AreaId, "areaId"),
            (resolved.MovesFrom(stored), "deadline"),
            (task.VisibleFrom != model.VisibleFrom, "visibleFrom"),
            (task.VisibleReminder != model.VisibleReminder || task.DeadlineReminder != model.DeadlineReminder
             || task.DeadlineReminderRepeat != model.DeadlineReminderRepeat
             || task.VisibleReminderTimeMinutes != model.VisibleReminderTimeMinutes
             || task.DeadlineReminderTimeMinutes != model.DeadlineReminderTimeMinutes, "reminders"),
            (task.ExecutionRule != model.ExecutionRule, "executionRule"),
        ];

        // Null lists (REST PUT, G6) and the skip flags (§11.2) leave assignees alone, so they cannot change them.
        if (!model.SkipAssigneeReconcile && model.AssignedWorkerIds != null)
        {
            var assigned = await LoadAssignedWorkerIdsAsync(task.Id);
            fields.Add((!assigned.ToHashSet().SetEquals(model.AssignedWorkerIds), "assignees"));
        }

        var tagIds = await dbContext.AdhocTaskTags
            .Where(tt => tt.AdhocTaskId == task.Id && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(tt => tt.AdhocTagId)
            .ToListAsync();
        fields.Add((!tagIds.ToHashSet().SetEquals(model.TagIds), "tags"));

        // Photos are not listed: each removed photo has its own PhotoRemoved event (WS-G).
        return fields.Where(f => f.Changed).Select(f => f.Name).ToList();
    }
}
