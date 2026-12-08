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

        var folders = await LiveFoldersAsync(tracked: false);
        var direct = await OpenCountsAsync(access);

        var byParent = folders.ToLookup(f => f.ParentId);
        var liveIds = folders.Select(f => f.Id).ToHashSet();
        var result = new List<AdhocFolderModel>(folders.Count);

        int Visit(AdhocFolder folder, int depth)
        {
            var model = ToModel(folder, depth, direct.GetValueOrDefault(folder.Id));
            result.Add(model);
            foreach (var child in Ordered(byParent[folder.Id]))
            {
                model.OpenCountInclSub += Visit(child, depth + 1);
            }

            return model.OpenCountInclSub;
        }

        // A folder whose parent is not live would be unreachable; it is shown at the top level instead of vanishing.
        foreach (var root in Ordered(folders.Where(f => f.ParentId == null || !liveIds.Contains(f.ParentId.Value))))
        {
            Visit(root, 1);
        }

        return result;
    }

    public async Task<string?> PathOf(int? folderId)
    {
        if (folderId == null)
        {
            return null;
        }

        var folders = await LiveFoldersAsync(tracked: false);
        return folders.Any(f => f.Id == folderId.Value) ? AdhocFolderTree.Path(folders, folderId.Value) : null;
    }

    public async Task<IReadOnlyDictionary<int, string>> Paths()
    {
        var folders = await LiveFoldersAsync(tracked: false);
        return folders.ToDictionary(f => f.Id, f => AdhocFolderTree.Path(folders, f.Id));
    }

    public async Task<IReadOnlyList<int>> SubtreeIds(int folderId)
    {
        var folders = await LiveFoldersAsync(tracked: false);
        return folders.Any(f => f.Id == folderId) ? AdhocFolderTree.SubtreeIds(folders, folderId) : [];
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
            var folders = await LiveFoldersAsync(tracked: false);
            var parentId = model.ParentId;
            if (parentId != null)
            {
                RequireLive(folders, parentId.Value);
                // W9: "Ny mappe" under a level-3 folder creates a sibling of it.
                if (AdhocFolderTree.Depth(folders, parentId.Value) >= MaxDepth)
                {
                    parentId = folders.Single(f => f.Id == parentId.Value).ParentId;
                }
            }

            var last = folders.Where(f => f.ParentId == parentId).Select(f => (int?)f.SortOrder).Max();
            var folder = new AdhocFolder { Name = name, ParentId = parentId, SortOrder = (last ?? 0) + SortGap };
            await folder.Create(db);

            var depth = parentId == null ? 1 : AdhocFolderTree.Depth(folders, parentId.Value) + 1;
            return ToModel(folder, depth, 0);
        });
    }

    public async Task<AdhocFolderModel> Rename(AdhocActor actor, int folderId, AdhocFolderRenameModel model)
    {
        var name = ValidName(model.Name);
        await RequireManageFoldersAsync(actor);

        var folders = await LiveFoldersAsync(tracked: true);
        var folder = RequireLive(folders, folderId);
        folder.Name = name;
        await folder.Update(db);

        var tree = await GetTree(actor);
        return tree.Single(f => f.Id == folderId);
    }

    // ------------------------------------------------------------------
    // Move / reorder (W10, W11)
    // ------------------------------------------------------------------

    public async Task Move(AdhocActor actor, int folderId, AdhocFolderMoveModel model)
    {
        await RequireManageFoldersAsync(actor);

        await AdhocWrite.InTransactionAsync(db, async () =>
        {
            var folders = await LiveFoldersAsync(tracked: true);
            var folder = RequireLive(folders, folderId);
            var parentId = model.ParentId;

            if (parentId == folderId)
            {
                throw new AdhocFolderValidationException(AdhocFolderValidationException.IntoItself);
            }

            if (parentId != null)
            {
                RequireLive(folders, parentId.Value);
                if (AdhocFolderTree.IsDescendant(folders, folderId, parentId.Value))
                {
                    throw new AdhocFolderValidationException(AdhocFolderValidationException.IntoOwnSubfolder);
                }
            }

            var parentDepth = parentId == null ? 0 : AdhocFolderTree.Depth(folders, parentId.Value);
            if (parentDepth + AdhocFolderTree.Height(folders, folderId) > MaxDepth)
            {
                throw new AdhocFolderValidationException(AdhocFolderValidationException.TooDeep, folder.Name);
            }

            var siblings = Ordered(folders.Where(f => f.ParentId == parentId && f.Id != folderId)).ToList();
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
            var folders = await LiveFoldersAsync(tracked: true);
            RequireLive(folders, folderId);
            var subtree = AdhocFolderTree.SubtreeIds(folders, folderId);

            // Every task in the subtree, also ones outside the caller's scope: none may keep a removed folder.
            var tasks = await db.AdhocTasks.AsNoTracking()
                .Where(t => t.FolderId != null && subtree.Contains(t.FolderId.Value) && t.WorkflowState != Removed)
                .Select(t => new { t.Id, t.PropertyId, t.FolderId })
                .ToListAsync();

            var result = new AdhocFolderDeleteResult
            {
                DryRun = dryRun, FolderCount = subtree.Count, MovedTaskCount = tasks.Count,
            };
            if (dryRun)
            {
                return result;
            }

            var taskIds = tasks.Select(t => t.Id).ToList();
            await SetFolderAsync(taskIds, null);
            foreach (var task in tasks)
            {
                await AppendMovedAsync(access, task.Id, task.PropertyId, task.FolderId, null, "");
            }

            // Deepest first, so no live folder ever points at a removed parent.
            foreach (var folder in folders.Where(f => subtree.Contains(f.Id))
                         .OrderByDescending(f => AdhocFolderTree.Depth(folders, f.Id)))
            {
                await folder.Delete(db);
            }

            return result;
        });
    }

    // ------------------------------------------------------------------
    // Move tasks
    // ------------------------------------------------------------------

    public async Task<AdhocTasksMoveResult> MoveTasks(AdhocActor actor, AdhocTasksMoveModel model)
    {
        var access = await accessResolver.ResolveAsync(actor);
        var ids = (model.TaskIds ?? []).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new AdhocTasksMoveResult();
        }

        var tasks = await db.AdhocTasks.AsNoTracking()
            .Where(t => ids.Contains(t.Id) && t.WorkflowState != Removed)
            .ToListAsync();
        var missing = ids.Except(tasks.Select(t => t.Id)).ToList();
        if (missing.Count > 0)
        {
            throw new AdhocTaskNotFoundException(missing[0]);
        }

        // Every task is checked before anything is written: one refusal refuses the whole request.
        foreach (var task in tasks)
        {
            AdhocPolicy.Require(AdhocOperation.ManageFolders, access, Facts(task));
        }

        var target = model.FolderId;
        var toPath = "";
        if (target != null)
        {
            toPath = await PathOf(target)
                     ?? throw new ArgumentException($"Adhoc folder {target.Value} was not found.");
        }

        var moving = tasks.Where(t => t.FolderId != target).ToList();
        if (moving.Count == 0)
        {
            return new AdhocTasksMoveResult();
        }

        await AdhocWrite.InTransactionAsync(db, async () =>
        {
            await SetFolderAsync(moving.Select(t => t.Id).ToList(), target);
            foreach (var task in moving)
            {
                await AppendMovedAsync(access, task.Id, task.PropertyId, task.FolderId, target, toPath);
            }

            return true;
        });

        return new AdhocTasksMoveResult { Moved = moving.Count };
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------

    private async Task<List<AdhocFolder>> LiveFoldersAsync(bool tracked)
    {
        var query = db.AdhocFolders.Where(f => f.WorkflowState != Removed);
        return await (tracked ? query : query.AsNoTracking()).ToListAsync();
    }

    /// <summary>Direct open counts per folder (one grouped query, W6), within the caller's property scope.</summary>
    private async Task<Dictionary<int, int>> OpenCountsAsync(AdhocAccess access)
    {
        var query = db.AdhocTasks.Where(t => t.WorkflowState != Removed && t.FolderId != null
                                             && (t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.InProgress));
        if (access.LeaderScopePropertyIds is { } scope)
        {
            var propertyIds = scope.ToList();
            query = query.Where(t => propertyIds.Contains(t.PropertyId));
        }

        return await query
            .GroupBy(t => t.FolderId!.Value)
            .Select(g => new { FolderId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.FolderId, x => x.Count);
    }

    /// <summary>
    /// The folder column only: no Version row and no EditVersion bump (spec §5.2, "Move to folder"); the event append
    /// that follows touches UpdatedAt for delta sync.
    /// </summary>
    private Task SetFolderAsync(List<int> taskIds, int? folderId) =>
        db.AdhocTasks.Where(t => taskIds.Contains(t.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.FolderId, folderId));

    private Task AppendMovedAsync(AdhocAccess access, int taskId, int propertyId, int? fromFolderId, int? toFolderId,
        string toPath) =>
        AdhocEvents.AppendAsync(db, access, taskId, propertyId, AdhocEventType.MovedToFolder,
            new { fromFolderId, toFolderId, toPath });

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

    private static AdhocFolder RequireLive(List<AdhocFolder> folders, int folderId) =>
        folders.FirstOrDefault(f => f.Id == folderId)
        ?? throw new ArgumentException($"Adhoc folder {folderId} was not found.");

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
