#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <summary>
/// Draft and publish of a tenant template that live controls use: "Gem" keeps the editor model as the template's
/// draft and leaves its form alone, so workers never see half an edit; "Udgiv" saves the draft through part 2's save
/// path. Refusals as <see cref="ComplianceTemplates.ComplianceRequestException"/>: 404 for a missing template or
/// draft, 409 for a locked template.
/// </summary>
public interface IComplianceTemplateDraftService
{
    Task<OperationResult> SaveDraftAsync(int templateId, ComplianceTemplateModel model, CancellationToken ct = default);

    /// <summary>The template's draft, or null when it has none.</summary>
    Task<OperationDataResult<ComplianceTemplateModel?>> GetDraftAsync(int templateId, CancellationToken ct = default);

    /// <summary>Saves the draft to the form as part 2's editor save does, then removes the draft.</summary>
    Task<OperationResult> PublishAsync(int templateId, CancellationToken ct = default);

    /// <summary>The template's draft (null when it has none) and whether a control that is not closed uses it.</summary>
    Task<OperationDataResult<ComplianceTemplateDraftStateModel>> GetDraftStateAsync(int templateId,
        CancellationToken ct = default);

    /// <summary>"Kassér kladden": removes the live draft and leaves the form alone; nothing to remove is a success.</summary>
    Task<OperationResult> DeleteDraftAsync(int templateId, CancellationToken ct = default);
}
