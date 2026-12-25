using System;
using System.Collections.Generic;
using System.Linq;
using Microting.eForm.Infrastructure.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <param name="RepeatType">Day 1, Week 2, Month 3, Year 4 (the values of the RepeatType enum).</param>
public readonly record struct ControlRhythm(int RepeatType, int RepeatEvery);

/// <param name="Rhythm">Null when the control is skipped.</param>
/// <param name="DrivingFieldId">First field, by display order, with the winning frequency; null for a fallback.</param>
/// <param name="SkipReason">Set only when the control is skipped.</param>
/// <param name="FromFallback">True when every live field is "Altid" and the set's fallback rhythm was used.</param>
public sealed record ControlRhythmResult(ControlRhythm? Rhythm, int? DrivingFieldId, string? SkipReason, bool FromFallback);

/// <summary>A live field of a control's template, in display order. A null Unit means "Altid".</summary>
public sealed record ControlRhythmField(int FieldId, FieldFrequencyUnit? Unit, int? Every);

/// <summary>Works out a control's repeat rule from its most frequent field (C9). Pure; no database.</summary>
internal static class ControlRhythmCalculator
{
    internal const string NoFieldsShown = "Ingen felter vises";

    private const int DayType = 1;
    private const int WeekType = 2;
    private const int MonthType = 3;
    private const int YearType = 4;

    internal static ControlRhythmResult Compute(
        IReadOnlyList<ControlRhythmField> fields,
        int? fallbackRepeatType,
        int? fallbackRepeatEvery)
    {
        var live = fields.Where(f => f.Unit != FieldFrequencyUnit.Never).ToList();
        if (live.Count == 0)
        {
            return new ControlRhythmResult(null, null, NoFieldsShown, false);
        }

        List<(ControlRhythmField Field, int Every)> OfUnit(FieldFrequencyUnit unit) => live
            .Where(f => f.Unit == unit)
            .Select(f => (Field: f, Every: Math.Max(1, f.Every ?? 1)))
            .ToList();
        var weekly = OfUnit(FieldFrequencyUnit.Week);
        var monthly = OfUnit(FieldFrequencyUnit.Month);

        // A day field drives the control only when it is shown more often than every week and month field, so
        // the daily rhythm reaches them too. A week has 7 days and the shortest month 28; on a tie the week or
        // month rhythm wins, as it would without the day field. Without day fields nothing below changes.
        var daily = OfUnit(FieldFrequencyUnit.Day);
        if (daily.Count > 0)
        {
            var best = daily.Min(d => d.Every);
            var other = int.MaxValue;
            if (weekly.Count > 0)
            {
                other = 7 * weekly.Min(w => w.Every);
            }
            else if (monthly.Count > 0)
            {
                other = 28 * monthly.Min(m => m.Every);
            }

            if (best < other)
            {
                var driver = daily.First(d => d.Every == best).Field;
                return new ControlRhythmResult(new ControlRhythm(DayType, best), driver.FieldId, null, false);
            }
        }

        if (weekly.Count > 0)
        {
            var best = weekly.Min(w => w.Every);
            var driver = weekly.First(w => w.Every == best).Field;
            return new ControlRhythmResult(new ControlRhythm(WeekType, best), driver.FieldId, null, false);
        }

        if (monthly.Count > 0)
        {
            var best = monthly.Min(m => m.Every);
            var driver = monthly.First(m => m.Every == best).Field;
            var rhythm = best == 12
                ? new ControlRhythm(YearType, 1)
                : new ControlRhythm(MonthType, best);
            return new ControlRhythmResult(rhythm, driver.FieldId, null, false);
        }

        // Only "Altid" fields are left: they do not set a rhythm, so the set's fallback decides.
        var fallback = fallbackRepeatType.HasValue && fallbackRepeatEvery.HasValue
            ? new ControlRhythm(fallbackRepeatType.Value, fallbackRepeatEvery.Value)
            : new ControlRhythm(MonthType, 1);
        return new ControlRhythmResult(fallback, null, null, true);
    }
}
