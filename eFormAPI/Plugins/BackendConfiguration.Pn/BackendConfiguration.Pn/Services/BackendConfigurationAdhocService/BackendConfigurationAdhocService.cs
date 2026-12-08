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

/// <summary>
/// Shared task CRUD + visibility implementation. Every read/authorization
/// check replicates, field for field, the predicates in the Dart
/// <c>TaskVisibility</c> class (<c>canSee</c>/<c>matchesScope</c>) so the
/// server is the authoritative mirror of the client's own filtering logic -
/// see the plan's Architecture section ("Authorization lives server-side
/// with the same predicates as the client").
/// </summary>
public partial class BackendConfigurationAdhocService(
    BackendConfigurationPnDbContext dbContext,
    IBackendConfigurationUserPropertyAccess propertyAccess,
    IEFormCoreService coreHelper,
    IAdhocPhotoStorage photoStorage)
    : IBackendConfigurationAdhocService
{
    /// <summary>
    /// Server-side page-size clamp for the paged REST paths (IndexTasks /
    /// ListHistory): non-positive values fall back to the default 25, and a
    /// caller-supplied size is capped at 100 so a single request can never
    /// hydrate an unbounded page (each page row fans out into tags/photos/
    /// assignment-log/comment lookups).
    /// </summary>
    private static int ClampPageSize(int pageSize)
    {
        return pageSize < 1 ? 25 : Math.Min(pageSize, 100);
    }

    // --- Visibility predicates (mirror TaskVisibility.canSee/matchesScope exactly) ---

    /// <summary>
    /// Mirrors <c>TaskVisibility.canSee</c> exactly: property access is an
    /// unconditional gate checked BEFORE the creator/everyone/assigned
    /// checks - even the creator is excluded if they no longer have
    /// property access. <paramref name="hasPropertyAccess"/> is resolved by
    /// the caller (bulk via <see cref="ListTasks"/>'s accessible-property
    /// set, or a single <see cref="IBackendConfigurationUserPropertyAccess.HasAccessAsync"/>
    /// check for the single-task paths) rather than looked up in here, so
    /// this predicate stays synchronous and directly testable.
    /// </summary>
    private static bool CanSee(AdhocTaskEntity task, int workerId, bool isAdmin, bool hasPropertyAccess, List<int> assignedWorkerIds)
    {
        if (isAdmin)
        {
            return true;
        }

        if (!hasPropertyAccess)
        {
            return false;
        }

        if (task.CreatedByWorkerId == workerId)
        {
            return true;
        }

        if (task.ExecutionRule == (int)AdhocExecutionRuleValue.Everyone)
        {
            return true;
        }

        return assignedWorkerIds.Contains(workerId);
    }

    private static bool MatchesScope(AdhocTaskEntity task, TaskScopeFilter scope, int workerId, List<int> assignedWorkerIds)
    {
        // All = the caller's full canSee set with no scope narrowing at all
        // (regardless of completed/archived state) - this is what the
        // mobile client requests, filtering scope locally afterwards.
        if (scope == TaskScopeFilter.All)
        {
            return true;
        }

        // CreatedByMe (dashboard-only "Oprettet af mig" tab) is likewise a
        // creator filter independent of completed/archived state.
        if (scope == TaskScopeFilter.CreatedByMe)
        {
            return task.CreatedByWorkerId == workerId;
        }

        if (task.Completed || task.Archived)
        {
            return scope == TaskScopeFilter.Completed;
        }

        var assignedToMe = assignedWorkerIds.Contains(workerId);
        return scope switch
        {
            TaskScopeFilter.Mine => assignedToMe,
            TaskScopeFilter.Everyone => task.ExecutionRule == (int)AdhocExecutionRuleValue.Everyone && !assignedToMe,
            TaskScopeFilter.Completed => false,
            _ => false,
        };
    }

    // --- Authorization helpers ---

    private static void RequireCreator(AdhocTaskEntity task, int workerId, bool isAdmin, string action)
    {
        if (isAdmin)
        {
            return;
        }

        // Worker id 0 is the REST dashboard's synthetic caller identity
        // (AdhocController.DashboardWorkerId), and web-created tasks are
        // themselves stamped CreatedByWorkerId = 0 - so a plain equality check
        // would let any (0, isAdmin false) caller pass the creator gate on
        // every web-created task. Pseudo-identity 0 owns nothing.
        //
        // What this guarantees is about gRPC: a mobile caller always resolves
        // to a real, positive SDK site id (AdhocGrpcService rejects an
        // unresolvable one with Unauthenticated) and passes isAdmin: false, so
        // it may only act on tasks it actually created.
        //
        // The web path deliberately bypasses this since 2026-08-24:
        // AdhocController passes DashboardHasFullAccess = true, so the isAdmin
        // early-return above fires for every authenticated web user and they
        // may archive/reopen/delete/update any task - including deleting one a
        // worker created on their phone. That delete is the Microting soft
        // delete (Delete sets WorkflowState = Removed on the task and cascades
        // the same onto its assignments, logs, comments and photos), so the
        // task vanishes from mobile and from every list but the rows remain
        // recoverable in the database. Accepted consequence of the "web is
        // unrestricted" decision, not a controller bug. Keep the guard: it is
        // what still holds the gRPC path narrow.
        if (workerId == 0 || task.CreatedByWorkerId != workerId)
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not {action} adhoc task {task.Id}: not the creator.");
        }
    }

    private async Task<AdhocTaskEntity> LoadTaskOrThrowAsync(int taskId)
    {
        var task = await dbContext.AdhocTasks
            .FirstOrDefaultAsync(t => t.Id == taskId && t.WorkflowState != Constants.WorkflowStates.Removed);
        if (task == null)
        {
            throw new AdhocTaskNotFoundException(taskId);
        }

        return task;
    }

    private async Task ValidateAreaBelongsToPropertyAsync(int? areaId, int propertyId)
    {
        if (areaId == null)
        {
            return;
        }

        var belongs = await dbContext.AdhocAreas.AnyAsync(a =>
            a.Id == areaId.Value
            && a.PropertyId == propertyId
            && a.WorkflowState != Constants.WorkflowStates.Removed);

        if (!belongs)
        {
            throw new ArgumentException(
                $"Area {areaId.Value} does not belong to property {propertyId}.");
        }
    }

    // --- Assignment delta + log ---

    private async Task<List<int>> ReconcileAssignmentsAsync(int taskId, int changedByWorkerId, List<int> newWorkerIds)
    {
        var newSet = newWorkerIds.Distinct().ToList();

        var existingAssignments = await dbContext.AdhocTaskAssignments
            .Where(a => a.AdhocTaskId == taskId && a.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        var currentSet = existingAssignments.Select(a => a.WorkerId).ToList();

        var toRemove = existingAssignments.Where(a => !newSet.Contains(a.WorkerId)).ToList();
        var toAdd = newSet.Where(id => !currentSet.Contains(id)).ToList();

        foreach (var assignment in toRemove)
        {
            await assignment.Delete(dbContext);
        }

        foreach (var workerId in toAdd)
        {
            var assignment = new AdhocTaskAssignment { AdhocTaskId = taskId, WorkerId = workerId };
            await assignment.Create(dbContext);
        }

        if (toRemove.Count > 0 || toAdd.Count > 0)
        {
            await AppendAssignmentLogAsync(taskId, changedByWorkerId, currentSet, newSet);
        }

        return newSet;
    }

    private async Task AppendAssignmentLogAsync(int taskId, int changedByWorkerId, List<int> fromWorkerIds, List<int> toWorkerIds)
    {
        var log = new AdhocTaskAssignmentLog
        {
            AdhocTaskId = taskId,
            ChangedByWorkerId = changedByWorkerId,
            FromWorkerIdsJson = JsonSerializer.Serialize(fromWorkerIds.OrderBy(id => id)),
            ToWorkerIdsJson = JsonSerializer.Serialize(toWorkerIds.OrderBy(id => id)),
        };
        await log.Create(dbContext);
    }

    private async Task ReconcileTagsAsync(int taskId, List<int> newTagIds)
    {
        var newSet = newTagIds.Distinct().ToList();

        var existingJoins = await dbContext.AdhocTaskTags
            .Where(tt => tt.AdhocTaskId == taskId && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        var currentSet = existingJoins.Select(tt => tt.AdhocTagId).ToList();

        var toRemove = existingJoins.Where(tt => !newSet.Contains(tt.AdhocTagId)).ToList();
        var toAdd = newSet.Where(id => !currentSet.Contains(id)).ToList();

        foreach (var join in toRemove)
        {
            await join.Delete(dbContext);
        }

        foreach (var tagId in toAdd)
        {
            var join = new AdhocTaskTag { AdhocTaskId = taskId, AdhocTagId = tagId };
            await join.Create(dbContext);
        }
    }

    private async Task ReconcilePhotosAsync(int taskId, List<int> keepPhotoIds)
    {
        var keepSet = keepPhotoIds.Distinct().ToList();

        var existingPhotos = await dbContext.AdhocTaskPhotos
            .Where(p => p.AdhocTaskId == taskId && p.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();

        var toRemove = existingPhotos.Where(p => !keepSet.Contains(p.Id)).ToList();
        foreach (var photo in toRemove)
        {
            await photo.Delete(dbContext);
        }
    }

    // --- Loading / mapping ---

    private async Task<List<int>> LoadAssignedWorkerIdsAsync(int taskId)
    {
        return await dbContext.AdhocTaskAssignments
            .Where(a => a.AdhocTaskId == taskId && a.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(a => a.WorkerId)
            .ToListAsync();
    }

    private async Task<Dictionary<int, List<int>>> LoadAssignedWorkerIdsAsync(List<int> taskIds)
    {
        var rows = await dbContext.AdhocTaskAssignments
            .Where(a => taskIds.Contains(a.AdhocTaskId) && a.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(a => new { a.AdhocTaskId, a.WorkerId })
            .ToListAsync();

        return rows
            .GroupBy(r => r.AdhocTaskId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.WorkerId).ToList());
    }

    private async Task<AdhocTaskModel> MapToModelAsync(AdhocTaskEntity task, List<int> assignedWorkerIds)
    {
        var tagIds = await dbContext.AdhocTaskTags
            .Where(tt => tt.AdhocTaskId == task.Id && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(tt => tt.AdhocTagId)
            .ToListAsync();

        var photos = await dbContext.AdhocTaskPhotos
            .Where(p => p.AdhocTaskId == task.Id && p.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(p => new AdhocTaskPhotoModel { Id = p.Id, ContentType = p.ContentType })
            .ToListAsync();

        var assignmentLog = await dbContext.AdhocTaskAssignmentLogs
            .Where(l => l.AdhocTaskId == task.Id && l.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(l => l.CreatedAt)
            .Select(l => new AdhocAssignmentLogModel
            {
                ChangedByWorkerId = l.ChangedByWorkerId,
                ChangedAt = l.CreatedAt,
                FromWorkerIds = DeserializeIds(l.FromWorkerIdsJson),
                ToWorkerIds = DeserializeIds(l.ToWorkerIdsJson),
            })
            .ToListAsync();

        var comments = await dbContext.AdhocTaskComments
            .Where(c => c.AdhocTaskId == task.Id && c.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(c => c.CreatedAt)
            .Select(c => new AdhocCommentModel
            {
                AuthorWorkerId = c.AuthorWorkerId,
                CreatedAt = c.CreatedAt,
                Text = c.Text,
            })
            .ToListAsync();

        return new AdhocTaskModel
        {
            Id = task.Id,
            CreatedByWorkerId = task.CreatedByWorkerId,
            CreatedAt = task.CreatedAt,
            Title = task.Title,
            Description = task.Description,
            Urgent = task.Urgent,
            PropertyId = task.PropertyId,
            AreaId = task.AreaId,
            TagIds = tagIds,
            Photos = photos,
            VisibleFrom = task.VisibleFrom,
            Deadline = task.Deadline,
            VisibleReminder = task.VisibleReminder,
            DeadlineReminder = task.DeadlineReminder,
            DeadlineReminderRepeat = task.DeadlineReminderRepeat,
            VisibleReminderTimeMinutes = task.VisibleReminderTimeMinutes,
            DeadlineReminderTimeMinutes = task.DeadlineReminderTimeMinutes,
            ExecutionRule = task.ExecutionRule,
            AssignedWorkerIds = assignedWorkerIds,
            AssignmentLog = assignmentLog,
            Completed = task.Completed,
            CompletedByWorkerId = task.CompletedByWorkerId,
            CompletedAt = task.CompletedAt,
            Archived = task.Archived,
            ArchivedAt = task.ArchivedAt,
            Comments = comments,
        };
    }

    private static List<int> DeserializeIds(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        return JsonSerializer.Deserialize<List<int>>(json) ?? [];
    }

    private enum AdhocExecutionRuleValue
    {
        AssignedOnly = 0,
        Everyone = 1,
    }
}
