#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The folder tree of the compliance templates. Refusals are thrown as <see cref="ComplianceRequestException"/>
/// before anything is written: a locked (Microting) folder cannot be renamed, moved or deleted (409), only an
/// empty folder can be deleted (409), and the tree has at most three levels (400).
/// </summary>
public interface IComplianceFolderService
{
    Task<OperationDataResult<List<ComplianceFolderModel>>> GetTreeAsync(CancellationToken ct = default);

    /// <summary>Returns the new folder's id; it is placed last among its siblings.</summary>
    Task<OperationDataResult<int>> CreateAsync(ComplianceFolderCreateModel model, CancellationToken ct = default);

    Task<OperationResult> UpdateAsync(int id, ComplianceFolderUpdateModel model, CancellationToken ct = default);

    /// <summary>Soft delete.</summary>
    Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// Soft delete of the folder and every folder below it, when no live template lies anywhere in it (409) and none
    /// of it is locked (409).
    /// </summary>
    Task<OperationResult> DeleteTreeAsync(int id, CancellationToken ct = default);
}
