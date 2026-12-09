#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <inheritdoc />
/// <remarks>
/// Every structural write (create, move, delete) runs in one transaction that first locks the live folder rows
/// (<c>SELECT … FOR UPDATE</c>), so two concurrent moves are serialised and the W11 rules are always checked against
/// the committed tree: no cycle, never a fourth level.
/// </remarks>
public sealed class AdhocFolderService(BackendConfigurationPnDbContext db, IAdhocAccessResolver accessResolver)
    : IAdhocFolderService
{
    /// <summary>Top level = depth 1.</summary>
    public const int MaxDepth = 3;

    /// <summary>The SortOrder step between siblings.</summary>
    public const int SortGap = 1024;

    public const int MaxNameLength = 250;

    private const string Removed = Constants.WorkflowStates.Removed;

    // ------------------------------------------------------------------
    // Read
    // ------------------------------------------------------------------

    public async Task<List<AdhocFolderModel>> GetTree(AdhocActor actor)
    {
        var access = await accessResolver.ResolveAsync(actor);
        if (!access.HasAnyRole)
        {
            throw new AdhocTaskUnauthorizedException("The caller has no Adhoc role.");
        }

        var tree = await LiveTreeAsync();
        var direct = await OpenCountsAsync(access);
        var result = new List<AdhocFolderModel>();

        int Visit(AdhocFolder folder, int depth)
        {
            var model = ToModel(folder, depth, direct.GetValueOrDefault(folder.Id));
            result.Add(model);
            foreach (var child in Ordered(tree.ChildrenOf(folder.Id)))
            {
                model.OpenCountInclSub += Visit(child, depth + 1);
            }

            return model.OpenCountInclSub;
        }

        // A folder whose parent is not live is shown at the top level instead of vanishing.
        foreach (var root in Ordered(tree.ChildrenOf(null)))
        {
            Visit(root, 1);
        }

        return result;
    }

    public async Task<AdhocFolderSummaryModel> GetSummary(AdhocActor actor)
    {
        var access = await accessResolver.ResolveAsync(actor);
        if (!access.HasAnyRole)
        {
            throw new AdhocTaskUnauthorizedException("The caller has no Adhoc role.");
        }

        var counts = await OpenTasksInScope(access)
            .GroupBy(t => t.FolderId == null)
            .Select(g => new { NoFolder = g.Key, Count = g.Count() })
            .ToListAsync();

        return new AdhocFolderSummaryModel
        {
            AllOpenCount = counts.Sum(c => c.Count),
            NoFolderOpenCount = counts.Where(c => c.NoFolder).Sum(c => c.Count),
        };
    }

    public async Task<bool> Exists(int folderId) =>
        await db.AdhocFolders.AnyAsync(f => f.Id == folderId && f.WorkflowState != Removed);

    public async Task<string?> PathOf(int? folderId)
    {
        if (folderId is not { } id)
        {
            return null;
        }

        var tree = await LiveTreeAsync();
        return tree.Contains(id) ? tree.Path(id) : null;
    }

    public async Task<IReadOnlyDictionary<int, string>> Paths()
    {
        var tree = await LiveTreeAsync();
        return tree.All.ToDictionary(f => f.Id, f => tree.Path(f.Id));
    }

    public async Task<IReadOnlyList<int>> SubtreeIds(int folderId)
    {
        var tree = await LiveTreeAsync();
        return tree.Contains(folderId) ? tree.SubtreeIds(folderId) : [];
    }

    // ------------------------------------------------------------------
    // Create / rename
    // ------------------------------------------------------------------

    public async Task<AdhocFolderModel> Create(AdhocActor actor, AdhocFolderCreateModel model)
    {
        var name = ValidName(model.Name);
        await RequireManageFoldersAsync(actor);

        return await AdhocWrite.InTransactionAsync(db, async () =>
        {
            var tree = await LockedTreeAsync();
            var parentId = model.ParentId;
            var depth = 1;
            if (parentId is { } requested)
            {
                RequireLive(tree, requested);
                var parentDepth = tree.Depth(requested);
                // W9: "Ny mappe" under a level-3 folder creates a sibling of it.
                if (parentDepth >= MaxDepth)
                {
                    parentId = tree[requested].ParentId;
                    parentDepth--;
                }

                depth = parentDepth + 1;
            }

            var last = tree.ChildrenOf(parentId).Select(f => (int?)f.SortOrder).Max();
            var folder = new AdhocFolder { Name = name, ParentId = parentId, SortOrder = (last ?? 0) + SortGap };
            await folder.Create(db);
            return ToModel(folder, depth, 0);
        });
    }

    public async Task<AdhocFolderModel> Rename(AdhocActor actor, int folderId, AdhocFolderRenameModel model)
    {
        var name = ValidName(model.Name);
        var access = await RequireManageFoldersAsync(actor);

        var folder = await db.AdhocFolders.FirstOrDefaultAsync(f => f.Id == folderId && f.WorkflowState != Removed)
                     ?? throw NotFound(folderId);
        await RequireSubtreeInScopeAsync(access, (await LiveTreeAsync()).SubtreeIds(folderId), folderId);
        folder.Name = name;
        await folder.Update(db);

        return (await GetTree(actor)).Single(f => f.Id == folderId);
    }

    // ------------------------------------------------------------------
    // Move / reorder (W10, W11)
    // ------------------------------------------------------------------

    public async Task Move(AdhocActor actor, int folderId, AdhocFolderMoveModel model)
    {
        var access = await RequireManageFoldersAsync(actor);

        await AdhocWrite.InTransactionAsync(db, async () =>
        {
            var tree = await LockedTreeAsync();
            var folder = RequireLive(tree, folderId);
            await RequireSubtreeInScopeAsync(access, tree.SubtreeIds(folderId), folderId);
            var parentId = model.ParentId;

            // Dropped on its own place: nothing to do.
            if (model.BeforeId == folderId && parentId == folder.ParentId)
            {
                return true;
            }

            if (parentId == folderId)
            {
                throw new AdhocFolderValidationException(AdhocFolderValidationException.IntoItself);
            }

            if (parentId is { } target)
            {
                RequireLive(tree, target);
                if (tree.IsDescendant(folderId, target))
                {
                    throw new AdhocFolderValidationException(AdhocFolderValidationException.IntoOwnSubfolder);
                }
            }

            var parentDepth = parentId is { } p ? tree.Depth(p) : 0;
            if (parentDepth + tree.Height(folderId) > MaxDepth)
            {
                throw new AdhocFolderValidationException(AdhocFolderValidationException.TooDeep, folder.Name);
            }

            var siblings = Ordered(tree.ChildrenOf(parentId).Where(f => f.Id != folderId)).ToList();
            folder.SortOrder = await SortOrderBeforeAsync(siblings, model.BeforeId);
            folder.ParentId = parentId;
            await folder.Update(db);
            return true;
        });
    }

    /// <summary>
    /// The SortOrder that puts a folder before <paramref name="beforeId"/> (null = last) among
    /// <paramref name="siblings"/>; renumbers the siblings 1024, 2048, … when no integer fits.
    /// </summary>
    private async Task<int> SortOrderBeforeAsync(List<AdhocFolder> siblings, int? beforeId)
    {
        if (beforeId == null)
        {
            return (siblings.Count == 0 ? 0 : siblings[^1].SortOrder) + SortGap;
        }

        var index = siblings.FindIndex(f => f.Id == beforeId.Value);
        if (index < 0)
        {
            throw new ArgumentException($"Folder {beforeId.Value} is not a sibling at the target.");
        }

        int Previous() => index == 0 ? 0 : siblings[index - 1].SortOrder;

        if (siblings[index].SortOrder - Previous() < 2)
        {
            for (var i = 0; i < siblings.Count; i++)
            {
                var wanted = (i + 1) * SortGap;
                if (siblings[i].SortOrder != wanted)
                {
                    siblings[i].SortOrder = wanted;
                    await siblings[i].Update(db);
                }
            }
        }

        return Previous() + (siblings[index].SortOrder - Previous()) / 2;
    }

    // ------------------------------------------------------------------
    // Delete (Q6, O-2)
    // ------------------------------------------------------------------

    public async Task<AdhocFolderDeleteResult> Delete(AdhocActor actor, int folderId, bool dryRun)
    {
        var access = await RequireManageFoldersAsync(actor);

        return await AdhocWrite.InTransactionAsync(db, async () =>
        {
            var tree = await LockedTreeAsync();
            RequireLive(tree, folderId);
            var subtree = tree.SubtreeIds(folderId);
            // Refused before the dry run answers, so the dry run reports exactly what the delete would do.
            await RequireSubtreeInScopeAsync(access, subtree, folderId);

            // Every task in the subtree, also ones outside the caller's scope: none may keep a removed folder.
            var tasks = await db.AdhocTasks.AsNoTracking()
                .Where(t => t.FolderId != null && subtree.Contains(t.FolderId.Value) && t.WorkflowState != Removed)
                .Select(t => new TaskRef(t.Id, t.PropertyId, t.FolderId))
                .ToListAsync();

            var result = new AdhocFolderDeleteResult
            {
                DryRun = dryRun, FolderCount = subtree.Count, MovedTaskCount = tasks.Count,
            };
            if (dryRun)
            {
                return result;
            }

            await MoveTasksToFolderAsync(access, tasks, null, "");

            // Deepest first, so no live folder ever points at a removed parent.
            foreach (var id in Enumerable.Reverse(subtree))
            {
                await tree[id].Delete(db);
            }

            return result;
        });
    }

    // ------------------------------------------------------------------
    // Move tasks
    // ------------------------------------------------------------------

    public async Task<AdhocTasksMoveResult> MoveTasks(AdhocActor actor, AdhocTasksMoveModel model)
    {
        var access = await RequireManageFoldersAsync(actor);
        var ids = (model.TaskIds ?? []).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new AdhocTasksMoveResult();
        }

        var target = model.FolderId;
        return await AdhocWrite.InTransactionAsync(db, async () =>
        {
            var tasks = await db.AdhocTasks.AsNoTracking()
                .Where(t => ids.Contains(t.Id) && t.WorkflowState != Removed)
                .ToListAsync();

            // Every task is checked before anything is written, and an unknown id is refused like a forbidden one,
            // so the answer never tells which tasks exist outside the caller's scope.
            var missing = ids.Except(tasks.Select(t => t.Id)).ToList();
            if (missing.Count > 0)
            {
                throw new AdhocTaskUnauthorizedException($"May not move adhoc task {missing[0]}.");
            }

            foreach (var task in tasks)
            {
                AdhocPolicy.Require(AdhocOperation.ManageFolders, access, Facts(task));
                // §5.2 "Move to folder": any live status, unchanged; the table refuses a row without a status.
                AdhocTransitions.Require(AdhocTransition.MoveToFolder, task);
            }

            var toPath = "";
            if (target is { } folderId)
            {
                // Locking the target row makes a concurrent Delete of it wait (or this move fail after it).
                // Not composed (no Any/Count): the locking clause must stay the outermost statement.
                var locked = await db.AdhocFolders
                    .FromSql($"SELECT * FROM AdhocFolders WHERE Id = {folderId} AND WorkflowState <> {Removed} FOR UPDATE")
                    .AsNoTracking().ToListAsync();
                if (locked.Count == 0)
                {
                    throw NotFound(folderId);
                }

                toPath = (await LiveTreeAsync()).Path(folderId);
            }

            var moving = tasks.Where(t => t.FolderId != target)
                .Select(t => new TaskRef(t.Id, t.PropertyId, t.FolderId)).ToList();
            await MoveTasksToFolderAsync(access, moving, target, toPath);
            return new AdhocTasksMoveResult { Moved = moving.Count };
        });
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private sealed record TaskRef(int Id, int PropertyId, int? FolderId);

    private async Task<AdhocFolderTree> LiveTreeAsync() =>
        new(await db.AdhocFolders.AsNoTracking().Where(f => f.WorkflowState != Removed).ToListAsync());

    /// <summary>The live folders, tracked and row-locked until the surrounding transaction ends.</summary>
    private async Task<AdhocFolderTree> LockedTreeAsync() =>
        new(await db.AdhocFolders
            .FromSql($"SELECT * FROM AdhocFolders WHERE WorkflowState <> {Removed} FOR UPDATE")
            .ToListAsync());

    /// <summary>Direct open counts per folder (one grouped query, W6), within the caller's property scope (§12).</summary>
    /// <summary>Live New/InProgress tasks within the caller's leader property scope (spec §12 open counts).</summary>
    private IQueryable<AdhocTaskEntity> OpenTasksInScope(AdhocAccess access)
    {
        var query = db.AdhocTasks.Where(t => t.WorkflowState != Removed
                                             && (t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.InProgress));
        if (access.LeaderScopePropertyIds is { } scope)
        {
            var propertyIds = scope.ToList();
            query = query.Where(t => propertyIds.Contains(t.PropertyId));
        }

        return query;
    }

    private async Task<Dictionary<int, int>> OpenCountsAsync(AdhocAccess access)
    {
        return await OpenTasksInScope(access)
            .Where(t => t.FolderId != null)
            .GroupBy(t => t.FolderId!.Value)
            .Select(g => new { FolderId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.FolderId, x => x.Count);
    }

    /// <summary>
    /// Sets the folder column only - no Version row, no EditVersion bump (spec §5.2, "Move to folder") - and appends
    /// one MovedToFolder event per task, which also touches UpdatedAt for delta sync.
    /// </summary>
    private async Task MoveTasksToFolderAsync(AdhocAccess access, List<TaskRef> tasks, int? folderId, string toPath)
    {
        if (tasks.Count == 0)
        {
            return;
        }

        var taskIds = tasks.Select(t => t.Id).ToList();
        await db.AdhocTasks.Where(t => taskIds.Contains(t.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.FolderId, folderId));
        foreach (var task in tasks)
        {
            await AdhocEvents.AppendAsync(db, access, task.Id, task.PropertyId, AdhocEventType.MovedToFolder,
                new { fromFolderId = task.FolderId, toFolderId = folderId, toPath });
        }
    }

    /// <summary>
    /// A leader (property-scoped access) may rename, move or delete a folder only when its subtree holds no live task
    /// on a property outside the leader's scope: those changes reach every task in it (a delete moves them all to
    /// "Uden mappe"). Owners and Web Adhoc users (scope = every property) are not limited.
    /// </summary>
    private async Task RequireSubtreeInScopeAsync(AdhocAccess access, IReadOnlyCollection<int> subtree, int folderId)
    {
        if (access.LeaderScopePropertyIds is not { } scope)
        {
            return;
        }

        var inScope = scope.ToList();
        var folderIds = subtree.ToList();
        var outside = await db.AdhocTasks.AnyAsync(t => t.FolderId != null && folderIds.Contains(t.FolderId.Value)
                                                        && t.WorkflowState != Removed
                                                        && !inScope.Contains(t.PropertyId));
        if (outside)
        {
            throw new AdhocTaskUnauthorizedException(
                $"Adhoc folder {folderId} holds tasks on properties outside the caller's scope.");
        }
    }

    private async Task<AdhocAccess> RequireManageFoldersAsync(AdhocActor actor)
    {
        var access = await accessResolver.ResolveAsync(actor);
        AdhocPolicy.Require(AdhocOperation.ManageFolders, access, null);
        return access;
    }

    /// <summary>ManageFolders on a task reads only its property (leader there); recipients are not needed.</summary>
    private static AdhocTaskFacts Facts(AdhocTaskEntity task) =>
        new(task.Id, task.PropertyId, task.CreatedByWorkerId, task.CreatedByKind, task.CreatedByEformUserId,
            task.ExecutionRule, new HashSet<int>(), task.CompletedByWorkerId, task.CompletedByUserId);

    private static AdhocFolder RequireLive(AdhocFolderTree tree, int folderId) =>
        tree.Contains(folderId) ? tree[folderId] : throw NotFound(folderId);

    private static ArgumentException NotFound(int folderId) => new($"Adhoc folder {folderId} was not found.");

    private static string ValidName(string? name)
    {
        var trimmed = (name ?? "").Trim();
        if (trimmed.Length is 0 or > MaxNameLength)
        {
            throw new ArgumentException($"A folder name has 1 to {MaxNameLength} characters.");
        }

        return trimmed;
    }

    private static IEnumerable<AdhocFolder> Ordered(IEnumerable<AdhocFolder> folders) =>
        folders.OrderBy(f => f.SortOrder).ThenBy(f => f.Id);

    private static AdhocFolderModel ToModel(AdhocFolder folder, int depth, int openCount) => new()
    {
        Id = folder.Id,
        Name = folder.Name,
        ParentId = folder.ParentId,
        SortOrder = folder.SortOrder,
        Depth = depth,
        OpenCount = openCount,
        OpenCountInclSub = openCount,
    };
}
