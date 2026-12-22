#nullable enable
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The soffice seam of the control reports: docx in, PDF bytes out, or null when the conversion could not be made.
/// A singleton; the integration fixtures register a fake before the plugin's lines, which keep it.
/// </summary>
internal interface IControlReportPdfConverter
{
    Task<byte[]?> ConvertAsync(Stream docx, CancellationToken ct);
}
