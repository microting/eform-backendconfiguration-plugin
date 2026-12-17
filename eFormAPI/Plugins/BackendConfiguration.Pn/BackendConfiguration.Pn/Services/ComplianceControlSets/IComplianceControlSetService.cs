#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <summary>
/// Control sets ("Program"): a named, ordered list of templates, each for the property or for each place of one kind.
/// Refusals are thrown as <see cref="ComplianceTemplates.ComplianceRequestException"/> before anything is written:
/// 400 for invalid input, 404 for a missing set, 409 for a locked set or a set that a rollout uses.
/// </summary>
public interface IComplianceControlSetService
{
    /// <summary>The live sets, locked ones first, then by name.</summary>
    Task<OperationDataResult<List<ControlSetListItemModel>>> ListAsync(CancellationToken ct = default);

    Task<OperationDataResult<ControlSetModel>> GetAsync(int id, CancellationToken ct = default);

    /// <summary>A new, empty, unlocked set. Returns its id.</summary>
    Task<OperationDataResult<int>> CreateAsync(ControlSetCreateModel model, CancellationToken ct = default);

    /// <summary>A new name and description; locked: 409.</summary>
    Task<OperationResult> UpdateAsync(int id, ControlSetCreateModel model, CancellationToken ct = default);

    /// <summary>Soft delete of the set and its templates; locked or used by a live rollout: 409.</summary>
    Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default);

    /// <summary>"Kopiér til egen": an unlocked "&lt;name&gt; (kopi)" with the same templates in order. Returns its id.</summary>
    Task<OperationDataResult<int>> CopyAsync(int id, CancellationToken ct = default);

    /// <summary>
    /// The set's templates become the list, in its order. Only live "Planlagt kontrol" templates; a template whose
    /// fields are all "Altid" gets "Hver måned" as its fallback when none is sent. Locked: 409.
    /// </summary>
    Task<OperationResult> ReplaceTemplatesAsync(int id, List<ControlSetTemplateModel> templates,
        CancellationToken ct = default);
}
