#nullable enable
using System;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// The shared calendar's range rule (spec section 5 step 4, with the week-aligned window of Review Focus 2 and
/// ruling F2): on 2026-12-19 the window runs from Monday 2024-12-30 (the week holding 1 January 2025) to Sunday
/// 2027-12-19 (the week holding today + 12 months). A range is Monday to Sunday, at most 42 days, inside it.
/// </summary>
[TestFixture]
public class SharedCalendarRangeTests
{
    private static readonly DateOnly Today = new(2026, 12, 19);

    [TestCase("2026-11-30", "2027-01-10", TestName = "Range_Accepted(six-week grid)")]
    [TestCase("2026-12-14", "2026-12-20", TestName = "Range_Accepted(one week)")]
    [TestCase("2024-12-30", "2025-02-09", TestName = "Range_Accepted(first grid of the window)")]
    [TestCase("2027-11-29", "2027-12-19", TestName = "Range_Accepted(last grid of the window, clamped to its end)")]
    [TestCase("2027-12-13", "2027-12-19", TestName = "Range_Accepted(last week of the window)")]
    public void Range_Accepted(string from, string to)
    {
        var error = SharedCalendarRange.Check(from, to, Today, out var fromDate, out var toDate);

        Assert.That(error, Is.Null);
        Assert.That((fromDate, toDate), Is.EqualTo((DateOnly.Parse(from), DateOnly.Parse(to))));
    }

    [TestCase("2026-13-01", "2026-12-20", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(month 13)")]
    [TestCase("2026-1-5", "2026-01-11", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(no leading zero)")]
    [TestCase(null, "2026-12-20", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(from missing)")]
    [TestCase("2026-12-14", null, "SharedCalendarDatesInvalid", TestName = "Range_Rejected(to missing)")]
    [TestCase("", "", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(empty)")]
    [TestCase("2026-12-14T00:00", "2026-12-20", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(a time)")]
    [TestCase("2026-12-14\n", "2026-12-20", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(a trailing newline)")]
    [TestCase(" 2026-12-14", "2026-12-20", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(a space)")]
    [TestCase("２０２６-12-14", "2026-12-20", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(non-ASCII digits)")]
    [TestCase("2026-02-30", "2026-03-08", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(no such day)")]
    [TestCase("2026-12-21", "2026-12-20", "SharedCalendarDatesInvalid", TestName = "Range_Rejected(to before from)")]
    [TestCase("2026-12-15", "2026-12-20", "SharedCalendarRangeNotWeeks", TestName = "Range_Rejected(non-Monday)")]
    [TestCase("2026-12-14", "2026-12-19", "SharedCalendarRangeNotWeeks", TestName = "Range_Rejected(non-Sunday)")]
    [TestCase("2026-11-30", "2027-01-11", "SharedCalendarRangeTooLong", TestName = "Range_Rejected(43 days)")]
    [TestCase("2026-11-30", "2027-01-17", "SharedCalendarRangeTooLong", TestName = "Range_Rejected(seven weeks)")]
    [TestCase("2024-12-23", "2024-12-29", "SharedCalendarRangeOutsideWindow", TestName = "Range_Rejected(one week before the window)")]
    [TestCase("2027-12-20", "2027-12-26", "SharedCalendarRangeOutsideWindow", TestName = "Range_Rejected(one week after the window)")]
    [TestCase("2027-11-29", "2028-01-09", "SharedCalendarRangeOutsideWindow", TestName = "Range_Rejected(last grid not clamped)")]
    [TestCase("2024-12-23", "2025-02-02", "SharedCalendarRangeOutsideWindow", TestName = "Range_Rejected(grid starting before the window)")]
    public void Range_Rejected(string? from, string? to, string expected)
    {
        string? error = null;
        DateOnly fromDate = new(2000, 1, 1), toDate = new(2000, 1, 1);

        Assert.DoesNotThrow(() => error = SharedCalendarRange.Check(from, to, Today, out fromDate, out toDate));

        Assert.That(error, Is.EqualTo(expected));
        Assert.That((fromDate, toDate), Is.EqualTo((default(DateOnly), default(DateOnly))));
    }

    [Test]
    public void Window_IsWholeWeeks()
    {
        var (first, last) = SharedCalendarRange.Window(Today);

        Assert.That((first, last), Is.EqualTo((new DateOnly(2024, 12, 30), new DateOnly(2027, 12, 19))));
        Assert.That((first.DayOfWeek, last.DayOfWeek), Is.EqualTo((DayOfWeek.Monday, DayOfWeek.Sunday)));
    }
}
