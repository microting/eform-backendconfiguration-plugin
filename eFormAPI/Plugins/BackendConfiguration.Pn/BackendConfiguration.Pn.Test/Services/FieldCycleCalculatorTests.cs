using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Services.FieldFrequency;
using Microting.eForm.Infrastructure.Constants;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class FieldCycleCalculatorTests
{
    private const RepeatType Year = FieldCycleCalculator.Year;

    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static FieldCycle Cycle(DateTime start, RepeatType repeatType) => new(start, start, repeatType, 0);

    /// <summary>
    /// Walks the rounds in order and returns those the field is due in, each round seeing the
    /// earlier rounds that got the field.
    /// </summary>
    private static List<DateTime> DueRounds(FieldCycle cycle, FieldFrequencyUnit? unit, int? every,
        IEnumerable<DateTime> rounds)
    {
        var withField = new List<DateTime>();
        foreach (var round in rounds)
        {
            if (FieldCycleCalculator.IsDue(cycle, unit, every, round, withField))
            {
                withField.Add(round);
            }
        }
        return withField;
    }

    private static IEnumerable<DateTime> EveryNDays(DateTime from, int days, DateTime toInclusive)
    {
        for (var d = from; d <= toInclusive; d = d.AddDays(days)) yield return d;
    }

    [TestCase(FieldFrequencyUnit.Week, 1, 2027, 1, 1, true)]
    [TestCase(FieldFrequencyUnit.Month, 1, 2027, 1, 1, true)]
    [TestCase(FieldFrequencyUnit.Month, 3, 2027, 1, 1, true)]
    [TestCase(FieldFrequencyUnit.Month, 12, 2027, 1, 1, true)]
    [TestCase(FieldFrequencyUnit.Week, 1, 2027, 1, 8, true)]
    [TestCase(FieldFrequencyUnit.Month, 1, 2027, 1, 8, false)]
    [TestCase(FieldFrequencyUnit.Month, 3, 2027, 1, 8, false)]
    [TestCase(FieldFrequencyUnit.Month, 12, 2027, 1, 8, false)]
    [TestCase(FieldFrequencyUnit.Week, 1, 2027, 2, 5, true)]
    [TestCase(FieldFrequencyUnit.Month, 1, 2027, 2, 5, true)]
    [TestCase(FieldFrequencyUnit.Month, 3, 2027, 2, 5, false)]
    [TestCase(FieldFrequencyUnit.Month, 12, 2027, 2, 5, false)]
    [TestCase(FieldFrequencyUnit.Week, 1, 2027, 4, 2, true)]
    [TestCase(FieldFrequencyUnit.Month, 1, 2027, 4, 2, true)]
    [TestCase(FieldFrequencyUnit.Month, 3, 2027, 4, 2, true)]
    [TestCase(FieldFrequencyUnit.Month, 12, 2027, 4, 2, false)]
    [TestCase(FieldFrequencyUnit.Week, 1, 2028, 1, 7, true)]
    [TestCase(FieldFrequencyUnit.Month, 1, 2028, 1, 7, true)]
    [TestCase(FieldFrequencyUnit.Month, 3, 2028, 1, 7, true)]
    [TestCase(FieldFrequencyUnit.Month, 12, 2028, 1, 7, true)]
    public void WeeklyTask_FromFri1Jan2027(FieldFrequencyUnit unit, int every, int year, int month, int day,
        bool expected)
    {
        var start = D(2027, 1, 1);
        var round = D(year, month, day);

        var due = DueRounds(Cycle(start, RepeatType.Week), unit, every, EveryNDays(start, 7, round));

        Assert.That(due.Contains(round), Is.EqualTo(expected));
    }

    [TestCase(2027, 1, 29, false)]
    [TestCase(2027, 2, 12, true)]
    public void TwoWeeklyTask_MonthlyField_JoinsNextRound(int year, int month, int day, bool expected)
    {
        var start = D(2027, 1, 1);
        var round = D(year, month, day);

        var due = DueRounds(Cycle(start, RepeatType.Week), FieldFrequencyUnit.Month, 1,
            EveryNDays(start, 14, round));

        Assert.That(due.Contains(round), Is.EqualTo(expected));
    }

    [TestCase(2027, 2, 26)]
    [TestCase(2027, 3, 26)]
    [TestCase(2027, 4, 30)]
    public void FifthWeekday_UsesLastInMonth(int year, int month, int day)
    {
        var start = D(2027, 1, 29);
        var expected = D(year, month, day);

        var due = DueRounds(Cycle(start, RepeatType.Week), FieldFrequencyUnit.Month, 1,
            EveryNDays(start, 7, expected));

        Assert.That(due, Does.Contain(expected));
        Assert.That(FieldCycleCalculator.LatestCycleDate(Cycle(start, RepeatType.Week), FieldFrequencyUnit.Month, 1,
            expected), Is.EqualTo(expected));
    }

    [TestCase(1, new[] { 0, 1, 2, 3 })]
    [TestCase(3, new[] { 0, 3 })]
    public void MonthlyTaskFrom31Jan_FollowsTheCalendar(int every, int[] dueRoundIndexes)
    {
        var rounds = new[] { D(2027, 1, 31), D(2027, 2, 28), D(2027, 3, 28), D(2027, 4, 28) };

        var due = DueRounds(Cycle(rounds[0], RepeatType.Month), FieldFrequencyUnit.Month, every, rounds);

        Assert.That(due, Is.EqualTo(dueRoundIndexes.Select(i => rounds[i])));
    }

    [Test]
    public void MonthlyTask_DayOfMonthDiffersFromStart()
    {
        var rounds = new[] { D(2027, 9, 20), D(2027, 10, 8), D(2027, 11, 8) };

        var due = DueRounds(Cycle(rounds[0], RepeatType.Month), FieldFrequencyUnit.Month, 1, rounds);

        Assert.That(due, Is.EqualTo(rounds));
    }

    [Test]
    public void MonthlyTask_OrdinalDiffersFromStart()
    {
        var rounds = new[] { D(2027, 9, 8), D(2027, 10, 4), D(2027, 11, 1) };

        var due = DueRounds(Cycle(rounds[0], RepeatType.Month), FieldFrequencyUnit.Month, 1, rounds);

        Assert.That(due, Is.EqualTo(rounds));
    }

    [Test]
    public void MonthlyTask_MovedToAnEarlierDay()
    {
        // 20 Nov moved to 5 Nov by "this and following" (Shift 0: same month).
        var cycle = new FieldCycle(D(2027, 9, 20), D(2027, 11, 5), RepeatType.Month, 0);

        var due = FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 1, D(2027, 11, 5),
            [D(2027, 9, 20), D(2027, 10, 20)]);

        Assert.That(due, Is.True);
    }

    [TestCase(2028)]
    [TestCase(2029)]
    public void YearlyTask_TwelveMonthField_EveryYear(int year)
    {
        var start = D(2027, 3, 1);
        var rounds = Enumerable.Range(2027, year - 2027 + 1).Select(y => D(y, 3, 1)).ToList();

        var due = DueRounds(Cycle(start, Year), FieldFrequencyUnit.Month, 12, rounds);

        Assert.That(due, Does.Contain(D(year, 3, 1)));
    }

    [TestCase(2028, 3, 1)]
    [TestCase(2028, 2, 10)]
    public void YearlyTask_MovedBack_KeepsTheYearlyField(int year, int month, int day)
    {
        var taskStart = D(year, month, day);
        var cycle = new FieldCycle(D(2027, 3, 15), taskStart, Year, 0);

        var due = FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 12, taskStart, [D(2027, 3, 15)]);

        Assert.That(due, Is.True);
    }

    [Test]
    public void ThreeMonthlyTask_MovedBackOverMonthEnd()
    {
        // 15 Apr moved to 30 Mar by "this and following" (Shift -1).
        var cycle = new FieldCycle(D(2027, 1, 15), D(2027, 3, 30), RepeatType.Month, -1);
        var earlier = new List<DateTime> { D(2027, 1, 15) };

        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 3, 30), earlier), Is.True);
        earlier.Add(D(2027, 3, 30));
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 4, 30), earlier), Is.False);
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 5, 30), earlier), Is.False);
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 6, 30), earlier), Is.True);
    }

    [Test]
    public void ThreeMonthlyTask_MovedForwardOverMonthEnd()
    {
        // 15 Apr moved to 3 May by "this and following" (Shift 1).
        // With the shift the cycle months are Feb, May, Aug; without it Jan, Apr, Jul.
        var cycle = new FieldCycle(D(2027, 1, 15), D(2027, 5, 3), RepeatType.Month, 1);
        var earlier = new List<DateTime> { D(2027, 1, 15) };

        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 5, 3), earlier), Is.True);
        earlier.Add(D(2027, 5, 3));
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 7, 3), earlier), Is.False);
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 8, 3), earlier), Is.True);
        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Month, 3, D(2027, 8, 3)),
            Is.EqualTo(D(2027, 8, 1)));
    }

    [Test]
    public void SixMonthlyTask_MovedBack()
    {
        // 15 Jul moved to 28 Jun by "this and following" (Shift -1).
        var cycle = new FieldCycle(D(2027, 1, 15), D(2027, 6, 28), RepeatType.Month, -1);
        var earlier = new List<DateTime> { D(2027, 1, 15) };

        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 6, D(2027, 6, 28), earlier), Is.True);
        earlier.Add(D(2027, 6, 28));
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 6, D(2027, 12, 28), earlier), Is.True);
    }

    [Test]
    public void MonthlyTask_MovedBack_TwoRoundsInOneMonth()
    {
        // 15 Mar done, then 15 Apr moved to 30 Mar by "this and following" (Shift -1).
        var cycle = new FieldCycle(D(2027, 1, 15), D(2027, 3, 30), RepeatType.Month, -1);
        var earlier = new List<DateTime> { D(2027, 1, 15), D(2027, 2, 15), D(2027, 3, 15) };

        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 1, D(2027, 3, 30), earlier), Is.True);
    }

    [Test]
    public void TwoWeeklyTask_MovedBackOverWeekEnd()
    {
        // 15 Jan moved to Thu 7 Jan by "this and following" (Shift -1).
        var cycle = new FieldCycle(D(2027, 1, 1), D(2027, 1, 7), RepeatType.Week, -1);
        var earlier = new List<DateTime> { D(2027, 1, 1) };

        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Week, 2, D(2027, 1, 7), earlier), Is.True);
        earlier.Add(D(2027, 1, 7));
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Week, 2, D(2027, 1, 21), earlier), Is.True);
    }

    [Test]
    public void TwoWeeklyTask_MovedBack_MonthlyFieldStaysFirstWeekday()
    {
        var cycle = new FieldCycle(D(2027, 1, 1), D(2027, 1, 7), RepeatType.Week, -1);

        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Month, 1, D(2027, 2, 4)),
            Is.EqualTo(D(2027, 2, 4)));
        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Month, 1, D(2027, 2, 18)),
            Is.EqualTo(D(2027, 2, 4)));
    }

    [TestCase(10)]
    [TestCase(17)]
    public void SundayTask_WeeklyField(int day)
    {
        var start = D(2027, 1, 3);
        var round = D(2027, 1, day);

        var cycle = Cycle(start, RepeatType.Week);

        var due = DueRounds(cycle, FieldFrequencyUnit.Week, 1, EveryNDays(start, 7, round));

        Assert.That(due, Does.Contain(round));
        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Week, 1, round), Is.EqualTo(round));
    }

    [Test]
    public void EarlierRoundLacksField_FieldStaysDue()
    {
        // The 2 Apr round was deleted, so it does not count. 9 and 16 Apr exist but were created without the
        // 3-month field, so they are not in earlierRoundsWithField: only 1 Jan has the field.
        var cycle = Cycle(D(2027, 1, 1), RepeatType.Week);
        var earlierRoundsWithField = new[] { D(2027, 1, 1) };

        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Month, 3, D(2027, 4, 23)),
            Is.EqualTo(D(2027, 4, 2)));
        var due = FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Month, 3, D(2027, 4, 23), earlierRoundsWithField);

        Assert.That(due, Is.True);
    }

    [Test]
    public void SplitFridayToMonday_IsNotLost()
    {
        var cycle = new FieldCycle(D(2027, 1, 1), D(2027, 1, 4), RepeatType.Week, 0);

        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Month, 1, D(2027, 2, 8)),
            Is.EqualTo(D(2027, 2, 1)));
    }

    [TestCase(8, true)]
    [TestCase(9, false)]
    [TestCase(10, false)]
    [TestCase(11, false)]
    [TestCase(12, false)]
    [TestCase(13, false)]
    [TestCase(14, false)]
    public void DailyTask_WeeklyField_OncePerWeek(int day, bool expected)
    {
        var start = D(2027, 1, 1);
        var round = D(2027, 1, day);

        var due = DueRounds(Cycle(start, RepeatType.Day), FieldFrequencyUnit.Week, 1, EveryNDays(start, 1, round));

        Assert.That(due.Contains(round), Is.EqualTo(expected));
    }

    [TestCase(null)]
    [TestCase(1)]
    public void Never_NotEvenFirstRound(int? every)
    {
        var start = D(2027, 1, 1);

        Assert.That(FieldCycleCalculator.IsDue(Cycle(start, RepeatType.Week), FieldFrequencyUnit.Never, every, start, []),
            Is.False);
    }

    [TestCase(null)]
    [TestCase(1)]
    public void NullUnit_AlwaysDue(int? every)
    {
        var start = D(2027, 1, 1);

        Assert.That(FieldCycleCalculator.IsDue(Cycle(start, RepeatType.Week), null, every, start, [start]), Is.True);
    }

    [TestCase(FieldFrequencyUnit.Week, null)]
    [TestCase(FieldFrequencyUnit.Week, 0)]
    [TestCase(FieldFrequencyUnit.Month, -1)]
    public void InvalidEvery_AlwaysDue(FieldFrequencyUnit unit, int? every)
    {
        var start = D(2027, 1, 1);

        Assert.That(FieldCycleCalculator.IsDue(Cycle(start, RepeatType.Week), unit, every, start, [start]), Is.True);
    }

    [Test]
    public void UnknownUnit_AlwaysDue()
    {
        var start = D(2027, 1, 1);

        Assert.That(FieldCycleCalculator.IsDue(Cycle(start, RepeatType.Week), (FieldFrequencyUnit)99, 1, start, [start]),
            Is.True);
    }
}
