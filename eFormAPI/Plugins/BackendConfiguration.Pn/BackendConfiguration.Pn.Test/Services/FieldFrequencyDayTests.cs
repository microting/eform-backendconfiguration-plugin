using System;
using System.Collections.Generic;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.FieldFrequency;
using Microting.eForm.Infrastructure.Constants;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>"Hver N. dag" (FieldFrequencyUnit.Day): when the field is due, the control rhythm and the own-points limit.</summary>
[TestFixture]
public class FieldFrequencyDayTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static FieldCycle Cycle(DateTime start, RepeatType repeatType) => new(start, start, repeatType, 0);

    private static List<DateTime> DueRounds(FieldCycle cycle, int every, IEnumerable<DateTime> rounds)
    {
        var withField = new List<DateTime>();
        foreach (var round in rounds)
        {
            if (FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Day, every, round, withField))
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

    [Test]
    public void DailyTask_Every3rdDay_DueEveryThirdRound()
    {
        var start = D(2027, 1, 1);

        var due = DueRounds(Cycle(start, RepeatType.Day), 3, EveryNDays(start, 1, D(2027, 1, 10)));

        Assert.That(due, Is.EqualTo(new[] { D(2027, 1, 1), D(2027, 1, 4), D(2027, 1, 7), D(2027, 1, 10) }));
    }

    [Test]
    public void DailyTask_Every1stDay_DueEveryRound()
    {
        var start = D(2027, 1, 1);
        var rounds = new List<DateTime>(EveryNDays(start, 1, D(2027, 1, 31)));

        Assert.That(DueRounds(Cycle(start, RepeatType.Day), 1, rounds), Is.EqualTo(rounds));
    }

    [Test]
    public void WeeklyTask_Every10thDay_FirstRoundOnOrAfterEachCycleDate()
    {
        // Cycle dates 1, 11, 21 and 31 Jan; weekly rounds 1, 8, 15, 22 and 29 Jan.
        var start = D(2027, 1, 1);

        var due = DueRounds(Cycle(start, RepeatType.Week), 10, EveryNDays(start, 7, D(2027, 2, 5)));

        Assert.That(due, Is.EqualTo(new[] { D(2027, 1, 1), D(2027, 1, 15), D(2027, 1, 22), D(2027, 2, 5) }));
    }

    [Test]
    public void LatestCycleDate_CountsFromTheStart_KeepsTheKind()
    {
        var cycle = Cycle(D(2027, 1, 1), RepeatType.Day);

        var latest = FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Day, 7, D(2027, 1, 20));

        Assert.That(latest, Is.EqualTo(D(2027, 1, 15)));
        Assert.That(latest!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
    }

    [Test]
    public void LatestCycleDate_BeforeTheStart_IsNull()
    {
        var cycle = Cycle(D(2027, 1, 10), RepeatType.Day);

        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Day, 3, D(2027, 1, 9)), Is.Null);
    }

    [Test]
    public void ThisAndFollowing_CountsFromTheNewStart_MovedRoundKeepsTheField()
    {
        // A daily task from 1 Jan moved from 10 Feb: before the move the 7-day cycle counts from 1 Jan, from 10 Feb on
        // it counts from 10 Feb.
        var cycle = new FieldCycle(D(2027, 1, 1), D(2027, 2, 10), RepeatType.Day, 1);

        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Day, 7, D(2027, 2, 9)),
            Is.EqualTo(D(2027, 2, 5)));
        Assert.That(FieldCycleCalculator.LatestCycleDate(cycle, FieldFrequencyUnit.Day, 7, D(2027, 2, 16)),
            Is.EqualTo(D(2027, 2, 10)));
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Day, 7, D(2027, 2, 10), [D(2027, 2, 5)]),
            Is.True);
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Day, 7, D(2027, 2, 16), [D(2027, 2, 10)]),
            Is.False);
        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Day, 7, D(2027, 2, 17), [D(2027, 2, 10)]),
            Is.True);
    }

    [Test]
    public void SkippedRound_FieldJoinsTheNextRound()
    {
        // The 4 Jan round is missing, so the 3-day field is due on 5 Jan.
        var cycle = Cycle(D(2027, 1, 1), RepeatType.Day);

        Assert.That(FieldCycleCalculator.IsDue(cycle, FieldFrequencyUnit.Day, 3, D(2027, 1, 5), [D(2027, 1, 1)]),
            Is.True);
    }

    [TestCase(null)]
    [TestCase(0)]
    public void NoUsableN_AlwaysDue(int? every)
    {
        var start = D(2027, 1, 1);

        Assert.That(FieldCycleCalculator.IsDue(Cycle(start, RepeatType.Day), FieldFrequencyUnit.Day, every,
            D(2027, 1, 2), [start]), Is.True);
    }

    private static ControlRhythmResult Rhythm(params ControlRhythmField[] fields)
        => ControlRhythmCalculator.Compute(fields, null, null);

    [Test]
    public void Rhythm_DayFieldAlone_DailyEveryN()
    {
        var r = Rhythm(new ControlRhythmField(1, null, null), new ControlRhythmField(2, FieldFrequencyUnit.Day, 3));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(1, 3)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(2));
        Assert.That(r.FromFallback, Is.False);
    }

    [Test]
    public void Rhythm_LowestDayWins_FirstFieldDrives()
    {
        var r = Rhythm(new ControlRhythmField(5, FieldFrequencyUnit.Day, 4), new ControlRhythmField(6, FieldFrequencyUnit.Day, 2),
            new ControlRhythmField(7, FieldFrequencyUnit.Day, 2));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(1, 2)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(6));
    }

    [TestCase(6, 1, 1, 6, 1)]   // every 6 days beats every week
    [TestCase(7, 1, 2, 1, 2)]   // a tie: the week rhythm, as without the day field
    [TestCase(10, 1, 2, 1, 2)]  // every week beats every 10 days
    [TestCase(13, 2, 1, 13, 1)] // every 13 days beats every 2nd week
    public void Rhythm_DayAgainstWeek(int days, int weeks, int type, int every, int driver)
    {
        var r = Rhythm(new ControlRhythmField(1, FieldFrequencyUnit.Day, days),
            new ControlRhythmField(2, FieldFrequencyUnit.Week, weeks));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(type, every)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(driver));
    }

    [TestCase(14, 1, 1, 14, 1)]  // every 14 days beats every month
    [TestCase(27, 1, 1, 27, 1)]
    [TestCase(28, 1, 3, 1, 2)]   // a month is at least 28 days: from 28 on the month rhythm stays
    [TestCase(60, 3, 1, 60, 1)]  // every 60 days beats every 3rd month
    [TestCase(365, 12, 4, 1, 2)] // every 12th month stays yearly
    public void Rhythm_DayAgainstMonth(int days, int months, int type, int every, int driver)
    {
        var r = Rhythm(new ControlRhythmField(1, FieldFrequencyUnit.Day, days),
            new ControlRhythmField(2, FieldFrequencyUnit.Month, months));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(type, every)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(driver));
    }

    [Test]
    public void Rhythm_DayAndNever_Daily()
    {
        var r = Rhythm(new ControlRhythmField(1, FieldFrequencyUnit.Never, null),
            new ControlRhythmField(2, FieldFrequencyUnit.Day, 1));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(1, 1)));
    }

    [TestCase(FieldFrequencyUnit.Week, 5, 35)]
    [TestCase(FieldFrequencyUnit.Week, 52, 364)]
    [TestCase(FieldFrequencyUnit.Month, 2, 60)]
    [TestCase(FieldFrequencyUnit.Month, 12, 365)]
    [TestCase(FieldFrequencyUnit.Month, 18, 540)]
    [TestCase(FieldFrequencyUnit.Month, 24, 720)]
    public void OwnPoints_FreeWeeksAndMonths(FieldFrequencyUnit unit, int every, int days)
    {
        Assert.That(ComplianceOwnPointsService.FieldDays(unit, every), Is.EqualTo(days));
    }

    [TestCase(52, 1, 3, 1, 2)]  // every month beats every 52nd week
    [TestCase(5, 1, 3, 1, 2)]   // every month (28 days) beats every 5th week (35)
    [TestCase(4, 1, 2, 4, 1)]   // a tie: the week, as before free N
    [TestCase(8, 2, 2, 8, 1)]
    [TestCase(9, 2, 3, 2, 2)]
    public void Rhythm_FreeWeekAgainstMonth(int weeks, int months, int type, int every, int driver)
    {
        var r = Rhythm(new ControlRhythmField(1, FieldFrequencyUnit.Week, weeks),
            new ControlRhythmField(2, FieldFrequencyUnit.Month, months));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(type, every)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(driver));
    }

    [Test]
    public void Rhythm_DayComparedWithBothWeekAndMonth()
    {
        var r = Rhythm(new ControlRhythmField(1, FieldFrequencyUnit.Day, 100),
            new ControlRhythmField(2, FieldFrequencyUnit.Week, 52), new ControlRhythmField(3, FieldFrequencyUnit.Month, 1));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(3, 1)));
        Assert.That(r.DrivingFieldId, Is.EqualTo(3));
    }

    [Test]
    public void Rhythm_Every24thMonth_MonthlyEvery24()
    {
        var r = Rhythm(new ControlRhythmField(1, FieldFrequencyUnit.Month, 24));

        Assert.That(r.Rhythm, Is.EqualTo(new ControlRhythm(3, 24)));
    }

    [Test]
    public void WeeklyTask_Every5thWeekField_DueEveryFifthRound()
    {
        var start = D(2027, 1, 1);
        var due = new List<DateTime>();
        foreach (var round in EveryNDays(start, 7, D(2027, 3, 5)))
        {
            if (FieldCycleCalculator.IsDue(Cycle(start, RepeatType.Week), FieldFrequencyUnit.Week, 5, round, due))
            {
                due.Add(round);
            }
        }

        Assert.That(due, Is.EqualTo(new[] { D(2027, 1, 1), D(2027, 2, 5) }));
    }

    [TestCase(1, 1)]
    [TestCase(5, 5)]
    [TestCase(365, 365)]
    public void OwnPoints_DayField_NDays(int every, int days)
    {
        Assert.That(ComplianceOwnPointsService.FieldDays(FieldFrequencyUnit.Day, every), Is.EqualTo(days));
    }
}
