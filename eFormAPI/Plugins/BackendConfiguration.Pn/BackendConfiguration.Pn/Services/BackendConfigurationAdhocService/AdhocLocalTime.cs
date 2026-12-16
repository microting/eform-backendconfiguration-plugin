#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>Tenant wall-clock helpers for the notification and KPI code (the tenant zone, D-8).</summary>
public static class AdhocLocalTime
{
    public const int MinutesPerDay = 24 * 60;

    /// <summary>23:59, the minute a date-only deadline stands for in keys and "end of the day" instants.</summary>
    public const int EndOfDayMinutes = MinutesPerDay - 1;

    /// <summary>
    /// The first instant strictly after <paramref name="afterUtc"/> whose local time is <paramref name="minuteOfDay"/>,
    /// in UTC. A local time that does not exist (the spring DST gap) moves to the next minute that does; one that exists
    /// twice is read as standard time.
    /// </summary>
    public static DateTime NextLocalOccurrenceUtc(DateTime afterUtc, TimeZoneInfo zone, int minuteOfDay)
    {
        if (minuteOfDay is < 0 or >= MinutesPerDay)
        {
            throw new ArgumentOutOfRangeException(nameof(minuteOfDay), minuteOfDay, "Must be 0..1439.");
        }

        var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(afterUtc, DateTimeKind.Utc), zone);
        for (var day = local.Date; ; day = day.AddDays(1))
        {
            var candidate = DateTime.SpecifyKind(day.AddMinutes(minuteOfDay), DateTimeKind.Unspecified);
            while (zone.IsInvalidTime(candidate))
            {
                candidate = candidate.AddMinutes(1);
            }

            var utc = TimeZoneInfo.ConvertTimeToUtc(candidate, zone);
            if (utc > afterUtc)
            {
                return utc;
            }
        }
    }

    /// <summary>A task's deadline date: <c>DeadlineDate</c>, else the legacy <c>Deadline</c> read in the tenant zone.</summary>
    public static DateOnly? EffectiveDate(DateOnly? deadlineDate, DateTime? legacyDeadline, TimeZoneInfo zone) =>
        deadlineDate ?? (legacyDeadline is { } legacy ? AdhocDeadline.FromLegacy(legacy, zone) : null);
}
