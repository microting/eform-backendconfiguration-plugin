#nullable enable
namespace BackendConfiguration.Pn.Services.CompliancePropertyCard;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceLocations;
using ComplianceTemplates;
using Infrastructure.Models.CompliancePropertyCard;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using SharedAreas;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The reads of the property card (R6) that no other endpoint has: the header with the structured address, the closed
/// areas with whether "Genåbn" would go through, and the Program summary. The open areas, workers and every write are
/// the existing endpoints'. Read-only.
/// </summary>
public sealed class PropertyCardService(BackendConfigurationPnDbContext db)
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<OperationDataResult<PropertyCardModel>> GetAsync(int propertyId, CancellationToken ct = default)
    {
        var card = await db.Properties.AsNoTracking()
                       .Where(x => x.Id == propertyId && x.WorkflowState != Removed)
                       .Select(x => new PropertyCardModel
                       {
                           Id = x.Id, Name = x.Name, Address = x.Address, Street = x.Street, ZipCode = x.ZipCode,
                           City = x.City, Chr = x.CHR, Cvr = x.CVR, OwnerName = x.OwnerName
                       })
                       .FirstOrDefaultAsync(ct).ConfigureAwait(false)
                   ?? throw PropertyNotFound();
        return new OperationDataResult<PropertyCardModel>(true, card);
    }

    /// <summary>
    /// The property's live, closed areas (the root aside), in tree order: an area follows the closed area above it.
    /// <see cref="PropertyCardClosedAreaModel.ReopenBlockedBy"/> mirrors <see cref="SharedLocationService.ReopenAsync"/>:
    /// the direct parent is closed, else a closed type on the area or on an area below it closed at the same time.
    /// </summary>
    public async Task<OperationDataResult<List<PropertyCardClosedAreaModel>>> GetClosedAreasAsync(int propertyId,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        var areas = await db.PropertyLocations.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.ParentId, x.Name, x.Kind, x.AreaTypeId, x.ClosedAt })
            .ToListAsync(ct).ConfigureAwait(false);
        var closedTypes = (await db.AreaTypes.AsNoTracking()
                // As ReopenAsync reads them: any closed type, removed or not.
                .Where(x => x.ClosedAt != null)
                .Select(x => x.Id).ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();

        var byId = areas.ToDictionary(x => x.Id);
        var children = areas.Where(x => x.ParentId != null).ToLookup(x => x.ParentId!.Value, x => x.Id);
        var closed = areas.Where(x => x.ClosedAt != null && x.Kind != PropertyLocationKind.PropertyRoot).ToList();
        var closedIds = closed.Select(x => x.Id).ToHashSet();

        string? BlockedBy(int id)
        {
            var area = byId[id];
            if (area.ParentId is { } parentId && byId.TryGetValue(parentId, out var parent) && parent.ClosedAt != null)
            {
                return PropertyCardReopenBlock.Parent;
            }

            var reopening = SharedAreaStore.Descendants(children, id).Where(x => byId[x].ClosedAt == area.ClosedAt);
            return reopening.Any(x => byId[x].AreaTypeId is { } typeId && closedTypes.Contains(typeId))
                ? PropertyCardReopenBlock.Type
                : null;
        }

        // Tops: closed areas with no closed area above them in the list. Below each, its closed descendants.
        var rows = new List<PropertyCardClosedAreaModel>();
        var seen = new HashSet<int>();

        void Add(int id)
        {
            if (!seen.Add(id))
            {
                return;
            }

            var area = byId[id];
            rows.Add(new PropertyCardClosedAreaModel
            {
                Id = area.Id, ParentId = area.ParentId, Name = area.Name, Kind = area.Kind,
                AreaTypeId = area.AreaTypeId, ClosedAt = area.ClosedAt!.Value, ReopenBlockedBy = BlockedBy(id)
            });
            foreach (var child in children[id].Where(closedIds.Contains))
            {
                Add(child);
            }
        }

        foreach (var area in closed.Where(x => x.ParentId is not { } p || !closedIds.Contains(p)))
        {
            Add(area.Id);
        }

        // Only a parent cycle (bad data) leaves areas unvisited above; they are listed once, at the end.
        foreach (var area in closed)
        {
            Add(area.Id);
        }

        return new OperationDataResult<List<PropertyCardClosedAreaModel>>(true, rows);
    }

    /// <summary>
    /// Each rollout that covers the property or still holds live controls on it, by name, with its live controls on
    /// the property (not removed, not closed: R3's test); the total counts every live control on the property.
    /// </summary>
    public async Task<OperationDataResult<PropertyCardControlsModel>> GetControlsAsync(int propertyId,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        var live = await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.State != ControlState.Closed && x.WorkflowState != Removed)
            .GroupBy(x => x.ControlRolloutId)
            .Select(g => new { RolloutId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.RolloutId, x => x.Count, ct).ConfigureAwait(false);
        var covering = await db.ControlRolloutProperties.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .Select(x => x.ControlRolloutId)
            .ToListAsync(ct).ConfigureAwait(false);
        var rolloutIds = covering.Concat(live.Keys).Distinct().ToList();

        var rollouts = await db.ControlRollouts.AsNoTracking()
            .Where(x => rolloutIds.Contains(x.Id) && x.WorkflowState != Removed)
            .Select(x => new
            {
                x.Id, x.Name,
                SetName = db.ControlSets.Where(s => s.Id == x.ControlSetId).Select(s => s.Name).FirstOrDefault()
            })
            .ToListAsync(ct).ConfigureAwait(false);

        var model = new PropertyCardControlsModel
        {
            Rollouts = rollouts
                .Select(x => new PropertyCardRolloutModel
                {
                    RolloutId = x.Id, Name = x.Name, ControlSetName = x.SetName ?? "",
                    LiveControlCount = live.GetValueOrDefault(x.Id)
                })
                .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.RolloutId)
                .ToList(),
            LiveControlCount = live.Values.Sum()
        };
        return new OperationDataResult<PropertyCardControlsModel>(true, model);
    }

    private async Task RequirePropertyAsync(int propertyId, CancellationToken ct)
    {
        if (!await db.Properties.AnyAsync(x => x.Id == propertyId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw PropertyNotFound();
        }
    }

    private static ComplianceRequestException PropertyNotFound() =>
        ComplianceRequestException.NotFound(ComplianceLocationErrors.PropertyNotFound);
}
