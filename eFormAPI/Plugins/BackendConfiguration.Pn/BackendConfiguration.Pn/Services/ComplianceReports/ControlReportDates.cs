#nullable enable
using System;
using System.Globalization;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>Fixed Danish, culture-free date text: the report must read the same on every host.</summary>
internal static class ControlReportDates
{
    private static readonly string[] Months =
        ["jan", "feb", "mar", "apr", "maj", "jun", "jul", "aug", "sep", "okt", "nov", "dec"];

    // Indexed by DayOfWeek (Sunday = 0).
    private static readonly string[] Weekdays = ["sø", "ma", "ti", "on", "to", "fr", "lø"];

    internal static string Format(DateTime date, ControlReportDateFormat format) => format switch
    {
        ControlReportDateFormat.DayMonthName => $"{date.Day}. {Months[date.Month - 1]}",
        ControlReportDateFormat.WeekdayDate => $"{Weekdays[(int)date.DayOfWeek]} {Short(date)}",
        ControlReportDateFormat.Date => Full(date),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null)
    };

    internal static string Full(DateTime date) => date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    internal static string Short(DateTime date) => date.ToString("dd.MM", CultureInfo.InvariantCulture);
}
