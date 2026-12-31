#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using Microting.eForm.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>One property's control report: its download name, its archive name (no extension) and the PDF.</summary>
internal sealed record RenderedControlReport(int PropertyId, string FileName, string ArchiveName, byte[] Pdf);

/// <summary>A property's PDF could not be made (the converter gave nothing or timed out).</summary>
internal sealed class ControlReportRenderException(int propertyId, Exception? inner = null)
    : Exception($"The control report of property {propertyId} could not be converted to PDF", inner)
{
    public int PropertyId { get; } = propertyId;
}

/// <summary>
/// Renders control reports: one PDF per property, through the report reader, the report builder, today's Word writer
/// and the soffice seam. The module switch is not read here; its callers read it.
/// </summary>
internal interface IControlReportRenderer
{
    /// <summary>
    /// The properties the spec renders, in the set's order (by name). Validates the spec first: the set is not live →
    /// 404; a chosen property is not a live rollout property of the set, or the set has none → 400; no control is
    /// left after the folder and the unticked templates → 400; an invalid period → 400. No cap on the count.
    /// </summary>
    Task<IReadOnlyList<int>> ResolvePropertiesAsync(ControlReportSpecModel spec, CancellationToken ct);

    /// <summary>
    /// One property's PDF for the period <paramref name="from"/>-<paramref name="to"/> (as resolved; rounds are read
    /// up to today at the latest) in <paramref name="language"/>. Throws <see cref="ControlReportRenderException"/>
    /// when the converter returns null or times out.
    /// </summary>
    Task<RenderedControlReport> RenderPropertyAsync(ControlReportSpecModel spec, int propertyId, DateTime from,
        DateTime to, Language language, CancellationToken ct);

    /// <summary>
    /// One property's report data for the period (rounds read up to today at the latest): what
    /// <see cref="RenderPropertyAsync"/> builds the PDF from, and what the live preview shows.
    /// </summary>
    Task<ControlReportData> ReadDataAsync(ControlReportSpecModel spec, int propertyId, DateTime from, DateTime to,
        Language language, CancellationToken ct);
}
