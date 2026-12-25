using System;
using System.Collections.Generic;
using System.Linq;
using Microting.eForm.Infrastructure.Constants;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using Calendar = BackendConfiguration.Pn.Services.BackendConfigurationCalendarService.BackendConfigurationCalendarService;

namespace BackendConfiguration.Pn.Services.FieldFrequency;

/// <param name="CycleStart">Where the field cycle counts from.</param>
/// <param name="TaskStart">The task's start date now; differs from CycleStart after "this and following".</param>
/// <param name="RepeatType">How the task repeats.</param>
/// <param name="Shift">How far "this and following" has moved the rounds: calendar months when the task
/// repeats by month, Monday-aligned weeks when it repeats by day or week. 0 for a yearly task.</param>
internal sealed record FieldCycle(DateTime CycleStart, DateTime TaskStart, RepeatType RepeatType, int Shift);

/// <summary>
/// Decides whether a field with a frequency is due in a round. All dates are original round dates: the date
/// the task's current pattern gives the round. A single moved round keeps its old date; after "this and
/// following" the task's start date changed, so the moved-to dates are the new rounds' original dates.
/// </summary>
internal static class FieldCycleCalculator
{
    /// <summary>RepeatType has no yearly member; 4 is the yearly value used throughout the calendar code.</summary>
    internal const RepeatType Year = (RepeatType)4;

    /// <summary>The field's latest cycle date on or before <paramref name="originalDate"/>, or null when there is none.</summary>
    internal static DateTime? LatestCycleDate(FieldCycle cycle, FieldFrequencyUnit unit, int every, DateTime originalDate)
    {
        var date = originalDate.Date;
        var taskStart = cycle.TaskStart.Date;
        // A round before the task's start date predates the move, so it has no shift.
        var shift = date < taskStart ? 0 : cycle.Shift;
        var byDayOrWeek = cycle.RepeatType is RepeatType.Day or RepeatType.Week;

        switch (unit)
        {
            case FieldFrequencyUnit.Day:
            {
                // Every N days from the cycle start; after "this and following" from the new start, so the moved
                // round keeps its fields and the field follows the moved rounds.
                var anchor = date < taskStart ? cycle.CycleStart.Date : taskStart;
                if (date < anchor) return null;
                var days = (int)(date - anchor).TotalDays;
                return DateTime.SpecifyKind(anchor.AddDays(days / every * every), originalDate.Kind);
            }
            case FieldFrequencyUnit.Week:
            {
                var weekOffset = byDayOrWeek ? shift : 0;
                var daysFromMonday = ((int)taskStart.DayOfWeek + 6) % 7;
                var anchor = Calendar.MondayOf(cycle.CycleStart).AddDays(7 * weekOffset + daysFromMonday);
                return LastOccurrence(new Planning
                {
                    StartDate = anchor, RepeatType = RepeatType.Week, RepeatEvery = every
                }, date);
            }
            case FieldFrequencyUnit.Month when byDayOrWeek:
                return LastOccurrence(new Planning
                    {
                        StartDate = cycle.CycleStart.Date, RepeatType = RepeatType.Month, RepeatEvery = every
                    }, date,
                    Calendar.OrdinalWeekOf(cycle.CycleStart), (int)taskStart.DayOfWeek);
            case FieldFrequencyUnit.Month:
            {
                // Whole calendar months, so the field follows the round whatever day of the month it is on.
                var firstMonth = cycle.RepeatType == Year
                    ? new DateTime(cycle.CycleStart.Year, taskStart.Month, 1)
                    : new DateTime(cycle.CycleStart.Year, cycle.CycleStart.Month, 1).AddMonths(shift);
                var months = (date.Year - firstMonth.Year) * 12 + date.Month - firstMonth.Month;
                if (months < 0) return null;
                var cycleMonth = firstMonth.AddMonths(months / every * every);
                var inTaskStartMonth = date >= taskStart
                                       && cycleMonth.Year == taskStart.Year && cycleMonth.Month == taskStart.Month;
                return inTaskStartMonth
                    ? taskStart
                    : new DateTime(cycleMonth.Year, cycleMonth.Month, 1, 0, 0, 0, originalDate.Kind);
            }
            default: // Never has no cycle dates; unknown values are refused.
                throw new ArgumentOutOfRangeException(nameof(unit), unit, "Only Day, Week and Month have cycle dates.");
        }
    }

    /// <summary>
    /// Whether the field is due in the round. An unknown unit (e.g. a bad value from the database) counts as due,
    /// so the round gets the whole form rather than losing a check.
    /// </summary>
    /// <param name="earlierRoundsWithField">Original dates (see the class summary) of earlier counted rounds that
    /// contain the field.</param>
    internal static bool IsDue(FieldCycle cycle, FieldFrequencyUnit? unit, int? every,
        DateTime originalDate, IReadOnlyCollection<DateTime> earlierRoundsWithField)
    {
        if (unit == FieldFrequencyUnit.Never) return false;
        if (unit is not (FieldFrequencyUnit.Day or FieldFrequencyUnit.Week or FieldFrequencyUnit.Month)
            || every is null or < 1) return true;

        var date = originalDate.Date;
        var latest = LatestCycleDate(cycle, unit.Value, every.Value, date);
        // No cycle date yet: only the very first round gets the field.
        if (latest == null) return earlierRoundsWithField.Count == 0;
        return !earlierRoundsWithField.Any(r => r.Date >= latest.Value && r.Date < date);
    }

    private static DateTime? LastOccurrence(Planning planning, DateTime onOrBefore,
        int? repeatOrdinalWeek = null, int? dayOfWeekOverride = null)
    {
        return Calendar.EnumerateOccurrences(planning, planning.StartDate, onOrBefore.AddDays(1),
                repeatOrdinalWeek: repeatOrdinalWeek, dayOfWeekOverride: dayOfWeekOverride)
            .Cast<DateTime?>().LastOrDefault(); // nullable, so "no occurrence" is null rather than MinValue
    }
}
