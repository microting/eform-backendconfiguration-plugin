#nullable enable

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using SharedAreas;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>A live Kemi place: its area and its Kemi details row (both tracked when read so).</summary>
public sealed class ChemicalPlaceRow
{
    public PropertyLocation Area { get; init; } = null!;

    public ChemicalPlaceDetail Detail { get; init; } = null!;
}

/// <summary>
/// Kemi's places on the shared areas (R15 spec §2). A Kemi place is a live, open area that Kemi uses
/// (<see cref="SharedAreaStore.LiveAndOpen(BackendConfigurationPnDbContext, LocationModule?)"/>) with a live
/// <see cref="ChemicalPlaceDetail"/> row. Its id is the area id and its name the area's name; its path is the names from
/// the top-level area down. Every Kemi list and picker reads through here, so an area event in "Områder" needs no
/// Kemi write.
/// </summary>
public static class ChemicalPlaces
{
    public const string PathSeparator = " › ";

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The live places, on one property or on all, in Kemi's order.</summary>
    public static IQueryable<ChemicalPlaceRow> Live(BackendConfigurationPnDbContext db, int? propertyId = null) =>
        from area in propertyId is { } id
            ? SharedAreaStore.LiveAndOpen(db, id, LocationModule.Chemicals)
            : SharedAreaStore.LiveAndOpen(db, LocationModule.Chemicals)
        join detail in db.ChemicalPlaceDetails on area.Id equals detail.PropertyLocationId
        where detail.WorkflowState != Removed && area.Kind != PropertyLocationKind.PropertyRoot
        orderby detail.SortOrder, area.Id
        select new ChemicalPlaceRow { Area = area, Detail = detail };

    /// <summary>
    /// The one way a details row comes into being: created, or the removed one revived (one row per area, ever), at
    /// the end of the property's order. A revived row keeps its description and photo; a live row is left alone.
    /// </summary>
    public static async Task<ChemicalPlaceDetail> AddAsync(BackendConfigurationPnDbContext db, int areaId, int userId,
        CancellationToken ct = default)
    {
        var detail = await db.ChemicalPlaceDetails.FirstOrDefaultAsync(x => x.PropertyLocationId == areaId, ct)
            .ConfigureAwait(false);
        if (detail is { WorkflowState: not Removed })
        {
            return detail;
        }

        var propertyId = await db.PropertyLocations.Where(x => x.Id == areaId).Select(x => x.PropertyId)
            .SingleAsync(ct).ConfigureAwait(false);
        var last = await (from d in db.ChemicalPlaceDetails
                join a in db.PropertyLocations on d.PropertyLocationId equals a.Id
                where a.PropertyId == propertyId && d.WorkflowState != Removed
                select (int?)d.SortOrder)
            .MaxAsync(ct).ConfigureAwait(false);
        var sortOrder = (last ?? 0) + 1;
        if (detail is null)
        {
            detail = new ChemicalPlaceDetail
            {
                PropertyLocationId = areaId, SortOrder = sortOrder, CreatedByUserId = userId, UpdatedByUserId = userId,
            };
            await detail.Create(db).ConfigureAwait(false);
            return detail;
        }

        detail.WorkflowState = Constants.WorkflowStates.Created;
        detail.SortOrder = sortOrder;
        detail.UpdatedByUserId = userId;
        await detail.Update(db).ConfigureAwait(false);
        return detail;
    }

