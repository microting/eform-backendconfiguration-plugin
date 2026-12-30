// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Helpers;

/// <summary>ISO weeks (Monday to Sunday) in Copenhagen time, each named by the local date of its Monday.</summary>
internal static class TailBiteWeeks
{
    /// <summary>The Monday of the week a stored instant falls in, in Copenhagen. An Unspecified instant is read as UTC.</summary>
    public static DateOnly WeekOf(DateTime utcInstant)
        => MondayOf(DateOnly.FromDateTime(ComplianceFutureTaskGuard.CopenhagenTimeOf(utcInstant)));

    /// <summary>The Monday of the ISO week a calendar date falls in.</summary>
    public static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>The UTC instant the week starts: Monday 00:00 in Copenhagen. A week is 167 or 169 hours around a DST change.</summary>
    public static DateTime StartUtc(DateOnly monday)
    {
        if (monday.DayOfWeek != DayOfWeek.Monday)
            throw new ArgumentException($"{monday:yyyy-MM-dd} is not a Monday.", nameof(monday));
        return ComplianceFutureTaskGuard.UtcFromCopenhagen(monday.ToDateTime(TimeOnly.MinValue));
    }

    /// <summary>The last <paramref name="count"/> weeks, oldest first, ending with the week of today in Copenhagen.</summary>
    public static IReadOnlyList<DateOnly> LastWeeks(DateTime nowUtc, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        var oldest = WeekOf(nowUtc).AddDays(-7 * (count - 1));
        return Enumerable.Range(0, count).Select(i => oldest.AddDays(7 * i)).ToList();
    }
}
