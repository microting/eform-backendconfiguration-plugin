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

/// <summary>Task reads: the app list, the dashboard index, one task, the Historik table.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<List<AdhocTaskModel>> ListTasks(int workerId, TaskScopeFilter scope, int? propertyId, bool isAdmin = false)
    {
        var query = dbContext.AdhocTasks
            .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed);

        HashSet<int>? accessiblePropertyIds = null;
        if (!isAdmin)
        {
            accessiblePropertyIds = (await propertyAccess.GetAccessiblePropertyIdsAsync(workerId)).ToHashSet();
            query = query.Where(t => accessiblePropertyIds.Contains(t.PropertyId));
        }

        if (propertyId.HasValue)
        {
            query = query.Where(t => t.PropertyId == propertyId.Value);
        }

        var candidates = await query.ToListAsync();
        if (candidates.Count == 0)
        {
            return [];
        }

        var taskIds = candidates.Select(t => t.Id).ToList();
        var assignmentsByTask = await LoadAssignedWorkerIdsAsync(taskIds);

        var visible = candidates
            .Where(t => CanSee(t, workerId, isAdmin, isAdmin || accessiblePropertyIds!.Contains(t.PropertyId), assignmentsByTask.GetValueOrDefault(t.Id, [])))
            .Where(t => MatchesScope(t, scope, workerId, assignmentsByTask.GetValueOrDefault(t.Id, [])))
            .OrderByDescending(t => t.CreatedAt)
            .ToList();

        var result = new List<AdhocTaskModel>(visible.Count);
        foreach (var task in visible)
        {
            result.Add(await MapToModelAsync(task, assignmentsByTask.GetValueOrDefault(task.Id, [])));
        }

        return result;
    }

    public async Task<AdhocTaskIndexResultModel> IndexTasks(int workerId, bool isAdmin, AdhocTaskFiltersModel filters)
    {
        filters ??= new AdhocTaskFiltersModel();

        var query = BuildIndexCandidateQuery(workerId, isAdmin, filters);

        // Counts reflect every filter above EXCEPT Status, so the mockup's
        // status-tab counts stay meaningful as the caller switches tabs.
        var openCount = await query.CountAsync(t => !t.Completed && !t.Archived);
        var completedCount = await query.CountAsync(t => t.Completed && !t.Archived);
        var archivedCount = await query.CountAsync(t => t.Archived);

        if (filters.Status.HasValue)
        {
            query = filters.Status.Value switch
            {
                AdhocTaskStatusFilter.Open => query.Where(t => !t.Completed && !t.Archived),
                AdhocTaskStatusFilter.Completed => query.Where(t => t.Completed && !t.Archived),
                AdhocTaskStatusFilter.Archived => query.Where(t => t.Archived),
                _ => query
            };
        }

        var total = await query.CountAsync();

        query = ApplyIndexSort(query, filters.SortColumn, filters.SortAscending);

        var pageNumber = filters.PageNumber < 1 ? 1 : filters.PageNumber;
        var pageSize = ClampPageSize(filters.PageSize);

        var pageEntities = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var taskIds = pageEntities.Select(t => t.Id).ToList();
        var assignmentsByTask = await LoadAssignedWorkerIdsAsync(taskIds);

        var mapped = new List<AdhocTaskModel>(pageEntities.Count);
        foreach (var task in pageEntities)
        {
            mapped.Add(await MapToModelAsync(task, assignmentsByTask.GetValueOrDefault(task.Id, [])));
        }

        return new AdhocTaskIndexResultModel
        {
            Total = total,
            Entities = mapped,
            OpenCount = openCount,
            CompletedCount = completedCount,
            ArchivedCount = archivedCount,
        };
    }

    /// <summary>
    /// Property-access/visibility/area/tag/search filters, all pushed into
    /// SQL - the part of the old controller-side <c>ApplyFiltersAndPaging</c>
    /// that scaled worst (it ran over every visible task, fully hydrated,
    /// before any of these were applied). Status is deliberately excluded
    /// here so <see cref="IndexTasks"/> can compute all three status counts
    /// against the same base query before narrowing to one status.
    /// </summary>
    private IQueryable<AdhocTaskEntity> BuildIndexCandidateQuery(int workerId, bool isAdmin, AdhocTaskFiltersModel filters)
    {
        var query = dbContext.AdhocTasks
            .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed);

        if (!isAdmin)
        {
            var everyoneRule = (int)AdhocExecutionRuleValue.Everyone;
            query = query.Where(t =>
                dbContext.PropertyWorkers.Any(pw =>
                    pw.PropertyId == t.PropertyId && pw.WorkerId == workerId && pw.WorkflowState != Constants.WorkflowStates.Removed)
                && (t.CreatedByWorkerId == workerId
                    || t.ExecutionRule == everyoneRule
                    || dbContext.AdhocTaskAssignments.Any(a =>
                        a.AdhocTaskId == t.Id && a.WorkerId == workerId && a.WorkflowState != Constants.WorkflowStates.Removed)));
        }

        if (filters.PropertyId.HasValue)
        {
            query = query.Where(t => t.PropertyId == filters.PropertyId.Value);
        }

        if (filters.AreaId.HasValue)
        {
            query = query.Where(t => t.AreaId == filters.AreaId.Value);
        }

        if (filters.TagIds is { Count: > 0 })
        {
            if (filters.TagsMatchAll)
            {
                // AND: apply one correlated-EXISTS Where per tag, so a task
                // must satisfy every one of them.
                foreach (var tagId in filters.TagIds.Distinct())
                {
                    query = query.Where(t => dbContext.AdhocTaskTags.Any(tt =>
                        tt.AdhocTaskId == t.Id && tt.AdhocTagId == tagId && tt.WorkflowState != Constants.WorkflowStates.Removed));
                }
            }
            else
            {
                var tagIds = filters.TagIds.Distinct().ToList();
                query = query.Where(t => dbContext.AdhocTaskTags.Any(tt =>
                    tt.AdhocTaskId == t.Id && tagIds.Contains(tt.AdhocTagId) && tt.WorkflowState != Constants.WorkflowStates.Removed));
            }
        }

        if (!string.IsNullOrWhiteSpace(filters.SearchText))
        {
            var needle = filters.SearchText.Trim();
            query = query.Where(t => t.Title.Contains(needle) || t.Description.Contains(needle));
        }

        return query;
    }

    private static IQueryable<AdhocTaskEntity> ApplyIndexSort(IQueryable<AdhocTaskEntity> query, string? sortColumn, bool ascending)
    {
        return (sortColumn ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "title" => ascending ? query.OrderBy(t => t.Title) : query.OrderByDescending(t => t.Title),
            "deadline" => ascending ? query.OrderBy(t => t.Deadline) : query.OrderByDescending(t => t.Deadline),
            "urgent" => ascending ? query.OrderBy(t => t.Urgent) : query.OrderByDescending(t => t.Urgent),
            "completed" => ascending ? query.OrderBy(t => t.Completed) : query.OrderByDescending(t => t.Completed),
            _ => ascending ? query.OrderBy(t => t.CreatedAt) : query.OrderByDescending(t => t.CreatedAt),
        };
    }

    public async Task<AdhocTaskModel> GetTask(int workerId, int taskId, bool isAdmin = false)
    {
        var task = await LoadTaskOrThrowAsync(taskId);
        var assignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
        var hasPropertyAccess = isAdmin || await propertyAccess.HasAccessAsync(workerId, task.PropertyId);

        if (!CanSee(task, workerId, isAdmin, hasPropertyAccess, assignedWorkerIds))
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not view adhoc task {taskId}.");
        }

        return await MapToModelAsync(task, assignedWorkerIds);
    }

    // --- History table (#1095, mockup parity) ---

    public async Task<Paged<AdhocTaskHistoryRowModel>> ListHistory(int workerId, bool isAdmin, AdhocHistoryFiltersModel filters)
    {
        filters ??= new AdhocHistoryFiltersModel();

        // Property/area/tag(AND)/access/status filters pushed into SQL
        // against the candidate task set - the dominant scale factor for a
        // customer's total adhoc-task volume. The per-task row build and the
        // date-range filter/sort/paging happen in memory over that
        // already-bounded candidate set (see the interface doc comment).
        var candidateQuery = dbContext.AdhocTasks
            .Where(t => t.WorkflowState != Constants.WorkflowStates.Removed);

        // Historik shows only resolved ("Løst") or archived tasks, one row
        // per task, keyed on the completion date. The invariant today is
        // Archived ⇒ Completed ⇒ CompletedAt set (Archive never touches
        // Completed/CompletedAt; Reopen clears both together) - the guard is
        // written defensively so a row that somehow breaks it (e.g.
        // Archived=true with a null CompletedAt) silently stays out of
        // Historik instead of crashing on CompletedAt!.Value below.
        candidateQuery = candidateQuery.Where(t => (t.Completed || t.Archived) && t.CompletedAt.HasValue);

        if (!isAdmin)
        {
            var everyoneRule = (int)AdhocExecutionRuleValue.Everyone;
            candidateQuery = candidateQuery.Where(t =>
                dbContext.PropertyWorkers.Any(pw =>
                    pw.PropertyId == t.PropertyId && pw.WorkerId == workerId && pw.WorkflowState != Constants.WorkflowStates.Removed)
                && (t.CreatedByWorkerId == workerId
                    || t.ExecutionRule == everyoneRule
                    || dbContext.AdhocTaskAssignments.Any(a =>
                        a.AdhocTaskId == t.Id && a.WorkerId == workerId && a.WorkflowState != Constants.WorkflowStates.Removed)));
        }

        if (filters.PropertyId.HasValue)
        {
            candidateQuery = candidateQuery.Where(t => t.PropertyId == filters.PropertyId.Value);
        }

        if (filters.AreaId.HasValue)
        {
            candidateQuery = candidateQuery.Where(t => t.AreaId == filters.AreaId.Value);
        }

        if (filters.TagIds is { Count: > 0 })
        {
            foreach (var tagId in filters.TagIds.Distinct())
            {
                candidateQuery = candidateQuery.Where(t => dbContext.AdhocTaskTags.Any(tt =>
                    tt.AdhocTaskId == t.Id && tt.AdhocTagId == tagId && tt.WorkflowState != Constants.WorkflowStates.Removed));
            }
        }

        var candidates = await candidateQuery.ToListAsync();
        if (candidates.Count == 0)
        {
            return new Paged<AdhocTaskHistoryRowModel> { Total = 0, Entities = [] };
        }

        var taskIds = candidates.Select(t => t.Id).ToList();

        var comments = await dbContext.AdhocTaskComments
            .Where(c => taskIds.Contains(c.AdhocTaskId) && c.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync();
        var commentsByTask = comments.GroupBy(c => c.AdhocTaskId).ToDictionary(g => g.Key, g => g.ToList());

        var tagJoins = await dbContext.AdhocTaskTags
            .Where(tt => taskIds.Contains(tt.AdhocTaskId) && tt.WorkflowState != Constants.WorkflowStates.Removed)
            .ToListAsync();
        var involvedTagIds = tagJoins.Select(tt => tt.AdhocTagId).Distinct().ToList();
        var tagNamesById = involvedTagIds.Count == 0
            ? new Dictionary<int, string>()
            : await dbContext.AdhocTags
                .Where(t => involvedTagIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Name);
        var tagNamesByTask = tagJoins
            .GroupBy(tt => tt.AdhocTaskId)
            .ToDictionary(g => g.Key, g => g.Select(tt => tagNamesById.GetValueOrDefault(tt.AdhocTagId, "")).Where(n => n.Length > 0).ToList());

        var propertyIds = candidates.Select(t => t.PropertyId).Distinct().ToList();
        var propertyNamesById = await dbContext.Properties
            .Where(p => propertyIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name);

        var areaIds = candidates.Where(t => t.AreaId.HasValue).Select(t => t.AreaId!.Value).Distinct().ToList();
        var areaNamesById = areaIds.Count == 0
            ? new Dictionary<int, string>()
            : await dbContext.AdhocAreas.Where(a => areaIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name);

        // Performer/comment-author display names, resolved from the SDK
        // Site table in one batch - same pattern as ListWorkers.
        var actorWorkerIds = new HashSet<int>();
        foreach (var task in candidates)
        {
            if (task.CompletedByWorkerId.HasValue)
            {
                actorWorkerIds.Add(task.CompletedByWorkerId.Value);
            }
        }

        foreach (var comment in comments)
        {
            actorWorkerIds.Add(comment.AuthorWorkerId);
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        var displayNamesById = await sdkDbContext.Sites
            .Where(s => actorWorkerIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name);

        string ActorName(int id) => displayNamesById.GetValueOrDefault(id, "");

        var rows = new List<AdhocTaskHistoryRowModel>();

        foreach (var task in candidates)
        {
            var taskComments = commentsByTask.GetValueOrDefault(task.Id, []);
            var lastComment = taskComments.Count > 0 ? taskComments[^1] : null;

            rows.Add(new AdhocTaskHistoryRowModel
            {
                TaskId = task.Id,
                TaskTitle = task.Title,
                // Always the completion ("Løst") date - never ArchivedAt.
                CompletedAt = task.CompletedAt!.Value,
                CompletedByName = task.CompletedByWorkerId.HasValue ? ActorName(task.CompletedByWorkerId.Value) : "",
                Status = task.Archived ? AdhocTaskStatusFilter.Archived : AdhocTaskStatusFilter.Completed,
                PropertyName = propertyNamesById.GetValueOrDefault(task.PropertyId, ""),
                AreaName = task.AreaId.HasValue ? areaNamesById.GetValueOrDefault(task.AreaId.Value) : null,
                TagNames = tagNamesByTask.GetValueOrDefault(task.Id, []),
                LastCommentText = lastComment?.Text,
                LastCommentAuthor = lastComment != null ? ActorName(lastComment.AuthorWorkerId) : null,
                LastCommentAt = lastComment?.CreatedAt,
            });
        }

        // Date-truncated comparison on both bounds - the mockup's period is
        // "inkl. begge dage" (whole calendar days, inclusive of both ends),
        // so a task completed at 14:37 on the DateTo day must still match a
        // midnight-stamped DateTo. Kept in memory (not pushed to SQL) to
        // avoid an EF `.Date`-on-nullable-column translation risk; the
        // candidate set is already SQL-bounded by status/property/area/tags.
        IEnumerable<AdhocTaskHistoryRowModel> filtered = rows;
        if (filters.DateFrom.HasValue)
        {
            filtered = filtered.Where(r => r.CompletedAt.Date >= filters.DateFrom.Value.Date);
        }

        if (filters.DateTo.HasValue)
        {
            filtered = filtered.Where(r => r.CompletedAt.Date <= filters.DateTo.Value.Date);
        }

        var sorted = filtered.OrderByDescending(r => r.CompletedAt).ToList();

        var pageNumber = filters.PageNumber < 1 ? 1 : filters.PageNumber;
        var pageSize = ClampPageSize(filters.PageSize);
        var page = sorted.Skip((pageNumber - 1) * pageSize).Take(pageSize).ToList();

        return new Paged<AdhocTaskHistoryRowModel> { Total = sorted.Count, Entities = page };
    }
}
