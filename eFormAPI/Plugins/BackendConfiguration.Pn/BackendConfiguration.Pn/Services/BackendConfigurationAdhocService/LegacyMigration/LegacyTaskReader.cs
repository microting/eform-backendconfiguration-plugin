#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Reads the legacy "Task management" chains the migrator moves into Adhoc (design §6.1). Strictly read-only:
/// every query is <c>AsNoTracking</c>, nothing is saved, and the GroupId backfill rule is applied in memory only.
/// </summary>
public class LegacyTaskReader(BackendConfigurationPnDbContext db)
{
    /// <summary>
    /// Families whose newest-generation leading row is not Removed and not NewTask, and is Ongoing, Ordered or
    /// Awaiting, or Completed with UpdatedAt no more than 12 months before <paramref name="nowUtc"/> (inclusive).
    /// </summary>
    public async Task<IReadOnlyList<LegacyFamily>> ReadInScopeAsync(DateTime nowUtc, CancellationToken ct)
    {
        var all = await db.WorkorderCases.AsNoTracking().IgnoreQueryFilters()
            .Include(x => x.PropertyWorker)
            .ToListAsync(ct);
        var byId = all.ToDictionary(x => x.Id);
        var groups = ResolveGroups(all, byId);
        var cutoff = nowUtc.AddMonths(-12);

        var picked = new List<(Guid GroupId, List<WorkorderCase> Rows, WorkorderCase Leading, bool Duplicate)>();
        foreach (var family in all.GroupBy(x => groups[x.Id]))
        {
            var rows = family.ToList();
            var depth = rows.ToDictionary(x => x.Id, x => DepthOf(x, byId));
            var leadingRows = rows
                .Where(x => x.LeadingCase && x.CaseStatusesEnum != CaseStatusesEnum.NewTask)
                .ToList();
            if (leadingRows.Count == 0)
            {
                continue;
            }

            var newest = leadingRows.Max(x => depth[x.Id]);
            var live = leadingRows
                .Where(x => depth[x.Id] == newest && x.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderByDescending(x => x.Id)
                .ToList();
            if (live.Count == 0)
            {
                continue;
            }

            var leading = live[0];
            var inScope = leading.CaseStatusesEnum switch
            {
                CaseStatusesEnum.Ongoing or CaseStatusesEnum.Ordered or CaseStatusesEnum.Awaiting => true,
                CaseStatusesEnum.Completed => leading.UpdatedAt >= cutoff,
                _ => false,
            };
            if (inScope)
            {
                picked.Add((family.Key, rows, leading, live.Count > 1));
            }
        }

        if (picked.Count == 0)
        {
            return [];
        }

        var rowIds = picked.SelectMany(p => p.Rows.Select(r => r.Id)).ToList();
        var images = await db.WorkorderCaseImages.AsNoTracking()
            .Where(i => rowIds.Contains(i.WorkorderCaseId) && i.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(i => i.Id)
            .Select(i => new { i.WorkorderCaseId, i.UploadedDataId })
            .ToListAsync(ct);
        var imagesByRow = images.GroupBy(i => i.WorkorderCaseId)
            .ToDictionary(g => g.Key, g => g.Select(i => i.UploadedDataId).ToList());

        var result = new List<LegacyFamily>(picked.Count);
        foreach (var (groupId, rows, leading, duplicate) in picked.OrderBy(p => p.Leading.Id))
        {
            var depth = rows.ToDictionary(x => x.Id, x => DepthOf(x, byId));
            var inFamily = rows.ToDictionary(x => x.Id);
            var root = rows.OrderBy(x => depth[x.Id]).ThenBy(x => x.Id).First();

            var older = new List<WorkorderCase>();
            var seen = new HashSet<int> { leading.Id };
            for (var cursor = leading;
                 cursor.ParentWorkorderCaseId is { } parentId && inFamily.TryGetValue(parentId, out var parent) &&
                 seen.Add(parent.Id);
                 cursor = parent)
            {
                if (parent.CaseStatusesEnum != CaseStatusesEnum.NewTask &&
                    parent.WorkflowState != Constants.WorkflowStates.Removed)
                {
                    older.Add(parent);
                }
            }

            older.Reverse();

            var uploaded = new List<int>();
            foreach (var row in rows.OrderBy(x => depth[x.Id]).ThenBy(x => x.Id))
            {
                if (!imagesByRow.TryGetValue(row.Id, out var ids))
                {
                    continue;
                }

                foreach (var id in ids.Where(id => !uploaded.Contains(id)))
                {
                    uploaded.Add(id);
                }
            }

            result.Add(new LegacyFamily(groupId, leading, root, older, uploaded, duplicate));
        }

        return result;
    }

    private static int DepthOf(WorkorderCase row, Dictionary<int, WorkorderCase> byId)
    {
        var depth = 0;
        var seen = new HashSet<int> { row.Id };
        var cursor = row;
        while (cursor.ParentWorkorderCaseId is { } parentId && byId.TryGetValue(parentId, out var parent) &&
               seen.Add(parent.Id))
        {
            depth++;
            cursor = parent;
        }

        return depth;
    }

    /// <summary>
    /// The WorkorderCaseGroupIdBackfillService rule, in memory and for rows without a GroupId only: a root or orphan
    /// starts a family, an intake boundary (not leading, CaseId 0, with children) starts a new one, any other child
    /// takes its parent's. A started family gets a GroupId derived from the row id, so the result is stable.
    /// </summary>
    private static Dictionary<int, Guid> ResolveGroups(List<WorkorderCase> all, Dictionary<int, WorkorderCase> byId)
    {
        var hasChildren = all.Where(x => x.ParentWorkorderCaseId.HasValue)
            .Select(x => x.ParentWorkorderCaseId!.Value).ToHashSet();
        var resolved = new Dictionary<int, Guid>();

        Guid Resolve(WorkorderCase row)
        {
            var path = new List<WorkorderCase>();
            var seen = new HashSet<int>();
            var cursor = row;
            Guid? found = null;
            while (true)
            {
                if (resolved.TryGetValue(cursor.Id, out var known))
                {
                    found = known;
                    break;
                }

                if (cursor.GroupId.HasValue)
                {
                    found = cursor.GroupId.Value;
                    resolved[cursor.Id] = found.Value;
                    break;
                }

                path.Add(cursor);
                var startsFamily = !cursor.ParentWorkorderCaseId.HasValue
                                   || !byId.ContainsKey(cursor.ParentWorkorderCaseId.Value)
                                   || (!cursor.LeadingCase && cursor.CaseId == 0 && hasChildren.Contains(cursor.Id))
                                   || !seen.Add(cursor.Id);
                if (startsFamily)
                {
                    found = Derive(cursor.Id);
                    break;
                }

                cursor = byId[cursor.ParentWorkorderCaseId!.Value];
            }

            // Walking back down the path: the last row on it started the family (or hit a resolved parent).
            var group = found!.Value;
            foreach (var node in Enumerable.Reverse(path))
            {
                var isBoundary = !node.LeadingCase && node.CaseId == 0 && hasChildren.Contains(node.Id);
                if (isBoundary || !node.ParentWorkorderCaseId.HasValue || !byId.ContainsKey(node.ParentWorkorderCaseId.Value))
                {
                    group = Derive(node.Id);
                }

                resolved[node.Id] = group;
            }

            return resolved[row.Id];
        }

        foreach (var row in all)
        {
            Resolve(row);
        }

        return resolved;
    }

    private static Guid Derive(int rootId) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes($"adhoc-legacy-group:{rootId}")));
}
