#nullable enable
using System;
using System.Globalization;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

internal static class ControlReportFileNames
{
    private static string Part(string value) => ComplianceExportFileNaming.SanitiseFileNamePart(value);

    private static string Who(string propertyName, string? chr) =>
        string.IsNullOrWhiteSpace(chr) ? Part(propertyName) : $"{ControlReportTexts.Chr} {Part(chr)}";

    internal static string PdfName(string setName, string propertyName, string? chr, string periodText,
        string prefix = ControlReportTexts.Report) =>
        $"{prefix} {Part(setName)} – {Who(propertyName, chr)} – {Part(periodText)}.pdf";

    internal static string ZipName(string setName, string periodText, string prefix = ControlReportTexts.Reports) =>
        $"{prefix} {Part(setName)} – {Part(periodText)}.zip";

    /// <summary>The archive name, with no extension (the archive adds its own).</summary>
    internal static string ArchiveName(string setName, string propertyName, string? chr, int year) =>
        $"{ControlReportTexts.Report} {Part(setName)} – {Who(propertyName, chr)} – {year}";

    internal static string PeriodText(ControlReportPeriodKind kind, DateTime from, DateTime to) => kind switch
    {
        ControlReportPeriodKind.YearToDate or ControlReportPeriodKind.CalendarYear =>
            from.Year.ToString(CultureInfo.InvariantCulture),
        ControlReportPeriodKind.Free => $"{ControlReportDates.Full(from)}-{ControlReportDates.Full(to)}",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };
}
