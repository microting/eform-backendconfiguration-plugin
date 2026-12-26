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
using Folders;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Rules;
using Sentry;
using UserPropertyAccess;
using WorkerTagMembership;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>
/// Shared task CRUD + visibility implementation. Every entry point takes the resolved <see cref="AdhocActor"/>,
/// resolves its roles once (<see cref="IAdhocAccessResolver"/>) and asks <see cref="AdhocPolicy"/> (spec §6.3). The
/// partial files split the members by area so later streams edit disjoint files.
/// </summary>
public partial class BackendConfigurationAdhocService(
    BackendConfigurationPnDbContext dbContext,
    IBackendConfigurationUserPropertyAccess propertyAccess,
    IEFormCoreService coreHelper,
    IAdhocPhotoStorage photoStorage,
    IAdhocAccessResolver accessResolver,
    IWorkerTagMembershipService tagMembership,
    IAdhocFolderService folders,
    IAdhocRuleEvaluator rules,
    TimeProvider? timeProvider = null,
    Notifications.IAdhocLeaderEmailResolver? leaderEmails = null,
    LiveSync.IAdhocLiveSyncGate? liveSync = null)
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

    // --- Access ---

    /// <summary>The live task, the actor's access and the facts <see cref="AdhocPolicy"/> needs about the task.</summary>
    private async Task<(AdhocTaskEntity Task, AdhocAccess Access, AdhocTaskFacts Facts)> LoadForAsync(AdhocActor actor, int taskId)
    {
        var task = await LoadTaskOrThrowAsync(taskId);
        var access = await accessResolver.ResolveAsync(actor);
        return (task, access, await LoadFactsAsync(task));
    }

    /// <summary>
    /// Recipients = explicitly assigned sites ∪ live members of the task's assigned groups on its property. The group
    /// lookup (SDK) only runs when the task has live group assignments.
    /// </summary>
    private async Task<AdhocTaskFacts> LoadFactsAsync(AdhocTaskEntity task)
    {
        var recipients = (await LoadAssignedWorkerIdsAsync(task.Id)).ToHashSet();
        var groupIds = await dbContext.AdhocTaskGroupAssignments
            .Where(g => g.AdhocTaskId == task.Id && g.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(g => g.WorkerTagId)
            .ToListAsync();
        if (groupIds.Count > 0)
        {
            recipients.UnionWith(await tagMembership.GetLiveMemberSiteIdsOnPropertyAsync(groupIds, task.PropertyId));
        }

        return new AdhocTaskFacts(task.Id, task.PropertyId, task.CreatedByWorkerId, task.CreatedByKind,
            task.CreatedByEformUserId, task.ExecutionRule, recipients, task.CompletedByWorkerId, task.CompletedByUserId);
    }

    /// <summary>
    /// The tasks <paramref name="access"/> may See, as SQL - the same rule as <see cref="AdhocPolicy"/>'s See:
    /// App (decision F5) = on an employee property AND (creator OR recipient OR everyone); Web = on a leader property,
    /// OR creator, OR explicit/group recipient, OR (everyone AND on an employee property). Owner/Web Adhoc see all.
    /// A group recipient is a (property, tag) pair: a tag one of the actor's sites is a live member of WHILE linked to
    /// that same property (D-12) - the rule LoadFactsAsync applies through the property-scoped member lookup, so the
    /// SQL and AdhocPolicy.Allows(See) cannot disagree.
    /// </summary>
    private async Task<IQueryable<AdhocTaskEntity>> VisibleTasksAsync(IQueryable<AdhocTaskEntity> query, AdhocAccess access)
    {
        var actor = access.Actor;
        var web = actor.Channel == AdhocChannel.Web;
        if (web && access.LeaderScopePropertyIds == null)
        {
            return query;
        }

        var siteIds = actor.SiteIds.ToList();
        var userId = actor.UserId ?? -1;
        // Properties where the actor has at least the Employee role (RoleOn >= Employee).
        var employeeProperties = access.EmployeePropertyIds.Union(access.LeaderPropertyIds).ToList();
        var leaderProperties = web ? access.LeaderScopePropertyIds!.ToList() : [];
        var everyoneRule = (int)AdhocExecutionRuleValue.Everyone;

        // Group recipients as (property, tag) keys; only looked up when any task has a live group assignment, so a
        // tenant without groups never asks the SDK.
        var groupKeys = siteIds.Count > 0 && await dbContext.AdhocTaskGroupAssignments
            .AnyAsync(g => g.WorkflowState != Constants.WorkflowStates.Removed)
            ? (await tagMembership.GetTagIdsForSitesByPropertyAsync(siteIds))
                .SelectMany(p => p.Value.Select(tagId => GroupKey(p.Key, tagId))).ToList()
            : [];

        var removed = Constants.WorkflowStates.Removed;
        if (web)
        {
            return query.Where(t =>
                leaderProperties.Contains(t.PropertyId)
                || (t.ExecutionRule == everyoneRule && employeeProperties.Contains(t.PropertyId))
                || (t.CreatedByKind == AdhocActorKind.Worker && siteIds.Contains(t.CreatedByWorkerId))
                || (t.CreatedByKind == AdhocActorKind.User && t.CreatedByEformUserId == userId)
                || dbContext.AdhocTaskAssignments.Any(a =>
                    a.AdhocTaskId == t.Id && siteIds.Contains(a.WorkerId) && a.WorkflowState != removed)
                || dbContext.AdhocTaskGroupAssignments.Any(g => g.AdhocTaskId == t.Id && g.WorkflowState != removed
                    && groupKeys.Contains((long)t.PropertyId * GroupKeyFactor + g.WorkerTagId)));
        }

        return query.Where(t =>
            employeeProperties.Contains(t.PropertyId)
            && (t.ExecutionRule == everyoneRule
                || (t.CreatedByKind == AdhocActorKind.Worker && siteIds.Contains(t.CreatedByWorkerId))
                || (t.CreatedByKind == AdhocActorKind.User && t.CreatedByEformUserId == userId)
                || dbContext.AdhocTaskAssignments.Any(a =>
                    a.AdhocTaskId == t.Id && siteIds.Contains(a.WorkerId) && a.WorkflowState != removed)
                || dbContext.AdhocTaskGroupAssignments.Any(g => g.AdhocTaskId == t.Id && g.WorkflowState != removed
                    && groupKeys.Contains((long)t.PropertyId * GroupKeyFactor + g.WorkerTagId))));
    }

    /// <summary>One number per (property, tag) pair, so the pair set can be an SQL IN list.</summary>
    private const long GroupKeyFactor = 1L << 32;

    private static long GroupKey(int propertyId, int tagId) => propertyId * GroupKeyFactor + tagId;

    private static bool MatchesScope(AdhocTaskEntity task, TaskScopeFilter scope, AdhocAccess access, AdhocTaskFacts facts, List<int> assignedWorkerIds)
    {
        // All = the caller's full See set with no scope narrowing at all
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
            return AdhocPolicy.IsCreator(access, facts);
        }

        if (task.Completed || task.Archived)
        {
            return scope == TaskScopeFilter.Completed;
        }

        var assignedToMe = assignedWorkerIds.Any(access.IsOwnSite);
        return scope switch
        {
            TaskScopeFilter.Mine => assignedToMe,
            TaskScopeFilter.Everyone => task.ExecutionRule == (int)AdhocExecutionRuleValue.Everyone && !assignedToMe,
            _ => false,
        };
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

    /// <summary>
    /// The legacy keep-set (old apps, §10.3): a photo missing from <paramref name="keepPhotoIds"/> is soft-deleted only
    /// when it is a legacy photo (no uploader) or the caller's own upload (decision G5). Another user's photo the
    /// caller has not synced yet survives. Each removal writes PhotoRemoved {photoId}, as RemovePhoto does.
    /// </summary>
    private async Task ReconcilePhotosAsync(AdhocAccess access, AdhocTaskEntity task, List<int> keepPhotoIds)
    {
        var keepSet = keepPhotoIds.Distinct().ToList();

        var existingPhotos = await dbContext.AdhocTaskPhotos
            .Where(p => p.AdhocTaskId == task.Id && p.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();

        foreach (var photo in existingPhotos.Where(p => !keepSet.Contains(p.Id) && IsLegacyOrOwnPhoto(access.Actor, p)))
        {
            await photo.Delete(dbContext);
            await AdhocEvents.AppendAsync(dbContext, access, task.Id, task.PropertyId, AdhocEventType.PhotoRemoved,
                new AdhocPhotoPayload(photo.Id));
        }
    }

    private static bool IsLegacyOrOwnPhoto(AdhocActor actor, AdhocTaskPhoto photo) =>
        (photo.UploadedByWorkerId == null && photo.UploadedByUserId == null)
        || (photo.UploadedByWorkerId is { } siteId && actor.SiteIds.Contains(siteId))
        || (photo.UploadedByUserId != null && photo.UploadedByUserId == actor.UserId);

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
            .OrderBy(a => a.Id)
            .Select(a => new { a.AdhocTaskId, a.WorkerId })
            .ToListAsync();

        return rows
            .GroupBy(r => r.AdhocTaskId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.WorkerId).ToList());
    }

    /// <param name="withHistory">
    /// Fill Events and SeenBy (one event query, plus SDK names for synthesized history). Only single-task reads ask for
    /// it (GET {id}, the web drawer); lists and write responses leave the history empty.
    /// </param>
    private async Task<AdhocTaskModel> MapToModelAsync(AdhocTaskEntity task, List<int> assignedWorkerIds,
        bool withHistory = false)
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
                AuthorName = c.AuthorName ?? "",
                AuthorKind = c.AuthorKind,
                AuthorUserId = c.AuthorUserId,
            })
            .ToListAsync();

        // Rows from before M6 carry no name snapshot: read the SDK site name for display, never write it back.
        var missingSiteIds = comments.Where(c => c.AuthorName.Length == 0 && c.AuthorKind == AdhocActorKind.Worker)
            .Select(c => c.AuthorWorkerId).ToList();
        if (string.IsNullOrEmpty(task.CreatedByName) && task.CreatedByKind == AdhocActorKind.Worker)
        {
            missingSiteIds.Add(task.CreatedByWorkerId);
        }

        var siteNames = await SiteNamesAsync(missingSiteIds);
        foreach (var comment in comments.Where(c => c.AuthorName.Length == 0 && c.AuthorKind == AdhocActorKind.Worker))
        {
            comment.AuthorName = siteNames.GetValueOrDefault(comment.AuthorWorkerId, "");
        }

        var model = new AdhocTaskModel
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
            VisibleReminder = task.VisibleReminder,
            DeadlineReminder = task.DeadlineReminder,
            DeadlineReminderRepeat = task.DeadlineReminderRepeat,
            VisibleReminderTimeMinutes = task.VisibleReminderTimeMinutes,
            DeadlineReminderTimeMinutes = task.DeadlineReminderTimeMinutes,
            ExecutionRule = task.ExecutionRule,
            AssignedWorkerIds = assignedWorkerIds,
            GroupIds = await LoadGroupIdsAsync(task.Id),
            AssignmentLog = assignmentLog,
            Completed = task.Completed,
            CompletedByWorkerId = task.CompletedByWorkerId,
            CompletedAt = task.CompletedAt,
            Archived = task.Archived,
            ArchivedAt = task.ArchivedAt,
            Comments = comments,
            Status = AdhocTransitions.EffectiveStatus(task),
            EditVersion = task.EditVersion,
            CreatedByName = string.IsNullOrEmpty(task.CreatedByName)
                ? siteNames.GetValueOrDefault(task.CreatedByWorkerId, "")
                : task.CreatedByName,
            CreatedByKind = task.CreatedByKind,
            CompletedByName = task.CompletedByName,
            FolderId = task.FolderId,
            Source = task.Source,
            SourceRef = task.SourceRef,
            UpdatedAt = task.UpdatedAt ?? task.CreatedAt,
        };
        await MapDeadlineAsync(task, model);
        if (withHistory)
        {
            await MapEventsAsync(task, model);
        }
        return model;
    }

    /// <summary>
    /// SDK Sites.Name for the positive ids, in one query. Empty when there is nothing to look up or no core (a test
    /// double without one): a missing name is a display gap, not an error.
    /// </summary>
    private async Task<Dictionary<int, string>> SiteNamesAsync(IEnumerable<int> siteIds)
    {
        var ids = siteIds.Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        if (core == null)
        {
            return [];
        }

        await using var sdkDbContext = core.DbContextHelper.GetDbContext();
        return await sdkDbContext.Sites.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name ?? "");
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
