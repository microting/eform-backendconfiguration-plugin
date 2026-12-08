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
    /// The row's status. A row an old build wrote between the base bump and S3 can carry Completed/Archived with
    /// Status still at New (or 0); the legacy flags win then, until <c>admin/resync-status</c> has fixed the row.
    /// </summary>
    internal static AdhocTaskStatus EffectiveStatus(AdhocTaskEntity task) =>
        task.Status == AdhocTaskStatus.Unspecified
        || (task.Status == AdhocTaskStatus.New && (task.Completed || task.Archived))
            ? AdhocTaskStatuses.FromLegacyFlags(task.Completed, task.Archived)
            : task.Status;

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
    /// The status a create starts in. A web create without recipients goes to ToDistribute only when
    /// <see cref="AdhocSettings.WebCreateWithoutRecipientsToDistributeName"/> is on (phase 2); until then it is New, so
    /// today's web never makes a task it cannot dispatch.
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
    private async Task<object> StampCompletionAsync(AdhocTaskEntity task, AdhocAccess access, int? performerSiteId)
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
        return new { performerSiteId = task.CompletedByWorkerId, performerName = task.CompletedByName ?? "" };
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
    /// Auto-start (§5.2): a New task moves to InProgress, with a Started event, on the first comment or photo by a
    /// recipient who is not its creator.
    /// </summary>
    private async Task AutoStartAsync(AdhocTaskEntity task, AdhocAccess access, AdhocTaskFacts facts)
    {
        if (EffectiveStatus(task) != AdhocTaskStatus.New
            || !AdhocPolicy.IsRecipient(access, facts) || AdhocPolicy.IsCreator(access, facts))
        {
            return;
        }

        AdhocTransitions.ApplyStatus(task, AdhocTransitions.Next(AdhocTransition.AutoStart, AdhocTaskStatus.New, false));
        await task.Update(dbContext);
        await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, AdhocEventType.Started);
    }

    /// <summary>
    /// The Edited payload's field names (§4.4) that <paramref name="model"/> changes on <paramref name="task"/>. Photo
    /// removals are left out: they write their own PhotoRemoved events.
    /// </summary>
    private async Task<List<string>> ChangedFieldsAsync(AdhocTaskEntity task, AdhocTaskCreateModel model,
        (DateTime? Deadline, DateOnly? Date, int? Minutes) deadline)
    {
        var fields = new List<string>();
        void Add(bool changed, string name)
        {
            if (changed)
            {
                fields.Add(name);
            }
        }

        Add(task.Title != model.Title, "title");
        Add(task.Description != model.Description, "description");
        Add(task.Urgent != model.Urgent, "urgent");
        Add(task.PropertyId != model.PropertyId, "propertyId");
        Add(task.AreaId != model.AreaId, "areaId");
        Add(task.Deadline != deadline.Deadline || task.DeadlineDate != deadline.Date
            || task.DeadlineTimeMinutes != deadline.Minutes, "deadline");
        Add(task.VisibleFrom != model.VisibleFrom, "visibleFrom");
        Add(task.VisibleReminder != model.VisibleReminder || task.DeadlineReminder != model.DeadlineReminder
            || task.DeadlineReminderRepeat != model.DeadlineReminderRepeat
            || task.VisibleReminderTimeMinutes != model.VisibleReminderTimeMinutes
            || task.DeadlineReminderTimeMinutes != model.DeadlineReminderTimeMinutes, "reminders");
        Add(task.ExecutionRule != model.ExecutionRule, "executionRule");

        // Null lists (REST PUT, G6) and the skip flags (§11.2) leave assignees alone, so they cannot change them.
        if (!model.SkipAssigneeReconcile && model.AssignedWorkerIds != null)
        {
            var assigned = await LoadAssignedWorkerIdsAsync(task.Id);
            Add(!assigned.ToHashSet().SetEquals(model.AssignedWorkerIds), "assignees");
        }

        var tagIds = await dbContext.AdhocTaskTags
            .Where(tt => tt.AdhocTaskId == task.Id && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(tt => tt.AdhocTagId)
            .ToListAsync();
        Add(!tagIds.ToHashSet().SetEquals(model.TagIds), "tags");

        // Photos are not listed: each removed photo has its own PhotoRemoved event (WS-G).
        return fields;
    }
}
