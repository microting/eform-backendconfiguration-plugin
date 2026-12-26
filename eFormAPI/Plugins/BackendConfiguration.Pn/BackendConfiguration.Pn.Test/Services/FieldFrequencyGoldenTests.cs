using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.FieldFrequency;
using Microting.eForm.Infrastructure.Constants;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NUnit.Framework;
using Calendar = BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// Golden tests: they pin what every "Vis feltet" value of part 1 gives today (the rounds a field is due in, the
/// control's rhythm and the own-points limit), so adding the Day unit can not change an existing schedule.
/// The expected values were recorded from the code before the Day unit was added. Never re-record them to make a
/// change pass: a difference here means an existing tenant would see a change.
/// </summary>
[TestFixture]
public class FieldFrequencyGoldenTests
{
    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The ten values of part 1, written out so a change to ComplianceFrequencyOptions can't hide here.</summary>
    private static readonly (FieldFrequencyUnit? Unit, int? Every)[] ExistingOptions =
    [
        (null, null), (FieldFrequencyUnit.Week, 1), (FieldFrequencyUnit.Week, 2), (FieldFrequencyUnit.Week, 3),
        (FieldFrequencyUnit.Week, 4), (FieldFrequencyUnit.Month, 1), (FieldFrequencyUnit.Month, 3),
        (FieldFrequencyUnit.Month, 6), (FieldFrequencyUnit.Month, 12), (FieldFrequencyUnit.Never, null)
    ];

    private static readonly DateTime[] Starts = [D(2027, 1, 1), D(2027, 3, 31), D(2027, 5, 17)];

    /// <summary>
    /// A task's repeat rule as the calendar stores it: the planning's type and interval plus the AreaRulePlanning's
    /// weekdays (0 = Sunday) or "Nth weekday of the month".
    /// </summary>
    private sealed record TaskShape(RepeatType Type, int Every, string? Weekdays = null, int? OrdinalWeek = null,
        int? DayOfWeek = null)
    {
        public override string ToString()
            => $"{(int)Type}/{Every}" + (Weekdays == null ? "" : $" days={Weekdays}")
                                      + (OrdinalWeek == null ? "" : $" ord={OrdinalWeek} dow={DayOfWeek}");
    }

    private static readonly TaskShape[] TaskShapes =
    [
        new(RepeatType.Day, 1), new(RepeatType.Day, 3), new(RepeatType.Week, 1), new(RepeatType.Week, 2),
        new(RepeatType.Week, 4), new(RepeatType.Week, 1, "1,3,5"), new(RepeatType.Week, 2, "2,4"),
        new(RepeatType.Month, 1), new(RepeatType.Month, 2), new(RepeatType.Month, 3), new(RepeatType.Month, 6),
        new(RepeatType.Month, 12), new(RepeatType.Month, 1, OrdinalWeek: 2, DayOfWeek: 2),
        new(RepeatType.Month, 3, OrdinalWeek: 5, DayOfWeek: 5), new(FieldCycleCalculator.Year, 1)
    ];

    /// <summary>"This and following": the task's new shape and start, and the shift the calendar saved.</summary>
    private static readonly (TaskShape Shape, DateTime TaskStart, int Shift)[] MovedTasks =
    [
        (new(RepeatType.Week, 1), D(2027, 3, 15), 2), (new(RepeatType.Week, 2), D(2027, 3, 16), 1),
        (new(RepeatType.Day, 1), D(2027, 2, 10), 1), (new(RepeatType.Month, 1), D(2027, 4, 5), 3),
        (new(RepeatType.Month, 3), D(2027, 5, 31), 4), (new(FieldCycleCalculator.Year, 1), D(2027, 6, 7), 0)
    ];

    private static string Label(FieldFrequencyUnit? unit, int? every)
        => $"{unit?.ToString() ?? "Altid"}/{every?.ToString() ?? "-"}";

    private static string Key(DateTime start, TaskShape shape, FieldFrequencyUnit? unit, int? fieldEvery)
        => $"{Day(start)} {shape} {Label(unit, fieldEvery)}";

    /// <summary>The task's rounds from its start as RoundFieldsService enumerates them: two years, four if yearly.</summary>
    private static List<DateTime> Rounds(DateTime start, TaskShape shape)
    {
        var planning = new Planning { StartDate = start, RepeatType = shape.Type, RepeatEvery = shape.Every };
        var years = shape.Type == FieldCycleCalculator.Year ? 4 : 2;
        return Calendar.EnumerateOccurrences(planning, start, start.AddYears(years), shape.Weekdays,
            shape.OrdinalWeek, shape.DayOfWeek).ToList();
    }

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

