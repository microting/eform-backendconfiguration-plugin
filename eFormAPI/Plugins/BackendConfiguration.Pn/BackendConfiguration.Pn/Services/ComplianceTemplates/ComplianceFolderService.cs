#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <inheritdoc />
public sealed class ComplianceFolderService(BackendConfigurationPnDbContext dbContext) : IComplianceFolderService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int SortStep = 1024;

    /// <summary>The deepest level a folder may have: three levels, 0 at the top (Skallen's <c>MAXD</c>).</summary>
    internal const int MaxDepth = 2;

    public async Task<OperationDataResult<List<ComplianceFolderModel>>> GetTreeAsync(CancellationToken ct = default)
    {
        var folders = await dbContext.ControlFolders.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new ComplianceFolderModel
            {
                Id = x.Id, Name = x.Name, ParentId = x.ParentId, SortOrder = x.SortOrder, IsLocked = x.IsLocked
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var own = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.CheckListId != 0 && x.ControlFolderId != null)
            .GroupBy(x => x.ControlFolderId!.Value)
            .Select(g => new { FolderId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.FolderId, x => x.Count, ct).ConfigureAwait(false);

        var byId = folders.ToDictionary(x => x.Id);
        var roots = new List<ComplianceFolderModel>();
        foreach (var folder in folders)
        {
            // A folder under a removed parent has no live place in the tree; it is shown at the top.
            if (folder.ParentId is { } parentId && byId.TryGetValue(parentId, out var parent))
            {
                parent.Children.Add(folder);
            }
            else
            {
                roots.Add(folder);
            }
        }

        foreach (var root in roots)
        {
            Count(root, own);
        }

        return new OperationDataResult<List<ComplianceFolderModel>>(true, roots);
    }

    private static int Count(ComplianceFolderModel folder, IReadOnlyDictionary<int, int> own)
    {
        folder.TemplateCount = own.GetValueOrDefault(folder.Id) + folder.Children.Sum(child => Count(child, own));
        return folder.TemplateCount;
    }

    public async Task<OperationDataResult<int>> CreateAsync(ComplianceFolderCreateModel model,
        CancellationToken ct = default)
    {
        var name = ValidName(model.Name);
        await RequireUnlockedFolderAsync(dbContext, model.ParentId, ct).ConfigureAwait(false);
        if (model.ParentId is { } parentId)
        {
            var parents = await ParentsAsync(ct).ConfigureAwait(false);
            if (DepthOf(parentId, parents) + 1 > MaxDepth)
            {
                throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FolderTooDeep);
            }
        }

        var last = await dbContext.ControlFolders
            .Where(x => x.ParentId == model.ParentId && x.WorkflowState != Removed)
            .MaxAsync(x => (int?)x.SortOrder, ct).ConfigureAwait(false);
        var folder = new ControlFolder { Name = name, ParentId = model.ParentId, SortOrder = (last ?? 0) + SortStep };
        await folder.Create(dbContext).ConfigureAwait(false);
        return new OperationDataResult<int>(true, folder.Id);
    }

    public async Task<OperationResult> UpdateAsync(int id, ComplianceFolderUpdateModel model,
        CancellationToken ct = default)
    {
        var folder = await LiveFolderAsync(id, ct).ConfigureAwait(false);
        if (folder.IsLocked)
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.FolderLocked);
        }

        var name = ValidName(model.Name);
        if (model.ParentId != folder.ParentId && model.ParentId is { } parentId)
        {
            await RequireUnlockedFolderAsync(dbContext, parentId, ct).ConfigureAwait(false);
            var rows = await dbContext.ControlFolders.AsNoTracking()
                .Select(x => new { x.Id, x.ParentId, x.WorkflowState })
                .ToListAsync(ct).ConfigureAwait(false);
            // Removed folders too, as before: a move never closes a loop through a removed folder.
            if (IsSelfOrBelow(parentId, folder.Id, rows.ToDictionary(x => x.Id, x => x.ParentId)))
            {
                throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FolderParentInvalid);
            }

            var parents = rows.Where(x => x.WorkflowState != Removed).ToDictionary(x => x.Id, x => x.ParentId);
            if (DepthOf(parentId, parents) + 1 + HeightOf(folder.Id, parents) > MaxDepth)
            {
                throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FolderTooDeep);
            }
        }

        folder.Name = name;
        folder.ParentId = model.ParentId;
        folder.SortOrder = model.SortOrder;
        await folder.Update(dbContext).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default)
    {
        var folder = await LiveFolderAsync(id, ct).ConfigureAwait(false);
        if (folder.IsLocked)
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.FolderLocked);
        }

        var hasChild = await dbContext.ControlFolders
            .AnyAsync(x => x.ParentId == id && x.WorkflowState != Removed, ct).ConfigureAwait(false);
        var hasTemplate = await dbContext.ControlTemplates
            .AnyAsync(x => x.ControlFolderId == id && x.CheckListId != 0 && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);
        if (hasChild || hasTemplate)
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.FolderNotEmpty);
        }

        await folder.Delete(dbContext).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationResult> DeleteTreeAsync(int id, CancellationToken ct = default)
    {
        await LiveFolderAsync(id, ct).ConfigureAwait(false); // 404 for a missing folder
        var treeIds = DescendantsOf(id, await ParentsAsync(ct).ConfigureAwait(false));
        treeIds.Insert(0, id);
        var tree = await dbContext.ControlFolders
            .Where(x => treeIds.Contains(x.Id) && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        if (tree.Any(x => x.IsLocked))
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.FolderLocked);
        }

        var hasTemplate = await dbContext.ControlTemplates
            .AnyAsync(x => x.ControlFolderId != null && treeIds.Contains(x.ControlFolderId.Value) &&
                           x.CheckListId != 0 && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);
        if (hasTemplate)
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.FolderNotEmpty);
        }

        // The deepest first and the folder itself last, so no live folder is ever left under a removed one if a
        // delete fails halfway.
        foreach (var node in tree.OrderByDescending(x => treeIds.IndexOf(x.Id)))
        {
            await node.Delete(dbContext).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    /// <summary>A live folder, or 404.</summary>
    internal static async Task<ControlFolder> LiveFolderAsync(BackendConfigurationPnDbContext db, int id,
        CancellationToken ct) =>
        await db.ControlFolders.FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceTemplateErrors.FolderNotFound);

    private Task<ControlFolder> LiveFolderAsync(int id, CancellationToken ct) => LiveFolderAsync(dbContext, id, ct);

    /// <summary>
    /// No folder, or a live tenant folder (else 404): a locked folder is Microting's, so nothing of a tenant, folder
    /// or template, is placed in it (409).
    /// </summary>
    internal static async Task RequireUnlockedFolderAsync(BackendConfigurationPnDbContext db, int? folderId,
        CancellationToken ct)
    {
        if (folderId is { } id && (await LiveFolderAsync(db, id, ct).ConfigureAwait(false)).IsLocked)
        {
            throw ComplianceRequestException.Conflict(ComplianceTemplateErrors.FolderLocked);
        }
    }

    /// <summary>Each live folder's parent id.</summary>
    private Task<Dictionary<int, int?>> ParentsAsync(CancellationToken ct) =>
        dbContext.ControlFolders.AsNoTracking()
            .Where(x => x.WorkflowState != Removed)
            .Select(x => new { x.Id, x.ParentId })
            .ToDictionaryAsync(x => x.Id, x => x.ParentId, ct);

    /// <summary>The folder's ancestors, nearest first; a cycle or a removed parent ends the walk.</summary>
    private static IEnumerable<int> SelfAndAncestors(int folderId, IReadOnlyDictionary<int, int?> parents)
    {
        var seen = new HashSet<int>();
        for (int? current = folderId; current is { } id && seen.Add(id) && parents.ContainsKey(id);
             current = parents[id])
        {
            yield return id;
        }
    }

    /// <summary>Whether <paramref name="candidateId"/> is <paramref name="folderId"/> or one of its descendants.</summary>
    private static bool IsSelfOrBelow(int candidateId, int folderId, IReadOnlyDictionary<int, int?> parents) =>
        SelfAndAncestors(candidateId, parents).Contains(folderId);

    /// <summary>0 for a folder at the top, as the tree shows it (a folder under a removed parent is at the top).</summary>
    internal static int DepthOf(int folderId, IReadOnlyDictionary<int, int?> parents) =>
        Math.Max(SelfAndAncestors(folderId, parents).Count() - 1, 0);

    /// <summary>How many levels of live subfolders lie below the folder: 0 without any.</summary>
    internal static int HeightOf(int folderId, IReadOnlyDictionary<int, int?> parents)
    {
        var depth = DepthOf(folderId, parents);
        return DescendantsOf(folderId, parents).Select(id => DepthOf(id, parents) - depth).DefaultIfEmpty(0).Max();
    }

    /// <summary>The live folders below the folder, at any depth.</summary>
    internal static List<int> DescendantsOf(int folderId, IReadOnlyDictionary<int, int?> parents)
    {
        var below = new List<int>();
        var seen = new HashSet<int> { folderId };
        for (var level = new HashSet<int> { folderId }; level.Count > 0;)
        {
            var current = level;
            level = parents.Where(x => x.Value is { } p && current.Contains(p) && seen.Add(x.Key))
                .Select(x => x.Key).ToHashSet();
            below.AddRange(level.Order());
        }

        return below;
    }

    private static string ValidName(string? name) =>
        ComplianceTemplateValidator.IsValidName(name)
            ? name!.Trim()
            : throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FolderNameInvalid);
}
