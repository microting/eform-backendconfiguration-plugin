/*
The MIT License (MIT)

Copyright (c) 2007 - 2022 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Task creation, update and copy.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<AdhocTaskModel> CreateTask(AdhocActor actor, AdhocTaskCreateModel model)
    {
        var clientRequestId = AdhocIdempotency.Normalize(model.ClientRequestId);
        await ValidateAreaBelongsToPropertyAsync(model.AreaId, model.PropertyId);

        var access = await accessResolver.ResolveAsync(actor);
        AdhocPolicy.Require(AdhocOperation.Create, access, null, model.PropertyId);
        var workerId = access.StampSiteFor(model.PropertyId) ?? 0;
        var folderId = await CreateFolderIdAsync(access, model);

        // §10.2: a retried create (same creator, same key) answers with the task the first call made.
        if (clientRequestId != null && await ReplayCreatedTaskAsync(actor, clientRequestId) is { } replay)
        {
            return replay;
        }

        // §9.3: a locked caller's create is a submission - what it may not set is stripped, never refused.
        var locked = await rules.IsLockedAsync(access, model.PropertyId);
        return await AdhocIdempotency.InsertOrRecoverAsync(dbContext, clientRequestId,
            () => InsertTaskAsync(actor, access, model, workerId, folderId, clientRequestId, locked),
            () => ReplayCreatedTaskAsync(actor, clientRequestId!));
    }

    /// <summary>
    /// The task this actor created under the key, removed rows included (WS-C); null when there is none. A replay of
    /// a task deleted since is <see cref="AdhocTaskNotFoundException"/>.
    /// </summary>
    private async Task<AdhocTaskModel?> ReplayCreatedTaskAsync(AdhocActor actor, string clientRequestId)
    {
        if (AdhocActorKey.For(actor) is not { } owner)
        {
            return null;
        }

        var (kind, siteIds, userId) = owner;
        var task = await dbContext.AdhocTasks.FirstOrDefaultAsync(t =>
            t.ClientRequestId == clientRequestId && t.CreatedByKind == kind
            && ((kind == AdhocActorKind.Worker && siteIds.Contains(t.CreatedByWorkerId))
                || (kind == AdhocActorKind.User && t.CreatedByEformUserId == userId)));
        if (task == null)
        {
            return null;
        }

        if (task.WorkflowState == Constants.WorkflowStates.Removed)
        {
            throw new AdhocTaskNotFoundException(task.Id);
        }

        return await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(task.Id));
    }

    private async Task<AdhocTaskModel> InsertTaskAsync(AdhocActor actor, AdhocAccess access, AdhocTaskCreateModel model,
        int workerId, int? folderId, string? clientRequestId, bool locked)
    {
        var siteIds = (model.AssignedWorkerIds ?? []).Distinct().ToList();
        var groupIds = model.GroupIds.Distinct().ToList();
        var executionRule = model.ExecutionRule;
        // D-11 (H2): a new app build that chooses nobody sends the task to everyone; an old build keeps its rule.
        // Not for a locked caller (J2): a submission goes to the leaders, not to everyone.
        if (!locked && actor.IsNewClient && siteIds.Count == 0 && groupIds.Count == 0)
        {
            executionRule = (int)AdhocExecutionRuleValue.Everyone;
        }

        var resolved = await ResolveDeadlineAsync(model, null);
        List<string> stripped = [];
        if (locked)
        {
            stripped = StrippedOnCreate(model);
            (siteIds, groupIds, executionRule, resolved) = ([], [], (int)AdhocExecutionRuleValue.AssignedOnly, default);
        }
        else if (groupIds.Count > 0)
        {
            // J5: a group without a live member on the property would send the task to nobody.
            await ValidateRecipientsAsync(model.PropertyId, [], groupIds, false);
        }

        var transition = locked ? AdhocTransition.CreateAppLocked
            : CreateTransition(actor, siteIds, groupIds, executionRule);

        var entity = new AdhocTaskEntity
        {
            Title = model.Title,
            Description = model.Description,
            Urgent = model.Urgent,
            PropertyId = model.PropertyId,
            AreaId = model.AreaId,
            VisibleFrom = model.VisibleFrom,
            VisibleReminder = model.VisibleReminder,
            DeadlineReminder = model.DeadlineReminder,
            DeadlineReminderRepeat = model.DeadlineReminderRepeat,
            VisibleReminderTimeMinutes = model.VisibleReminderTimeMinutes,
            DeadlineReminderTimeMinutes = model.DeadlineReminderTimeMinutes,
            ExecutionRule = executionRule,
            FolderId = folderId,
            ClientRequestId = clientRequestId,
        };
        // CreatedByWorkerId/Kind/EformUserId are also what the actor-bound replay lookup matches.
        ApplyDeadline(entity, resolved);
        StampCreator(entity, access);
        AdhocTransitions.ApplyStatus(entity, await CreateStatusAsync(transition));
        await entity.Create(dbContext);

        foreach (var tagId in model.TagIds.Distinct())
        {
            var tagJoin = new AdhocTaskTag { AdhocTaskId = entity.Id, AdhocTagId = tagId };
            await tagJoin.Create(dbContext);
        }

        foreach (var assignedWorkerId in siteIds)
        {
            var assignment = new AdhocTaskAssignment { AdhocTaskId = entity.Id, WorkerId = assignedWorkerId };
            await assignment.Create(dbContext);
        }

        if (siteIds.Count > 0)
        {
            await AppendAssignmentLogAsync(entity.Id, workerId, [], siteIds);
        }

        foreach (var groupId in groupIds)
        {
            await new AdhocTaskGroupAssignment { AdhocTaskId = entity.Id, WorkerTagId = groupId }.Create(dbContext);
        }

        await AppendCreatedAsync(access, entity, transition, siteIds, groupIds, stripped);

        // The events touched UpdatedAt behind the tracker.
        await dbContext.Entry(entity).ReloadAsync();
        return await WithFolderPathAsync(await MapToModelAsync(entity, siteIds));
    }

    /// <summary>
    /// The create's events (§14): Created, plus Dispatched with the recipients when a web create sends the task out.
    /// A locked create (J3) is Submitted, plus RuleApplied when anything was stripped. A create that sends the task to
    /// someone queues Assigned for its effective recipients (§15), keyed on the Created (app) or Dispatched (web) event;
    /// a submission queues nothing (its push to the leaders is phase 4).
    /// </summary>
    private async Task AppendCreatedAsync(AdhocAccess access, AdhocTaskEntity task, AdhocTransition transition,
        List<int> siteIds, List<int> groupIds, List<string>? stripped = null)
    {
        if (transition == AdhocTransition.CreateAppLocked)
        {
            await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, AdhocEventType.Submitted);
            await AppendRuleAppliedAsync(access, task, stripped ?? []);
            return;
        }

        var trigger = await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, AdhocEventType.Created);
        if (transition == AdhocTransition.CreateWebWithRecipients)
        {
            trigger = await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId,
                AdhocEventType.Dispatched,
                new
                {
                    addedSites = siteIds,
                    removedSites = Array.Empty<int>(),
                    addedGroups = groupIds,
                    removedGroups = Array.Empty<int>(),
                    deadlineDate = task.DeadlineDate,
                    deadlineTimeMinutes = task.DeadlineTimeMinutes,
                });
        }

        if (transition is AdhocTransition.CreateApp or AdhocTransition.CreateWebWithRecipients)
        {
            await QueuePushAsync(access, AdhocNotificationType.Assigned, task, trigger.Id,
                await EffectiveRecipientsAsync(task.PropertyId, siteIds, groupIds, task.ExecutionRule));
        }
    }

    /// <summary>
    /// A leader on the property may file the new task in a live folder (an unknown or removed one is refused); for
    /// anyone else the folder is ignored, as folders are managed by leaders (§6.3).
    /// </summary>
    private async Task<int?> CreateFolderIdAsync(AdhocAccess access, AdhocTaskCreateModel model)
    {
        if (model.FolderId is not { } folderId || !access.IsLeaderOn(model.PropertyId))
        {
            return null;
        }

        return await folders.Exists(folderId)
            ? folderId
            : throw new ArgumentException($"Adhoc folder {folderId} was not found.");
    }

    /// <summary>Write responses carry the folder path like <see cref="GetTask"/>.</summary>
    private async Task<AdhocTaskModel> WithFolderPathAsync(AdhocTaskModel model)
    {
        model.FolderPath = await folders.PathOf(model.FolderId);
        return model;
    }

    public async Task<AdhocTaskModel> UpdateTask(AdhocActor actor, int taskId, AdhocTaskCreateModel model)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);

        // An old app's non-creator save is accepted and IGNORED (§11.5). The
        // assigned worker's mobile save arrives here as a no-op: the client
        // re-reads the task and changes only photos, and the photo it just
        // added is still pendingUpload, so it is filtered out of PhotoIds. The
        // bytes arrive separately via SavePhoto (AddPhoto). Rejecting the no-op
        // broke assignee photos entirely: the mobile outbox classifies
        // PermissionDenied as permanent and parks the row, and its per-task
        // head-of-line rule then blocks the photo upload (and later comments)
        // behind it forever. Nothing on the model is applied - not a diff,
        // because the client's cache may lag a concurrent edit, and PhotoIds
        // especially not (ReconcilePhotosAsync deletes by omission). Clients
        // that send x-adhoc-client-version know PermissionDenied and get it.
        if (!AdhocPolicy.Allows(AdhocOperation.Edit, access, facts))
        {
            if (actor.Channel == AdhocChannel.App && !actor.IsNewClient
                && AdhocPolicy.Allows(AdhocOperation.See, access, facts))
            {
                Console.WriteLine(
                    $"BackendConfigurationAdhocService.UpdateTask: accepted-and-ignored a no-op update from non-editor worker {actor.PrimarySiteId} on adhoc task {taskId} (created by worker {task.CreatedByWorkerId}).");
                return await WithFolderPathAsync(await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(taskId)));
            }

            AdhocPolicy.Require(AdhocOperation.Edit, access, facts);
        }

        // §5.2: an archived task is read-only.
        AdhocTransitions.Require(AdhocTransition.Edit, task);
        await ValidateAreaBelongsToPropertyAsync(model.AreaId, model.PropertyId);

        // The task may only land on a property the actor may create on (the same or a new one).
        AdhocPolicy.Require(AdhocOperation.Create, access, null, model.PropertyId);

        // §9.3: a locked caller keeps the stored assignees, deadline and execution rule (on the task's property and on
        // the one it moves to).
        var locked = await rules.IsLockedAsync(access, task.PropertyId)
                     || (model.PropertyId != task.PropertyId && await rules.IsLockedAsync(access, model.PropertyId));

        return await AdhocWrite.InTransactionAsync(dbContext, async () =>
        {
            // §10.4: claim the edit by bumping EditVersion only while it is still the version the client edited
            // (0 = no check, old clients). One conditional UPDATE, so of two saves racing on one version exactly one
            // wins and the other is edit_conflict before anything is written. Comments, photos and touches never bump.
            var claim = dbContext.AdhocTasks.Where(t => t.Id == taskId);
            if (model.ExpectedEditVersion > 0)
            {
                claim = claim.Where(t => t.EditVersion == model.ExpectedEditVersion);
            }

            if (await claim.ExecuteUpdateAsync(s => s.SetProperty(t => t.EditVersion, t => t.EditVersion + 1)) == 0)
            {
                throw new AdhocPreconditionException(AdhocPreconditionException.EditConflict);
            }

            await dbContext.Entry(task).ReloadAsync();
            var stored = await StoredDeadlineAsync(task);
            var resolved = await ResolveDeadlineAsync(model, task);
            // A locked caller's request with the stored assignees, deadline and execution rule put back (J2).
            var (stripped, edit) = locked
                ? await StripLockedUpdateAsync(task, model, stored, resolved)
                : ([], model);
            if (stripped.Contains(StrippedDeadline))
            {
                resolved = stored;
            }

            var changedFields = await ChangedFieldsAsync(task, edit, stored, resolved);
            task.Title = edit.Title;
            task.Description = edit.Description;
            task.Urgent = edit.Urgent;
            task.PropertyId = edit.PropertyId;
            task.AreaId = edit.AreaId;
            task.VisibleFrom = edit.VisibleFrom;
            ApplyDeadline(task, resolved);
            if (resolved.MovesFrom(stored))
            {
                task.LastDeadlineReminderSentAt = null;
            }

            task.VisibleReminder = edit.VisibleReminder;
            task.DeadlineReminder = edit.DeadlineReminder;
            task.DeadlineReminderRepeat = edit.DeadlineReminderRepeat;
            task.VisibleReminderTimeMinutes = edit.VisibleReminderTimeMinutes;
            task.DeadlineReminderTimeMinutes = edit.DeadlineReminderTimeMinutes;
            task.ExecutionRule = edit.ExecutionRule;
            await task.Update(dbContext);

            // Null lists (REST PUT, decision G6) and the skip flags (new apps, §11.2) leave assignees/photos alone.
            var assignedWorkerIds = !edit.SkipAssigneeReconcile && edit.AssignedWorkerIds != null
                ? await ReconcileAssignmentsAsync(taskId, access.StampSiteFor(edit.PropertyId) ?? 0, edit.AssignedWorkerIds)
                : await LoadAssignedWorkerIdsAsync(taskId);
            await ReconcileTagsAsync(taskId, edit.TagIds);
            if (!edit.SkipPhotoReconcile && edit.PhotoIds != null)
            {
                // Each removed photo writes its own PhotoRemoved event (WS-G), so "photos" is not an Edited field.
                await ReconcilePhotosAsync(access, task, edit.PhotoIds);
            }

            if (changedFields.Count > 0)
            {
                await AdhocEvents.AppendAsync(dbContext, access, taskId, task.PropertyId, AdhocEventType.Edited,
                    new { fields = changedFields });
            }

            await AppendRuleAppliedAsync(access, task, stripped);

            return await WithFolderPathAsync(await MapToModelAsync(task, assignedWorkerIds));
        });
    }

    public async Task<AdhocTaskModel> CopyTask(AdhocActor actor, int taskId, bool includeComments)
    {
        var (source, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.See, access, facts);
        AdhocPolicy.Require(AdhocOperation.Create, access, null, source.PropertyId);
        var locked = await rules.IsLockedAsync(access, source.PropertyId);
        return await AdhocWrite.InTransactionAsync(dbContext,
            () => CopyTaskCoreAsync(actor, access, source, includeComments, locked));
    }

    private async Task<AdhocTaskModel> CopyTaskCoreAsync(AdhocActor actor, AdhocAccess access, AdhocTaskEntity source,
        bool includeComments, bool locked)
    {
        var taskId = source.Id;
        var sourceAssignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
        var sourceDeadline = await StoredDeadlineAsync(source);
        var executionRule = source.ExecutionRule;
        List<string> stripped = [];
        if (locked)
        {
            // §9.3: a locked copy is a submission, like a locked create.
            stripped = StrippedOnCopy(sourceAssignedWorkerIds, sourceDeadline, executionRule);
            (sourceAssignedWorkerIds, sourceDeadline, executionRule) =
                ([], default, (int)AdhocExecutionRuleValue.AssignedOnly);
        }

        var workerId = access.StampSiteFor(source.PropertyId) ?? 0;
        // A copy is a create (§5.2): its status follows the create rule for its recipients. Group assignments are
        // not copied, so only sites and the execution rule count.
        var transition = locked ? AdhocTransition.CreateAppLocked
            : CreateTransition(actor, sourceAssignedWorkerIds, [], executionRule);

        // New task, created by the copier (not the original's creator) -
        // REST "duplicate" semantics; starts uncompleted/unarchived
        // regardless of the source's current state.
        var copy = new AdhocTaskEntity
        {
            Title = source.Title,
            Description = source.Description,
            Urgent = source.Urgent,
            PropertyId = source.PropertyId,
            AreaId = source.AreaId,
            VisibleFrom = source.VisibleFrom,
            VisibleReminder = source.VisibleReminder,
            DeadlineReminder = source.DeadlineReminder,
            DeadlineReminderRepeat = source.DeadlineReminderRepeat,
            VisibleReminderTimeMinutes = source.VisibleReminderTimeMinutes,
            DeadlineReminderTimeMinutes = source.DeadlineReminderTimeMinutes,
            ExecutionRule = executionRule,
        };
        ApplyDeadline(copy, sourceDeadline);
        StampCreator(copy, access);
        AdhocTransitions.ApplyStatus(copy, await CreateStatusAsync(transition));
        await copy.Create(dbContext);

        var sourceTagIds = await dbContext.AdhocTaskTags
            .Where(tt => tt.AdhocTaskId == taskId && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(tt => tt.AdhocTagId)
            .ToListAsync();
        foreach (var tagId in sourceTagIds)
        {
            var tagJoin = new AdhocTaskTag { AdhocTaskId = copy.Id, AdhocTagId = tagId };
            await tagJoin.Create(dbContext);
        }

        foreach (var assignedWorkerId in sourceAssignedWorkerIds)
        {
            var assignment = new AdhocTaskAssignment { AdhocTaskId = copy.Id, WorkerId = assignedWorkerId };
            await assignment.Create(dbContext);
        }

        if (sourceAssignedWorkerIds.Count > 0)
        {
            await AppendAssignmentLogAsync(copy.Id, workerId, [], sourceAssignedWorkerIds);
        }

        // Photos: new AdhocTaskPhoto rows sharing the SAME UploadedDataId as
        // the source (verified safe - see IBackendConfigurationAdhocService.
        // CopyTask's doc comment).
        var sourcePhotos = await dbContext.AdhocTaskPhotos
            .Where(p => p.AdhocTaskId == taskId && p.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var photo in sourcePhotos)
        {
            var photoCopy = new AdhocTaskPhoto
            {
                AdhocTaskId = copy.Id,
                UploadedDataId = photo.UploadedDataId,
                ContentType = photo.ContentType,
            };
            await photoCopy.Create(dbContext);
        }

        if (includeComments)
        {
            var sourceComments = await dbContext.AdhocTaskComments
                .Where(c => c.AdhocTaskId == taskId && c.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderBy(c => c.CreatedAt)
                .ToListAsync();
            foreach (var comment in sourceComments)
            {
                // Author*/Text preserved verbatim; CreatedAt cannot be
                // preserved through the shared PnBase.Create helper (always
                // stamps "now") - see the interface doc comment.
                var commentCopy = new AdhocTaskComment
                {
                    AdhocTaskId = copy.Id,
                    AuthorWorkerId = comment.AuthorWorkerId,
                    AuthorKind = comment.AuthorKind,
                    AuthorUserId = comment.AuthorUserId,
                    AuthorName = comment.AuthorName,
                    Text = comment.Text,
                };
                await commentCopy.Create(dbContext);
            }
        }

        await AppendCreatedAsync(access, copy, transition, sourceAssignedWorkerIds, [], stripped);

        return await MapToModelAsync(copy, sourceAssignedWorkerIds);
    }

    /// <summary>
    /// Who created the row (§6.1): the R-3 site (0 for a web user without a site - the column is NOT NULL, decision
    /// F2), the actor's kind, login (User kind only) and name snapshot, and where it came from.
    /// </summary>
    private static void StampCreator(AdhocTaskEntity task, AdhocAccess access)
    {
        var actor = access.Actor;
        task.CreatedByWorkerId = access.StampSiteFor(task.PropertyId) ?? 0;
        task.CreatedByKind = actor.Kind;
        task.CreatedByEformUserId = actor.Kind == AdhocActorKind.User ? actor.UserId : null;
        task.CreatedByName = actor.Name;
        task.Source = actor.Channel == AdhocChannel.Web ? AdhocTaskSource.Web : AdhocTaskSource.App;
    }
}
