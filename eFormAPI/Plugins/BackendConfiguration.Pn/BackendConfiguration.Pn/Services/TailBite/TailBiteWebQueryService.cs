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
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// Read-only queries for the tail-bite web admin (sub-project 3) that the foundation's services do not answer.
/// Properties and workers are plugin-admin reads (the routes that enable a property and set a manager are too);
/// everything else is checked against the property derived from the entity (spec §7.1), and an id that is
/// missing is refused exactly like a foreign one.
/// </summary>
public interface ITailBiteWebQueryService
{
    Task<IReadOnlyList<TailBitePropertyStatus>> ListPropertiesAsync();
    Task<IReadOnlyList<TailBitePropertyStatus>> ListCallerPropertiesAsync(int callerSiteId);
    Task<IReadOnlyList<TailBiteWorker>> ListWorkersAsync(int propertyId);
    Task<IReadOnlyList<TailBiteAssignableWorker>> ListAssignableWorkersAsync(int callerSiteId, int propertyId);
    Task<IReadOnlyList<RuleDto>> ListRulesAsync(int callerSiteId, int propertyId);
    Task<IReadOnlyList<RuleVersionDto>> RuleHistoryAsync(int callerSiteId, int ruleId);
    Task<IReadOnlyList<OccupancyDto>> CurrentOccupancyAsync(int callerSiteId, int propertyId);
    Task<OutbreakRegistrations> OutbreakRegistrationsAsync(int callerSiteId, int outbreakId);
    Task<RegistrationList> RegistrationsAsync(int callerSiteId, int propertyId, RegistrationListQuery query);
}