    /// <summary>"count first..last #hash": short, but any change to any due date changes it.</summary>
    private static string Signature(IReadOnlyList<DateTime> due)
    {
        if (due.Count == 0) return "0";
        var text = string.Join(",", due.Select(Day));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..12];
        return $"{due.Count} {Day(due[0])}..{Day(due[^1])} #{hash}";
    }

    private static IEnumerable<string> AllSignatures()
    {
        foreach (var start in Starts)
        foreach (var shape in TaskShapes)
        {
            var rounds = Rounds(start, shape);
            foreach (var (unit, fieldEvery) in ExistingOptions)
            {
                var due = DueRounds(new FieldCycle(start, start, shape.Type, 0), unit, fieldEvery, rounds);
                yield return $"{Key(start, shape, unit, fieldEvery)} = {Signature(due)}";
            }
        }
    }

    /// <summary>After "this and following": the cycle counts from the old start, the rounds from the new one.</summary>
    private static IEnumerable<string> MovedSignatures()
    {
        var cycleStart = D(2027, 1, 1);
        foreach (var (shape, taskStart, shift) in MovedTasks)
        {
            var rounds = Rounds(cycleStart, shape).Where(d => d < taskStart)
                .Concat(Rounds(taskStart, shape)).ToList();
            foreach (var (unit, fieldEvery) in ExistingOptions)
            {
                var due = DueRounds(new FieldCycle(cycleStart, taskStart, shape.Type, shift), unit, fieldEvery, rounds);
                yield return $"moved {Day(taskStart)}+{shift} {Key(cycleStart, shape, unit, fieldEvery)}"
                             + $" = {Signature(due)}";
            }
        }
    }

    [Test]
    public void FieldCycle_EveryExistingOption_DueRoundsUnchanged()
    {
        Assert.That(AllSignatures().ToList(), Is.EqualTo(FieldFrequencyGoldenData.DueRounds));
    }

    [Test]
    public void FieldCycle_EveryExistingOption_AfterThisAndFollowing_DueRoundsUnchanged()
    {
        Assert.That(MovedSignatures().ToList(), Is.EqualTo(FieldFrequencyGoldenData.MovedDueRounds));
    }

    private static ControlRhythmResult Rhythm(int? fbType, int? fbEvery, params ControlRhythmField[] fields)
        => ControlRhythmCalculator.Compute(fields, fbType, fbEvery);

    private static string Describe(ControlRhythmResult r)
        => $"{r.Rhythm?.RepeatType.ToString() ?? "-"}/{r.Rhythm?.RepeatEvery.ToString() ?? "-"}"
           + $" driver={r.DrivingFieldId?.ToString() ?? "-"} skip={r.SkipReason ?? "-"} fallback={r.FromFallback}";

    [Test]
    public void ControlRhythm_EveryExistingOption_Unchanged()
    {
        var actual = new List<string>();
        foreach (var (unit, every) in ExistingOptions)
        {
            var label = Label(unit, every);
            var field = new ControlRhythmField(7, unit, every);
            actual.Add($"{label} alone = {Describe(Rhythm(null, null, field))}");
            actual.Add($"{label} alone, fallback 2/3 = {Describe(Rhythm(2, 3, field))}");
            actual.Add($"{label} with Altid = "
                       + Describe(Rhythm(null, null, new ControlRhythmField(1, null, null), field)));
            foreach (var (other, otherEvery) in ExistingOptions)
            {
                actual.Add($"{label} + {Label(other, otherEvery)} = "
                           + Describe(Rhythm(null, null, field, new ControlRhythmField(8, other, otherEvery))));
            }
        }

        Assert.That(actual, Is.EqualTo(FieldFrequencyGoldenData.Rhythms));
    }

    [Test]
    public void OwnPointsFieldDays_EveryExistingOption_Unchanged()
    {
        var actual = ExistingOptions
            .Select(o => $"{Label(o.Unit, o.Every)} = "
                         + (ComplianceOwnPointsService.FieldDays(o.Unit, o.Every)?.ToString() ?? "-"))
            .ToList();

        Assert.That(actual, Is.EqualTo(FieldFrequencyGoldenData.OwnPointsFieldDays));
    }
}
