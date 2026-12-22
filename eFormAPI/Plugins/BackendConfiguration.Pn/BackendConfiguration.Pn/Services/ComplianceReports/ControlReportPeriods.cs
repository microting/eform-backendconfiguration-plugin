#nullable enable
using System;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The periods of a control report and the monthly update's calendar. Pure: every "today" and "now" is a Copenhagen
/// day or wall-clock time the caller passes in.
/// </summary>
internal static class ControlReportPeriods
{
    /// <summary>The hour of the 1st (Copenhagen time) from which the monthly update is due.</summary>
    private static readonly TimeSpan MonthlyRunTime = TimeSpan.FromHours(2);

    /// <summary>
    /// The days the report covers, both included: YearToDate is 1 January this year to today, CalendarYear the whole
    /// of <paramref name="year"/> (2000 to this year), Free is <paramref name="from"/> to <paramref name="to"/>
    /// (from not after to, not before 2000 and not after today). Anything else is refused as an invalid period.
    /// </summary>
    internal static (DateTime From, DateTime To) Resolve(ControlReportPeriodKind kind, int? year, DateTime? from,
        DateTime? to, DateTime today)
    {
        today = today.Date;
        switch (kind)
        {
            case ControlReportPeriodKind.YearToDate:
                return (new DateTime(today.Year, 1, 1), today);
            case ControlReportPeriodKind.CalendarYear
                when year is { } y && y >= ComplianceStatusService.EarliestFrom.Year && y <= today.Year:
                return (new DateTime(y, 1, 1), new DateTime(y, 12, 31));
            case ControlReportPeriodKind.Free
                when from is { } f && to is { } t && f.Date <= t.Date
                     && f.Date >= ComplianceStatusService.EarliestFrom && f.Date <= today:
                return (f.Date, t.Date);
            default:
                throw ComplianceRequestException.BadRequest(ControlReportErrors.InvalidPeriod);
        }
    }

    /// <summary>Only a period that still grows may update itself each month: YearToDate and the current calendar year.</summary>
    internal static bool MayAutoUpdate(ControlReportPeriodKind kind, int? year, DateTime today) => kind switch
    {
        ControlReportPeriodKind.YearToDate => true,
        ControlReportPeriodKind.CalendarYear => year == today.Year,
        _ => false
    };

    /// <summary>The last day of the previous month: the last finished month a monthly update covers.</summary>
    internal static DateTime CutOff(DateTime today) => new DateTime(today.Year, today.Month, 1).AddDays(-1);

    /// <summary>The 1st of the next month.</summary>
    internal static DateTime NextRunOn(DateTime today) => new DateTime(today.Year, today.Month, 1).AddMonths(1);

    /// <summary>Whether the update planned for <paramref name="nextRunOn"/> is due: from 02:00 Copenhagen time that day.</summary>
    internal static bool IsDue(DateTime nextRunOn, DateTime copenhagenNow) =>
        copenhagenNow >= nextRunOn.Date + MonthlyRunTime;
}
