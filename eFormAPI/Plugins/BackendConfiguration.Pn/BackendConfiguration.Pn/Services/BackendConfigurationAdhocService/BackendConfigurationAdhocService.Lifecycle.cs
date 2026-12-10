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
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Complete/uncomplete, archive, restore, reopen, delete - every one through <see cref="AdhocTransitions"/>.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<AdhocTaskModel> SetCompleted(AdhocActor actor, int taskId, bool completed, int? completedByWorkerId = null,
        AdhocPosition? position = null)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        // An old app client (no x-adhoc-client-version) that may See the task but not Uncomplete it is accepted
        // and IGNORED, like UpdateTask's non-editor save: a PERMISSION_DENIED would park its outbox row and block
        // the task for good, and reopening for it would hand a right to anyone who omits the header. Nothing
        // changes; the client re-reads the still-completed task.
        if (!completed && actor.Channel == AdhocChannel.App && !actor.IsNewClient
            && !AdhocPolicy.Allows(AdhocOperation.Uncomplete, access, facts)
            && AdhocPolicy.Allows(AdhocOperation.See, access, facts))
        {
            Console.WriteLine(
                $"BackendConfigurationAdhocService.SetCompleted: accepted-and-ignored an uncomplete from worker {actor.PrimarySiteId} without the right on adhoc task {taskId}.");
            return await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(taskId));
        }

        var (operation, action) = completed
            ? (AdhocOperation.Complete, AdhocTransition.Complete)
            : (AdhocOperation.Uncomplete, AdhocTransition.Uncomplete);
        AdhocPolicy.Require(operation, access, facts);

        if (!completed)
        {
            return await TransitionAsync(task, access, action, AdhocEventType.Uncompleted, () =>
            {
                ClearCompletion(task);
                return NoPayload;
            });
        }

        // Only the leader column (leader on the property, Owner, Web Adhoc) may name another performer (§6.3 "with a
        // performer select on the web"); anyone else completes as themselves.
        var performer = access.IsLeaderOn(task.PropertyId) ? completedByWorkerId : null;
        // WS-T S4: kept only when valid and the worker switched "location on completion" on; else dropped, the
        // completion stands.
        var where = position is { IsValid: true } && await LocationOnCompletionAsync(actor) ? position : null;
        return await TransitionAsync(task, access, action, AdhocEventType.Completed,
            () => StampCompletionAsync(task, access, performer, where?.CapturedAtUtc),
            completed => QueueCompletedAsync(access, task, completed), where);
    }

    /// <summary>
    /// The worker's own GpsOnCompletion for the Adhoc app (owner, phase 4 review): no row = the default, off. Checked
    /// on the server too, so a position sent while the setting is off is never stored.
    /// </summary>
    private async Task<bool> LocationOnCompletionAsync(AdhocActor actor)
    {
        var site = actor.PrimarySiteId;
        if (site is not > 0)
        {
            return false;
        }

        return await dbContext.UserNotificationPreferences.AsNoTracking()
            .AnyAsync(p => p.SdkSiteId == site && p.AppId == DeviceAppIds.Adhoc
                           && p.WorkflowState != Constants.WorkflowStates.Removed && p.GpsOnCompletion);
    }

    public async Task<AdhocTaskModel> Archive(AdhocActor actor, int taskId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.Archive, access, facts);

        return await TransitionAsync(task, access, AdhocTransition.Archive, AdhocEventType.Archived, () =>
        {
            task.ArchivedAt = DateTime.UtcNow;
            return NoPayload;
        });
    }

    public async Task<AdhocTaskModel> Restore(AdhocActor actor, int taskId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.Restore, access, facts);

        // Gendan: back to Done when the task was completed before it was archived, else New; completion is kept.
        return await TransitionAsync(task, access, AdhocTransition.Restore, AdhocEventType.Restored, () =>
        {
            task.ArchivedAt = null;
            return NoPayload;
        });
    }

    public async Task<AdhocTaskModel> Reopen(AdhocActor actor, int taskId)
    {
        // §5.2: a leader restores; the creator may reopen their own task.
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(access.IsLeaderOn(task.PropertyId) ? AdhocOperation.Restore : AdhocOperation.Edit, access, facts);

        // The old RPC keeps its semantics: completion and archive are both cleared.
        var eventType = AdhocTransitions.EffectiveStatus(task) == AdhocTaskStatus.Archived
            ? AdhocEventType.Restored
            : AdhocEventType.Uncompleted;
        return await TransitionAsync(task, access, AdhocTransition.Reopen, eventType, () =>
        {
            task.ArchivedAt = null;
            ClearCompletion(task);
            return NoPayload;
        });
    }

    private static readonly Task<object?> NoPayload = Task.FromResult<object?>(null);

    /// <summary>Attempts at a transition before a caller that keeps losing the race to concurrent writers gives up.</summary>
    private const int TransitionAttempts = 3;

    /// <summary>
    /// Runs one status transition: refuses it when the table has no row, returns the task unchanged for a no-op (H4),
    /// else - in one transaction - claims the row, applies <paramref name="apply"/> (which returns the event payload),
    /// the new status and its flags, and writes the event. The claim is a conditional UPDATE on the status columns the
    /// decision was made on, so of two concurrent callers exactly one writes; the other re-reads the winner's row and
    /// decides again (typically a no-op, so no second event).
    /// </summary>
    /// <param name="afterEvent">Runs in the same transaction after the event is written (the push outbox).</param>
    private async Task<AdhocTaskModel> TransitionAsync(AdhocTaskEntity task, AdhocAccess access,
        AdhocTransition action, AdhocEventType eventType, Func<Task<object?>> apply,
        Func<AdhocTaskEvent, Task>? afterEvent = null, AdhocPosition? position = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            var from = AdhocTransitions.EffectiveStatus(task);
            if (AdhocTransitions.IsNoOp(action, from))
            {
                break;
            }

            var to = AdhocTransitions.Next(action, from, task.CompletedAt.HasValue);
            var claimed = await AdhocWrite.InTransactionAsync(dbContext, async () =>
            {
                if (!await ClaimStatusAsync(task, to))
                {
                    return false;
                }

                var payload = await apply();
                AdhocTransitions.ApplyStatus(task, to);
                await task.Update(dbContext);
                var row = await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, eventType, payload,
                    position: position);
                if (afterEvent != null)
                {
                    await afterEvent(row);
                }

                return true;
            });
            if (claimed)
            {
                break;
            }

            await dbContext.Entry(task).ReloadAsync();
            if (attempt == TransitionAttempts && !AdhocTransitions.IsNoOp(action, AdhocTransitions.EffectiveStatus(task)))
            {
                throw new AdhocPreconditionException(AdhocPreconditionException.EditConflict);
            }
        }

        return await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(task.Id));
    }

    public async Task Delete(AdhocActor actor, int taskId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.Delete, access, facts);
        AdhocTransitions.Require(AdhocTransition.Delete, task);
        await AdhocWrite.InTransactionAsync(dbContext, () => DeleteCoreAsync(task, access));
    }

    private async Task DeleteCoreAsync(AdhocTaskEntity task, AdhocAccess access)
    {
        var taskId = task.Id;
        await AdhocEvents.AppendAsync(dbContext, access, taskId, task.PropertyId, AdhocEventType.Deleted);
        task.PurgeAfter = DateTime.UtcNow.AddDays(PurgeAfterDays);

        var assignments = await dbContext.AdhocTaskAssignments
            .Where(a => a.AdhocTaskId == taskId && a.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var assignment in assignments)
        {
            await assignment.Delete(dbContext);
        }

        var logs = await dbContext.AdhocTaskAssignmentLogs
            .Where(l => l.AdhocTaskId == taskId && l.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var log in logs)
        {
            await log.Delete(dbContext);
        }

        var comments = await dbContext.AdhocTaskComments
            .Where(c => c.AdhocTaskId == taskId && c.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var comment in comments)
        {
            await comment.Delete(dbContext);
        }

        var photos = await dbContext.AdhocTaskPhotos
            .Where(p => p.AdhocTaskId == taskId && p.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var photo in photos)
        {
            await photo.Delete(dbContext);
        }

        var tagJoins = await dbContext.AdhocTaskTags
            .Where(tt => tt.AdhocTaskId == taskId && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        foreach (var tagJoin in tagJoins)
        {
            await tagJoin.Delete(dbContext);
        }

        await task.Delete(dbContext);
    }
}
