#nullable enable
using System;
using BackendConfiguration.Pn.Services.TailBite;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.TailBite;

[TestFixture]
public class TailBiteWeeksTests
{
    private static DateTime Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);

    [Test]
    public void SundayLateEveningUtc_IsMondayInCopenhagen_Winter()
    {
        // 23:30 UTC on Sunday 29 November is 00:30 on Monday 30 November in Copenhagen (UTC+1).
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 11, 29, 23, 30)), Is.EqualTo(new DateOnly(2026, 11, 30)));
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 11, 29, 22, 59)), Is.EqualTo(new DateOnly(2026, 11, 23)));
    }

    [Test]
    public void SundayLateEveningUtc_IsMondayInCopenhagen_Summer()
    {
        // 23:30 UTC on Sunday 28 June is 01:30 on Monday 29 June in Copenhagen (UTC+2); 21:59 UTC is still Sunday.
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 6, 28, 23, 30)), Is.EqualTo(new DateOnly(2026, 6, 29)));
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 6, 28, 21, 59)), Is.EqualTo(new DateOnly(2026, 6, 22)));
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 6, 28, 22, 0)), Is.EqualTo(new DateOnly(2026, 6, 29)));
    }

    [Test]
    public void UnspecifiedKind_IsReadAsUtc()
        => Assert.That(TailBiteWeeks.WeekOf(new DateTime(2026, 11, 29, 23, 30, 0, DateTimeKind.Unspecified)),
            Is.EqualTo(new DateOnly(2026, 11, 30)));

    [Test]
    public void WeekWithSpringDstChange_Is167Hours()
    {
        // Summer time starts on Sunday 29 March 2026: the week of Monday 23 March is one hour short.
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 3, 22, 23, 0)), Is.EqualTo(new DateOnly(2026, 3, 23)));
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 3, 29, 21, 59)), Is.EqualTo(new DateOnly(2026, 3, 23)));
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 3, 29, 22, 0)), Is.EqualTo(new DateOnly(2026, 3, 30)));
        Assert.That(TailBiteWeeks.StartUtc(new DateOnly(2026, 3, 23)), Is.EqualTo(Utc(2026, 3, 22, 23)));
        Assert.That(TailBiteWeeks.StartUtc(new DateOnly(2026, 3, 30)), Is.EqualTo(Utc(2026, 3, 29, 22)));
        Assert.That(TailBiteWeeks.StartUtc(new DateOnly(2026, 3, 23)).Kind, Is.EqualTo(DateTimeKind.Utc)); // DateTime equality ignores Kind
    }

    [Test]
    public void WeekWithAutumnDstChange_Is169Hours()
    {
        // Summer time ends on Sunday 25 October 2026: the week of Monday 19 October is one hour longer.
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 10, 18, 22, 0)), Is.EqualTo(new DateOnly(2026, 10, 19)));
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 10, 25, 22, 59)), Is.EqualTo(new DateOnly(2026, 10, 19)));
        Assert.That(TailBiteWeeks.WeekOf(Utc(2026, 10, 25, 23, 0)), Is.EqualTo(new DateOnly(2026, 10, 26)));
        Assert.That(TailBiteWeeks.StartUtc(new DateOnly(2026, 10, 19)), Is.EqualTo(Utc(2026, 10, 18, 22)));
        Assert.That(TailBiteWeeks.StartUtc(new DateOnly(2026, 10, 26)), Is.EqualTo(Utc(2026, 10, 25, 23)));
    }

    [Test]
    public void StartUtc_RefusesADayThatIsNotAMonday()
        => Assert.Throws<ArgumentException>(() => TailBiteWeeks.StartUtc(new DateOnly(2026, 12, 2)));

    [Test]
    public void LastWeeks_OldestFirst_EndingWithTheWeekOfTodayInCopenhagen()
    {
        Assert.That(TailBiteWeeks.LastWeeks(Utc(2026, 12, 2, 10), 3),
            Is.EqualTo(new[] { new DateOnly(2026, 11, 16), new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 30) }));
        // Already Monday in Copenhagen although still Sunday in UTC.
        Assert.That(TailBiteWeeks.LastWeeks(Utc(2026, 11, 29, 23, 30), 2),
            Is.EqualTo(new[] { new DateOnly(2026, 11, 23), new DateOnly(2026, 11, 30) }));
        // Across a year boundary.
        Assert.That(TailBiteWeeks.LastWeeks(Utc(2027, 1, 5, 12), 2),
            Is.EqualTo(new[] { new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 4) }));
    }

    [Test]
    public void LastWeeks_ZeroIsEmpty_NegativeRefused()
    {
        Assert.That(TailBiteWeeks.LastWeeks(Utc(2026, 12, 2, 10), 0), Is.Empty);
        Assert.Throws<ArgumentOutOfRangeException>(() => TailBiteWeeks.LastWeeks(Utc(2026, 12, 2, 10), -1));
    }
}
