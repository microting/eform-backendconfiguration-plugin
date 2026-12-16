#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;
using System.Linq;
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
/// A family that starts at a row without a GroupId is returned flagged <c>PendingGroupId</c>: the plugin backfill
/// gives it a random GroupId at its next start, so migrating it before that would migrate it twice.
/// </summary>
public class LegacyTaskReader(BackendConfigurationPnDbContext db)
{
    /// <summary>
    /// Families whose newest-generation leading row is not Removed and not NewTask, and is Ongoing, Ordered or
    /// Awaiting, or Completed with UpdatedAt no more than 12 months before <paramref name="nowUtc"/> (inclusive).
    /// With <paramref name="onlyGroupId"/> only that family is read (a retry).
    /// </summary>
    public async Task<IReadOnlyList<LegacyFamily>> ReadInScopeAsync(DateTime nowUtc, CancellationToken ct,
        Guid? onlyGroupId = null)
    {
        var rowsQuery = db.WorkorderCases.AsNoTracking().IgnoreQueryFilters().Include(x => x.PropertyWorker).AsQueryable();
        if (onlyGroupId != null)
        {
            rowsQuery = rowsQuery.Where(x => x.GroupId == onlyGroupId || x.GroupId == null);
        }

        var all = await rowsQuery.ToListAsync(ct);
        var byId = all.ToDictionary(x => x.Id);
        var keys = ResolveGroups(all, byId);
        var cutoff = nowUtc.AddMonths(-12);

        var picked = new List<PickedFamily>();
        foreach (var family in all.GroupBy(x => keys[x.Id]))
        {
            if (onlyGroupId != null && family.Key.Group != onlyGroupId)
            {
                continue;
            }

            var pick = PickLeading(family.Key, family.ToList(), byId, cutoff);
            if (pick != null)
            {
                picked.Add(pick);
            }
        }

        if (picked.Count == 0)
        {
            return [];
        }

        var liveProperties = (await db.Properties.AsNoTracking()
                .Where(p => p.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(p => p.Id)
                .ToListAsync(ct))
            .ToHashSet();
        var imagesByRow = await ImagesByRowAsync(picked, ct);

        return picked.OrderBy(p => p.Leading.Id).Select(p => ToFamily(p, imagesByRow, liveProperties)).ToList();
    }

    private sealed record PickedFamily(GroupKey Key, List<WorkorderCase> Rows, Dictionary<int, int> Depth,
        WorkorderCase Leading, bool Duplicate);

    private static PickedFamily? PickLeading(GroupKey key, List<WorkorderCase> rows,
        Dictionary<int, WorkorderCase> byId, DateTime cutoff)
    {
        var depth = rows.ToDictionary(x => x.Id, x => DepthOf(x, byId));
        var leadingRows = rows
            .Where(x => x.LeadingCase && x.CaseStatusesEnum != CaseStatusesEnum.NewTask)
            .ToList();
        if (leadingRows.Count == 0)
        {
            return null;
        }

        var newest = leadingRows.Max(x => depth[x.Id]);
        var live = leadingRows
            .Where(x => depth[x.Id] == newest && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderByDescending(x => x.Id)
            .ToList();
        if (live.Count == 0)
        {
            return null;
        }

        var leading = live[0];
        var inScope = leading.CaseStatusesEnum switch
        {
            CaseStatusesEnum.Ongoing or CaseStatusesEnum.Ordered or CaseStatusesEnum.Awaiting => true,
            CaseStatusesEnum.Completed => leading.UpdatedAt >= cutoff,
            _ => false,
        };
        return inScope ? new PickedFamily(key, rows, depth, leading, live.Count > 1) : null;
    }

    private async Task<Dictionary<int, List<int>>> ImagesByRowAsync(List<PickedFamily> picked, CancellationToken ct)
    {
        var rowIds = picked.SelectMany(p => p.Rows.Select(r => r.Id)).ToList();
        var images = await db.WorkorderCaseImages.AsNoTracking()
            .Where(i => rowIds.Contains(i.WorkorderCaseId) && i.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(i => i.Id)
            .Select(i => new { i.WorkorderCaseId, i.UploadedDataId })
            .ToListAsync(ct);
        return images.GroupBy(i => i.WorkorderCaseId)
            .ToDictionary(g => g.Key, g => g.Select(i => i.UploadedDataId).ToList());
    }

    private static LegacyFamily ToFamily(PickedFamily p, Dictionary<int, List<int>> imagesByRow,
        HashSet<int> liveProperties)
    {
        var inFamily = p.Rows.ToDictionary(x => x.Id);
        var root = p.Rows.OrderBy(x => p.Depth[x.Id]).ThenBy(x => x.Id).First();
        var pw = p.Leading.PropertyWorker;
        var invalid = pw == null || pw.WorkflowState == Constants.WorkflowStates.Removed ||
                      !liveProperties.Contains(pw.PropertyId);
        return new LegacyFamily(p.Key.Group ?? Guid.Empty, p.Leading, root, CollectOlder(p.Leading, inFamily),
            CollectPhotos(p, imagesByRow), p.Duplicate, p.Rows.Max(x => x.Id), p.Key.Group == null, invalid);
    }

    private static List<WorkorderCase> CollectOlder(WorkorderCase leading, Dictionary<int, WorkorderCase> inFamily)
    {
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
        return older;
    }

    private static List<int> CollectPhotos(PickedFamily p, Dictionary<int, List<int>> imagesByRow) =>
        p.Rows.OrderBy(x => p.Depth[x.Id]).ThenBy(x => x.Id)
            .SelectMany(row => imagesByRow.GetValueOrDefault(row.Id) ?? [])
            .Distinct()
            .ToList();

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

    /// <summary>A persisted GroupId, or (null, the id of the row the family starts at) while there is none.</summary>
    private readonly record struct GroupKey(Guid? Group, int StartRowId);

    /// <summary>
    /// The WorkorderCaseGroupIdBackfillService rule, in memory and for rows without a GroupId only: a root or orphan
    /// starts a family, an intake boundary (not leading, CaseId 0, with children) starts a new one, any other child
    /// takes its parent's. A family still without a GroupId is keyed by its start row and reported as pending.
    /// </summary>
    private static Dictionary<int, GroupKey> ResolveGroups(List<WorkorderCase> all, Dictionary<int, WorkorderCase> byId)
    {
        var hasChildren = all.Where(x => x.ParentWorkorderCaseId.HasValue)
            .Select(x => x.ParentWorkorderCaseId!.Value).ToHashSet();
        var resolved = new Dictionary<int, GroupKey>();

        bool StartsFamily(WorkorderCase row) =>
            !row.ParentWorkorderCaseId.HasValue || !byId.ContainsKey(row.ParentWorkorderCaseId.Value) ||
            (!row.LeadingCase && row.CaseId == 0 && hasChildren.Contains(row.Id));

        GroupKey Resolve(WorkorderCase row)
        {
            var path = new List<WorkorderCase>();
            var seen = new HashSet<int>();
            var cursor = row;
            GroupKey inherited = default;
            while (true)
            {
                if (resolved.TryGetValue(cursor.Id, out var known))
                {
                    inherited = known;
                    break;
                }

                if (cursor.GroupId.HasValue)
                {
                    inherited = resolved[cursor.Id] = new GroupKey(cursor.GroupId, 0);
                    break;
                }

                path.Add(cursor);
                if (StartsFamily(cursor) || !seen.Add(cursor.Id))
                {
                    break;
                }

                cursor = byId[cursor.ParentWorkorderCaseId!.Value];
            }

            // Back down the path, from the family start: a start row opens its own key, the rest inherit.
            var key = inherited.Group == null && inherited.StartRowId == 0
                ? new GroupKey(null, path[^1].Id)
                : inherited;
            foreach (var node in Enumerable.Reverse(path))
            {
                if (StartsFamily(node))
                {
                    key = new GroupKey(null, node.Id);
                }

                resolved[node.Id] = key;
            }

            return resolved[row.Id];
        }

        foreach (var row in all)
        {
            Resolve(row);
        }

        return resolved;
    }
}
