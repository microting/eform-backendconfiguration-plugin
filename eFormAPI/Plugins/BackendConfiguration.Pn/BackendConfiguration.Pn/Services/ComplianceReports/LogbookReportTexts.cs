#nullable enable
using System;
using System.Globalization;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The Danish copy of the logbook report (L5), beside <see cref="ControlReportTexts"/>, whose shared words it reuses.
/// Constants, not localization lookups: the report is an external document.
/// </summary>
internal static class LogbookReportTexts
{
    public const string Report = "Logbog";
    public const string Reports = "Logbøger";
    public const string OnDemand = "udfyldes ved behov";
    public const string Entries = "Registreringer";
    public const string WithDeviation = "Med afvigelse";
    public const string DateAndTime = "Dato kl.";
    public const string CreatedBy = "Oprettet af";
    public const string NoEntries = "Ingen registreringer i perioden";
    public const string Comments = "Kommentarer";

    public static string Title(string logbookName) => $"{Report} · {logbookName} · {OnDemand}";

    /// <summary>"3. jan kl. 14:05" in the chosen date format.</summary>
    public static string When(DateTime local, ControlReportDateFormat format) =>
        $"{ControlReportDates.Format(local, format)} kl. {local.ToString("HH:mm", CultureInfo.InvariantCulture)}";
}
