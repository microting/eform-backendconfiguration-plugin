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
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Task creation, update and copy.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<AdhocTaskModel> CreateTask(int workerId, AdhocTaskCreateModel model, bool isAdmin = false)
    {
        await ValidateAreaBelongsToPropertyAsync(model.AreaId, model.PropertyId);

        var hasAccess = isAdmin || await propertyAccess.HasAccessAsync(workerId, model.PropertyId);
        if (!hasAccess)
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} has no access to property {model.PropertyId}.");
        }

        var entity = new AdhocTaskEntity
        {
            Title = model.Title,
            Description = model.Description,
            Urgent = model.Urgent,
            PropertyId = model.PropertyId,
            AreaId = model.AreaId,
            VisibleFrom = model.VisibleFrom,
            Deadline = model.Deadline,
            VisibleReminder = model.VisibleReminder,
            DeadlineReminder = model.DeadlineReminder,
            DeadlineReminderRepeat = model.DeadlineReminderRepeat,
            VisibleReminderTimeMinutes = model.VisibleReminderTimeMinutes,
            DeadlineReminderTimeMinutes = model.DeadlineReminderTimeMinutes,
            ExecutionRule = model.ExecutionRule,
            CreatedByWorkerId = workerId,
            Completed = false,
            Archived = false,
        };
        await entity.Create(dbContext);

        foreach (var tagId in model.TagIds.Distinct())
        {
            var tagJoin = new AdhocTaskTag { AdhocTaskId = entity.Id, AdhocTagId = tagId };
            await tagJoin.Create(dbContext);
        }

        var assignedWorkerIds = model.AssignedWorkerIds.Distinct().ToList();
        foreach (var assignedWorkerId in assignedWorkerIds)
        {
            var assignment = new AdhocTaskAssignment { AdhocTaskId = entity.Id, WorkerId = assignedWorkerId };
            await assignment.Create(dbContext);
        }

        if (assignedWorkerIds.Count > 0)
        {
            await AppendAssignmentLogAsync(entity.Id, workerId, [], assignedWorkerIds);
        }

        return await MapToModelAsync(entity, assignedWorkerIds);
    }

    public async Task<AdhocTaskModel> UpdateTask(int workerId, int taskId, AdhocTaskCreateModel model, bool isAdmin = false)
    {
        var task = await LoadTaskOrThrowAsync(taskId);

        // An assigned-but-not-creating worker's mobile save arrives here as a
        // no-op: the client re-reads the task and changes only photos, and the
        // photo it just added is still pendingUpload, so it is filtered out of
        // PhotoIds before the request is built. The bytes themselves arrive
        // separately via SavePhoto, which is CanSee-gated and has always
        // allowed this worker.
        //
        // Rejecting that no-op is what broke assignee photos entirely: the
        // mobile outbox classifies PermissionDenied as permanent and parks the
        // row, and its per-task head-of-line rule then blocks the photo upload
        // queued behind it forever - taking that worker's later comments on
        // the same task with it.
        //
        // So a CanSee-eligible non-creator is accepted and IGNORED: nothing on
        // the model is applied. Deliberately not a field-by-field diff - the
        // client builds its request from a local cache that may legitimately
        // lag a concurrent creator or web edit, so a diff would reject exactly
        // the offline saves this exists to accept. Ignoring is also strictly
        // stronger: a non-creator provably mutates nothing, whatever they send.
        //
        // PhotoIds is deliberately not honoured either - ReconcilePhotosAsync
        // soft-deletes by omission, so a stale client's list would wipe the
        // creator's photos.
        //
        // One more consequence of adding this branch: RequireCreator's
        // "pseudo-identity 0 owns nothing" guard below is now reached only
        // for a task whose CreatedByWorkerId == 0 (web-created). For a task
        // created by a real worker, a (workerId == 0, isAdmin == false)
        // caller now enters THIS branch instead of falling through to
        // RequireCreator - still safe (it still needs
        // HasAccessAsync(0, ...) to pass CanSee, and even then only gets a
        // read via MapToModelAsync, never a mutation), but the guard's
        // coverage changed and is worth writing down.
        if (!isAdmin && task.CreatedByWorkerId != workerId)
        {
            var taskAssignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
            var callerHasPropertyAccess = await propertyAccess.HasAccessAsync(workerId, task.PropertyId);
            if (!CanSee(task, workerId, isAdmin, callerHasPropertyAccess, taskAssignedWorkerIds))
            {
                throw new AdhocTaskUnauthorizedException(
                    $"Worker {workerId} may not update adhoc task {taskId}.");
            }

            // Make the accept-and-ignore outcome observable: without this, a
            // caller sees the same 200/AdhocTaskModel as a real update, and
            // the day the mobile UI widens what it lets an assignee edit,
            // this branch will silently eat those writes with nothing to
            // debug from.
            Console.WriteLine(
                $"BackendConfigurationAdhocService.UpdateTask: accepted-and-ignored a no-op update from non-creator worker {workerId} on adhoc task {taskId} (created by worker {task.CreatedByWorkerId}).");

            return await MapToModelAsync(task, taskAssignedWorkerIds);
        }

        RequireCreator(task, workerId, isAdmin, "update");

        await ValidateAreaBelongsToPropertyAsync(model.AreaId, model.PropertyId);

        var hasAccess = await propertyAccess.HasAccessAsync(workerId, model.PropertyId);
        if (!hasAccess && !isAdmin)
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} has no access to property {model.PropertyId}.");
        }

        task.Title = model.Title;
        task.Description = model.Description;
        task.Urgent = model.Urgent;
        task.PropertyId = model.PropertyId;
        task.AreaId = model.AreaId;
        task.VisibleFrom = model.VisibleFrom;
        task.Deadline = model.Deadline;
        task.VisibleReminder = model.VisibleReminder;
        task.DeadlineReminder = model.DeadlineReminder;
        task.DeadlineReminderRepeat = model.DeadlineReminderRepeat;
        task.VisibleReminderTimeMinutes = model.VisibleReminderTimeMinutes;
        task.DeadlineReminderTimeMinutes = model.DeadlineReminderTimeMinutes;
        task.ExecutionRule = model.ExecutionRule;
        await task.Update(dbContext);

        var assignedWorkerIds = await ReconcileAssignmentsAsync(taskId, workerId, model.AssignedWorkerIds);
        await ReconcileTagsAsync(taskId, model.TagIds);
        await ReconcilePhotosAsync(taskId, model.PhotoIds);

        return await MapToModelAsync(task, assignedWorkerIds);
    }

    public async Task<AdhocTaskModel> CopyTask(int workerId, bool isAdmin, int taskId, bool includeComments)
    {
        var source = await LoadTaskOrThrowAsync(taskId);
        var sourceAssignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
        var hasPropertyAccess = isAdmin || await propertyAccess.HasAccessAsync(workerId, source.PropertyId);

        if (!CanSee(source, workerId, isAdmin, hasPropertyAccess, sourceAssignedWorkerIds))
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not copy adhoc task {taskId}.");
        }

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
            Deadline = source.Deadline,
            VisibleReminder = source.VisibleReminder,
            DeadlineReminder = source.DeadlineReminder,
            DeadlineReminderRepeat = source.DeadlineReminderRepeat,
            VisibleReminderTimeMinutes = source.VisibleReminderTimeMinutes,
            DeadlineReminderTimeMinutes = source.DeadlineReminderTimeMinutes,
            ExecutionRule = source.ExecutionRule,
            CreatedByWorkerId = workerId,
            Completed = false,
            Archived = false,
        };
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
                // AuthorWorkerId/Text preserved verbatim; CreatedAt cannot be
                // preserved through the shared PnBase.Create helper (always
                // stamps "now") - see the interface doc comment.
                var commentCopy = new AdhocTaskComment
                {
                    AdhocTaskId = copy.Id,
                    AuthorWorkerId = comment.AuthorWorkerId,
                    Text = comment.Text,
                };
                await commentCopy.Create(dbContext);
            }
        }

        return await MapToModelAsync(copy, sourceAssignedWorkerIds);
    }
}