    /// <summary>Removes the area's live details row, if any (the row and its photo stay for a later revive).</summary>
    public static async Task RemoveAsync(BackendConfigurationPnDbContext db, int areaId, int userId,
        CancellationToken ct = default)
    {
        var detail = await db.ChemicalPlaceDetails
            .FirstOrDefaultAsync(x => x.PropertyLocationId == areaId && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);
        if (detail is not null)
        {
            detail.UpdatedByUserId = userId;
            await detail.Delete(db).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Every place the properties ever had (every details row), live or not, with its path and "also used in", in
    /// Kemi's order. A place is <see cref="ChemicalLocationModel.Archived"/> when it left Kemi: its details or Kemi
    /// row is removed, or its area is closed, removed or on a removed property. Its <c>UpdatedAt</c> is the newest
    /// change on its details row, its Kemi row, its area or any area above it (a rename above changes the path), so a
    /// delta sync sends it again. Three reads in all, whatever the number of places.
    /// </summary>
    public static async Task<List<ChemicalLocationModel>> LoadAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> propertyIds, CancellationToken ct = default)
    {
        var ids = propertyIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var areas = await db.PropertyLocations.AsNoTracking()
            .Where(a => ids.Contains(a.PropertyId))
            // LiveAndOpen: the predicate of SharedAreaStore.LiveAndOpen, keep the two in step.
            .Select(a => new Area(a.Id, a.ParentId, a.PropertyId, a.Name, a.Kind,
                a.WorkflowState != Removed && a.ClosedAt == null
                && db.Properties.Any(p => p.Id == a.PropertyId && p.WorkflowState != Removed),
                a.UpdatedAt))
            .ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        var areaIds = areas.Keys.ToList();
        var details = await db.ChemicalPlaceDetails.AsNoTracking()
            .Where(d => areaIds.Contains(d.PropertyLocationId))
            .ToListAsync(ct).ConfigureAwait(false);
        var placeIds = details.Select(d => d.PropertyLocationId).ToList();
        var modules = (await db.PropertyLocationModules.AsNoTracking()
                .Where(m => placeIds.Contains(m.PropertyLocationId))
                .Select(m => new { m.PropertyLocationId, m.Module, Live = m.WorkflowState != Removed, m.UpdatedAt })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(m => m.PropertyLocationId);

        return details.Select(detail =>
            {
                var area = areas[detail.PropertyLocationId];
                var own = modules[area.Id].ToList();
                var kemi = own.FirstOrDefault(m => m.Module == LocationModule.Chemicals);
                var chain = Ancestry(areas, area).ToList();
                var changedAt = chain.Select(a => a.UpdatedAt)
                    .Append(detail.UpdatedAt).Append(kemi?.UpdatedAt)
                    .Max() ?? detail.CreatedAt;
                var archived = detail.WorkflowState == Removed || kemi is not { Live: true } || !area.LiveAndOpen;
                return new ChemicalLocationModel(
                    area.Id, area.PropertyId, area.Name ?? string.Empty, detail.Description ?? string.Empty,
                    detail.PhotoFileName ?? string.Empty, detail.SortOrder, archived,
                    DateTime.SpecifyKind(changedAt, DateTimeKind.Utc),
                    PathOf(chain),
                    own.Where(m => m.Live && m.Module != LocationModule.Chemicals).Select(m => m.Module).Order().ToList());
            })
            .OrderBy(l => l.PropertyId).ThenBy(l => l.SortOrder).ThenBy(l => l.Id)
            .ToList();
    }

    /// <summary><see cref="LoadAsync"/> for one place, live or not; null when the area has no details row.</summary>
    public static async Task<ChemicalLocationModel?> LoadOneAsync(BackendConfigurationPnDbContext db, int areaId,
        CancellationToken ct = default)
    {
        var propertyId = await db.PropertyLocations.AsNoTracking().Where(a => a.Id == areaId)
            .Select(a => (int?)a.PropertyId).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return propertyId is { } id
            ? (await LoadAsync(db, [id], ct).ConfigureAwait(false)).FirstOrDefault(l => l.Id == areaId)
            : null;
    }

    /// <summary>
    /// The paths of the areas ("Stald 1 › Kemirum"; a top-level area's is its name), read in one query per property
    /// set. Any area state: an old placement keeps its place's path in history and reports.
    /// </summary>
    public static async Task<Dictionary<int, string>> PathsAsync(BackendConfigurationPnDbContext db,
        IReadOnlyCollection<int> propertyIds, CancellationToken ct = default)
    {
        var ids = propertyIds.Distinct().ToList();
        var areas = await db.PropertyLocations.AsNoTracking()
            .Where(a => ids.Contains(a.PropertyId))
            .Select(a => new Area(a.Id, a.ParentId, a.PropertyId, a.Name, a.Kind, true, a.UpdatedAt))
            .ToDictionaryAsync(a => a.Id, ct).ConfigureAwait(false);
        return areas.Values.ToDictionary(a => a.Id, a => PathOf(Ancestry(areas, a).ToList()));
    }

    /// <summary>The module's Danish name in Kemi's texts ("Området bruges også i …").</summary>
    public static string ModuleName(LocationModule module) => module switch
    {
        LocationModule.Compliance => "Compliance",
        LocationModule.TailBite => "Halebid",
        LocationModule.Chemicals => "Kemi",
        LocationModule.Board => "eBoard",
        LocationModule.Adhoc => "Opgaver",
        LocationModule.TankTasks => "Tankopgaver",
        _ => module.ToString(),
    };

    private sealed record Area(int Id, int? ParentId, int PropertyId, string? Name, PropertyLocationKind Kind,
        bool LiveAndOpen, DateTime? UpdatedAt);

    /// <summary>The area, then each area above it, the property root aside; a cycle is walked once.</summary>
    private static IEnumerable<Area> Ancestry(IReadOnlyDictionary<int, Area> areas, Area area)
    {
        var seen = new HashSet<int>();
        for (Area? at = area; at is not null && seen.Add(at.Id);
             at = at.ParentId is { } parentId ? areas.GetValueOrDefault(parentId) : null)
        {
            if (at.Kind != PropertyLocationKind.PropertyRoot)
            {
                yield return at;
            }
        }
    }

    private static string PathOf(IReadOnlyList<Area> ancestry) =>
        string.Join(PathSeparator, ancestry.Reverse().Select(a => a.Name ?? string.Empty));
}
