/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/


#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microsoft.EntityFrameworkCore;

public partial class TailBiteReportsService
{
    private const int MinWeeks = 4;
    private const int MaxWeeks = 52;

    private sealed record ComparedCount(int Id, int LocationId, int PigCount, DateTime ValidFrom);

    /// <summary>
    /// Unlike the other reports this one is not for one property: it covers every property where the caller is a tail-bite
    /// manager and tail biting is enabled (TailBiteManagedProperties), and is empty, not refused, when there is none.
    /// </summary>
    public async Task<TailBiteCompareReport> CompareAsync(int callerSiteId, int weeks)
    {
        if (weeks is < MinWeeks or > MaxWeeks) throw new TailBiteValidationException($"Weeks must be between {MinWeeks} and {MaxWeeks}.");
        var now = clock.GetUtcNow().UtcDateTime;
        var mondays = TailBiteWeeks.LastWeeks(now, weeks);
        var starts = mondays.Select(TailBiteWeeks.StartUtc).ToList(); // Utc kind
        var periodStart = starts[0];
        var periodEnd = TailBiteWeeks.StartUtc(mondays[^1].AddDays(7)); // the end of the current week
        var propertyIds = await TailBiteManagedProperties.EnabledAsync(db, callerSiteId);
        if (propertyIds.Count == 0) return new TailBiteCompareReport(starts, []);

        var names = await db.Properties.AsNoTracking().Where(p => propertyIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name);
        // Every registration of the period, not only those linked to an outbreak. The join takes the shape of an outbreak's
        // rows (with no outbreak) so that the one counting rule, Counted(), applies.
        var rows = (await (from row in db.TailBiteRegistrationLocations.AsNoTracking()
                           join reg in db.TailBiteRegistrations on row.RegistrationId equals reg.Id
                           where propertyIds.Contains(reg.PropertyId) && reg.EffectiveAt >= periodStart && reg.EffectiveAt < periodEnd
                           select new OutbreakRowJoin { OutbreakId = 0, Row = row, Registration = reg })
                .Counted()
                .Select(x => new
                {
                    x.Registration.PropertyId, x.Registration.EffectiveAt, Bitten = x.Row.MinorCount + x.Row.SevereCount,
                    Severe = x.Row.SevereCount
                })
                .ToListAsync())
            .ToLookup(x => x.PropertyId);
        var outbreaks = (await db.TailBiteOutbreaks.AsNoTracking()
                .Where(o => propertyIds.Contains(o.PropertyId) && o.WorkflowState != Removed && o.OpenedAt >= periodStart && o.OpenedAt < periodEnd)
                .Select(o => new { o.PropertyId, o.OpenedAt, o.ClosedAt })
                .ToListAsync())
            .ToLookup(o => o.PropertyId);
        // Removed locations are loaded too: the rollup leaves them out, and their counts never reach a parent.
        var nodes = (await db.TailBiteLocations.AsNoTracking().Where(l => propertyIds.Contains(l.PropertyId))
                .Select(l => new { l.PropertyId, l.Id, l.ParentId, l.WorkflowState }).ToListAsync())
            .ToLookup(l => l.PropertyId, l => new TailBiteTreeNode(l.Id, l.ParentId, l.WorkflowState == Removed));
        var counts = (await (from o in db.TailBiteOccupancies.AsNoTracking()
                             join l in db.TailBiteLocations on o.LocationId equals l.Id
                             where propertyIds.Contains(l.PropertyId) && o.WorkflowState != Removed && o.ValidFrom < periodEnd
                             select new { l.PropertyId, o.Id, o.LocationId, o.PigCount, o.ValidFrom }).ToListAsync())
            .ToLookup(o => o.PropertyId, o => new ComparedCount(o.Id, o.LocationId, o.PigCount, o.ValidFrom));

        // A week's pig count is the one valid at its end: the start of the next week, or now for the current week.
        var weekEnds = starts.Skip(1).Append(now).ToList();
        var comparisons = propertyIds.Select(id =>
        {
            var propertyRows = rows[id].ToList();
            var bitten = propertyRows.Sum(r => r.Bitten);
            var severe = propertyRows.Sum(r => r.Severe);
            var bittenByWeek = propertyRows.GroupBy(r => TailBiteWeeks.WeekOf(r.EffectiveAt)).ToDictionary(g => g.Key, g => g.Sum(r => r.Bitten));
            var tree = nodes[id].ToList();
            var propertyCounts = counts[id].ToList();
            var pigs = weekEnds.Select(end => PigTotal(tree, propertyCounts, end)).ToList();
            var per100 = Per100PerWeek(mondays, bittenByWeek, pigs);
            var opened = outbreaks[id].ToList();
            var daysToClose = opened.Where(o => o.ClosedAt != null)
                .Select(o => CopenhagenDate(o.ClosedAt!.Value).DayNumber - CopenhagenDate(o.OpenedAt).DayNumber).ToList();
            return new TailBitePropertyComparison(id, names.GetValueOrDefault(id, ""), bitten, severe,
                bitten > 0 ? (double)severe / bitten : null, per100, per100 is null, opened.Count, Median(daysToClose));
        }).OrderBy(p => p.Name).ThenBy(p => p.PropertyId).ToList();
        return new TailBiteCompareReport(starts, comparisons);
    }

    /// <summary>
    /// The property's pig total at <paramref name="end"/> (exclusive): per location the newest count that started before it,
    /// rolled up as the location tree shows it (TailBitePigRollup), summed over the roots that have one; null when none has.
    /// </summary>
    private static int? PigTotal(IReadOnlyList<TailBiteTreeNode> nodes, IEnumerable<ComparedCount> counts, DateTime end)
    {
        var own = counts.Where(c => c.ValidFrom < end)
            .GroupBy(c => c.LocationId)
            .ToDictionary(g => g.Key, g => g.MaxBy(c => (c.ValidFrom, c.Id))!.PigCount);
        var rollup = TailBitePigRollup.Of(nodes, own);
        var rootCounts = nodes.Where(n => !n.Removed && n.ParentId is null)
            .Select(n => rollup.GetValueOrDefault(n.Id)).OfType<TailBitePigCount>().ToList();
        return rootCounts.Count == 0 ? null : rootCounts.Sum(c => c.Count);
    }

    /// <summary>
    /// The mean over the weeks of the week's bitten pigs per 100 pigs, one decimal. A week with no count (null) and one with
    /// 0 pigs are different facts, but neither gives a ratio, so either makes the whole figure null.
    /// </summary>
    private static double? Per100PerWeek(IReadOnlyList<DateOnly> mondays, IReadOnlyDictionary<DateOnly, int> bittenByWeek,
        IReadOnlyList<int?> pigs)
    {
        if (pigs.Any(p => p is null or 0)) return null;
        var perWeek = mondays.Zip(pigs, (monday, count) => 100.0 * bittenByWeek.GetValueOrDefault(monday) / count!.Value);
        return Math.Round(perWeek.Average(), 1, MidpointRounding.AwayFromZero);
    }

    // Outbreak timestamps are stored without a kind and are UTC.
    private static DateOnly CopenhagenDate(DateTime utc) => DateOnly.FromDateTime(ComplianceFutureTaskGuard.CopenhagenTimeOf(utc));

    private static double? Median(IReadOnlyCollection<int> values)
    {
        if (values.Count == 0) return null;
        var sorted = values.Order().ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }
}
