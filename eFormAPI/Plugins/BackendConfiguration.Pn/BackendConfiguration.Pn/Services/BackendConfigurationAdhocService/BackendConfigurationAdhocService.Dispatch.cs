#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Udsend / Udsend igen (spec §13.1): a leader sends a task to people and groups. Reassign ("Overdrag", §13.2): a
/// recipient, the creator or a leader hands an open task to another set of people and groups.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    public const string ToastDispatched = "AdhocToastDispatched";
    public const string ToastDispatchedNoDeadline = "AdhocToastDispatchedNoDeadline";
    public const string ToastRedispatched = "AdhocToastRedispatched";

    /// <summary>The recipient change of a Dispatch/Reassign: the payload diff and the effective sets around it.</summary>
    private sealed record RecipientChange(List<int> AddedSites, List<int> RemovedSites, List<int> AddedGroups,
        List<int> RemovedGroups, HashSet<int> Before, HashSet<int> After)
    {
        /// <summary>The Dispatched/Redispatched/Reassigned payload (§4.4); Dispatch adds its deadline and comment.</summary>
        public Dictionary<string, object?> ToPayload() => new()
        {
            ["addedSites"] = AddedSites,
            ["removedSites"] = RemovedSites,
            ["addedGroups"] = AddedGroups,
            ["removedGroups"] = RemovedGroups,
        };

        /// <summary>Effective recipients the change adds (they get "ny opgave").</summary>
        public IEnumerable<int> Added => After.Except(Before);
    }

    /// <summary>The events a Dispatch writes: a key of either is a Dispatch replay.</summary>
    private static readonly AdhocEventType[] DispatchEvents = [AdhocEventType.Dispatched, AdhocEventType.Redispatched];

    private static readonly AdhocEventType[] ReassignEvents = [AdhocEventType.Reassigned];

    public async Task<AdhocDispatchResultModel> Dispatch(AdhocActor actor, int taskId, AdhocDispatchModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var key = AdhocIdempotency.Normalize(model.ClientRequestId);
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.Dispatch, access, facts);

        // J8: a retry answers before the version check, which the first call already moved on.
        if (await FindOwnRecipientEventAsync(actor, taskId, key, DispatchEvents) is { } replay)
        {
            return await DispatchResultAsync(task, replay.Type);
        }

        var transition = AdhocTransitions.EffectiveStatus(task) == AdhocTaskStatus.ToDistribute
            ? AdhocTransition.Dispatch
            : AdhocTransition.Redispatch;
        AdhocTransitions.Require(transition, task);
        var (siteIds, groupIds) = await ValidatedRecipientsAsync(task, model.SiteIds, model.GroupIds);
        var comment = string.IsNullOrWhiteSpace(model.Comment) ? null : model.Comment.Trim();

        var written = await AdhocIdempotency.InsertOrRecoverAsync(dbContext, key, async () =>
            {
                await ClaimEditVersionAsync(actor, taskId, model.ExpectedEditVersion);
                await dbContext.Entry(task).ReloadAsync();
                var from = AdhocTransitions.EffectiveStatus(task);
                var to = AdhocTransitions.Next(transition, from, task.CompletedAt.HasValue);
                if (!await ClaimStatusAsync(task, to))
                {
                    throw new AdhocPreconditionException(AdhocPreconditionException.EditConflict);
                }

                var change = await ReplaceRecipientsAsync(access, task, siteIds, groupIds);
                var deadlineMoved = false;
                if (model.DeadlineDate != null || model.ClearDeadline)
                {
                    var stored = await StoredDeadlineAsync(task);
                    // A create model without any deadline resolves to "none": that is the clear.
                    var resolved = await ResolveDeadlineAsync(model.ClearDeadline
                        ? new AdhocTaskCreateModel()
                        : new AdhocTaskCreateModel
                        {
                            DeadlineDate = model.DeadlineDate,
                            DeadlineTimeMinutes = model.DeadlineTimeMinutes,
                        }, task);
                    deadlineMoved = resolved.MovesFrom(stored);
                    ApplyDeadline(task, resolved);
                    if (deadlineMoved)
                    {
                        task.LastDeadlineReminderSentAt = null;
                    }
                }

                if (comment != null)
                {
                    await new AdhocTaskComment
                    {
                        AdhocTaskId = task.Id,
                        AuthorWorkerId = access.StampSiteFor(task.PropertyId) ?? 0,
                        AuthorKind = actor.Kind,
                        AuthorUserId = actor.Kind == AdhocActorKind.User ? actor.UserId : null,
                        AuthorName = actor.Name,
                        Text = comment,
                    }.Create(dbContext);
                }

                if (from == AdhocTaskStatus.Done)
                {
                    ClearCompletion(task);
                }

                AdhocTransitions.ApplyStatus(task, to);
                await task.Update(dbContext);

                var type = transition == AdhocTransition.Dispatch
                    ? AdhocEventType.Dispatched
                    : AdhocEventType.Redispatched;
                var payload = change.ToPayload();
                payload["deadlineDate"] = model.ClearDeadline ? null : model.DeadlineDate;
                payload["deadlineTimeMinutes"] = model.ClearDeadline || model.DeadlineDate == null
                    ? null
                    : model.DeadlineTimeMinutes;
                if (model.ClearDeadline)
                {
                    payload["deadlineCleared"] = true;
                }
                payload["comment"] = comment;
                var row = await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, type, payload,
                    key);

                // §15 / Q14: new recipients get "ny opgave"; the ones kept get "sendt igen" only when the deadline
                // or the comment is new.
                await QueuePushAsync(access, AdhocNotificationType.Assigned, task, row.Id, change.Added);
                if (deadlineMoved || comment != null)
                {
                    await QueuePushAsync(access, AdhocNotificationType.Resent, task, row.Id,
                        change.After.Intersect(change.Before));
                }

                return row;
            },
            () => FindOwnRecipientEventAsync(actor, taskId, key, DispatchEvents));

        task = await LoadTaskOrThrowAsync(taskId);
        return await DispatchResultAsync(task, written.Type);
    }

    public async Task<AdhocTaskModel> Reassign(AdhocActor actor, int taskId, AdhocReassignModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var key = AdhocIdempotency.Normalize(model.ClientRequestId);
        var (task, access, facts) = await LoadForAsync(actor, taskId);

        // J8: a replay answers with the current task, so the caller must still See it. Only See, not Reassign: a
        // recipient who handed the task on and is still its creator (or leader) can retry; one who lost the task
        // altogether is refused like any caller without access.
        AdhocPolicy.Require(AdhocOperation.See, access, facts);
        if (await FindOwnRecipientEventAsync(actor, taskId, key, ReassignEvents) is not null)
        {
            return await MapWithFolderAsync(task);
        }

        // Q2: open to recipients even when the submit-only rule locks them.
        AdhocPolicy.Require(AdhocOperation.Reassign, access, facts);

        AdhocTransitions.Require(AdhocTransition.Reassign, task);
        var (siteIds, groupIds) = await ValidatedRecipientsAsync(task, model.SiteIds, model.GroupIds);

        await AdhocIdempotency.InsertOrRecoverAsync(dbContext, key, async () =>
            {
                // The status stays (ny/igang); claiming it unchanged keeps a concurrent completion from slipping in.
                await dbContext.Entry(task).ReloadAsync();
                AdhocTransitions.Require(AdhocTransition.Reassign, task);
                if (!await ClaimStatusAsync(task, task.Status))
                {
                    throw new AdhocPreconditionException(AdhocPreconditionException.EditConflict);
                }

                // J7: the body is the full set; no EditVersion bump (§10.4).
                var change = await ReplaceRecipientsAsync(access, task, siteIds, groupIds);
                await task.Update(dbContext);
                var row = await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId,
                    AdhocEventType.Reassigned, change.ToPayload(), key);
                await QueuePushAsync(access, AdhocNotificationType.Assigned, task, row.Id, change.Added);
                return row;
            },
            () => FindOwnRecipientEventAsync(actor, taskId, key, ReassignEvents));

        return await MapWithFolderAsync(await LoadTaskOrThrowAsync(taskId));
    }

    /// <summary>The task as a write returns it: assignees, folder path, no history.</summary>
    private async Task<AdhocTaskModel> MapWithFolderAsync(AdhocTaskEntity task) =>
        await WithFolderPathAsync(await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(task.Id)));

    /// <summary>The request's sites and groups without repeats, refused when J5 refuses them (at least one).</summary>
    private async Task<(List<int> SiteIds, List<int> GroupIds)> ValidatedRecipientsAsync(AdhocTaskEntity task,
        IEnumerable<int> siteIds, IEnumerable<int> groupIds)
    {
        var sites = siteIds.Distinct().ToList();
        var groups = groupIds.Distinct().ToList();
        await ValidateRecipientsAsync(task.PropertyId, sites, groups, true);
        return (sites, groups);
    }

    /// <summary>
    /// §10.4: claims the edit by bumping EditVersion only while it is still <paramref name="expected"/>. One
    /// conditional UPDATE, so of two writes on one version exactly one wins. Web callers and new app clients send the
    /// version they read, so 0 is checked like any other value (a never-edited task is at 0, #1599); only an old app
    /// (no x-adhoc-client-version header) sends 0 meaning "no check".
    /// </summary>
    /// <exception cref="AdhocPreconditionException">edit_conflict.</exception>
    private async Task ClaimEditVersionAsync(AdhocActor actor, int taskId, int expected)
    {
        var claim = dbContext.AdhocTasks.Where(t => t.Id == taskId);
        if (expected > 0 || ChecksEditVersionZero(actor))
        {
            claim = claim.Where(t => t.EditVersion == expected);
        }

        if (await claim.ExecuteUpdateAsync(s => s.SetProperty(t => t.EditVersion, t => t.EditVersion + 1)) == 0)
        {
            throw new AdhocPreconditionException(AdhocPreconditionException.EditConflict);
        }
    }

    /// <summary>Whether an expected EditVersion of 0 is a real version (web, new app) or "no check" (old app).</summary>
    private static bool ChecksEditVersionZero(AdhocActor actor) =>
        actor.Channel == AdhocChannel.Web || actor.IsNewClient;

    /// <summary>
    /// J8: the event of one of <paramref name="types"/> this actor wrote under <paramref name="key"/> on the task, or
    /// null when the key is unused. The key on the task by anyone else, or for another action, is
    /// <see cref="AdhocIdempotency.KeyInUse"/> - never a replay. Callers check the actor's access to the task first.
    /// </summary>
    private async Task<AdhocTaskEvent?> FindOwnRecipientEventAsync(AdhocActor actor, int taskId, string? key,
        IReadOnlyCollection<AdhocEventType> types)
    {
        if (key == null)
        {
            return null;
        }

        var row = await dbContext.AdhocTaskEvents.AsNoTracking()
            .FirstOrDefaultAsync(e => e.AdhocTaskId == taskId && e.ClientRequestId == key);
        if (row == null)
        {
            return null;
        }

        var own = (actor.UserId != null && row.ActorUserId == actor.UserId)
                  || (row.ActorKind == actor.Kind && row.ActorSiteId is { } site && actor.SiteIds.Contains(site));
        return own && types.Contains(row.Type) ? row : throw AdhocIdempotency.KeyInUse();
    }

    /// <summary>
    /// Full replace of the task's sites and groups (one assignment-log row when the sites change, so old apps keep
    /// their log) and ExecutionRule = assignedOnly (J7). The caller saves the task.
    /// </summary>
    private async Task<RecipientChange> ReplaceRecipientsAsync(AdhocAccess access, AdhocTaskEntity task,
        List<int> siteIds, List<int> groupIds)
    {
        var oldSites = await LoadAssignedWorkerIdsAsync(task.Id);
        var oldGroups = await LoadGroupIdsAsync(task.Id);
        var before = await EffectiveRecipientsAsync(task.PropertyId, oldSites, oldGroups, task.ExecutionRule);

        await ReconcileAssignmentsAsync(task.Id, access.StampSiteFor(task.PropertyId) ?? 0, siteIds);
        var (addedGroups, removedGroups) = await ReconcileGroupsAsync(task.Id, groupIds);
        task.ExecutionRule = (int)AdhocExecutionRuleValue.AssignedOnly;

        var after = await EffectiveRecipientsAsync(task.PropertyId, siteIds, groupIds, task.ExecutionRule);
        return new RecipientChange(siteIds.Except(oldSites).ToList(), oldSites.Except(siteIds).ToList(),
            addedGroups, removedGroups, before, after);
    }

    private async Task<AdhocDispatchResultModel> DispatchResultAsync(AdhocTaskEntity task, AdhocEventType type)
    {
        var model = await MapWithFolderAsync(task);
        return new AdhocDispatchResultModel { Task = model, Toast = await ToastAsync(model, type) };
    }

    /// <summary>J9: the toast key and its parameters, the deadline in the tenant's wall clock.</summary>
    private async Task<AdhocToastModel> ToastAsync(AdhocTaskModel task, AdhocEventType type)
    {
        var groupNames = await TagNamesAsync(task.GroupIds);
        var siteNames = await SiteNamesAsync(task.AssignedWorkerIds);
        var list = task.GroupIds.Select(id => groupNames.GetValueOrDefault(id, ""))
            .Concat(task.AssignedWorkerIds.Select(id => siteNames.GetValueOrDefault(id, "")))
            .Where(name => name.Length > 0);

        var deadline = FormatDeadline(task.DeadlineDate, task.DeadlineTimeMinutes);
        return new AdhocToastModel
        {
            Key = ToastKey(type, deadline),
            Title = task.Title,
            List = string.Join(", ", list),
            Deadline = deadline,
        };
    }

    private static string ToastKey(AdhocEventType type, string deadline)
    {
        if (type == AdhocEventType.Redispatched)
        {
            return ToastRedispatched;
        }

        return deadline.Length > 0 ? ToastDispatched : ToastDispatchedNoDeadline;
    }

    /// <summary>"dd.MM.yyyy", plus " kl. HH.mm" with a time; "" without a deadline. The date is tenant-local.</summary>
    private static string FormatDeadline(DateOnly? date, int? minutes)
    {
        if (date is not { } day)
        {
            return "";
        }

        var text = day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        return minutes is { } m ? $"{text} kl. {m / 60:00}.{m % 60:00}" : text;
    }
}
