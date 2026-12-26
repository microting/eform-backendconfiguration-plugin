#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceLocations;
using ComplianceTemplates;
using ChemicalInventoryService;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using TailBite;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// "Compliance (ny)" › "Områder": every live area of a property, whichever module uses it, with "Bruges i" (spec §2,
/// §3). Part 3's four place routes call it. Rename, move and delete apply to every module; ticking follows "closed
/// upward" (<see cref="AllowedModules"/>), and unticking is refused while the module still points at the area.
/// The property's <see cref="PropertyLocationKind.PropertyRoot"/> belongs to Halebid and is invisible here.
/// </summary>
/// <remarks>
/// On a property with a <c>TailBiteProperties</c> row every write's database part runs inside Halebid's property lock,
/// so a tick here and a Halebid create of the same name make one area and one row; on any other property it runs in
/// one transaction. Closing controls (<paramref name="closeLinks"/>) runs before, outside both, as part 3 does.
/// </remarks>
public sealed class SharedLocationService(
    BackendConfigurationPnDbContext db,
    ITailBiteAreaGuard tailBite,
    ITailBitePropertyLock tailBiteLock,
    CloseLinksAtLocation? closeLinks = null,
    AreaTypeService? areaTypes = null,
    IUserService? userService = null,
    IChemicalAreaGuard? chemicalsGuard = null,
    ITankSharedAreaTasks? tanks = null)
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private readonly SharedAreaWriter writer = new(db, tailBiteLock);
    private readonly IChemicalAreaGuard chemicals = chemicalsGuard ?? new ChemicalAreaGuard(db);

    /// <summary>Who writes, for the Kemi details rows; 0 when no user is known (as the history's system events).</summary>
    private int CallerUserId => userService?.UserId ?? 0;

    private const int SortStep = 1024;
    private const int MaxNameLength = 250;

    /// <summary>
    /// The modules a property offers: Compliance always, Halebid once it was set up there, Kemi where the caller offers
    /// it (6b: "Områder" always does, and Kemi has no per-property set-up), Adhoc and tank tasks only with the
    /// shared-areas switch on (never in 6a). eBoard is never offered.
    /// </summary>
    public static IReadOnlyList<LocationModule> AvailableModules(bool tailBiteSetUp, bool sharedAreasOn,
        bool chemicalsOn = false)
    {
        var modules = new List<LocationModule> { LocationModule.Compliance };
        if (tailBiteSetUp)
        {
            modules.Add(LocationModule.TailBite);
        }

        if (chemicalsOn)
        {
            modules.Add(LocationModule.Chemicals);
        }

        if (sharedAreasOn)
        {
            modules.AddRange([LocationModule.Adhoc, LocationModule.TankTasks]);
        }

        return modules;
    }

    /// <summary>
    /// Closed upward: at the top what the property offers, below that only what the parent also uses; then the area's
    /// own modules, so they can be kept or unticked. In enum order. Kemi is flat and exempt (6b): it is offered at
    /// every depth, and its nesting shows only as the place's path.
    /// </summary>
    /// <summary>Whether the module follows "closed upward". Kemi is flat and does not (6b).</summary>
    private static bool ClosedUpward(LocationModule module) => module != LocationModule.Chemicals;

    public static IReadOnlyList<LocationModule> AllowedModules(IReadOnlyCollection<LocationModule> available,
        IReadOnlyCollection<LocationModule>? parentModules, IReadOnlyCollection<LocationModule> own) =>
        available.Where(m => parentModules is null || parentModules.Contains(m) || !ClosedUpward(m))
            .Union(own).Order().ToList();

    public async Task<OperationDataResult<List<SharedLocationModel>>> GetTreeAsync(int propertyId,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        var available = AvailableModules(await HasTailBiteAsync(propertyId, ct).ConfigureAwait(false),
            await SharedAreasSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false), chemicalsOn: true);
        var areas = await LiveAreas(propertyId).AsNoTracking()
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new SharedLocationModel
            {
                Id = x.Id, ParentId = x.ParentId, Kind = x.Kind, Name = x.Name, SortOrder = x.SortOrder,
                AreaTypeId = x.AreaTypeId,
                Modules = x.Modules.Where(m => m.WorkflowState != Removed).OrderBy(m => m.Module)
                    .Select(m => m.Module).ToList()
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var liveControls = await LiveLinks(areas.Select(x => x.Id).ToList())
            .GroupBy(x => x.PropertyLocationId!.Value)
            .Select(g => new { AreaId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.AreaId, x => x.Count, ct).ConfigureAwait(false);

        var byId = areas.ToDictionary(x => x.Id);
        var roots = new List<SharedLocationModel>();
        foreach (var area in areas)
        {
            area.LiveControlCount = liveControls.GetValueOrDefault(area.Id);
            // An area under one that is not live has no visible parent; it is shown, and offered modules, at the top.
            var parent = area.ParentId is { } parentId ? byId.GetValueOrDefault(parentId) : null;
            area.AllowedModules = AllowedModules(available, parent?.Modules, area.Modules).ToList();
            (parent?.Children ?? roots).Add(area);
        }

        return new OperationDataResult<List<SharedLocationModel>>(true, roots);
    }

    public async Task<OperationDataResult<int>> CreateAsync(int propertyId, SharedLocationCreateModel model,
        CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        if (model.AreaTypeId is { } typeId)
        {
            return await CreateFromTypeAsync(propertyId, typeId, model, ct).ConfigureAwait(false);
        }

        // The property's root belongs to Halebid; "Områder" never makes one.
        if (!Enum.IsDefined(model.Kind) || model.Kind == PropertyLocationKind.PropertyRoot)
        {
            throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.KindInvalid);
        }

        var name = ValidName(model.Name);
        var id = await WriteAsync(propertyId, async () =>
        {
            var parentModules = await ParentModulesAsync(propertyId, model.ParentId, ct).ConfigureAwait(false);
            var available = await WriteAvailableAsync(propertyId, ct).ConfigureAwait(false);
            var wanted = model.Modules?.Distinct().Order().ToList() ?? DefaultModules(available, parentModules);
            RequireAllowed(wanted, AllowedModules(available, parentModules, []));

            // Same name, same area (Decided 10): the sibling gets the rows it lacks.
            var sibling = await SharedAreaStore.FindSiblingAsync(db, propertyId, model.ParentId, name, null, ct)
                .ConfigureAwait(false);
            if (sibling is not null)
            {
                RequireOpenSibling(sibling);
                var own = await LiveModulesAsync(propertyId, sibling.Id, ct).ConfigureAwait(false) ?? [];
                var missing = wanted.Except(own).ToList();
                if (missing.Count == 0)
                {
                    throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameTaken);
                }

                await AddModulesAsync(sibling.Id, missing, ct).ConfigureAwait(false);
                return sibling.Id;
            }

            return await CreateAreaAsync(propertyId, model.ParentId, model.Kind, null, name, wanted, ct)
                .ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, id);
    }

    /// <summary>
    /// An area from one of the customer's types (spec §2): the type's kind, and the requested modules (else the type's
    /// defaults) that closed upward allows. An explicit empty list is refused. Each one left out is named in the
    /// answer's message ("" for none); when none is kept the area takes 6a's default. A same-name sibling gets the type
    /// and the missing rows when it has no type and the same kind; a sibling of the same type gets only the missing
    /// rows; any other sibling is the name taken.
    /// </summary>
    private async Task<OperationDataResult<int>> CreateFromTypeAsync(int propertyId, int typeId,
        SharedLocationCreateModel model, CancellationToken ct)
    {
        var types = RequireAreaTypes();
        var name = ValidName(model.Name);
        var (id, skipped) = await WriteAsync(propertyId, async () =>
        {
            var type = await types.RequireChoosableAsync(typeId, ct).ConfigureAwait(false);
            var parentModules = await ParentModulesAsync(propertyId, model.ParentId, ct).ConfigureAwait(false);
            var available = await WriteAvailableAsync(propertyId, ct).ConfigureAwait(false);
            var allowed = AllowedModules(available, parentModules, []);
            // An explicit empty list is refused, as on the untyped path; only a list that the filter below empties
            // falls back to 6a's default.
            if (model.Modules is { Count: 0 })
            {
                throw ComplianceRequestException.BadRequest(SharedLocationErrors.NeedsModule);
            }

            var requested = model.Modules?.Distinct().Order().ToList()
                            ?? await types.DefaultsAsync(type.Id, ct).ConfigureAwait(false);
            // A requested list is held to the kind's defaults too (Halebid only on a stable type), as the type's own
            // defaults are; modules no type can carry keep the other reasons.
            var kindAllows = AreaTypeRules.AllowedDefaults(type.Kind);
            DefaultSkip? SkipReason(LocationModule m)
            {
                if (!allowed.Contains(m))
                {
                    return available.Contains(m) ? DefaultSkip.NotOnParent : DefaultSkip.NotOnProperty;
                }

                if (AreaTypeRules.OfferedDefaults.Contains(m) && !kindAllows.Contains(m))
                {
                    return DefaultSkip.NotForKind;
                }

                return null;
            }

            var skipped = requested.Select(m => (Module: m, Reason: SkipReason(m)))
                .Where(x => x.Reason is not null)
                .Select(x => new SkippedDefault(x.Module, x.Reason!.Value))
                .ToList();
            var kept = requested.Where(m => SkipReason(m) is null).ToList();
            var wanted = kept.Count > 0 ? kept : DefaultModules(available, parentModules);
            RequireAllowed(wanted, allowed);

            var sibling = await SharedAreaStore.FindSiblingAsync(db, propertyId, model.ParentId, name, null, ct)
                .ConfigureAwait(false);
            if (sibling is not null)
            {
                RequireOpenSibling(sibling);
                var takesType = sibling.AreaTypeId is null && sibling.Kind == type.Kind;
                var own = await LiveModulesAsync(propertyId, sibling.Id, ct).ConfigureAwait(false) ?? [];
                var missing = wanted.Except(own).ToList();
                if (!takesType && (sibling.AreaTypeId != type.Id || missing.Count == 0))
                {
                    throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameTaken);
                }

                if (takesType)
                {
                    var tracked = await db.PropertyLocations.SingleAsync(x => x.Id == sibling.Id, ct)
                        .ConfigureAwait(false);
                    tracked.AreaTypeId = type.Id;
                    await tracked.Update(db).ConfigureAwait(false);
                }

                await AddModulesAsync(sibling.Id, missing, ct).ConfigureAwait(false);
                return (sibling.Id, skipped);
            }

            var id = await CreateAreaAsync(propertyId, model.ParentId, type.Kind, type.Id, name, wanted, ct)
                .ConfigureAwait(false);
            return (id, skipped);
        }, ct).ConfigureAwait(false);
        return new OperationDataResult<int>(true, types.DescribeSkipped(skipped), id);
    }

    /// <summary>
    /// Gives the area one of the customer's types, or none (null, which keeps the kind). The type it has is a no-op,
    /// even when closed; another must be choosable. A type of another kind changes the area's kind, which is refused
    /// while Compliance or Halebid uses the area. Module rows, name, parent and QR code are never touched.
    /// </summary>
    public async Task<OperationResult> SetTypeAsync(int id, SharedLocationTypeModel model, CancellationToken ct = default)
    {
        var propertyId = await PropertyOfAsync(id, ct).ConfigureAwait(false);
        await WriteAsync(propertyId, async () =>
        {
            var area = await LiveAreaAsync(id, ct).ConfigureAwait(false);
            // The type the area has needs no lookup, so this no-op runs before the area-type service is required.
            if (model.AreaTypeId == area.AreaTypeId)
            {
                return;
            }

            if (model.AreaTypeId is { } typeId)
            {
                var type = await RequireAreaTypes().RequireChoosableAsync(typeId, ct).ConfigureAwait(false);
                var own = await LiveModulesAsync(propertyId, area.Id, ct).ConfigureAwait(false) ?? [];
                if (type.Kind != area.Kind && own.Contains(LocationModule.Compliance))
                {
                    throw ComplianceRequestException.BadRequest(AreaTypeErrors.KindLockedByCompliance);
                }

                // Halebid fixes the kind while its row is live: a top-level area is a stable, anything deeper a room.
                if (type.Kind != area.Kind && own.Contains(LocationModule.TailBite))
                {
                    throw ComplianceRequestException.BadRequest(AreaTypeErrors.KindLockedByTailBite);
                }

                area.Kind = type.Kind;
            }

            area.AreaTypeId = model.AreaTypeId;
            await area.Update(db).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    public async Task<OperationResult> UpdateAsync(int id, PropertyLocationUpdateModel model,
        CancellationToken ct = default)
    {
        var propertyId = await PropertyOfAsync(id, ct).ConfigureAwait(false);
        var name = ValidName(model.Name);
        var sharedAreasOn = await SharedAreasSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false);
        int? renamedTank = null;
        await WriteAsync(propertyId, async () =>
        {
            renamedTank = null;
            var area = await LiveAreaAsync(id, ct).ConfigureAwait(false);
            var moved = model.ParentId != area.ParentId;
            // 6c: a tank's area stays a top-level area, and its rename asks first (it reaches the workers).
            if (sharedAreasOn && await TankAreas.RuleOfAsync(db, area.Id, ct).ConfigureAwait(false) is { } ruleId)
            {
                if (moved)
                {
                    throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.ParentInvalid);
                }

                if (area.Name != name)
                {
                    if (!model.ConfirmTaskRename)
                    {
                        throw ComplianceRequestException.BadRequest(SharedLocationErrors.ConfirmTaskRename);
                    }

                    renamedTank = ruleId;
                }
            }

            if (moved && model.ParentId is { } parentId)
            {
                var parentModules = await LiveModulesAsync(propertyId, parentId, ct).ConfigureAwait(false);
                var subtree = await SharedAreaStore.SubtreeAsync(db, propertyId, area.Id, ct).ConfigureAwait(false);
                if (parentModules is null || subtree.Contains(parentId))
                {
                    throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.ParentInvalid);
                }

                if ((await ModulesUsedInAsync(subtree, ct).ConfigureAwait(false))
                    .Except(parentModules).Any(ClosedUpward))
                {
                    throw ComplianceRequestException.BadRequest(SharedLocationErrors.ParentLacksModule);
                }
            }

            if (await SharedAreaStore.FindSiblingAsync(db, propertyId, model.ParentId, name, area.Id, ct)
                    .ConfigureAwait(false) is not null)
            {
                throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameTaken);
            }

            if (moved && (await LiveModulesAsync(propertyId, area.Id, ct).ConfigureAwait(false) ?? [])
                .Contains(LocationModule.TailBite))
            {
                await tailBite.RequireMovableAsync(propertyId, area.Id, model.ParentId, ct).ConfigureAwait(false);
            }

            area.ParentId = model.ParentId;
            area.Name = name;
            area.SortOrder = model.SortOrder;
            await area.Update(db).ConfigureAwait(false);
            // 6c: the Adhoc twin follows the name while the shared-areas switch is on (off stops the name sync).
            if (sharedAreasOn)
            {
                await AdhocTwins.RenameAsync(db, area.Id, name, ct).ConfigureAwait(false);
            }

            return true;
        }, ct).ConfigureAwait(false);
        if (renamedTank is { } tank && tanks is not null)
        {
            await tanks.RenameTankAsync(tank, name, ct).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    public async Task<OperationResult> SetModulesAsync(int id, SharedLocationModulesModel model,
        CancellationToken ct = default)
    {
        var propertyId = await PropertyOfAsync(id, ct).ConfigureAwait(false);
        var wanted = (model.Modules ?? []).Distinct().Order().ToList();
        if (wanted.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.NeedsModule);
        }

        await WriteAsync(propertyId, async () =>
        {
            var area = await LiveAreaAsync(id, ct).ConfigureAwait(false);
            var own = await LiveModulesAsync(propertyId, area.Id, ct).ConfigureAwait(false) ?? [];
            await ApplyModulesAsync(propertyId, area, own, wanted, ct).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// "+ / − ‹modul›" on several areas of the property (R2): each area is ticked or unticked through the single
    /// write's rules (<see cref="SetModulesAsync"/>), in a write of its own, so a refused area keeps nothing else from
    /// changing. Ticks run parents first and unticks children first, so a whole subtree goes in one call. An area that
    /// already is as wanted is unchanged; a closed one is refused as closed, and one that is no live area of the
    /// property as not found. Only open areas are offered (<see cref="LiveAreas"/>).
    /// </summary>
    public async Task<SharedLocationBulkModulesResult> SetModuleOnManyAsync(int propertyId,
        SharedLocationBulkModulesModel model, CancellationToken ct = default)
    {
        await RequirePropertyAsync(propertyId, ct).ConfigureAwait(false);
        if (!Enum.IsDefined(model.Module))
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.ModuleNotAllowed);
        }

        var parents = await LiveAreas(propertyId).AsNoTracking()
            .ToDictionaryAsync(x => x.Id, x => x.ParentId, ct).ConfigureAwait(false);
        int Depth(int id)
        {
            var depth = 0;
            for (var at = parents[id]; at is { } parentId && parents.ContainsKey(parentId); at = parents[parentId])
            {
                depth++;
            }

            return depth;
        }

        var result = new SharedLocationBulkModulesResult();
        void Refuse(int id, IEnumerable<string> keys) =>
            result.Refused.Add(new SharedLocationBulkRefusal { LocationId = id, Reason = string.Join(",", keys) });

        var ids = (model.LocationIds ?? []).Distinct().ToList();
        var missing = ids.Where(x => !parents.ContainsKey(x)).ToList();
        var closed = missing.Count == 0
            ? []
            : await db.PropertyLocations.AsNoTracking()
                .Where(x => missing.Contains(x.Id) && x.PropertyId == propertyId && x.WorkflowState != Removed
                            && x.ClosedAt != null && x.Kind != PropertyLocationKind.PropertyRoot)
                .Select(x => x.Id)
                .ToListAsync(ct).ConfigureAwait(false);
        foreach (var id in missing)
        {
            var reason = closed.Contains(id) ? SharedLocationErrors.AreaClosed : ComplianceLocationErrors.LocationNotFound;
            Refuse(id, [reason]);
        }

        var byDepth = ids.Where(parents.ContainsKey);
        var live = (model.Enabled ? byDepth.OrderBy(Depth) : byDepth.OrderByDescending(Depth)).ThenBy(x => x).ToList();

        foreach (var id in live)
        {
            try
            {
                var changed = await SetModuleAsync(propertyId, id, model.Module, model.Enabled, ct)
                    .ConfigureAwait(false);
                (changed ? result.Changed : result.Unchanged).Add(id);
            }
            catch (ComplianceRequestException e)
            {
                Refuse(id, e.ErrorKeys);
            }
        }

        return result;
    }

    /// <summary>Ticks or unticks one module on a live area of the property; false when it already was so.</summary>
    private Task<bool> SetModuleAsync(int propertyId, int id, LocationModule module, bool enabled,
        CancellationToken ct) =>
        WriteAsync(propertyId, async () =>
        {
            var area = await LiveAreaAsync(id, ct).ConfigureAwait(false);
            if (area.PropertyId != propertyId)
            {
                throw ComplianceRequestException.NotFound(ComplianceLocationErrors.LocationNotFound);
            }

            var own = await LiveModulesAsync(propertyId, area.Id, ct).ConfigureAwait(false) ?? [];
            if (own.Contains(module) == enabled)
            {
                return false;
            }

            var wanted = enabled ? own.Append(module).Order().ToList() : own.Where(m => m != module).ToList();
            if (wanted.Count == 0)
            {
                throw ComplianceRequestException.BadRequest(SharedLocationErrors.NeedsModule);
            }

            await ApplyModulesAsync(propertyId, area, own, wanted, ct).ConfigureAwait(false);
            return true;
        }, ct);

    /// <summary>
    /// The database part of "set modules", inside the write: closed upward, unticks refused while the module is kept
    /// below or still points at the area, then the rows.
    /// </summary>
    private async Task ApplyModulesAsync(int propertyId, PropertyLocation area, List<LocationModule> own,
        List<LocationModule> wanted, CancellationToken ct)
    {
        var parentModules = area.ParentId is { } parentId
            ? await LiveModulesAsync(propertyId, parentId, ct).ConfigureAwait(false)
            : null;
        var available = await WriteAvailableAsync(propertyId, ct, tankTasks: true).ConfigureAwait(false);
        RequireAllowed(wanted, AllowedModules(available, parentModules, own));

        var removing = own.Except(wanted).ToList();
        if (removing.Count > 0)
        {
            await RequireUntickableAsync(propertyId, area.Id, removing, ct).ConfigureAwait(false);
            foreach (var row in await db.PropertyLocationModules
                         .Where(x => x.PropertyLocationId == area.Id && x.WorkflowState != Removed
                                     && removing.Contains(x.Module))
                         .ToListAsync(ct).ConfigureAwait(false))
            {
                await row.Delete(db).ConfigureAwait(false);
            }

            if (removing.Contains(LocationModule.Chemicals))
            {
                await ChemicalPlaces.RemoveAsync(db, area.Id, CallerUserId, ct).ConfigureAwait(false);
            }

            if (removing.Contains(LocationModule.Adhoc))
            {
                await AdhocTwins.RemoveAsync(db, [area.Id], ct).ConfigureAwait(false);
            }
        }

        var adding = wanted.Except(own).ToList();
        if (adding.Contains(LocationModule.TankTasks)
            && (area.ParentId is not null || area.Kind != PropertyLocationKind.Outdoor))
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.TankAreaNotOutdoor);
        }

        await AddModulesAsync(area.Id, adding, ct).ConfigureAwait(false);
        // 6c: ticking Tankopgaver on an area with no tank makes the tank (today's create path) and links it.
        if (adding.Contains(LocationModule.TankTasks) && tanks is not null
            && await TankAreas.RuleOfAsync(db, area.Id, ct).ConfigureAwait(false) is null)
        {
            await tanks.CreateTankAsync(area, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Deletes the area and every area below it, in every module. Live controls answer part 3's 409 unless
    /// <paramref name="closeControls"/>; an open Halebid outbreak in the subtree always answers 409. Halebid's live
    /// rules there go with the areas; its registrations, pig counts and closed outbreaks keep pointing at them as history.
    /// </summary>
    public async Task<OperationResult> DeleteAsync(int id, bool closeControls, CancellationToken ct = default)
    {
        var propertyId = await PropertyOfAsync(id, ct).ConfigureAwait(false);
        var subtree = await SharedAreaStore.SubtreeAsync(db, propertyId, id, ct).ConfigureAwait(false);
        // Asked before any control is closed, and again inside the write: chemicals still placed, or Adhoc tasks on a
        // twin, refuse the delete.
        await RequireNoChemicalsAsync(subtree, ct).ConfigureAwait(false);
        await RequireNoAdhocTasksAsync(subtree, ct).ConfigureAwait(false);
        await RequireNoTanksAsync(subtree, ct).ConfigureAwait(false);
        var withLiveControls = await LiveLinks(subtree)
            .Select(x => x.PropertyLocationId!.Value).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        if (withLiveControls.Count > 0)
        {
            if (!closeControls)
            {
                throw ComplianceRequestException.Conflict(ComplianceLocationErrors.HasLiveControls);
            }

            // ITailBiteAreaGuard.PrepareDeleteAsync asks this again under the lock; asked here first too, so no control
            // is closed for a delete that is then refused.
            if (await HasOpenOutbreakAsync(subtree, ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.Conflict(SharedLocationErrors.HasOpenOutbreak);
            }

            var close = closeLinks ?? throw new InvalidOperationException(
                "No close action for controls is registered; an area with live controls cannot be deleted yet.");
            // In tree order, the area itself first, outside the lock and any transaction (as part 3).
            foreach (var areaId in subtree.Where(withLiveControls.Contains))
            {
                await close(areaId).ConfigureAwait(false);
            }
        }

        await WriteAsync(propertyId, async () =>
        {
            // A closed area can be deleted too (a mistake is deleted, an area no longer used is closed).
            await LiveAreaAsync(id, ct, allowClosed: true).ConfigureAwait(false);
            // Read again: a Halebid manager may have added an area below it meanwhile.
            var now = await SharedAreaStore.SubtreeAsync(db, propertyId, id, ct).ConfigureAwait(false);
            // The controls closed above were those of the first read. A control linked meanwhile, or one on an area
            // added below meanwhile, is still live: refused as live controls, so it is not left on a removed area.
            if (await LiveLinks(now).AnyAsync(ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.Conflict(ComplianceLocationErrors.HasLiveControls);
            }

            await RequireNoChemicalsAsync(now, ct).ConfigureAwait(false);
            await RequireNoAdhocTasksAsync(now, ct).ConfigureAwait(false);
            await RequireNoTanksAsync(now, ct).ConfigureAwait(false);
            await tailBite.PrepareDeleteAsync(propertyId, now, ct).ConfigureAwait(false);
            await chemicals.PrepareDeleteAsync(now, CallerUserId, ct).ConfigureAwait(false);
            await AdhocTwins.RemoveAsync(db, now, ct).ConfigureAwait(false);
            await SharedAreaStore.SoftDeleteAsync(db, now, module: null, ct).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// "Afslut": the area and every open area below it get <c>ClosedAt</c>, and every reader and picker stops offering
    /// them (<see cref="SharedAreaStore.LiveAndOpen(BackendConfigurationPnDbContext, int, LocationModule?)"/>); rows,
    /// names and history stay. Live controls are never closed silently (E3): they answer part 3's 409 unless
    /// <paramref name="closeControls"/>, and are then closed first, as a delete closes them. An open Halebid outbreak in
    /// the subtree always answers 409. Closing a closed area changes nothing.
    /// </summary>
    public async Task<OperationResult> CloseAsync(int id, bool closeControls, CancellationToken ct = default)
    {
        var propertyId = await PropertyOfAsync(id, ct).ConfigureAwait(false);
        var subtree = await OpenSubtreeAsync(propertyId, id, ct).ConfigureAwait(false);
        if (subtree.Count == 0)
        {
            return new OperationResult(true);
        }

        var withLiveControls = await LiveLinks(subtree)
            .Select(x => x.PropertyLocationId!.Value).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
        if (withLiveControls.Count > 0 && !closeControls)
        {
            throw ComplianceRequestException.Conflict(ComplianceLocationErrors.HasLiveControls);
        }

        // Asked before any control is closed, so none is closed for a close that is then refused.
        await tailBite.RequireNoOpenOutbreakAsync(propertyId, subtree, ct).ConfigureAwait(false);
        await RequireNoChemicalsAsync(subtree, ct).ConfigureAwait(false);

        if (withLiveControls.Count > 0)
        {
            var close = closeLinks ?? throw new InvalidOperationException(
                "No close action for controls is registered; an area with live controls cannot be closed yet.");
            // In tree order, the area itself first, outside the lock and any transaction (as the delete).
            foreach (var areaId in subtree.Where(withLiveControls.Contains))
            {
                await close(areaId).ConfigureAwait(false);
            }
        }

        await WriteAsync(propertyId, async () =>
        {
            var area = await LiveAreaAsync(id, ct, allowClosed: true).ConfigureAwait(false);
            if (area.ClosedAt is not null)
            {
                return;
            }

            // Read again under the lock: an area added below, a control linked or an outbreak opened meanwhile.
            var now = await OpenSubtreeAsync(propertyId, id, ct).ConfigureAwait(false);
            await tailBite.RequireNoOpenOutbreakAsync(propertyId, now, ct).ConfigureAwait(false);
            await RequireNoChemicalsAsync(now, ct).ConfigureAwait(false);
            if (await LiveLinks(now).AnyAsync(ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.Conflict(ComplianceLocationErrors.HasLiveControls);
            }

            var closedAt = DateTime.UtcNow;
            foreach (var closing in await db.PropertyLocations.Where(x => now.Contains(x.Id))
                         .ToListAsync(ct).ConfigureAwait(false))
            {
                closing.ClosedAt = closedAt;
                closing.ClosedByUserId = userService?.UserId;
                await closing.Update(db).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>
    /// "Genåbn": clears <c>ClosedAt</c> on the area and on the areas below it that were closed with it (the same
    /// <c>ClosedAt</c>); an area below that was closed on its own stays closed. Refused while the area above is closed,
    /// or while one of them has a closed type. Reopening an open area changes nothing.
    /// </summary>
    public async Task<OperationResult> ReopenAsync(int id, CancellationToken ct = default)
    {
        var propertyId = await PropertyOfAsync(id, ct).ConfigureAwait(false);
        await WriteAsync(propertyId, async () =>
        {
            var area = await LiveAreaAsync(id, ct, allowClosed: true).ConfigureAwait(false);
            if (area.ClosedAt is not { } closedAt)
            {
                return;
            }

            if (area.ParentId is { } parentId
                && await db.PropertyLocations.AnyAsync(x => x.Id == parentId && x.WorkflowState != Removed
                                                            && x.ClosedAt != null, ct).ConfigureAwait(false))
            {
                throw ComplianceRequestException.BadRequest(SharedLocationErrors.ParentClosed);
            }

            var subtree = await SharedAreaStore.SubtreeAsync(db, propertyId, id, ct).ConfigureAwait(false);
            var reopening = await db.PropertyLocations.Where(x => subtree.Contains(x.Id) && x.ClosedAt == closedAt)
                .ToListAsync(ct).ConfigureAwait(false);
            var typeIds = reopening.Select(x => x.AreaTypeId).OfType<int>().Distinct().ToList();
            if (typeIds.Count > 0 && await db.AreaTypes.AnyAsync(x => typeIds.Contains(x.Id) && x.ClosedAt != null, ct)
                    .ConfigureAwait(false))
            {
                throw ComplianceRequestException.BadRequest(AreaTypeErrors.Closed);
            }

            foreach (var opening in reopening)
            {
                opening.ClosedAt = null;
                opening.ClosedByUserId = null;
                await opening.Update(db).ConfigureAwait(false);
            }
        }, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    // ------------------------------------------------------------------ rules

    /// <summary>A closed area keeps its name: a create of that name is refused, never linked to the closed area.</summary>
    private static void RequireOpenSibling(PropertyLocation sibling)
    {
        if (sibling.ClosedAt is not null)
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.NameTakenByClosed);
        }
    }

    private static void RequireAllowed(IReadOnlyCollection<LocationModule> wanted,
        IReadOnlyCollection<LocationModule> allowed)
    {
        if (wanted.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.NeedsModule);
        }

        if (wanted.Except(allowed).Any())
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.ModuleNotAllowed);
        }
    }

    /// <summary>
    /// 6a's default: the parent's modules that the property offers; at the top, Compliance. Kemi is never copied from
    /// the parent: it is flat, and a child of a Kemi place is no Kemi place unless it is ticked.
    /// </summary>
    private static List<LocationModule> DefaultModules(IReadOnlyCollection<LocationModule> available,
        IReadOnlyCollection<LocationModule>? parentModules) =>
        parentModules is null
            ? [LocationModule.Compliance]
            : parentModules.Where(m => ClosedUpward(m) && available.Contains(m)).ToList();

    /// <summary>
    /// Unticking is refused while an area below keeps the module (closed upward; Kemi is exempt), and while the module
    /// still points at the area: Compliance by a control that is not closed, Halebid by a rule, open outbreak, pig count
    /// or registration, Kemi by an open placement, Adhoc by a task (open, done or archived) on the area's twin, Tankopgaver
    /// by a live tank linked to the area.
    /// </summary>
    private async Task RequireUntickableAsync(int propertyId, int areaId, IReadOnlyCollection<LocationModule> removing,
        CancellationToken ct)
    {
        var below = (await SharedAreaStore.SubtreeAsync(db, propertyId, areaId, ct).ConfigureAwait(false)).Skip(1).ToList();
        if ((await ModulesUsedInAsync(below, ct).ConfigureAwait(false))
            .Intersect(removing.Where(ClosedUpward)).Any())
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.ModuleKeptBelow);
        }

        if ((removing.Contains(LocationModule.Compliance)
             && await LiveLinks([areaId]).AnyAsync(ct).ConfigureAwait(false))
            || (removing.Contains(LocationModule.TailBite)
                && await tailBite.InUseAsync([areaId], ct).ConfigureAwait(false))
            || (removing.Contains(LocationModule.Chemicals)
                && await chemicals.InUseAsync([areaId], ct).ConfigureAwait(false))
            || (removing.Contains(LocationModule.Adhoc)
                && await AdhocTwins.HaveTasksAsync(db, [areaId], ct).ConfigureAwait(false))
            || (removing.Contains(LocationModule.TankTasks)
                && await TankAreas.HaveRulesAsync(db, [areaId], ct).ConfigureAwait(false)))
        {
            throw ComplianceRequestException.Conflict(SharedLocationErrors.ModuleInUse);
        }
    }

    // ------------------------------------------------------------------ reads

    /// <summary>The live, open areas of the property, the root aside.</summary>
    private IQueryable<PropertyLocation> LiveAreas(int propertyId) =>
        SharedAreaStore.LiveAndOpen(db, propertyId).Where(x => x.Kind != PropertyLocationKind.PropertyRoot);

    /// <summary>The area and every open area below it, parents first; empty when the area itself is closed.</summary>
    private async Task<List<int>> OpenSubtreeAsync(int propertyId, int areaId, CancellationToken ct)
    {
        var subtree = await SharedAreaStore.SubtreeAsync(db, propertyId, areaId, ct).ConfigureAwait(false);
        var open = await db.PropertyLocations.AsNoTracking()
            .Where(x => subtree.Contains(x.Id) && x.ClosedAt == null)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var openIds = open.ToHashSet();
        return openIds.Contains(areaId) ? subtree.Where(openIds.Contains).ToList() : [];
    }

    /// <summary>The live module rows of a live area of the property, in enum order; null when it is none (or the root).</summary>
    private async Task<List<LocationModule>?> LiveModulesAsync(int propertyId, int areaId, CancellationToken ct) =>
        (await LiveAreas(propertyId).AsNoTracking().Where(x => x.Id == areaId)
            .Select(x => new
            {
                Modules = x.Modules.Where(m => m.WorkflowState != Removed).OrderBy(m => m.Module)
                    .Select(m => m.Module).ToList()
            })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false))?.Modules;

    /// <summary>The live modules of the parent; null at the top. A parent that is no live area is invalid.</summary>
    private async Task<List<LocationModule>?> ParentModulesAsync(int propertyId, int? parentId, CancellationToken ct)
    {
        if (parentId is not { } id)
        {
            return null;
        }

        return await LiveModulesAsync(propertyId, id, ct).ConfigureAwait(false)
               ?? throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.ParentInvalid);
    }

    /// <summary>The customer's area types, or 404 for the type while they are not registered.</summary>
    private AreaTypeService RequireAreaTypes() =>
        areaTypes ?? throw ComplianceRequestException.NotFound(AreaTypeErrors.NotFound);

    /// <summary>Every module with a live row on any of the areas.</summary>
    private async Task<List<LocationModule>> ModulesUsedInAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct)
    {
        if (areaIds.Count == 0)
        {
            return [];
        }

        var ids = areaIds.ToList();
        return await db.PropertyLocationModules.AsNoTracking()
            .Where(x => ids.Contains(x.PropertyLocationId) && x.WorkflowState != Removed)
            .Select(x => x.Module).Distinct()
            .ToListAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Live links on the areas that are not closed (part 3's).</summary>
    private IQueryable<ControlTaskLink> LiveLinks(IReadOnlyCollection<int> areaIds) =>
        db.ControlTaskLinks.Where(x => x.PropertyLocationId != null
            && areaIds.Contains(x.PropertyLocationId.Value)
            && x.State != ControlState.Closed && x.WorkflowState != Removed);

    private Task<bool> HasOpenOutbreakAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct) =>
        db.TailBiteOutbreaks.AnyAsync(x => areaIds.Contains(x.PropertyLocationId) && x.ClosedAt == null
                                           && x.WorkflowState != Removed, ct);

    /// <summary>A close or delete is refused while chemicals are still placed in the areas (no override).</summary>
    private async Task RequireNoChemicalsAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct)
    {
        if (await chemicals.InUseAsync(areaIds, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(SharedLocationErrors.LiveChemicals);
        }
    }

    /// <summary>A delete is refused while an Adhoc task (open, done or archived) points at a twin of the areas.</summary>
    private async Task RequireNoAdhocTasksAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct)
    {
        if (await AdhocTwins.HaveTasksAsync(db, areaIds, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(SharedLocationErrors.LiveAdhocTasks);
        }
    }

    /// <summary>A delete is refused while a live tank is linked to one of the areas: the tank is deleted in its screen.</summary>
    private async Task RequireNoTanksAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct)
    {
        if (await TankAreas.HaveRulesAsync(db, areaIds, ct).ConfigureAwait(false))
        {
            throw ComplianceRequestException.Conflict(SharedLocationErrors.LiveTank);
        }
    }

    private Task<bool> HasTailBiteAsync(int propertyId, CancellationToken ct) =>
        db.TailBiteProperties.AnyAsync(x => x.PropertyId == propertyId, ct);

    /// <summary>
    /// What a write may tick. With the shared-areas switch on (6c) that includes Adhoc, whose tick makes the area's
    /// twin (<see cref="AdhocTwins"/>), and, for "set modules" alone (<paramref name="tankTasks"/>), Tankopgaver, whose
    /// tick makes the tank through the tank screen's create path. A create never ticks Tankopgaver.
    /// </summary>
    private async Task<IReadOnlyList<LocationModule>> WriteAvailableAsync(int propertyId, CancellationToken ct,
        bool tankTasks = false)
    {
        var modules = AvailableModules(await HasTailBiteAsync(propertyId, ct).ConfigureAwait(false),
            await SharedAreasSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false), chemicalsOn: true);
        return tankTasks && tanks is not null ? modules : modules.Where(m => m != LocationModule.TankTasks).ToList();
    }

    /// <summary>The property of a live area, closed or not (the root aside), or 404.</summary>
    private async Task<int> PropertyOfAsync(int id, CancellationToken ct) =>
        await db.PropertyLocations.AsNoTracking()
            .Where(x => x.Id == id && x.WorkflowState != Removed && x.Kind != PropertyLocationKind.PropertyRoot)
            .Select(x => (int?)x.PropertyId)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)
        ?? throw ComplianceRequestException.NotFound(ComplianceLocationErrors.LocationNotFound);

    /// <summary>
    /// A live area (tracked; the root aside), or 404. A closed one answers 400 "reopen it first" unless
    /// <paramref name="allowClosed"/>.
    /// </summary>
    private async Task<PropertyLocation> LiveAreaAsync(int id, CancellationToken ct, bool allowClosed = false)
    {
        var area = await db.PropertyLocations.FirstOrDefaultAsync(x => x.Id == id && x.WorkflowState != Removed
                                                                       && x.Kind != PropertyLocationKind.PropertyRoot, ct)
                       .ConfigureAwait(false)
                   ?? throw ComplianceRequestException.NotFound(ComplianceLocationErrors.LocationNotFound);
        if (!allowClosed && area.ClosedAt is not null)
        {
            throw ComplianceRequestException.BadRequest(SharedLocationErrors.AreaClosed);
        }

        return area;
    }

    private async Task RequirePropertyAsync(int propertyId, CancellationToken ct)
    {
        if (!await db.Properties.AnyAsync(x => x.Id == propertyId && x.WorkflowState != Removed, ct)
                .ConfigureAwait(false))
        {
            throw ComplianceRequestException.NotFound(ComplianceLocationErrors.PropertyNotFound);
        }
    }

    // ------------------------------------------------------------------ writes

    /// <summary>
    /// Adds (or revives) the rows; an area that Halebid now uses gets a QR code if it has none, and one that Kemi now
    /// uses gets its Kemi details (<see cref="ChemicalPlaces.AddAsync"/>). Every tick in "Områder" goes through here;
    /// Kemi's own create pairs the same two calls.
    /// </summary>
    private async Task AddModulesAsync(int areaId, IReadOnlyCollection<LocationModule> modules, CancellationToken ct)
    {
        foreach (var module in modules)
        {
            await SharedAreaStore.AddModuleAsync(db, areaId, module, ct).ConfigureAwait(false);
        }

        if (modules.Contains(LocationModule.Chemicals))
        {
            await ChemicalPlaces.AddAsync(db, areaId, CallerUserId, ct).ConfigureAwait(false);
        }

        if (modules.Contains(LocationModule.Adhoc))
        {
            var area = await db.PropertyLocations.SingleAsync(x => x.Id == areaId, ct).ConfigureAwait(false);
            await AdhocTwins.EnsureTwinAsync(db, area, ct).ConfigureAwait(false);
        }

        if (modules.Contains(LocationModule.TailBite))
        {
            var area = await db.PropertyLocations.SingleAsync(x => x.Id == areaId, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(area.QrCode))
            {
                area.QrCode = TailBiteDefaults.NewQrCode();
                await area.Update(db).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A new area at the end of its siblings, with its module rows.</summary>
    private async Task<int> CreateAreaAsync(int propertyId, int? parentId, PropertyLocationKind kind, int? areaTypeId,
        string name, IReadOnlyCollection<LocationModule> modules, CancellationToken ct)
    {
        var area = new PropertyLocation
        {
            PropertyId = propertyId, ParentId = parentId, Kind = kind, AreaTypeId = areaTypeId, Name = name,
            SortOrder = await NextSortOrderAsync(propertyId, parentId, ct).ConfigureAwait(false)
        };
        await area.Create(db).ConfigureAwait(false);
        await AddModulesAsync(area.Id, modules, ct).ConfigureAwait(false);
        return area.Id;
    }

    private async Task<int> NextSortOrderAsync(int propertyId, int? parentId, CancellationToken ct)
    {
        var last = await LiveAreas(propertyId).Where(x => x.ParentId == parentId)
            .MaxAsync(x => (int?)x.SortOrder, ct).ConfigureAwait(false);
        return (last ?? 0) + SortStep;
    }

    /// <summary>The database part of a write, in <see cref="SharedAreaWriter"/>'s lock or transaction.</summary>
    private Task<T> WriteAsync<T>(int propertyId, Func<Task<T>> work, CancellationToken ct) =>
        writer.RunAsync(propertyId, work, ct);

    /// <summary>As <see cref="WriteAsync{T}"/>, for a write that answers nothing.</summary>
    private Task WriteAsync(int propertyId, Func<Task> work, CancellationToken ct) =>
        writer.RunAsync(propertyId, work, ct);

    private static string ValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= MaxNameLength
            ? name.Trim()
            : throw ComplianceRequestException.BadRequest(ComplianceLocationErrors.NameInvalid);
}
