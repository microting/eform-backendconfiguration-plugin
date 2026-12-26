#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ChemicalInventoryService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Adhoc on the shared areas (6c, p6s4). Adhoc keeps its own <see cref="AdhocArea"/> rows as the truth, and each
/// shared area used in Adhoc has one, its twin, linked through <see cref="AdhocAreaPlace"/>. A task's AreaId is the
/// twin's id, so ids and shapes stay. Only code that runs while the shared-areas switch is on calls this.
/// </summary>
public static class AdhocTwins
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int SortStep = 1024;

    /// <summary>The live links.</summary>
    public static IQueryable<AdhocAreaPlace> LiveLinks(BackendConfigurationPnDbContext db) =>
        db.AdhocAreaPlaces.Where(x => x.WorkflowState != Removed);

    /// <summary>The live twin of the area, or null.</summary>
    public static Task<AdhocArea?> TwinOfAsync(BackendConfigurationPnDbContext db, int areaId,
        CancellationToken ct = default) =>
        LiveLinks(db).Where(x => x.PropertyLocationId == areaId)
            .Join(db.AdhocAreas.Where(a => a.WorkflowState != Removed), l => l.AdhocAreaId, a => a.Id, (l, a) => a)
            .FirstOrDefaultAsync(ct)!;

    /// <summary>The live shared area the Adhoc area is the twin of, or null (an ordinary Adhoc area).</summary>
    public static Task<PropertyLocation?> AreaOfAsync(BackendConfigurationPnDbContext db, int adhocAreaId,
        CancellationToken ct = default) =>
        LiveLinks(db).Where(x => x.AdhocAreaId == adhocAreaId)
            .Join(db.PropertyLocations.Where(a => a.WorkflowState != Removed), l => l.PropertyLocationId,
                a => a.Id, (l, a) => a)
            .FirstOrDefaultAsync(ct)!;

    /// <summary>
    /// The twin of a live area that Adhoc now uses: the linked one when it is live; else a live Adhoc area of the
    /// property with the area's name and no live link (same name, same area); else a new one. Returns its id.
    /// </summary>
    public static async Task<int> EnsureTwinAsync(BackendConfigurationPnDbContext db, PropertyLocation area,
        CancellationToken ct = default)
    {
        if (await TwinOfAsync(db, area.Id, ct).ConfigureAwait(false) is { } linked)
        {
            return linked.Id;
        }

        var linkedIds = LiveLinks(db).Select(l => l.AdhocAreaId);
        var candidates = await db.AdhocAreas
            .Where(a => a.PropertyId == area.PropertyId && a.WorkflowState != Removed && !linkedIds.Contains(a.Id))
            .ToListAsync(ct).ConfigureAwait(false);
        var twin = candidates.OrderBy(a => a.Id).FirstOrDefault(a => SharedAreaStore.SameName(a.Name, area.Name));
        if (twin is null)
        {
            twin = new AdhocArea { PropertyId = area.PropertyId, Name = area.Name };
            await twin.Create(db).ConfigureAwait(false);
        }

        await LinkAsync(db, twin.Id, area.Id, ct).ConfigureAwait(false);
        return twin.Id;
    }

    /// <summary>
    /// Links the Adhoc area to the shared area. A link row of either one, removed or live, is reused (both keys are
    /// unique): it is pointed at the pair and revived.
    /// </summary>
    public static async Task LinkAsync(BackendConfigurationPnDbContext db, int adhocAreaId, int areaId,
        CancellationToken ct = default)
    {
        var rows = await db.AdhocAreaPlaces
            .Where(x => x.AdhocAreaId == adhocAreaId || x.PropertyLocationId == areaId)
            .OrderBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        // A live link whose twin Adhoc deleted while the switch was off is dead: it is removed, then reused.
        foreach (var dead in rows.Where(x => x.WorkflowState != Removed && x.AdhocAreaId != adhocAreaId))
        {
            if (!await db.AdhocAreas.AnyAsync(a => a.Id == dead.AdhocAreaId && a.WorkflowState != Removed, ct)
                    .ConfigureAwait(false))
            {
                await dead.Delete(db).ConfigureAwait(false);
            }
        }

        if (rows.Count == 0)
        {
            await new AdhocAreaPlace { AdhocAreaId = adhocAreaId, PropertyLocationId = areaId }.Create(db)
                .ConfigureAwait(false);
            return;
        }

        if (rows.Count > 1 && rows.Any(x => x.WorkflowState != Removed))
        {
            throw AlreadyLinked(adhocAreaId, areaId);
        }

        var row = rows[0];
        if (rows.Count > 1)
        {
            // Two removed links, one per key: the second, dead row is dropped so the first can take both keys (its
            // history stays in the Versions table, which has no foreign key to it).
            db.AdhocAreaPlaces.Remove(rows[1]);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        if (row.AdhocAreaId == adhocAreaId && row.PropertyLocationId == areaId && row.WorkflowState != Removed)
        {
            return;
        }

        if (row.WorkflowState != Removed)
        {
            throw AlreadyLinked(adhocAreaId, areaId);
        }

        row.AdhocAreaId = adhocAreaId;
        row.PropertyLocationId = areaId;
        row.WorkflowState = Constants.WorkflowStates.Created;
        await row.Update(db).ConfigureAwait(false);
    }

    /// <summary>True while a task that is not deleted (open, done or archived) points at a twin of the areas.</summary>
    public static async Task<bool> HaveTasksAsync(BackendConfigurationPnDbContext db, IReadOnlyCollection<int> areaIds,
        CancellationToken ct = default)
    {
        if (areaIds.Count == 0)
        {
            return false;
        }

        var ids = areaIds.ToList();
        var twins = LiveLinks(db).Where(l => ids.Contains(l.PropertyLocationId)).Select(l => l.AdhocAreaId);
        return await db.AdhocTasks.AnyAsync(t => t.AreaId != null && twins.Contains(t.AreaId.Value)
                                                 && t.WorkflowState != Removed, ct).ConfigureAwait(false);
    }

    /// <summary>Adhoc leaves the areas: their links and twins are removed (soft); tasks keep their AreaId.</summary>
    public static async Task RemoveAsync(BackendConfigurationPnDbContext db, IReadOnlyCollection<int> areaIds,
        CancellationToken ct = default)
    {
        var ids = areaIds.ToList();
        foreach (var link in await LiveLinks(db).Where(l => ids.Contains(l.PropertyLocationId))
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            var twin = await db.AdhocAreas.FirstOrDefaultAsync(a => a.Id == link.AdhocAreaId && a.WorkflowState != Removed,
                ct).ConfigureAwait(false);
            if (twin is not null)
            {
                await twin.Delete(db).ConfigureAwait(false);
            }

            await link.Delete(db).ConfigureAwait(false);
        }
    }

    /// <summary>The twin takes the area's new name (a rename in "Områder").</summary>
    public static async Task RenameAsync(BackendConfigurationPnDbContext db, int areaId, string name,
        CancellationToken ct = default)
    {
        if (await TwinOfAsync(db, areaId, ct).ConfigureAwait(false) is { } twin && twin.Name != name)
        {
            var tracked = await db.AdhocAreas.SingleAsync(a => a.Id == twin.Id, ct).ConfigureAwait(false);
            tracked.Name = name;
            await tracked.Update(db).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The picker while the switch is on: the twins of the live, open areas used in Adhoc, in tree order (parents
    /// first, then sort order and name), named by their path ("Stald 1 › Rum"); then the property's live Adhoc areas
    /// that have no live link, by name. A twin whose area is closed, unticked or removed is not offered.
    /// </summary>
    public static async Task<List<(int Id, string Name)>> PickerAsync(BackendConfigurationPnDbContext db,
        int propertyId, CancellationToken ct = default)
    {
        var used = await SharedAreaStore.LiveAndOpen(db, propertyId, LocationModule.Adhoc)
            .Where(a => a.Kind != PropertyLocationKind.PropertyRoot)
            .Select(a => new { a.Id, a.ParentId, a.SortOrder, a.Name })
            .ToListAsync(ct).ConfigureAwait(false);
        var usedIds = used.Select(a => a.Id).ToList();
        var twins = await LiveLinks(db).Where(l => usedIds.Contains(l.PropertyLocationId))
            .Join(db.AdhocAreas.Where(a => a.WorkflowState != Removed && a.PropertyId == propertyId),
                l => l.AdhocAreaId, a => a.Id, (l, a) => new { l.PropertyLocationId, TwinId = a.Id })
            .ToDictionaryAsync(x => x.PropertyLocationId, x => x.TwinId, ct).ConfigureAwait(false);
        var paths = await ChemicalPlaces.PathsAsync(db, [propertyId], ct).ConfigureAwait(false);

        var children = used.ToLookup(a => used.Any(p => p.Id == a.ParentId) ? a.ParentId : null);
        var result = new List<(int Id, string Name)>();
        void Walk(int? parentId)
        {
            foreach (var area in children[parentId].OrderBy(a => a.SortOrder)
                         .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Id))
            {
                if (twins.TryGetValue(area.Id, out var twinId))
                {
                    result.Add((twinId, paths.GetValueOrDefault(area.Id, area.Name)));
                }

                Walk(area.Id);
            }
        }

        Walk(null);

        var anyLink = LiveLinks(db).Select(l => l.AdhocAreaId);
        var unlinked = await db.AdhocAreas
            .Where(a => a.PropertyId == propertyId && a.WorkflowState != Removed && !anyLink.Contains(a.Id))
            .OrderBy(a => a.Name)
            .Select(a => new { a.Id, a.Name })
            .ToListAsync(ct).ConfigureAwait(false);
        result.AddRange(unlinked.Select(a => (a.Id, a.Name)));
        return result;
    }

    /// <summary>A new top-level room at the end of its siblings (the kind of areas made by Adhoc, spec §2).</summary>
    public static async Task<PropertyLocation> CreateRoomAsync(BackendConfigurationPnDbContext db, int propertyId,
        string name, CancellationToken ct = default)
    {
        var last = await db.PropertyLocations
            .Where(x => x.PropertyId == propertyId && x.ParentId == null && x.WorkflowState != Removed
                        && x.Kind != PropertyLocationKind.PropertyRoot)
            .MaxAsync(x => (int?)x.SortOrder, ct).ConfigureAwait(false);
        var area = new PropertyLocation
        {
            PropertyId = propertyId, Kind = PropertyLocationKind.Room, Name = name, SortOrder = (last ?? 0) + SortStep
        };
        await area.Create(db).ConfigureAwait(false);
        return area;
    }

    private static InvalidOperationException AlreadyLinked(int adhocAreaId, int areaId) =>
        new($"Adhoc area {adhocAreaId} or area {areaId} is already linked to another area.");
}
