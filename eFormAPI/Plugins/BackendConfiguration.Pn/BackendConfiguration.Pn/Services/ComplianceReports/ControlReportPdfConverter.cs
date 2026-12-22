#nullable enable
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using Microsoft.Extensions.Logging;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>Today's soffice converter of the Compliance export, with its own timeout that kills a wedged soffice.</summary>
internal sealed class ControlReportPdfConverter(ILogger<ControlReportPdfConverter> logger) : IControlReportPdfConverter
{
    public Task<byte[]?> ConvertAsync(Stream docx, CancellationToken ct) =>
        ComplianceExportPdfConverter.ConvertAsync(docx, logger, ct);
}
