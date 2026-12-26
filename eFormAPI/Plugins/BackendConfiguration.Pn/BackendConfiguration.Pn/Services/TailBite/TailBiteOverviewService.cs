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
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>The Overblik page of a property: KPIs, a barn/section heat map, the weekly chart and the open outbreaks.</summary>
public interface ITailBiteOverviewService
{
    /// <param name="from">A Copenhagen calendar date (yyyy-MM-dd) in the first week; default 11 weeks before <paramref name="to"/>.</param>
    /// <param name="to">A Copenhagen calendar date (yyyy-MM-dd) in the last week; default this week.</param>
    Task<TailBiteOverview> OverviewAsync(int callerSiteId, int propertyId, string? from, string? to);
}

/// <remarks>
/// For a tail-bite manager of the property (a missing or switched-off property is refused like a foreign one). A fixed
/// handful of queries — the tree, the current pig counts, the counted rows of the period and of the last 7 days in one read
/// (served by the (PropertyId, EffectiveAt) index), the open outbreaks and their open follow-ups — grouped in memory.
/// </remarks>
public class TailBiteOverviewService(BackendConfigurationPnDbContext db, ITailBiteAccess access, TimeProvider clock) : ITailBiteOverviewService
{
    private const int DefaultWeeks = 12;
    private const int MaxWeeks = 53;
    private const string DateFormat = "yyyy-MM-dd";
    private const string Removed = Constants.WorkflowStates.Removed;
    private static readonly TimeSpan Last7Days = TimeSpan.FromDays(7);

    public async Task<TailBiteOverview> OverviewAsync(int callerSiteId, int propertyId, string? from, string? to)
    {
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        var now = clock.GetUtcNow().UtcDateTime;
        var weeks = Weeks(now, from, to);
        var weekIndex = weeks.Select((monday, i) => (monday, i)).ToDictionary(x => x.monday, x => x.i);
        var last7Start = now - Last7Days;

        var locations = await TailBiteAreas.Query(db).Where(l => l.PropertyId == propertyId)
            .Select(l => new { l.Id, l.ParentId, l.Name, l.SortOrder, l.WorkflowState }).ToListAsync();
        var ownCounts = (await TailBiteWebQueryService.CurrentOccupancyRecordsAsync(db, propertyId, now))
            .ToDictionary(o => o.PropertyLocationId, o => o.PigCount);
        var pigs = TailBitePigRollup.Of(locations.Select(l => new TailBiteTreeNode(l.Id, l.ParentId, l.WorkflowState == Removed)), ownCounts);

        // The heat rows: the live barns (depth 1) and sections (depth 2), depth first in the tree's sibling order.
        var liveChildren = locations.Where(l => l.WorkflowState != Removed).ToLookup(l => l.ParentId);
        var heat = new List<HeatRow>();
        void Visit(int? parentId, int depth)
        {
            foreach (var l in liveChildren[parentId].OrderBy(l => l.SortOrder).ThenBy(l => l.Name).ThenBy(l => l.Id))
            {
                if (depth > 0) heat.Add(new HeatRow(l.Id, l.ParentId, l.Name, depth, new int[weeks.Count]));
                if (depth < 2) Visit(l.Id, depth + 1);
            }
        }
        Visit(null, 0);

        // A row counts for every heat row on its location's path to the root, so a pen's row counts for its section and its
        // barn, and a row on a removed location counts for its live ancestors.
        var heatById = heat.ToDictionary(h => h.LocationId);
        var parentOf = locations.ToDictionary(l => l.Id, l => l.ParentId);
        var pathCache = new Dictionary<int, List<HeatRow>>();
        List<HeatRow> HeatPath(int locationId)
        {
            if (pathCache.TryGetValue(locationId, out var cached)) return cached;
            var path = new List<HeatRow>();
            int? id = locationId;
            for (var hops = 0; id is { } current && hops <= locations.Count; hops++, id = parentOf.GetValueOrDefault(current))
                if (heatById.TryGetValue(current, out var row)) path.Add(row);
            return pathCache[locationId] = path;
        }

        // One read for the period's weeks and the last 7 days, whichever reaches further.
        var readFrom = Min(TailBiteWeeks.StartUtc(weeks[0]), last7Start);
        var readTo = Max(TailBiteWeeks.StartUtc(weeks[^1].AddDays(7)), now.AddTicks(1));   // exclusive; the last 7 days end at now
        var rows = await (from reg in db.TailBiteRegistrations.AsNoTracking()
                          join row in db.TailBiteRegistrationLocations on reg.Id equals row.RegistrationId
                          where reg.PropertyId == propertyId && reg.EffectiveAt >= readFrom && reg.EffectiveAt < readTo
                          // Not an outbreak's row: the join type carries the counting rule (TailBiteCounting).
                          select new OutbreakRowJoin { OutbreakId = 0, Row = row, Registration = reg })
            .Counted()
            .Select(x => new { LocationId = x.Row.PropertyLocationId, x.Registration.EffectiveAt, x.Row.MinorCount, x.Row.SevereCount })
            .ToListAsync();

        var weeklyMinor = new int[weeks.Count];
        var weeklySevere = new int[weeks.Count];
        int last7Minor = 0, last7Severe = 0;
        foreach (var r in rows)
        {
            var bitten = r.MinorCount + r.SevereCount;
            var inLast7 = r.EffectiveAt >= last7Start && r.EffectiveAt <= now;
            var inPeriod = weekIndex.TryGetValue(TailBiteWeeks.WeekOf(r.EffectiveAt), out var week);
            if (inLast7) { last7Minor += r.MinorCount; last7Severe += r.SevereCount; }
            if (inPeriod) { weeklyMinor[week] += r.MinorCount; weeklySevere[week] += r.SevereCount; }
            foreach (var h in HeatPath(r.LocationId))
            {
                if (inLast7) h.Last7 += bitten;
                if (inPeriod) h.Weekly[week] += bitten;
            }
        }

        var (outbreaks, openOutbreaks, followUpsOverdue) = await OpenOutbreaksAsync(propertyId, now);
        return new TailBiteOverview(
            weeks.Select(w => new OverviewWeek(Day(w))).ToList(),
            new OverviewKpis(new OverviewLast7(last7Minor, last7Severe), Per100(heat, pigs), openOutbreaks, followUpsOverdue),
            heat.Select(h => new OverviewHeatRow(h.LocationId, h.ParentId, h.Name, h.Depth, h.Weekly, h.Weekly.Sum(),
                pigs.GetValueOrDefault(h.LocationId)?.Count)).ToList(),
            weeks.Select((w, i) => new OverviewWeekCount(Day(w), weeklyMinor[i], weeklySevere[i])).ToList(),
            outbreaks);
    }

