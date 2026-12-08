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
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Complete/uncomplete, archive, reopen, delete.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<AdhocTaskModel> SetCompleted(AdhocActor actor, int taskId, bool completed, int? completedByWorkerId = null)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        var assignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);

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
            return await MapToModelAsync(task, assignedWorkerIds);
        }

        AdhocPolicy.Require(completed ? AdhocOperation.Complete : AdhocOperation.Uncomplete, access, facts);

        if (completed)
        {
            var stampedWorkerId = access.StampSiteFor(task.PropertyId) ?? 0;
            // Only the leader column (leader on the property, Owner, Web Adhoc) may name another performer (§6.3
            // "with a performer select on the web"); anyone else completes as themselves.
            if (completedByWorkerId.HasValue && access.IsLeaderOn(task.PropertyId))
            {
                var performerHasAccess = await propertyAccess.HasAccessAsync(completedByWorkerId.Value, task.PropertyId);
                if (!performerHasAccess)
                {
                    throw new ArgumentException(
                        $"Worker {completedByWorkerId.Value} has no access to property {task.PropertyId} and cannot be recorded as the performer.",
                        nameof(completedByWorkerId));
                }

                stampedWorkerId = completedByWorkerId.Value;
            }

            task.Completed = true;
            // A web user without a site completing without selecting a
            // performer stamps NULL, not 0 - 0 is not a real SDK site, and
            // history/name resolution treats a null CompletedByWorkerId as "no
            // recorded performer".
            task.CompletedByWorkerId = stampedWorkerId == 0 ? null : stampedWorkerId;
            task.CompletedAt = DateTime.UtcNow;
        }
        else
        {
            task.Completed = false;
            task.CompletedByWorkerId = null;
            task.CompletedAt = null;
        }

        await task.Update(dbContext);

        return await MapToModelAsync(task, assignedWorkerIds);
    }

    public async Task<AdhocTaskModel> Archive(AdhocActor actor, int taskId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.Archive, access, facts);

        task.Archived = true;
        task.ArchivedAt = DateTime.UtcNow;
        await task.Update(dbContext);

        var assignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
        return await MapToModelAsync(task, assignedWorkerIds);
    }

    public async Task<AdhocTaskModel> Reopen(AdhocActor actor, int taskId)
    {
        // §5.2: a leader restores; the creator may reopen their own task.
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(access.IsLeaderOn(task.PropertyId) ? AdhocOperation.Restore : AdhocOperation.Edit, access, facts);

        task.Archived = false;
        task.ArchivedAt = null;
        task.Completed = false;
        task.CompletedByWorkerId = null;
        task.CompletedAt = null;
        await task.Update(dbContext);

        var assignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
        return await MapToModelAsync(task, assignedWorkerIds);
    }

    public async Task Delete(AdhocActor actor, int taskId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.Delete, access, facts);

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
