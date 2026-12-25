#nullable enable
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// Compliance templates: an SDK form plus its ControlTemplate row. Lists and lookups never see a removed row or a
/// row still being created (CheckListId 0). Refusals are thrown as <see cref="ComplianceRequestException"/> before
/// anything is written: 400 for invalid input, 404 for a missing template, folder or language, 409 for a locked
/// template or a locked target folder.
/// </summary>
public interface IComplianceTemplateService
{
    Task<OperationDataResult<List<ComplianceTemplateListItemModel>>> ListAsync(ComplianceTemplateListRequest request,
        CancellationToken ct = default);

    Task<OperationDataResult<ComplianceTemplateModel>> GetAsync(int id, CancellationToken ct = default);

    /// <summary>A new, empty tenant template; only <c>ScheduledControl</c> in part 2. Returns its id.</summary>
    Task<OperationDataResult<int>> CreateAsync(ComplianceTemplateCreateModel model, CancellationToken ct = default);

    /// <summary>
    /// Saves the editor model, then translates the Danish texts that changed. A template behind a live control: 409
    /// ("gem som kladde"), nothing written.
    /// </summary>
    Task<OperationResult> UpdateAsync(int id, ComplianceTemplateModel model, CancellationToken ct = default);

    /// <summary>An editable copy (new form, fresh field keys) in a tenant folder or none. Returns its id.</summary>
    Task<OperationDataResult<int>> CopyAsync(int id, ComplianceTemplateCopyModel model, CancellationToken ct = default);

    /// <summary>Soft delete of the row and its form. In a live set or behind a live control: 409.</summary>
    Task<OperationResult> DeleteAsync(int id, CancellationToken ct = default);

    /// <summary>"Flyt til mappe": many templates into one tenant folder, or out of every folder; all or nothing.</summary>
    Task<OperationResult> MoveAsync(ComplianceTemplateMoveModel model, CancellationToken ct = default);

    /// <summary>"Bruges på N ejendomme": the properties the template is used on, by name.</summary>
    Task<OperationDataResult<List<ComplianceTemplateUsageModel>>> GetUsageAsync(int id, CancellationToken ct = default);

    /// <summary>The saved form as the app draws it, in the given language.</summary>
    Task<OperationDataResult<List<CompliancePreviewFieldModel>>> PreviewAsync(int id, int languageId,
        CancellationToken ct = default);

    /// <summary>The eight field types offered.</summary>
    List<string> GetFieldTypes();
}