    // Bitten pigs of the last 7 days in the barns that have a pig count, per 100 of their pigs.
    private static OverviewPer100 Per100(IEnumerable<HeatRow> heat, IReadOnlyDictionary<int, TailBitePigCount?> pigs)
    {
        var barns = heat.Where(h => h.Depth == 1).ToList();
        var withCount = barns.Select(b => (Barn: b, Pigs: pigs.GetValueOrDefault(b.LocationId)?.Count))
            .Where(x => x.Pigs is not null).ToList();
        var pigSum = withCount.Sum(x => x.Pigs!.Value);
        decimal? value = pigSum == 0
            ? null
            : Math.Round(withCount.Sum(x => x.Barn.Last7) * 100m / pigSum, 1, MidpointRounding.AwayFromZero);
        return new OverviewPer100(value, withCount.Count, barns.Count);
    }

    // The open outbreaks as the outbreak list gives them, with the follow-ups of their open actions.
    private async Task<(IReadOnlyList<OverviewOutbreak> Outbreaks, OverviewOpenOutbreaks Open, OverviewFollowUpsOverdue Overdue)> OpenOutbreaksAsync(
        int propertyId, DateTime now)
    {
        var summaries = await TailBiteOutbreakService.SummariesAsync(db, propertyId, openOnly: true);
        var openIds = summaries.Select(s => s.Id).ToList();
        var followUps = (await (from a in db.TailBiteAssessmentActions.AsNoTracking().Where(TailBiteOutbreakService.IsOpen)
                                join s in db.TailBiteRiskAssessments on a.AssessmentId equals s.Id
                                where openIds.Contains(s.OutbreakId) && a.WorkflowState != Removed && s.WorkflowState != Removed
                                select new { s.OutbreakId, a.FollowUpDate }).ToListAsync())
            .Select(f => (f.OutbreakId, Date: DateOnly.FromDateTime(f.FollowUpDate)))   // a follow-up date is a calendar date
            .ToList();
        var oldestOf = followUps.GroupBy(f => f.OutbreakId).ToDictionary(g => g.Key, g => g.Min(f => f.Date));
        var today = DateOnly.FromDateTime(ComplianceFutureTaskGuard.TodayInCopenhagen(now));
        var overdue = followUps.Where(f => f.Date < today).Select(f => f.Date).ToList();

        var outbreaks = summaries.Select(s => new OverviewOutbreak(
            s with { OpenedAt = DateTime.SpecifyKind(s.OpenedAt, DateTimeKind.Utc) },
            oldestOf.TryGetValue(s.Id, out var oldest) ? Day(oldest) : null)).ToList();
        return (outbreaks,
            new OverviewOpenOutbreaks(summaries.Count, summaries.Count(s => !s.Assessed)),
            new OverviewFollowUpsOverdue(overdue.Count, overdue.Count == 0 ? null : Day(overdue.Min())));
    }

    private static IReadOnlyList<DateOnly> Weeks(DateTime nowUtc, string? from, string? to)
    {
        var last = to is null ? TailBiteWeeks.WeekOf(nowUtc) : TailBiteWeeks.MondayOf(ParseDay(to, nameof(to)));
        var first = from is null ? last.AddDays(-7 * (DefaultWeeks - 1)) : TailBiteWeeks.MondayOf(ParseDay(from, nameof(from)));
        if (first > last) throw new TailBiteValidationException("from must not be after to.");
        var count = (last.DayNumber - first.DayNumber) / 7 + 1;
        if (count > MaxWeeks) throw new TailBiteValidationException($"The range is at most {MaxWeeks} weeks.");
        return Enumerable.Range(0, count).Select(i => first.AddDays(7 * i)).ToList();
    }

    private static DateOnly ParseDay(string value, string name)
        => DateOnly.TryParseExact(value, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
            ? day
            : throw new TailBiteValidationException($"{name} must be a date as {DateFormat}.");

    private static string Day(DateOnly day) => day.ToString(DateFormat, CultureInfo.InvariantCulture);
    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;

    private sealed record HeatRow(int LocationId, int? ParentId, string Name, int Depth, int[] Weekly)
    {
        public int Last7 { get; set; }
    }
}
