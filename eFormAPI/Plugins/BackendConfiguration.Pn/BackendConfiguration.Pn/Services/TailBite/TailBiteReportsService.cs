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
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>The reports on the tail-bite Reports tab, one method per report card. Every report is for a tail-bite manager of the property.</summary>
public interface ITailBiteReportsService
{
    /// <summary>The <paramref name="months"/> (1..36) before today in Copenhagen: how often each risk factor was answered yes.</summary>
    Task<TailBiteFactorReport> FactorsAsync(int callerSiteId, int propertyId, int months);

    /// <summary>The <paramref name="months"/> (1..36) before today in Copenhagen: per action type, days to the next bite in the same pen.</summary>
    Task<TailBiteActionEffectReport> ActionEffectAsync(int callerSiteId, int propertyId, int months);

    /// <summary>"Compare properties": the last <paramref name="weeks"/> (4..52) Copenhagen weeks of every property the caller manages.</summary>
    Task<TailBiteCompareReport> CompareAsync(int callerSiteId, int weeks);
}

public partial class TailBiteReportsService(BackendConfigurationPnDbContext db, ITailBiteAccess access, TimeProvider clock) : ITailBiteReportsService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int MaxMonths = 36;

    public async Task<TailBiteFactorReport> FactorsAsync(int callerSiteId, int propertyId, int months)
    {
        var (from, now) = await WindowAsync(callerSiteId, propertyId, months);
        // A query, not a list: counted here and reused below as a subquery.
        var outbreakIds = db.TailBiteOutbreaks
            .Where(o => o.PropertyId == propertyId && o.WorkflowState != Removed && o.OpenedAt >= from)
            .Select(o => o.Id);
        var outbreakCount = await outbreakIds.CountAsync();
        // One live assessment per outbreak; DistinctBy guards the counts should a second one ever exist.
        var answers = (await db.TailBiteRiskAssessments.AsNoTracking()
                .Where(a => a.WorkflowState != Removed && outbreakIds.Contains(a.OutbreakId))
                .OrderBy(a => a.Id)
                .ToListAsync())
            .DistinctBy(a => a.OutbreakId)
            .Select(a => FactorAnswers.FromAssessment(a).ToDictionary())
            .ToList();

        var factors = Enum.GetValues<TailBiteFactor>()
            .Select(f => new TailBiteFactorCount(f, answers.Count(a => a[f])))
            .OrderByDescending(f => f.Yes) // stable: a tie keeps the factor order
            .ToList();
        return new TailBiteFactorReport(from, now, outbreakCount, answers.Count, outbreakCount - answers.Count, factors);
    }

    /// <summary>Checks the months and the caller, then the report period: <paramref name="months"/> back from Copenhagen midnight today, up to now (both UTC).</summary>
    private async Task<(DateTime From, DateTime Now)> WindowAsync(int callerSiteId, int propertyId, int months)
    {
        if (months is < 1 or > MaxMonths) throw new TailBiteValidationException($"Months must be between 1 and {MaxMonths}.");
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        var now = clock.GetUtcNow().UtcDateTime;
        var today = ComplianceFutureTaskGuard.TodayInCopenhagen(now);
        return (ComplianceFutureTaskGuard.UtcFromCopenhagen(today.AddMonths(-months)), now); // Utc kind
    }

    public async Task<TailBiteActionEffectReport> ActionEffectAsync(int callerSiteId, int propertyId, int months)
    {
        // `start`, not `from`: inside a query expression `from` begins a clause.
        var (start, now) = await WindowAsync(callerSiteId, propertyId, months);

        var windowRegistrations = db.TailBiteRegistrations
            .Where(r => r.PropertyId == propertyId && r.EffectiveAt >= start && r.EffectiveAt <= now);

        // The property's counted rows from the window start up to now: the action rows and every candidate next bite.
        var rows = await CountedRowsOf(windowRegistrations)
            .Select(x => new
            {
                x.Registration.Id, LocationId = x.Row.PropertyLocationId, x.Registration.EffectiveAt,
                Bitten = x.Row.MinorCount + x.Row.SevereCount > 0
            })
            .ToListAsync();
        // The live action links of the window's registrations (a join, not an id list: the window can be large).
        var actions = (await (from a in db.TailBiteRegistrationActions.AsNoTracking()
                              join reg in windowRegistrations on a.RegistrationId equals reg.Id
                              where a.WorkflowState != Removed
                              select new { a.RegistrationId, a.ActionTypeId })
                .ToListAsync())
            .ToLookup(a => a.RegistrationId, a => a.ActionTypeId);
        if (actions.Count == 0) return new TailBiteActionEffectReport(start, now, []); // nothing to report

        // Per pen, the times of its bites in order; the next bite after a row is the first strictly later one, so the
        // row's own registration (same EffectiveAt) never counts as its next bite.
        var bites = rows.Where(r => r.Bitten).GroupBy(r => r.LocationId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.EffectiveAt).Order().ToList());
        var days = rows.SelectMany(r => actions[r.Id].Distinct().Select(typeId => (TypeId: typeId, Days: DaysToNextBite(bites, r.LocationId, r.EffectiveAt))))
            .ToLookup(x => x.TypeId, x => x.Days);

        // Names for every type used, deleted ones included.
        var typeIds = days.Select(g => g.Key).ToList();
        var types = await db.TailBiteActionTypes.AsNoTracking()
            .Where(t => t.PropertyId == propertyId && typeIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Name, Deleted = t.WorkflowState == Removed })
            .ToListAsync();
        var effects = types
            .Select(t =>
            {
                var used = days[t.Id].ToList();
                var bitten = used.Where(d => d.HasValue).Select(d => d!.Value).ToList();
                return new TailBiteActionEffect(t.Id, t.Name, t.Deleted, used.Count, Median(bitten), used.Count - bitten.Count);
            })
            .OrderByDescending(e => e.Used).ThenBy(e => e.Name).ThenBy(e => e.ActionTypeId)
            .ToList();
        return new TailBiteActionEffectReport(start, now, effects);
    }

    // Whole days (elapsed time floored) to the pen's first bite strictly after the given time; null when it was not bitten again.
    private static int? DaysToNextBite(Dictionary<int, List<DateTime>> bites, int locationId, DateTime after)
    {
        if (!bites.TryGetValue(locationId, out var times)) return null;
        foreach (var t in times)
        {
            if (t > after) return (int)Math.Floor((t - after).TotalDays);
        }
        return null;
    }

    // The median of the values in any order; null when there are none. Shared by ActionEffectAsync and CompareAsync.
    private static double? Median(IEnumerable<int> values)
    {
        var sorted = values.Order().ToList();
        if (sorted.Count == 0) return null;
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    // A registration query's counted rows. OutbreakId is unused: the join type is built only to reuse the Counted() rule.
    private IQueryable<OutbreakRowJoin> CountedRowsOf(IQueryable<TailBiteRegistration> registrations)
        => (from row in db.TailBiteRegistrationLocations.AsNoTracking()
            join reg in registrations on row.RegistrationId equals reg.Id
            select new OutbreakRowJoin { OutbreakId = 0, Row = row, Registration = reg })
            .Counted();
}
