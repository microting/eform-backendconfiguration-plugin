#nullable enable
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The PDF (SOP) of a ShowPdf field of a tenant template: one PDF for every language. The template must be live and
/// not locked, and the field a live ShowPdf field of its form; anything else is 404
/// (<see cref="ComplianceRequestException"/>).
/// </summary>
public interface IComplianceTemplateSopService
{
    /// <summary>
    /// Stores the PDF as the host's visual editor does and points every live translation of the field at it. A PDF
    /// of at most <see cref="ComplianceTemplateSopService.MaxBytes"/> that starts with "%PDF-", else 400. A
    /// replaced PDF stays in storage.
    /// </summary>
    Task<OperationDataResult<ComplianceSopModel>> UploadAsync(int templateId, int fieldId, Stream pdf, string fileName,
        CancellationToken ct = default);

    /// <summary>The field's PDF, or 404 when it has none.</summary>
    Task<ComplianceSopFile> DownloadAsync(int templateId, int fieldId, CancellationToken ct = default);

    /// <summary>Detaches the PDF from the field (the stored file stays). Detaching when there is none succeeds.</summary>
    Task<OperationResult> DeleteAsync(int templateId, int fieldId, CancellationToken ct = default);
}
