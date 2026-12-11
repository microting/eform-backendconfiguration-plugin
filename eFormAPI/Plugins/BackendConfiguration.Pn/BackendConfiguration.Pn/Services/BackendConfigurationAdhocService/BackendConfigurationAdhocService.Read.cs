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
using System.Globalization;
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
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Task reads: the app list, the dashboard index, one task, the Historik table.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<List<AdhocTaskModel>> ListTasks(AdhocActor actor, TaskScopeFilter scope, int? propertyId)
    {
        var access = await accessResolver.ResolveAsync(actor);
        var visible = await LoadVisibleAsync(access, scope, propertyId);

        var result = new List<AdhocTaskModel>(visible.Count);
        foreach (var (task, assigned) in visible)
        {
            result.Add(await MapToModelAsync(task, assigned));
        }

        return result;
    }

    /// <summary>
    /// The live tasks <paramref name="access"/> may See in <paramref name="scope"/>, newest first, with their assigned
    /// sites. Shared by the full and the delta list, so the delta's visible set is exactly the full list's ids.
    /// </summary>
    private async Task<List<(AdhocTaskEntity Task, List<int> Assigned)>> LoadVisibleAsync(AdhocAccess access,
        TaskScopeFilter scope, int? propertyId)
    {
        var query = await VisibleTasksAsync(
            dbContext.AdhocTasks.Where(t => t.WorkflowState != Constants.WorkflowStates.Removed), access);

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

        // The SQL above is the visibility rule; the policy check per row keeps the two from drifting apart.
        var result = new List<(AdhocTaskEntity, List<int>)>(candidates.Count);
        // Snarest first (phase 6), then newest.
        foreach (var task in candidates.OrderByDescending(AdhocFollowUp.IsAsap).ThenByDescending(t => t.CreatedAt))
        {
            var facts = await LoadFactsAsync(task);
            var assigned = assignmentsByTask.GetValueOrDefault(task.Id, []);
            if (AdhocPolicy.Allows(AdhocOperation.See, access, facts) && MatchesScope(task, scope, access, facts, assigned))
            {
                result.Add((task, assigned));
            }
        }

        return result;
    }

    public async Task<AdhocTaskIndexResultModel> IndexTasks(AdhocActor actor, AdhocTaskFiltersModel filters)
    {
        filters ??= new AdhocTaskFiltersModel();

        var access = await accessResolver.ResolveAsync(actor);
        var query = await BuildIndexCandidateQueryAsync(access, filters);

        // Counts reflect every filter above EXCEPT the tab, so the tab counts stay meaningful as the caller switches.
        // The period applies to the Done and Archived counts (so each equals the rows its tab shows), never to Open or Til fordeling.
        var zone = await TenantZoneAsync();
        var openCount = await query.CountAsync(IsOpen);
        var completedCount = await ApplyPeriodFilter(query.Where(IsDone), IndexTabDone, filters.CompletedFrom, filters.CompletedTo, zone).CountAsync();
        var archivedCount = await ApplyPeriodFilter(query.Where(IsArchived), IndexTabArchived, filters.CompletedFrom, filters.CompletedTo, zone).CountAsync();
        var toDistributeCount = await query.CountAsync(IsToDistribute);

        // Tab 0 Open (ny + igang), 1 Done, 2 Archived, 3 ToDistribute. Without a tab the legacy Status filter keeps
        // what today's web page shows: its "open" is every task not done or archived, fordel included (§11.3).
        var tab = filters.Tab;
        if (tab == null && filters.Status == AdhocTaskStatusFilter.Open)
        {
            query = query.Where(IsOpenOrToDistribute);
        }
        else
        {
            tab ??= filters.Status switch
            {
                AdhocTaskStatusFilter.Completed => IndexTabDone,
                AdhocTaskStatusFilter.Archived => IndexTabArchived,
                _ => null,
            };
            query = tab switch
            {
                IndexTabOpen => query.Where(IsOpen),
                IndexTabDone => query.Where(IsDone),
                IndexTabArchived => query.Where(IsArchived),
                IndexTabToDistribute => query.Where(IsToDistribute),
                _ => query,
            };
        }

        query = ApplyPeriodFilter(query, tab, filters.CompletedFrom, filters.CompletedTo, zone);

        var total = await query.CountAsync();

        var sortColumn = (filters.SortColumn ?? string.Empty).Trim().ToLowerInvariant();
        // The smart order is the new tab UI's default; the legacy Status filter keeps its explicit/CreatedAt order.
        query = filters.Tab != null && sortColumn is "" or "smart"
            ? ApplySmartSort(query, tab.Value, Clock.GetUtcNow().UtcDateTime, zone)
            : ApplyIndexSort(query, filters.SortColumn, filters.SortAscending);

        var pageNumber = filters.PageNumber < 1 ? 1 : filters.PageNumber;
        var pageSize = ClampPageSize(filters.PageSize);

        var pageEntities = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var taskIds = pageEntities.Select(t => t.Id).ToList();
        var assignmentsByTask = await LoadAssignedWorkerIdsAsync(taskIds);

        var folderPaths = pageEntities.Any(t => t.FolderId != null)
            ? await folders.Paths()
            : new Dictionary<int, string>();
        var mapped = new List<AdhocTaskModel>(pageEntities.Count);
        foreach (var task in pageEntities)
        {
            var row = await MapToModelAsync(task, assignmentsByTask.GetValueOrDefault(task.Id, []));
            row.FolderPath = task.FolderId is { } folderId ? folderPaths.GetValueOrDefault(folderId) : null;
            mapped.Add(row);
        }

        // §17.1 row fields, one SDK lookup each for the whole page.
        var siteNames = await SiteNamesAsync(mapped.SelectMany(r => r.AssignedWorkerIds));
        var groupNames = await TagNamesAsync(mapped.SelectMany(r => r.GroupIds));
        foreach (var row in mapped)
        {
            row.AssigneeNames = row.AssignedWorkerIds.Select(id => siteNames.GetValueOrDefault(id, ""))
                .Where(name => name.Length > 0).ToList();
            row.GroupNames = row.GroupIds.Select(id => groupNames.GetValueOrDefault(id, ""))
                .Where(name => name.Length > 0).ToList();
            row.CommentCount = row.Comments.Count;
        }

        return new AdhocTaskIndexResultModel
        {
            Total = total,
            Entities = mapped,
            OpenCount = openCount,
            CompletedCount = completedCount,
            ArchivedCount = archivedCount,
            ToDistributeCount = toDistributeCount,
        };
    }

    // The tab predicates as SQL, with AdhocTransitions.EffectiveStatus's rule: a row an old build left at New (or 0)
    // with Completed/Archived set counts by its flags until admin/resync-status has fixed it.
    private static readonly System.Linq.Expressions.Expression<Func<AdhocTaskEntity, bool>> IsArchived = t =>
        t.Status == AdhocTaskStatus.Archived
        || ((t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.Unspecified) && t.Archived);

    private static readonly System.Linq.Expressions.Expression<Func<AdhocTaskEntity, bool>> IsDone = t =>
        t.Status == AdhocTaskStatus.Done
        || ((t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.Unspecified) && t.Completed && !t.Archived);

    private static readonly System.Linq.Expressions.Expression<Func<AdhocTaskEntity, bool>> IsOpen = t =>
        t.Status == AdhocTaskStatus.InProgress
        || ((t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.Unspecified) && !t.Completed && !t.Archived);

    private static readonly System.Linq.Expressions.Expression<Func<AdhocTaskEntity, bool>> IsToDistribute = t =>
        t.Status == AdhocTaskStatus.ToDistribute;

    private static readonly System.Linq.Expressions.Expression<Func<AdhocTaskEntity, bool>> IsOpenOrToDistribute = t =>
        t.Status == AdhocTaskStatus.ToDistribute || t.Status == AdhocTaskStatus.InProgress
        || ((t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.Unspecified) && !t.Completed && !t.Archived);

    private const int IndexTabOpen = 0;
    private const int IndexTabDone = 1;
    private const int IndexTabArchived = 2;
    private const int IndexTabToDistribute = 3;

    /// <summary>
    /// The period filter (tenant-local days, both inclusive) on CompletedAt for the Done tab and on ArchivedAt for the
    /// Archived tab; other tabs ignore it.
    /// </summary>
    private static IQueryable<AdhocTaskEntity> ApplyPeriodFilter(IQueryable<AdhocTaskEntity> query, int? tab,
        DateTime? from, DateTime? to, TimeZoneInfo zone)
    {
        if (tab is not (IndexTabDone or IndexTabArchived))
        {
            return query;
        }

        if (from.HasValue)
        {
            var fromUtc = AdhocDeadline.LegacyDeadlineUtc(DateOnly.FromDateTime(from.Value), zone);
            query = tab == IndexTabDone
                ? query.Where(t => t.CompletedAt >= fromUtc)
                : query.Where(t => t.ArchivedAt >= fromUtc);
        }

        if (to.HasValue)
        {
            var toUtc = AdhocDeadline.LegacyDeadlineUtc(DateOnly.FromDateTime(to.Value).AddDays(1), zone);
            query = tab == IndexTabDone
                ? query.Where(t => t.CompletedAt < toUtc)
                : query.Where(t => t.ArchivedAt < toUtc);
        }

        return query;
    }

    /// <summary>
    /// The "smart" order (spec §18). Open and ToDistribute: Snarest first (phase 6), then overdue, then urgent, then the deadline (date, then
    /// time, no deadline last), then newest. Done: newest completion first. Archived: newest archive first. "Today" and
    /// "now" are tenant-local and computed here, so the SQL compares plain values. A legacy row that has only the old
    /// Deadline column (before admin/backfill-deadlines ran) is overdue when that value is before today's date.
    /// </summary>
    private static IQueryable<AdhocTaskEntity> ApplySmartSort(IQueryable<AdhocTaskEntity> query, int tab,
        DateTime utcNow, TimeZoneInfo zone)
    {
        switch (tab)
        {
            case IndexTabDone:
                return query.OrderByDescending(t => t.CompletedAt).ThenByDescending(t => t.Id);
            case IndexTabArchived:
                return query.OrderByDescending(t => t.ArchivedAt).ThenByDescending(t => t.Id);
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone);
        var today = DateOnly.FromDateTime(local);
        var todayStart = local.Date;
        var nowMinutes = (int)local.TimeOfDay.TotalMinutes;

        return query
            .OrderByDescending(AdhocFollowUp.IsAsapExpression)
            .ThenByDescending(t =>
                (t.DeadlineDate != null
                 && (t.DeadlineDate < today
                     || (t.DeadlineDate == today && t.DeadlineTimeMinutes != null && t.DeadlineTimeMinutes < nowMinutes)))
                || (t.DeadlineDate == null && t.Deadline != null && t.Deadline < todayStart))
            .ThenByDescending(t => t.Urgent)
            .ThenBy(t => t.DeadlineDate == null && t.Deadline == null)
            .ThenBy(t => t.DeadlineDate == null)
            .ThenBy(t => t.DeadlineDate)
            .ThenBy(t => t.Deadline)
            .ThenBy(t => t.DeadlineTimeMinutes == null)
            .ThenBy(t => t.DeadlineTimeMinutes)
            .ThenByDescending(t => t.CreatedAt)
            .ThenByDescending(t => t.Id);
    }

    /// <summary>
    /// Property-access/visibility/area/tag/search filters, all pushed into
    /// SQL - the part of the old controller-side <c>ApplyFiltersAndPaging</c>
    /// that scaled worst (it ran over every visible task, fully hydrated,
    /// before any of these were applied). Status is deliberately excluded
    /// here so <see cref="IndexTasks"/> can compute all three status counts
    /// against the same base query before narrowing to one status.
    /// </summary>
    private async Task<IQueryable<AdhocTaskEntity>> BuildIndexCandidateQueryAsync(AdhocAccess access, AdhocTaskFiltersModel filters)
    {
        var query = await VisibleTasksAsync(
            dbContext.AdhocTasks.Where(t => t.WorkflowState != Constants.WorkflowStates.Removed), access);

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

        query = await ApplyAssigneeFilterAsync(query, filters);
        return await ApplyFolderFilterAsync(query, filters);
    }

    /// <summary>
    /// §17.1: <c>assigneeSiteId</c> = the site is explicitly assigned, or is a live member - on the task's property
    /// (D-12) - of an assigned group (the (property, tag) keys VisibleTasksAsync uses); <c>assigneeGroupId</c> = the
    /// group is assigned.
    /// </summary>
    private async Task<IQueryable<AdhocTaskEntity>> ApplyAssigneeFilterAsync(IQueryable<AdhocTaskEntity> query,
        AdhocTaskFiltersModel filters)
    {
        var removed = Constants.WorkflowStates.Removed;
        if (filters.AssigneeSiteId is { } siteId)
        {
            var groupKeys = (await tagMembership.GetTagIdsForSitesByPropertyAsync([siteId]))
                .SelectMany(p => p.Value.Select(tagId => GroupKey(p.Key, tagId))).ToList();
            query = query.Where(t =>
                dbContext.AdhocTaskAssignments.Any(a =>
                    a.AdhocTaskId == t.Id && a.WorkerId == siteId && a.WorkflowState != removed)
                || dbContext.AdhocTaskGroupAssignments.Any(g => g.AdhocTaskId == t.Id && g.WorkflowState != removed
                    && groupKeys.Contains((long)t.PropertyId * GroupKeyFactor + g.WorkerTagId)));
        }

        if (filters.AssigneeGroupId is { } groupId)
        {
            query = query.Where(t => dbContext.AdhocTaskGroupAssignments.Any(g =>
                g.AdhocTaskId == t.Id && g.WorkerTagId == groupId && g.WorkflowState != removed));
        }

        return query;
    }

    /// <summary>
    /// W7: <c>noFolder</c> = "Uden mappe" only; otherwise <c>folderId</c> with its live subfolders
    /// (<c>includeSubfolders</c>, default true) or the folder alone.
    /// </summary>
    private async Task<IQueryable<AdhocTaskEntity>> ApplyFolderFilterAsync(IQueryable<AdhocTaskEntity> query,
        AdhocTaskFiltersModel filters)
    {
        if (filters.NoFolder)
        {
            return query.Where(t => t.FolderId == null);
        }

        if (filters.FolderId is not { } folderId)
        {
            return query;
        }

        if (!filters.IncludeSubfolders)
        {
            return query.Where(t => t.FolderId == folderId);
        }

        var folderIds = (await folders.SubtreeIds(folderId)).ToList();
        return query.Where(t => t.FolderId != null && folderIds.Contains(t.FolderId.Value));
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

    public async Task<AdhocTaskModel> GetTask(AdhocActor actor, int taskId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.See, access, facts);

        return await WithFolderPathAsync(
            await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(taskId), withHistory: true));
    }

    public async Task<AdhocMeModel> GetMe(AdhocActor actor)
    {
        var access = await accessResolver.ResolveAsync(actor);
        var propertyIds = access.LeaderScopePropertyIds == null
            ? await dbContext.Properties.Where(p => p.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(p => p.Id).ToListAsync()
            : access.LeaderPropertyIds.Union(access.EmployeePropertyIds).ToList();
        var (minVersion, cutoffUtc) = await AdhocSettings.ClientCutoffAsync(dbContext);

        return new AdhocMeModel
        {
            ActorKind = actor.Kind,
            SiteId = actor.PrimarySiteId,
            UserId = actor.UserId,
            Name = actor.Name,
            Role = access.HighestRole switch
            {
                AdhocRole.Owner => "owner",
                AdhocRole.WebAdhoc => "adhoc",
                AdhocRole.Leader => "leader",
                AdhocRole.Employee => "employee",
                _ => "none",
            },
            PropertyIds = propertyIds.Order().ToList(),
            TimeZone = (await TenantZoneAsync()).Id,
            MinClientVersion = minVersion,
            ClientUnsupportedAfter = cutoffUtc,
        };
    }

    // --- History table (#1095, mockup parity) ---

    public async Task<Paged<AdhocTaskHistoryRowModel>> ListHistory(AdhocActor actor, AdhocHistoryFiltersModel filters)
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
        // H9: Status decides (the booleans too, for rows an old build wrote before admin/resync-status ran). A task
        // archived without ever being completed is listed at its ArchivedAt.
        candidateQuery = candidateQuery.Where(t =>
            (t.Status == AdhocTaskStatus.Done || t.Status == AdhocTaskStatus.Archived || t.Completed || t.Archived)
            && (t.CompletedAt.HasValue || t.ArchivedAt.HasValue));

        candidateQuery = await VisibleTasksAsync(candidateQuery, await accessResolver.ResolveAsync(actor));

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

        var displayNamesById = await SiteNamesAsync(actorWorkerIds);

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
                // The completion ("Løst") date; ArchivedAt only for a task archived without being completed (H9).
                CompletedAt = (task.CompletedAt ?? task.ArchivedAt)!.Value,
                CompletedByName = !string.IsNullOrEmpty(task.CompletedByName)
                    ? task.CompletedByName
                    : task.CompletedByWorkerId.HasValue ? ActorName(task.CompletedByWorkerId.Value) : "",
                Status = AdhocTransitions.EffectiveStatus(task) == AdhocTaskStatus.Archived
                    ? AdhocTaskStatusFilter.Archived
                    : AdhocTaskStatusFilter.Completed,
                PropertyName = propertyNamesById.GetValueOrDefault(task.PropertyId, ""),
                AreaName = task.AreaId.HasValue ? areaNamesById.GetValueOrDefault(task.AreaId.Value) : null,
                TagNames = tagNamesByTask.GetValueOrDefault(task.Id, []),
                LastCommentText = lastComment?.Text,
                LastCommentAuthor = lastComment == null ? null
                    : !string.IsNullOrEmpty(lastComment.AuthorName) ? lastComment.AuthorName
                    : ActorName(lastComment.AuthorWorkerId),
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

    // --- Delta list (spec §10.1, WS-G) ---

    /// <summary>Rows written up to this long before the cursor are sent again (commit order and pod clock skew).</summary>
    private static readonly TimeSpan DeltaOverlap = TimeSpan.FromSeconds(5);

    /// <summary>A cursor older than this answers with a full resync.</summary>
    private static readonly TimeSpan DeltaMaxCursorAge = TimeSpan.FromDays(30);

    public async Task<AdhocTaskDeltaModel> ListTasksDelta(AdhocActor actor, TaskScopeFilter scope, int? propertyId,
        string cursor)
    {
        // Taken before the reads: a write that commits during them is sent again next time, never lost.
        var now = DateTime.UtcNow;
        var access = await accessResolver.ResolveAsync(actor);
        var visible = await LoadVisibleAsync(access, scope, propertyId);
        var result = new AdhocTaskDeltaModel
        {
            NextCursor = now.Ticks.ToString(CultureInfo.InvariantCulture),
            VisibleTaskIds = visible.Select(v => v.Task.Id).ToList(),
        };

        var since = ParseDeltaCursor(cursor, now);
        result.FullResync = since == null;
        var threshold = since - DeltaOverlap;

        foreach (var (task, assigned) in visible)
        {
            if (threshold == null || (task.UpdatedAt ?? task.CreatedAt) > threshold)
            {
                result.Tasks.Add(await MapToModelAsync(task, assigned));
            }
        }

        if (threshold != null)
        {
            result.RemovedTaskIds = await RemovedSinceAsync(access, propertyId, threshold.Value);
        }

        return result;
    }

    /// <summary>
    /// The cursor as UTC, or null (full resync) when it is unparsable, older than 30 days, or further in the future
    /// than the overlap (a cursor this server never issued, or a clock that jumped).
    /// </summary>
    private static DateTime? ParseDeltaCursor(string cursor, DateTime now)
    {
        if (!long.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            || ticks > DateTime.MaxValue.Ticks)
        {
            return null;
        }

        var since = new DateTime(ticks, DateTimeKind.Utc);
        return since < now - DeltaMaxCursorAge || since > now + DeltaOverlap ? null : since;
    }

    /// <summary>
    /// Decision G8: tasks soft-deleted after <paramref name="threshold"/> on the caller's properties. A removed task's
    /// recipients can no longer be evaluated exactly; an id the client does not hold is harmless.
    /// </summary>
    private async Task<List<int>> RemovedSinceAsync(AdhocAccess access, int? propertyId, DateTime threshold)
    {
        var query = dbContext.AdhocTasks.Where(t =>
            t.WorkflowState == Constants.WorkflowStates.Removed && t.UpdatedAt > threshold);

        if (access.LeaderScopePropertyIds != null || access.Actor.Channel == AdhocChannel.App)
        {
            var propertyIds = access.EmployeePropertyIds.Union(access.LeaderPropertyIds).ToList();
            query = query.Where(t => propertyIds.Contains(t.PropertyId));
        }

        if (propertyId.HasValue)
        {
            query = query.Where(t => t.PropertyId == propertyId.Value);
        }

        return await query.Select(t => t.Id).ToListAsync();
    }
}
