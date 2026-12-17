#nullable enable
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
            if (await IsSelfOrBelowAsync(parentId, folder.Id, ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FolderParentInvalid);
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

    /// <summary>Whether <paramref name="candidateId"/> is <paramref name="folderId"/> or one of its descendants.</summary>
    private async Task<bool> IsSelfOrBelowAsync(int candidateId, int folderId, CancellationToken ct)
    {
        var parents = await dbContext.ControlFolders.AsNoTracking()
            .Select(x => new { x.Id, x.ParentId })
            .ToDictionaryAsync(x => x.Id, x => x.ParentId, ct).ConfigureAwait(false);
        var seen = new HashSet<int>();
        for (int? current = candidateId; current is { } id && seen.Add(id); current = parents.GetValueOrDefault(id))
        {
            if (id == folderId)
            {
                return true;
            }
        }

        return false;
    }

    private static string ValidName(string? name) =>
        ComplianceTemplateValidator.IsValidName(name)
            ? name!.Trim()
            : throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.FolderNameInvalid);
}
