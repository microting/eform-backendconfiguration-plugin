#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceLocations;

/// <inheritdoc />
/// <remarks>
/// A "Compliance place" is a live <see cref="PropertyLocation"/> with a live <see cref="LocationModule.Compliance"/>
/// row; another module's places are never listed, edited, used as a parent or expanded. Names are unique among all
/// live siblings, whichever module uses them, because the tree is shared. <paramref name="closeLinks"/> is Task 10's
/// close action; it is optional so the service resolves before Task 10 registers it.
/// </remarks>
public sealed class ComplianceLocationService(
    BackendConfigurationPnDbContext dbContext,
    CloseLinksAtLocation? closeLinks = null) : IComplianceLocationService
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int SortStep = 1024;
    private const int MaxNameLength = 250;

    public async Task<OperationDataResult<List<PropertyLocationModel>>> GetTreeAsync(int propertyId,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        var places = await CompliancePlaces(propertyId).AsNoTracking()
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new PropertyLocationModel
            {
                Id = x.Id, ParentId = x.ParentId, Kind = x.Kind, Name = x.Name, SortOrder = x.SortOrder,
                Modules = x.Modules.Where(m => m.WorkflowState != Removed).OrderBy(m => m.Module)
                    .Select(m => m.Module).ToList()
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var ids = places.Select(x => x.Id).ToList();
        var liveControls = await LiveLinks(ids)
            .GroupBy(x => x.PropertyLocationId!.Value)
            .Select(g => new { PlaceId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.PlaceId, x => x.Count, ct).ConfigureAwait(false);

        var byId = places.ToDictionary(x => x.Id);
        var roots = new List<PropertyLocationModel>();
        foreach (var place in places)
        {
            place.LiveControlCount = liveControls.GetValueOrDefault(place.Id);
            // A Compliance place under a place Compliance does not use has no visible parent; it is shown at the top.
            if (place.ParentId is { } parentId && byId.TryGetValue(parentId, out var parent))
            {
                parent.Children.Add(place);
            }
            else
            {
                roots.Add(place);
            }
        }

        return new OperationDataResult<List<PropertyLocationModel>>(true, roots);
    }

    public async Task<OperationDataResult<int>> CreateAsync(int propertyId, PropertyLocationCreateModel model,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        if (!Enum.IsDefined(model.Kind))
        {
            throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.KindInvalid);
        }

        var name = ValidName(model.Name);
        if (model.ParentId is { } parentId && !await IsCompliancePlaceAsync(propertyId, parentId, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.ParentInvalid);
        }

        await RequireFreeNameAsync(propertyId, model.ParentId, name, exceptId: null, ct).ConfigureAwait(false);
        var sortOrder = await NextSortOrderAsync(propertyId, model.ParentId, ct).ConfigureAwait(false);
        var id = 0;
        await InTransactionAsync(async () =>
        {
            id = await AddPlaceAsync(propertyId, model.ParentId, model.Kind, name, sortOrder).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, id);
    }

    public async Task<OperationResult> UpdateAsync(int id, PropertyLocationUpdateModel model,
        CancellationToken ct = default)
    {
        var place = await LivePlaceAsync(id, ct).ConfigureAwait(false);
        var name = ValidName(model.Name);
        if (model.ParentId != place.ParentId && model.ParentId is { } parentId)
        {
            if (!await IsCompliancePlaceAsync(place.PropertyId, parentId, ct).ConfigureAwait(false)
                || await IsSelfOrBelowAsync(place.PropertyId, parentId, place.Id, ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.ParentInvalid);
            }
        }

        await RequireFreeNameAsync(place.PropertyId, model.ParentId, name, place.Id, ct).ConfigureAwait(false);
        place.ParentId = model.ParentId;
        place.Name = name;
        place.SortOrder = model.SortOrder;
        await place.Update(dbContext).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationResult> DeleteAsync(int id, bool closeControls, CancellationToken ct = default)
    {
        var place = await LivePlaceAsync(id, ct).ConfigureAwait(false);
        var subtree = await SubtreeAsync(place.PropertyId, place.Id, ct).ConfigureAwait(false);
        var withLiveControls = await LiveLinks(subtree)
            .Select(x => x.PropertyLocationId!.Value).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        if (withLiveControls.Count > 0)
        {
            if (!closeControls)
            {
                throw ComplianceRequestException.Conflict(ComplianceLocationErrors.HasLiveControls);
            }

            var close = closeLinks ?? throw new InvalidOperationException(
                "No close action for controls is registered; a place with live controls cannot be deleted yet.");
            // In tree order, the place itself first.
            foreach (var placeId in subtree.Where(withLiveControls.Contains))
            {
                await close(placeId).ConfigureAwait(false);
            }
        }

        await InTransactionAsync(() => SoftDeleteAsync(subtree, ct), ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationDataResult<List<string>>> GetTankNamesAsync(int propertyId,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        return new OperationDataResult<List<string>>(true,
            (await OfferedTankNamesAsync(propertyId, ct).ConfigureAwait(false)).ToList());
    }

    public async Task<OperationDataResult<int>> ImportTanksAsync(int propertyId, List<string> names,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        var offered = await OfferedTankNamesAsync(propertyId, ct).ConfigureAwait(false);
        var wanted = new List<string>();
        foreach (var requested in names ?? [])
        {
            var name = offered.FirstOrDefault(x => SameName(x, requested?.Trim()))
                       ?? throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.TankNotOffered);
            if (!wanted.Any(x => SameName(x, name)))
            {
                await RequireFreeNameAsync(propertyId, null, name, exceptId: null, ct).ConfigureAwait(false);
                wanted.Add(name);
            }
        }

        var sortOrder = await NextSortOrderAsync(propertyId, null, ct).ConfigureAwait(false);
        await InTransactionAsync(async () =>
        {
            for (var i = 0; i < wanted.Count; i++)
            {
                await AddPlaceAsync(propertyId, null, PropertyLocationKind.Outdoor, wanted[i], sortOrder + i * SortStep)
                    .ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, wanted.Count);
    }

    /// <summary>
    /// The live Compliance places of one kind on a property (Task 8 expands <c>AppliesTo</c> with them), in tree
    /// order. Another module's places are never among them.
    /// </summary>
    internal async Task<IReadOnlyList<PropertyLocation>> GetComplianceLocationsAsync(int propertyId,
        PropertyLocationKind kind, CancellationToken ct) =>
        await CompliancePlaces(propertyId).AsNoTracking()
            .Where(x => x.Kind == kind)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);

    // ------------------------------------------------------------------ reads

    private IQueryable<PropertyLocation> CompliancePlaces(int propertyId) =>
        dbContext.PropertyLocations.Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed
            && x.Modules.Any(m => m.Module == LocationModule.Compliance && m.WorkflowState != Removed));

    /// <summary>Live links on the places that are not closed.</summary>
    private IQueryable<ControlTaskLink> LiveLinks(IReadOnlyCollection<int> placeIds) =>
        dbContext.ControlTaskLinks.Where(x => x.PropertyLocationId != null
            && placeIds.Contains(x.PropertyLocationId.Value)
            && x.State != ControlState.Closed && x.WorkflowState != Removed);

    private Task<bool> IsCompliancePlaceAsync(int propertyId, int placeId, CancellationToken ct) =>
        CompliancePlaces(propertyId).AnyAsync(x => x.Id == placeId, ct);

    /// <summary>A live Compliance place (tracked), or 404.</summary>
    private async Task<PropertyLocation> LivePlaceAsync(int id, CancellationToken ct) =>
        await dbContext.PropertyLocations.FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed
                && x.Modules.Any(m => m.Module == LocationModule.Compliance && m.WorkflowState != Removed), ct)
            .ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceLocationErrors.LocationNotFound);

    private async Task RequirePropertyAsync(int propertyId, CancellationToken ct)
    {
        if (!await dbContext.Properties.AnyAsync(x => x.Id == propertyId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceLocationErrors.PropertyNotFound);
        }
    }

    /// <summary>Parent of every live place of the property, whichever module uses it.</summary>
    private Task<Dictionary<int, int?>> ParentsAsync(int propertyId, CancellationToken ct) =>
        dbContext.PropertyLocations.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.Id, x => x.ParentId, ct);

    /// <summary>Whether <paramref name="candidateId"/> is <paramref name="placeId"/> or one of its descendants.</summary>
    private async Task<bool> IsSelfOrBelowAsync(int propertyId, int candidateId, int placeId, CancellationToken ct)
    {
        var parents = await ParentsAsync(propertyId, ct).ConfigureAwait(false);
        var seen = new HashSet<int>();
        for (int? current = candidateId; current is { } id && seen.Add(id); current = parents.GetValueOrDefault(id))
        {
            if (id == placeId)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The place and every live place below it, parents before their children.</summary>
    private async Task<List<int>> SubtreeAsync(int propertyId, int placeId, CancellationToken ct)
    {
        var children = (await ParentsAsync(propertyId, ct).ConfigureAwait(false))
            .Where(x => x.Value != null)
            .ToLookup(x => x.Value!.Value, x => x.Key);
        var order = new List<int> { placeId };
        var seen = new HashSet<int> { placeId };
        for (var i = 0; i < order.Count; i++)
        {
            order.AddRange(children[order[i]].Where(seen.Add));
        }

        return order;
    }

    /// <summary>
    /// The tank names the property's live slurry tanks carry (live area rules of a Type2 area, the first live
    /// translation by language), in the farm's order, without the names of live outdoor Compliance places.
    /// </summary>
    private async Task<IReadOnlyList<string>> OfferedTankNamesAsync(int propertyId, CancellationToken ct)
    {
        var names = await (from rule in dbContext.AreaRules.AsNoTracking()
                           join area in dbContext.Areas on rule.AreaId equals area.Id
                           where rule.PropertyId == propertyId && rule.WorkflowState != Removed
                                 && area.Type == AreaTypesEnum.Type2
                           orderby rule.Id
                           select rule.AreaRuleTranslations
                               .Where(t => t.WorkflowState != Removed && t.Name != null && t.Name != "")
                               .OrderBy(t => t.LanguageId)
                               .Select(t => t.Name)
                               .FirstOrDefault())
            .ToListAsync(ct).ConfigureAwait(false);
        var outdoor = await CompliancePlaces(propertyId).AsNoTracking()
            .Where(x => x.Kind == PropertyLocationKind.Outdoor)
            .Select(x => x.Name)
            .ToListAsync(ct).ConfigureAwait(false);

        var offered = new List<string>();
        foreach (var name in names.Select(x => x?.Trim()))
        {
            if (!string.IsNullOrEmpty(name) && name.Length <= MaxNameLength
                && !outdoor.Any(x => SameName(x, name)) && !offered.Any(x => SameName(x, name)))
            {
                offered.Add(name);
            }
        }

        return offered;
    }

    // ------------------------------------------------------------------ writes

    private async Task<int> AddPlaceAsync(int propertyId, int? parentId, PropertyLocationKind kind, string name,
        int sortOrder)
    {
        var place = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = kind, Name = name, SortOrder = sortOrder
        };
        await place.Create(dbContext).ConfigureAwait(false);
        await new PropertyLocationModule { PropertyLocationId = place.Id, Module = LocationModule.Compliance }
            .Create(dbContext).ConfigureAwait(false);
        return place.Id;
    }

    /// <summary>
    /// Removes the Compliance rows of the places, then, children first, every place that no module uses any more and
    /// that has no place left below it. Another module's rows, and the places they keep, stay.
    /// </summary>
    private async Task SoftDeleteAsync(IReadOnlyList<int> subtree, CancellationToken ct)
    {
        var places = await dbContext.PropertyLocations.Where(x => subtree.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct).ConfigureAwait(false);
        var modules = await dbContext.PropertyLocationModules
            .Where(x => subtree.Contains(x.PropertyLocationId) && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var row in modules.Where(x => x.Module == LocationModule.Compliance))
        {
            await row.Delete(dbContext).ConfigureAwait(false);
        }

        var kept = modules.Where(x => x.Module != LocationModule.Compliance)
            .Select(x => x.PropertyLocationId).ToHashSet();
        foreach (var id in subtree.AsEnumerable().Reverse())
        {
            var place = places[id];
            if (kept.Contains(id))
            {
                if (place.ParentId is { } parentId)
                {
                    kept.Add(parentId);
                }

                continue;
            }

            await place.Delete(dbContext).ConfigureAwait(false);
        }
    }

    private async Task<int> NextSortOrderAsync(int propertyId, int? parentId, CancellationToken ct)
    {
        var last = await dbContext.PropertyLocations
            .Where(x => x.PropertyId == propertyId && x.ParentId == parentId && x.WorkflowState != Removed)
            .MaxAsync(x => (int?)x.SortOrder, ct).ConfigureAwait(false);
        return (last ?? 0) + SortStep;
    }

    /// <summary>The name is free among the live places with the same parent on the property (any module), else 400.</summary>
    private async Task RequireFreeNameAsync(int propertyId, int? parentId, string name, int? exceptId,
        CancellationToken ct)
    {
        var siblings = await dbContext.PropertyLocations.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.ParentId == parentId && x.WorkflowState != Removed
                        && x.Id != exceptId)
            .Select(x => x.Name)
            .ToListAsync(ct).ConfigureAwait(false);
        if (siblings.Any(x => SameName(x, name)))
        {
            throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameTaken);
        }
    }

    /// <summary>One transaction, inside the execution strategy because the context retries on failure.</summary>
    private Task InTransactionAsync(Func<Task> work, CancellationToken ct) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await work().ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        });

    private static bool SameName(string? a, string? b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= MaxNameLength
            ? name.Trim()
            : throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameInvalid);
}