public class TailBiteWebQueryService(BackendConfigurationPnDbContext db, ITailBiteAccess access, IGrpcSiteResolver siteResolver,
    TimeProvider clock, ITailBiteOutbreakService outbreaks, ITailBitePhotoQuery photoQuery, ITailBiteSetupService setup)
    : ITailBiteWebQueryService
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? d) => d is { } v ? Utc(v) : null;

    public async Task<IReadOnlyList<TailBitePropertyStatus>> ListPropertiesAsync()
    {
        var enabled = (await db.TailBiteProperties.AsNoTracking().Where(t => t.Enabled).Select(t => t.PropertyId).ToListAsync()).ToHashSet();
        var properties = await db.Properties.AsNoTracking().Where(p => p.WorkflowState != Removed)
            .OrderBy(p => p.Name).ThenBy(p => p.Id).Select(p => new { p.Id, p.Name }).ToListAsync();
        return properties.Select(p => new TailBitePropertyStatus(p.Id, p.Name ?? "", enabled.Contains(p.Id))).ToList();
    }

    // The properties the caller can open in the web admin, and whether they manage tail biting there: the same list the
    // app gets over gRPC (tail biting enabled, the caller an active worker; manager if any of their rows says so).
    public async Task<IReadOnlyList<TailBitePropertyStatus>> ListCallerPropertiesAsync(int callerSiteId)
        => (await setup.ListEnabledPropertiesAsync(callerSiteId))
            .Select(p => new TailBitePropertyStatus(p.PropertyId, p.Name, true, p.IsManager)).ToList();

    public async Task<IReadOnlyList<TailBiteWorker>> ListWorkersAsync(int propertyId)
    {
        var rows = await db.PropertyWorkers.AsNoTracking()
            .Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != Removed)
            .Select(pw => new { pw.Id, pw.WorkerId, pw.TailBiteManager }).ToListAsync();
        var names = await siteResolver.DisplayNamesAsync(rows.Select(r => r.WorkerId));
        return rows.GroupBy(r => r.WorkerId)
            .Select(g => new TailBiteWorker(g.Key, names[g.Key], g.Any(r => r.TailBiteManager),
                g.Select(r => r.Id).Order().ToList()))
            .OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(w => w.SiteId)
            .ToList();
    }

    // The outbreak page's workers, for a tail-bite manager of the property: the same workers and refusal as the app's outbreak
    // ListWorkerSiteIds, with names, plus the resigned ones flagged not assignable (so past responsibles keep their names);
    // no PropertyWorker ids or manager flags.
    public async Task<IReadOnlyList<TailBiteAssignableWorker>> ListAssignableWorkersAsync(int callerSiteId, int propertyId)
    {
        var sites = await outbreaks.ListWorkerSitesAsync(callerSiteId, propertyId);
        var names = await siteResolver.DisplayNamesAsync(sites.Select(s => s.SiteId));
        return sites.Select(s => new TailBiteAssignableWorker(s.SiteId, names[s.SiteId], !s.Resigned))
            .OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(w => w.SiteId)
            .ToList();
    }

    public async Task<IReadOnlyList<RuleDto>> ListRulesAsync(int callerSiteId, int propertyId)
    {
        await RequireWorkerOrNoAccessAsync(callerSiteId, propertyId);
        var rules = await (from r in db.TailBiteRules.AsNoTracking()
                           join l in db.TailBiteLocations on r.LocationId equals l.Id
                           where l.PropertyId == propertyId && r.WorkflowState != Removed && l.WorkflowState != Removed
                           orderby r.Id
                           select r).ToListAsync();
        return rules.Select(r => new RuleDto(r.Id, r.LocationId, r.MinBittenPigs, r.MinSevere, r.WindowDays, r.CountDepth, r.Version,
            Utc(r.UpdatedAt))).ToList();
    }

    // A deleted rule is still readable: a closed outbreak names the rule version that opened it.
    public async Task<IReadOnlyList<RuleVersionDto>> RuleHistoryAsync(int callerSiteId, int ruleId)
    {
        var propertyId = await (from r in db.TailBiteRules
                                join l in db.TailBiteLocations on r.LocationId equals l.Id
                                where r.Id == ruleId
                                select (int?)l.PropertyId).SingleOrDefaultAsync()
                         ?? throw TailBiteForbiddenException.NoAccess();
        await RequireWorkerOrNoAccessAsync(callerSiteId, propertyId);
        // The delete of a rule writes a version row too (WorkflowState removed); it repeats the last settings and is left out.
        var versions = await db.TailBiteRuleVersions.AsNoTracking()
            .Where(v => v.TailBiteRuleId == ruleId && v.WorkflowState != Removed)
            .OrderByDescending(v => v.Version).ThenByDescending(v => v.Id).ToListAsync();
        return versions.Select(v => new RuleVersionDto(v.Version, v.LocationId, v.MinBittenPigs, v.MinSevere, v.WindowDays, v.CountDepth,
            Utc(v.UpdatedAt))).ToList();
    }

    // The count valid now per location: the newest ValidFrom that is not in the future.
    public async Task<IReadOnlyList<OccupancyDto>> CurrentOccupancyAsync(int callerSiteId, int propertyId)
    {
        await RequireWorkerOrNoAccessAsync(callerSiteId, propertyId);
        return (await CurrentOccupancyRecordsAsync(db, propertyId, clock.GetUtcNow().UtcDateTime))
            .Select(o => new OccupancyDto(o.LocationId, o.PigCount, o.Source, Utc(o.ValidFrom)))
            .ToList();
    }

    /// <summary>The current record of each live location, ordered by location id; no caller check (the callers make their own).</summary>
    internal static async Task<IReadOnlyList<TailBiteOccupancy>> CurrentOccupancyRecordsAsync(BackendConfigurationPnDbContext db,
        int propertyId, DateTime nowUtc)
    {
        var rows = await (from o in db.TailBiteOccupancies.AsNoTracking()
                          join l in db.TailBiteLocations on o.LocationId equals l.Id
                          where l.PropertyId == propertyId && l.WorkflowState != Removed && o.WorkflowState != Removed && o.ValidFrom <= nowUtc
                          select o).ToListAsync();
        return rows.GroupBy(o => o.LocationId)
            .Select(g => g.OrderByDescending(o => o.ValidFrom).ThenByDescending(o => o.Id).First())
            .OrderBy(o => o.LocationId)
            .ToList();
    }

    public async Task<OutbreakRegistrations> OutbreakRegistrationsAsync(int callerSiteId, int outbreakId)
    {
        var propertyId = await db.TailBiteOutbreaks.AsNoTracking().Where(o => o.Id == outbreakId && o.WorkflowState != Removed)
                             .Select(o => (int?)o.PropertyId).SingleOrDefaultAsync()
                         ?? throw TailBiteForbiddenException.NoAccess();
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        var rows = await TailBiteOutbreakRows.Of(db, [outbreakId])
            .OrderBy(x => x.Registration.EffectiveAt).ThenBy(x => x.Row.Id).ToListAsync();
        var details = await RegistrationDetailsAsync(propertyId, rows.Select(x => x.Registration).ToList());
        return new OutbreakRegistrations(propertyId, rows.Select(x => new OutbreakRegistrationRow(
            x.Registration.Id, x.Row.Id, x.Row.LocationId, Utc(x.Registration.EffectiveAt), x.Row.MinorCount, x.Row.SevereCount,
            details.ActionTypeIds[x.Registration.Id].Order().ToList(), x.Registration.SiteId, details.Names[x.Registration.SiteId],
            x.Registration.CancelledAt != null, x.Registration.CancelReason,
            details.PhotoCount.GetValueOrDefault(x.Registration.Id))).ToList(), details.ActionTypes, details.Photos);
    }

    private const int MaxPageSize = 200;
    private const int DefaultPeriodDays = 30;

    public async Task<RegistrationList> RegistrationsAsync(int callerSiteId, int propertyId, RegistrationListQuery query)
    {
        await access.RequireEnabledManagerAsync(callerSiteId, propertyId);
        var today = ComplianceFutureTaskGuard.TodayInCopenhagen(clock.GetUtcNow().UtcDateTime);
        var to = query.To?.Date ?? today;
        var from = query.From?.Date ?? to.AddDays(1 - DefaultPeriodDays);
        if (from > to) throw new TailBiteValidationException("The period starts after it ends.");
        var start = ComplianceFutureTaskGuard.UtcFromCopenhagen(from);
        var end = ComplianceFutureTaskGuard.UtcFromCopenhagen(to.AddDays(1));
        var pageSize = Math.Clamp(query.PageSize, 1, MaxPageSize);
        var page = Math.Max(query.Page, 1);

        var registrations = db.TailBiteRegistrations.AsNoTracking()
            .Where(r => r.PropertyId == propertyId && r.WorkflowState != Removed && r.EffectiveAt >= start && r.EffectiveAt < end);
        if (!query.IncludeCancelled) registrations = registrations.Where(r => r.CancelledAt == null);
        if (query.SiteId is { } siteId) registrations = registrations.Where(r => r.SiteId == siteId);
        if (query.LocationId is { } locationId)
        {
            var subtree = await SubtreeAsync(propertyId, locationId);
            registrations = registrations.Where(r => db.TailBiteRegistrationLocations.Any(l =>
                l.RegistrationId == r.Id && l.WorkflowState != Removed && subtree.Contains(l.LocationId)));
        }

        var total = await registrations.CountAsync();
        // One page of registrations first; their rows, links and the rest are loaded for that page only.
        var pageRegistrations = await registrations.OrderByDescending(r => r.EffectiveAt).ThenByDescending(r => r.Id)
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();
        var ids = pageRegistrations.Select(r => r.Id).ToList();
        var rows = (await db.TailBiteRegistrationLocations.AsNoTracking()
                .Where(l => ids.Contains(l.RegistrationId) && l.WorkflowState != Removed)
                .OrderBy(l => l.Id).ToListAsync())
            .ToLookup(l => l.RegistrationId);
        var outbreakIds = (await (from link in db.TailBiteOutbreakLinks.AsNoTracking()
                                  join row in db.TailBiteRegistrationLocations on link.RegistrationLocationId equals row.Id
                                  join o in db.TailBiteOutbreaks on link.OutbreakId equals o.Id
                                  where ids.Contains(row.RegistrationId) && link.WorkflowState != Removed
                                        && row.WorkflowState != Removed && o.WorkflowState != Removed
                                  select new { row.RegistrationId, link.OutbreakId }).Distinct().ToListAsync())
            .ToLookup(x => x.RegistrationId, x => x.OutbreakId);
        var details = await RegistrationDetailsAsync(propertyId, pageRegistrations);

        var items = pageRegistrations.Select(r => new RegistrationListItem(r.Id, Utc(r.EffectiveAt), r.SiteId, details.Names[r.SiteId],
            r.Comment, rows[r.Id].Select(l => new RegistrationListPen(l.LocationId, l.MinorCount, l.SevereCount)).ToList(),
            details.ActionTypeIds[r.Id].Order().ToList(), details.PhotoCount.GetValueOrDefault(r.Id), r.CancelledAt != null,
            r.CancelReason, r.LegacyCaseId != null || rows[r.Id].Any(l => l.CountUnknown), r.LegacyRawText,
            outbreakIds[r.Id].Order().ToList())).ToList();
        return new RegistrationList(total, items, details.ActionTypes, details.Photos);
    }

    // The location and every location below it, removed ones included (a registration on a since-deleted pen is still
    // found through its barn). A location of another property, or none, is refused like a foreign id.
    private async Task<List<int>> SubtreeAsync(int propertyId, int locationId)
    {
        var children = (await db.TailBiteLocations.AsNoTracking().Where(l => l.PropertyId == propertyId)
                .Select(l => new { l.Id, l.ParentId }).ToListAsync())
            .ToLookup(l => l.ParentId, l => l.Id);
        if (!children.SelectMany(g => g).Contains(locationId)) throw TailBiteForbiddenException.NoAccess();
        var subtree = new HashSet<int>();
        var pending = new Stack<int>([locationId]);
        while (pending.TryPop(out var id))
            if (subtree.Add(id))
                foreach (var child in children[id]) pending.Push(child);
        return subtree.ToList();
    }

    private sealed record RegistrationDetails(ILookup<int, int> ActionTypeIds, IReadOnlyList<ActionTypeName> ActionTypes,
        IReadOnlyList<RegistrationPhoto> Photos, IReadOnlyDictionary<int, int> PhotoCount, IReadOnlyDictionary<int, string> Names);

    // What a registration row shows beyond its own columns: its action types (names of deleted types included: the tree lists
    // live types only), its shown photos (the common rule of ITailBitePhotoQuery) and the registering worker's name.
    private async Task<RegistrationDetails> RegistrationDetailsAsync(int propertyId, IReadOnlyCollection<TailBiteRegistration> registrations)
    {
        var registrationIds = registrations.Select(r => r.Id).Distinct().ToList();
        var actionTypes = (await db.TailBiteRegistrationActions.AsNoTracking()
                .Where(a => registrationIds.Contains(a.RegistrationId) && a.WorkflowState != Removed)
                .Select(a => new { a.RegistrationId, a.ActionTypeId }).ToListAsync())
            .ToLookup(a => a.RegistrationId, a => a.ActionTypeId);
        var actionTypeIds = actionTypes.SelectMany(g => g).Distinct().ToList();
        var actionTypeNames = await db.TailBiteActionTypes.AsNoTracking()
            .Where(a => a.PropertyId == propertyId && actionTypeIds.Contains(a.Id))
            .OrderBy(a => a.Id).Select(a => new ActionTypeName(a.Id, a.Name)).ToListAsync();
        var photos = await photoQuery.ForRegistrationsAsync(registrations);
        var photoCount = photos.GroupBy(p => p.RegistrationId).ToDictionary(g => g.Key, g => g.Count());
        var names = await siteResolver.DisplayNamesAsync(registrations.Select(r => r.SiteId));
        return new RegistrationDetails(actionTypes, actionTypeNames, photos, photoCount, names);
    }

    // "Not a worker on that property" reads exactly like "no such id" (or no such property).
    private async Task RequireWorkerOrNoAccessAsync(int callerSiteId, int propertyId)
    {
        try { await access.RequireWorkerAsync(callerSiteId, propertyId); }
        catch (TailBiteForbiddenException) { throw TailBiteForbiddenException.NoAccess(); }
    }
}
