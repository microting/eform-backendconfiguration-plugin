#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The folder tree of the compliance templates. Refusals are thrown as <see cref="ComplianceRequestException"/>
/// before anything is written: a locked (Microting) folder cannot be renamed, moved or deleted (409), and only an
/// empty folder can be deleted (409).
/// </summary>
public interface IComplianceFolderService
{
    Task<OperationDataResult<List<ComplianceFolderModel>>> GetTreeAsync(CancellationToken ct = default);

    /// <summary>Returns the new folder's id; it is placed last among its siblings.</summary>
    Task<OperationDataResult<int>> CreateAsync(ComplianceFolderCreateModel model, CancellationToken ct = default);

    Task<OperationResult> UpdateAsync(int id, ComplianceFolderUpdateModel model, CancellationToken ct = default);

    /// <summary>Soft delete.</summary>
    Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default);
}
