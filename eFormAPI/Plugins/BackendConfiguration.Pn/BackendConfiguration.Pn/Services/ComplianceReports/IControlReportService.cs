#nullable enable
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The "Rapporter" tab (p4s5): the form's choices and the interactive render. Every call answers 404 while the
/// module is off; a refusal is a <see cref="ComplianceTemplates.ComplianceRequestException"/>.
/// </summary>
public interface IControlReportService
{
    /// <summary>The live sets; for <paramref name="setId"/> also its properties and its control folders with templates.</summary>
    Task<OperationDataResult<ControlReportFormModel>> GetFormAsync(int? setId, CancellationToken ct = default);

    /// <summary>
    /// One PDF per property in the request user's language: a single PDF for one property, a zip with one PDF per
    /// property for several. At most 50 properties at a time; a property whose PDF fails fails the whole request.
    /// </summary>
    Task<OperationDataResult<ComplianceExportFileModel>> RenderAsync(ControlReportSpecModel spec,
        CancellationToken ct = default);

    /// <summary>
    /// The data behind the PDFs, one document per property, for the live preview: the same spec, the same refusals and
    /// the same cap as <see cref="RenderAsync"/>, but nothing is converted to PDF.
    /// </summary>
    Task<OperationDataResult<ControlReportPreviewModel>> PreviewAsync(ControlReportSpecModel spec,
        CancellationToken ct = default);
}
