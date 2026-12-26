#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Ejendomme › Opsætning" (R5, E7): the live properties × the open area types. A cell counts the open, top-level
/// areas of the type on the property (<see cref="TopLevelOpen"/>). A top-level area of a closed type is counted nowhere:
/// its type is no column, and it is not "uden type". "+n uden type" counts every other open area: those without a type
/// and those below another area, whatever their type. Read only.
/// </summary>
public sealed class AreaMatrixService(BackendConfigurationPnDbContext db)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The most properties on one page, and the page size without one.</summary>
    public const int MaxPageSize = 200;

    /// <summary>
    /// The open areas (<see cref="SharedAreaStore.LiveAndOpen(BackendConfigurationPnDbContext, LocationModule?)"/>)
    /// that are top level, the property root aside: an area whose parent is none, the property root, or not open
    /// (removed or closed), as the area tree puts it at the top (SharedLocationService.GetTreeAsync).
    /// A matrix cell is these areas of one type on one property, so a write that checks a cell's count (N3) reads it
    /// here.
    /// </summary>
    public static IQueryable<PropertyLocation> TopLevelOpen(BackendConfigurationPnDbContext db) =>
        OpenAreas(db).Where(x => x.ParentId == null || !OpenAreas(db).Any(p => p.Id == x.ParentId));

    /// <param name="search">Part of the name, address, CHR or CVR; empty for every property.</param>
    /// <param name="page">From 0; a negative page is the first.</param>
    /// <param name="pageSize">1 to <see cref="MaxPageSize"/>; outside that, the nearest.</param>
    public async Task<OperationDataResult<AreaMatrixModel>> GetAsync(string? search, int page, int pageSize,
        CancellationToken ct = default)
    {
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        page = Math.Max(page, 0);

        var types = await db.AreaTypes.AsNoTracking()
            .Where(x => x.WorkflowState != Removed && x.ClosedAt == null)
            .OrderBy(x => x.Kind).ThenBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new AreaMatrixTypeModel
            {
                Id = x.Id, Name = x.Name, Kind = x.Kind, Color = x.Color, SortOrder = x.SortOrder
            })
            .ToListAsync(ct).ConfigureAwait(false);

        var properties = db.Properties.AsNoTracking().Where(x => x.WorkflowState != Removed);
        var term = search?.Trim();
        if (!string.IsNullOrEmpty(term))
        {
            properties = properties.Where(x => x.Name.Contains(term) || x.Address.Contains(term)
                                               || x.CHR.Contains(term) || x.CVR.Contains(term));
        }

        var total = await properties.CountAsync(ct).ConfigureAwait(false);
        var rows = await properties.OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Skip(page * pageSize).Take(pageSize)
            .Select(x => new AreaMatrixRowModel { PropertyId = x.Id, Name = x.Name, Address = x.Address })
            .ToListAsync(ct).ConfigureAwait(false);

        var ids = rows.Select(x => x.PropertyId).ToList();
        // Every type, closed ones too: a closed type's top-level areas are no cell, and not "uden type" either.
        var typed = await TopLevelOpen(db).AsNoTracking()
            .Where(x => ids.Contains(x.PropertyId) && x.AreaTypeId != null)
            .GroupBy(x => new { x.PropertyId, AreaTypeId = x.AreaTypeId!.Value })
            .Select(g => new { g.Key.PropertyId, g.Key.AreaTypeId, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);
        var openCountByProperty = await OpenAreas(db).AsNoTracking()
            .Where(x => ids.Contains(x.PropertyId))
            .GroupBy(x => x.PropertyId)
            .Select(g => new { PropertyId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PropertyId, x => x.Count, ct).ConfigureAwait(false);

        var columns = types.Select(x => x.Id).ToHashSet();
        var typedOf = typed.ToLookup(x => x.PropertyId);
        foreach (var row in rows)
        {
            var typedInRow = typedOf[row.PropertyId].ToList();
            row.Cells = typedInRow.Where(x => columns.Contains(x.AreaTypeId)).ToDictionary(x => x.AreaTypeId, x => x.Count);
            row.UntypedCount = openCountByProperty.GetValueOrDefault(row.PropertyId) - typedInRow.Sum(x => x.Count);
        }

        return new OperationDataResult<AreaMatrixModel>(true,
            new AreaMatrixModel { Types = types, Rows = rows, Total = total });
    }

    /// <summary>
    /// The areas the cell (property, type) counts (<see cref="TopLevelOpen"/>), by sort order, name and id: the cell
    /// dialog of "Godkend og overfør" (N3) lists them. Empty for an unknown property or type.
    /// </summary>
    public async Task<OperationDataResult<List<AreaMatrixCellAreaModel>>> CellAreasAsync(int propertyId, int typeId,
        CancellationToken ct = default)
    {
        var areas = await CellAreas(db, propertyId, typeId).ToListAsync(ct).ConfigureAwait(false);
        return new OperationDataResult<List<AreaMatrixCellAreaModel>>(true, areas);
    }

    /// <summary>The areas of one cell (<see cref="TopLevelOpen"/>), by sort order, name and id.</summary>
    internal static IQueryable<AreaMatrixCellAreaModel> CellAreas(BackendConfigurationPnDbContext db, int propertyId,
        int typeId) =>
        TopLevelOpen(db).AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.AreaTypeId == typeId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new AreaMatrixCellAreaModel { Id = x.Id, Name = x.Name });

    /// <summary>The open areas on the live properties, the property roots aside.</summary>
    private static IQueryable<PropertyLocation> OpenAreas(BackendConfigurationPnDbContext db) =>
        SharedAreaStore.LiveAndOpen(db).Where(x => x.Kind != PropertyLocationKind.PropertyRoot);
}
