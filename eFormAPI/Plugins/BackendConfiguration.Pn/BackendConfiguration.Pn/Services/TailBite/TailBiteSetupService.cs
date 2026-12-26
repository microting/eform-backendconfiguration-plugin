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
using BackendConfiguration.Pn.Services.SharedAreas;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using LocationModule = Microting.EformBackendConfigurationBase.Infrastructure.Const.LocationModule;
using PropertyLocationKind = Microting.EformBackendConfigurationBase.Infrastructure.Const.PropertyLocationKind;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// Tail-bite setup: enabling a property, the location tree, occupancy, action types, rules with a dry-run preview,
/// and the manager toggle. Edits are manager-only; reading the tree and the action types needs a worker.
/// </summary>
public interface ITailBiteSetupService
{
    /// <summary>Web admin only (no site check): creates the lock row, root, default rule and action types. Idempotent.</summary>
    Task EnableAsync(int callerSiteId, int propertyId);
    /// <summary>
    /// Web admin only (no site check): switches tail biting off. Keeps every row (locations, QR codes, rules, managers,
    /// registrations, outbreaks), so <see cref="EnableAsync"/> resumes where it stopped. Idempotent; a property that was
    /// never enabled is left alone.
    /// </summary>
    Task DisableAsync(int propertyId);
    Task<IReadOnlyList<(int PropertyId, string Name, bool IsManager)>> ListEnabledPropertiesAsync(int siteId);
    Task<LocationTree> GetTreeAsync(int callerSiteId, int propertyId);
    Task<int> CreateLocationAsync(int callerSiteId, int parentId, string name);
    Task<IReadOnlyList<int>> CreatePenRangeAsync(int callerSiteId, int parentId, string prefix, int from, int to);
    Task RenameLocationAsync(int callerSiteId, int locationId, string name);
    Task MoveLocationAsync(int callerSiteId, int locationId, int newParentId);
    Task DeleteLocationAsync(int callerSiteId, int locationId);
    Task SetOccupancyAsync(int callerSiteId, int locationId, int pigCount, DateTime validFromUtc);
    Task<IReadOnlyList<ActionTypeDto>> ListActionTypesAsync(int callerSiteId, int propertyId);
    Task<int> CreateActionTypeAsync(int callerSiteId, int propertyId, string name);
    Task RenameActionTypeAsync(int callerSiteId, int actionTypeId, string name);
    /// <summary>Soft delete; registrations that used the type keep their link.</summary>
    Task DeleteActionTypeAsync(int callerSiteId, int actionTypeId);
    Task<int> CreateRuleAsync(int callerSiteId, RuleInput input);
    Task UpdateRuleAsync(int callerSiteId, int ruleId, RuleInput input);
    Task DeleteRuleAsync(int callerSiteId, int ruleId);
    /// <summary>Replays the last <paramref name="days"/> days with <paramref name="input"/> as the rule on its location; writes nothing.</summary>
    Task<RulePreview> PreviewRuleAsync(int callerSiteId, RuleInput input, int days = 90);
    /// <summary>Web admin only; authorized by the controller policy.</summary>
    Task SetManagerAsync(int propertyWorkerId, bool isManager);
}

/// <remarks>
/// Every write runs under the property lock, which clears the change tracker: entities are (re-)queried inside the
/// locked work, never carried in from before it. The owning property of an id is looked up before the manager check;
/// a missing id there is refused exactly like a foreign one (<see cref="TailBiteForbiddenException.NotFoundOrNoAccess"/>),
/// so ids cannot be probed. Once the caller is proven a manager of the property, a missing entity is NotFound.
/// </remarks>
public class TailBiteSetupService(BackendConfigurationPnDbContext db, ITailBitePropertyLock propertyLock, ITailBiteAccess access,
    ITailBiteSnapshotLoader loader, TimeProvider clock, ITailBiteAreaGuard? areaGuard = null) : ITailBiteSetupService
{
    public const int MaxPenRange = 500;
    private const int MaxNameLength = 240; // leaves room for " {n}" in the 250-character Name column
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>The refusal to untick a shared area Halebid still points at (spec §2).</summary>
    public const string SharedAreaInUse = "This area is still in use in Halebid: a rule, an open outbreak, a pig count or a registration. "
                                          + "It can only be removed from Halebid when nothing points at it.";

    private readonly ITailBiteAreaGuard _areaGuard = areaGuard ?? new TailBiteAreaGuard(db);

    // ---------- enabling and listing ----------

    public async Task EnableAsync(int callerSiteId, int propertyId)
    {
        if (!await db.Properties.AnyAsync(p => p.Id == propertyId && p.WorkflowState != Removed))
            throw new TailBiteNotFoundException("Property not found.");
        // The lock row may not exist yet: create it outside the lock, tolerating a concurrent duplicate on the unique PropertyId.
        if (!await db.TailBiteProperties.AnyAsync(p => p.PropertyId == propertyId))
        {
            try { await new TailBiteProperty { PropertyId = propertyId, Enabled = false }.Create(db); }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                if (!await db.TailBiteProperties.AnyAsync(p => p.PropertyId == propertyId)) throw; // not the duplicate-key race
            }
        }
        await propertyLock.RunLockedAsync(propertyId, async () =>
        {
            var root = await TailBiteAreas.RootAsync(db, propertyId);
            if (root is null)
            {
                // The property's one root: no parent, the property's name, and only Halebid uses it.
                var propertyName = await db.Properties.Where(p => p.Id == propertyId).Select(p => p.Name).SingleAsync();
                root = new PropertyLocation { PropertyId = propertyId, ParentId = null, Kind = PropertyLocationKind.PropertyRoot,
                    Name = propertyName, QrCode = TailBiteDefaults.NewQrCode() };
                await root.Create(db);
                await TailBiteDefaults.DefaultRule(root.Id).Create(db);
            }
            // Found by kind: a root whose Halebid row was removed is revived, a live one is left alone.
            await SharedAreaStore.AddModuleAsync(db, root.Id, LocationModule.TailBite);
            // Removed defaults count as existing: the farm deleted them, and (PropertyId, Code) is unique.
            var existing = await db.TailBiteActionTypes.Where(a => a.PropertyId == propertyId).Select(a => a.Code).ToListAsync();
            var order = existing.Count;
            foreach (var (code, name) in TailBiteDefaults.ActionTypes.Where(d => !existing.Contains(d.Code)))
                await new TailBiteActionType { PropertyId = propertyId, Code = code, Name = name, SortOrder = order++ }.Create(db);
            var prop = await db.TailBiteProperties.SingleAsync(p => p.PropertyId == propertyId);
            if (!prop.Enabled)
            {
                prop.Enabled = true;
                prop.EnabledAt = clock.GetUtcNow().UtcDateTime;
                await prop.Update(db);
            }
        });
    }

    public async Task DisableAsync(int propertyId)
    {
        // No lock row means it was never enabled: nothing to switch off (and RunLockedAsync would refuse it).
        if (!await db.TailBiteProperties.AnyAsync(p => p.PropertyId == propertyId)) return;
        await propertyLock.RunLockedAsync(propertyId, async () =>
        {
            var prop = await db.TailBiteProperties.SingleAsync(p => p.PropertyId == propertyId);
            if (!prop.Enabled) return;
            // EnabledAt is kept: it records the last switch-on, and EnableAsync sets it again on the next one.
            prop.Enabled = false;
            await prop.Update(db);
        });
    }

    public async Task<IReadOnlyList<(int PropertyId, string Name, bool IsManager)>> ListEnabledPropertiesAsync(int siteId)
    {
        var rows = await (from pw in db.PropertyWorkers
                          join tp in db.TailBiteProperties on pw.PropertyId equals tp.PropertyId
                          join p in db.Properties on pw.PropertyId equals p.Id
                          where pw.WorkerId == siteId && pw.WorkflowState != Removed && tp.Enabled && p.WorkflowState != Removed
                          select new { pw.PropertyId, p.Name, pw.TailBiteManager }).ToListAsync();
        // A worker can have more than one PropertyWorker row for a property; manager if any row says so.
        return rows.GroupBy(r => r.PropertyId)
            .Select(g => (PropertyId: g.Key, Name: g.First().Name ?? "", IsManager: g.Any(r => r.TailBiteManager)))
            .OrderBy(x => x.Name).ThenBy(x => x.PropertyId).ToList();
    }

    // ---------- tree ----------

    public async Task<LocationTree> GetTreeAsync(int callerSiteId, int propertyId)
    {
        await access.RequireWorkerAsync(callerSiteId, propertyId);
        if (!await db.TailBiteProperties.AnyAsync(p => p.PropertyId == propertyId))
            throw new TailBiteNotFoundException($"Tail bite is not set up for property {propertyId}.");
        var locations = await TailBiteAreas.Query(db).Where(l => l.PropertyId == propertyId).ToListAsync();
        var locIds = locations.Select(l => l.Id).ToList();
        var ruleStamps = await db.TailBiteRules.Where(r => locIds.Contains(r.PropertyLocationId)).Select(r => r.UpdatedAt).ToListAsync();
        var actionTypeStamps = await db.TailBiteActionTypes.Where(a => a.PropertyId == propertyId).Select(a => a.UpdatedAt).ToListAsync();
        var actionTypes = await OrderedLiveActionTypes(propertyId).Select(a => new ActionTypeDto(a.Id, a.Code, a.Name, a.SortOrder)).ToListAsync();

        var modules = await LiveModulesAsync(propertyId);

        var shape = new EvaluationSnapshot(locations.ToDictionary(l => l.Id, l => new EvalLocation(l.Id, l.ParentId)), [], [], []);
        var nodes = locations.OrderBy(l => l.SortOrder).ThenBy(l => l.Name)
            .Select(l => new LocationNode(l.Id, l.ParentId, l.Name, l.SortOrder, l.QrCode ?? "", OutbreakEvaluator.Depth(shape, l.Id), l.WorkflowState == Removed,
                l.WorkflowState == Removed || l.IsRoot ? null : OtherModules(modules, l.Id)))
            .ToList();
        // Removed rows keep their UpdatedAt, so a delete moves the version too.
        var treeVersion = locations.Select(l => l.UpdatedAt).Concat(ruleStamps).Concat(actionTypeStamps)
            .Select(d => d?.Ticks ?? 0L).DefaultIfEmpty(0L).Max();
        return new LocationTree(propertyId, treeVersion, nodes, actionTypes);
    }

    public async Task<int> CreateLocationAsync(int callerSiteId, int parentId, string name)
    {
        var propertyId = await PropertyOfLocationAsync(parentId);
        var trimmed = ValidName(name);
        return await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var stored = await StoredParentAsync(propertyId, parentId);
            return (await LinkOrAddAreasAsync(propertyId, stored, [trimmed]))[0];
        });
    }

    public async Task<IReadOnlyList<int>> CreatePenRangeAsync(int callerSiteId, int parentId, string prefix, int from, int to)
    {
        var propertyId = await PropertyOfLocationAsync(parentId);
        var trimmedPrefix = ValidName(prefix);
        if (from > to) throw new TailBiteValidationException("The range must run from the lower number to the higher.");
        if ((long)to - from + 1 > MaxPenRange) throw new TailBiteValidationException($"At most {MaxPenRange} pens can be created at once.");
        var names = Enumerable.Range(from, to - from + 1).Select(n => $"{trimmedPrefix} {n}").ToList();
        return await ManagerLockedAsync<IReadOnlyList<int>>(callerSiteId, propertyId, async () =>
        {
            var stored = await StoredParentAsync(propertyId, parentId);
            return await LinkOrAddAreasAsync(propertyId, stored, names);
        });
    }

    public async Task RenameLocationAsync(int callerSiteId, int locationId, string name)
    {
        var propertyId = await PropertyOfLocationAsync(locationId);
        var trimmed = ValidName(name);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var loc = await LiveLocationAsync(locationId);
            await RequireNotSharedAsync(propertyId, locationId);
            // The root is no one's sibling: it shares the stored "no parent" with top-level areas, but not their names.
            if (loc.Kind != PropertyLocationKind.PropertyRoot)
                await RequireFreeLocationNamesAsync(propertyId, loc.ParentId, [trimmed], exceptId: loc.Id);
            loc.Name = trimmed;
            await loc.Update(db);
        });
    }

    public async Task MoveLocationAsync(int callerSiteId, int locationId, int newParentId)
    {
        var propertyId = await PropertyOfLocationAsync(locationId);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var loc = await LiveLocationAsync(locationId);
            if (loc.Kind == PropertyLocationKind.PropertyRoot) throw new TailBiteValidationException("The property's top location cannot be moved.");
            if (await TailBiteAreas.Query(db).Where(l => l.Id == locationId).Select(l => l.ParentId).SingleAsync() == newParentId) return;
            await RequireNotSharedAsync(propertyId, locationId);
            if (!await TailBiteAreas.Query(db).AnyAsync(l => l.Id == newParentId && l.PropertyId == propertyId && l.WorkflowState != Removed))
                throw new TailBiteValidationException("The new parent is not a location on this property.");
            var (snap, open) = await OpenContextAsync(propertyId);
            TailBiteMoveRules.Check(snap, open, locationId, newParentId);
            var stored = await StoredParentAsync(propertyId, newParentId);
            await RequireFreeLocationNamesAsync(propertyId, stored, [loc.Name], exceptId: loc.Id);
            loc.ParentId = stored;
            loc.SortOrder = await NextSortOrderAsync(propertyId, stored);
            await loc.Update(db);
        });
    }

    public async Task DeleteLocationAsync(int callerSiteId, int locationId)
    {
        var propertyId = await PropertyOfLocationAsync(locationId);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var loc = await TailBiteAreas.Query(db).SingleAsync(l => l.Id == locationId);
            if (loc.WorkflowState == Removed) return; // deleted while we waited: idempotent
            var (snap, open) = await OpenContextAsync(propertyId);
            // The stored subtree holds Halebid's subtree, plus areas of other modules stored below it.
            var subtree = await SharedAreaStore.SubtreeAsync(db, propertyId, locationId); // parents first
            var inSubtree = subtree.ToHashSet();
            // Decided per area (spec §2): one Halebid shares with another module is only unticked, and only while
            // Halebid points at nothing there; the areas only Halebid uses are deleted as before.
            var modules = await LiveModulesAsync(propertyId, subtree);
            var shared = subtree.Where(id => IsSharedWithHalebid(modules, id)).ToList();
            if (shared.Count > 0 && await _areaGuard.InUseAsync(shared))
                throw new TailBiteConflictException(SharedAreaInUse);
            // §5: refused only when the location or a descendant IS an open outbreak's summing node.
            if (TailBiteOpenOutbreaks.AtOrUnder(snap, open, locationId) || open.Any(o => inSubtree.Contains(o.Node)))
                throw new TailBiteConflictException("This location, or a location under it, has an open outbreak. Close the outbreak first.");
            if (loc.IsRoot) throw new TailBiteValidationException("The property's top location cannot be deleted.");
            foreach (var r in await db.TailBiteRules.Where(r => subtree.Contains(r.PropertyLocationId) && r.WorkflowState != Removed).ToListAsync())
                await r.Delete(db);
            await SharedAreaStore.SoftDeleteAsync(db, subtree, LocationModule.TailBite);
        });
    }

    public async Task SetOccupancyAsync(int callerSiteId, int locationId, int pigCount, DateTime validFromUtc)
    {
        var propertyId = await PropertyOfLocationAsync(locationId);
        if (pigCount < 0) throw new TailBiteValidationException("The pig count cannot be negative.");
        var validFrom = DateTime.SpecifyKind(validFromUtc, DateTimeKind.Utc);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            await LiveLocationAsync(locationId);
            var existing = await db.TailBiteOccupancies.FirstOrDefaultAsync(o => o.PropertyLocationId == locationId && o.ValidFrom == validFrom
                                                                                && o.WorkflowState != Removed);
            if (existing is null)
            {
                await new TailBiteOccupancy { PropertyLocationId = locationId, PigCount = pigCount, Source = TailBiteOccupancySource.Manual, ValidFrom = validFrom }.Create(db);
                return;
            }
            existing.PigCount = pigCount;
            existing.Source = TailBiteOccupancySource.Manual;
            await existing.Update(db);
        });
    }

    // ---------- action types ----------

    public async Task<IReadOnlyList<ActionTypeDto>> ListActionTypesAsync(int callerSiteId, int propertyId)
    {
        await access.RequireWorkerAsync(callerSiteId, propertyId);
        return await OrderedLiveActionTypes(propertyId).Select(a => new ActionTypeDto(a.Id, a.Code, a.Name, a.SortOrder)).ToListAsync();
    }

    public async Task<int> CreateActionTypeAsync(int callerSiteId, int propertyId, string name)
    {
        var trimmed = ValidName(name);
        return await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            await RequireFreeActionTypeNameAsync(propertyId, trimmed, exceptId: null);
            var maxOrder = await LiveActionTypes(propertyId).MaxAsync(a => (int?)a.SortOrder);
            // (PropertyId, Code) is unique and the Id is not known before the insert: a one-off placeholder, replaced right after.
            var type = new TailBiteActionType { PropertyId = propertyId, Code = $"CUSTOM_{Guid.NewGuid():N}", Name = trimmed,
                SortOrder = (maxOrder ?? -1) + 1 };
            await type.Create(db);
            type.Code = $"CUSTOM_{type.Id}";
            await type.Update(db);
            return type.Id;
        });
    }

    public async Task RenameActionTypeAsync(int callerSiteId, int actionTypeId, string name)
    {
        var propertyId = await PropertyOfActionTypeAsync(actionTypeId);
        var trimmed = ValidName(name);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var type = await LiveActionTypeAsync(actionTypeId);
            await RequireFreeActionTypeNameAsync(propertyId, trimmed, exceptId: actionTypeId);
            type.Name = trimmed;
            await type.Update(db);
        });
    }

    public async Task DeleteActionTypeAsync(int callerSiteId, int actionTypeId)
    {
        var propertyId = await PropertyOfActionTypeAsync(actionTypeId);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var type = await db.TailBiteActionTypes.SingleAsync(a => a.Id == actionTypeId);
            if (type.WorkflowState == Removed) return; // deleted while we waited: idempotent
            await type.Delete(db);
        });
    }

    // ---------- rules ----------

    public async Task<int> CreateRuleAsync(int callerSiteId, RuleInput input)
    {
        var propertyId = await PropertyOfLocationAsync(input.LocationId);
        return await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            await LiveLocationAsync(input.LocationId);
            var (snap, open) = await OpenContextAsync(propertyId);
            ValidateRule(snap, input);
            if (snap.Rules.Any(r => r.LocationId == input.LocationId))
                throw new TailBiteConflictException("This location already has a rule; edit it instead.");
            // §6.4: a new rule below the open outbreak's rule, on the path to or inside its summing node, would re-route its rows.
            var reroutesOpen = open.Any(o => input.LocationId != o.RuleLocationId
                && OutbreakEvaluator.IsDescendantOrSelf(snap, input.LocationId, o.RuleLocationId)
                && (OutbreakEvaluator.IsDescendantOrSelf(snap, o.Node, input.LocationId) || OutbreakEvaluator.IsDescendantOrSelf(snap, input.LocationId, o.Node)));
            if (reroutesOpen) throw new TailBiteConflictException("A rule cannot be added inside an open outbreak's area. Close the outbreak first.");
            var rule = new TailBiteRule { PropertyLocationId = input.LocationId, MinBittenPigs = input.MinBittenPigs, MinSevere = input.MinSevere,
                WindowDays = input.WindowDays, CountDepth = input.CountDepth };
            await rule.Create(db);
            return rule.Id;
        });
    }

    public async Task UpdateRuleAsync(int callerSiteId, int ruleId, RuleInput input)
    {
        var propertyId = await PropertyOfRuleAsync(ruleId);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var rule = await LiveRuleAsync(ruleId);
            if (input.LocationId != rule.PropertyLocationId)
                throw new TailBiteValidationException("A rule cannot move to another location; delete it and create a new one there.");
            var (snap, open) = await OpenContextAsync(propertyId);
            ValidateRule(snap, input);
            if (input.CountDepth != rule.CountDepth && open.Any(o => o.RuleId == ruleId))
                throw new TailBiteConflictException("The summing level cannot change while this rule has an open outbreak. Close the outbreak first.");
            (rule.MinBittenPigs, rule.MinSevere, rule.WindowDays, rule.CountDepth) = (input.MinBittenPigs, input.MinSevere, input.WindowDays, input.CountDepth);
            await rule.Update(db); // bumps Version; open outbreaks keep the RuleVersion they opened under
        });
    }

    public async Task DeleteRuleAsync(int callerSiteId, int ruleId)
    {
        var propertyId = await PropertyOfRuleAsync(ruleId);
        await ManagerLockedAsync(callerSiteId, propertyId, async () =>
        {
            var rule = await db.TailBiteRules.SingleAsync(r => r.Id == ruleId);
            if (rule.WorkflowState == Removed) return; // deleted while we waited: idempotent
            var (_, open) = await OpenContextAsync(propertyId);
            if (open.Any(o => o.RuleId == ruleId))
                throw new TailBiteConflictException("A rule with an open outbreak cannot be deleted. Close the outbreak first.");
            await rule.Delete(db);
        });
    }

    public async Task<RulePreview> PreviewRuleAsync(int callerSiteId, RuleInput input, int days = 90)
    {
        var propertyId = await PropertyOfLocationAsync(input.LocationId);
        await access.RequireManagerAsync(callerSiteId, propertyId);
        if (days is < 1 or > 365) throw new TailBiteValidationException("The preview period must be 1–365 days.");
        var now = clock.GetUtcNow().UtcDateTime;
        var snap = await loader.LoadAsync(propertyId, now.AddDays(-days), now);
        ValidateRule(snap, input);
        return RulePreviewSimulator.Simulate(snap, input);
    }

    // ---------- managers ----------

    public async Task SetManagerAsync(int propertyWorkerId, bool isManager)
    {
        var propertyId = await db.PropertyWorkers.Where(x => x.Id == propertyWorkerId && x.WorkflowState != Removed)
                             .Select(x => (int?)x.PropertyId).SingleOrDefaultAsync()
                         ?? throw new TailBiteNotFoundException("Property worker not found.");
        await propertyLock.RunLockedAsync(propertyId, async () =>
        {
            if (!await db.TailBiteProperties.AnyAsync(p => p.PropertyId == propertyId && p.Enabled))
                throw new TailBiteNotFoundException($"Tail bite is not enabled for property {propertyId}.");
            var pw = await db.PropertyWorkers.SingleAsync(x => x.Id == propertyWorkerId);
            if (pw.WorkflowState == Removed) throw new TailBiteNotFoundException("Property worker not found.");
            if (pw.TailBiteManager == isManager) return;
            pw.TailBiteManager = isManager;
            await pw.Update(db);
        });
    }

    // ---------- helpers ----------

    private Task ManagerLockedAsync(int callerSiteId, int propertyId, Func<Task> work)
        => TailBiteManagerLock.RunAsync(propertyLock, access, callerSiteId, propertyId, work);

    private Task<T> ManagerLockedAsync<T>(int callerSiteId, int propertyId, Func<Task<T>> work)
        => TailBiteManagerLock.RunAsync(propertyLock, access, callerSiteId, propertyId, work);

    // Tree + rules + open outbreaks, each open outbreak with its rule and the rule's location (§5, §6.4).
    private async Task<(EvaluationSnapshot Snap, List<OpenOutbreakRef> Open)> OpenContextAsync(int propertyId)
    {
        var snap = await loader.LoadTreeAsync(propertyId);
        return (snap, await TailBiteOpenOutbreaks.LoadAsync(db, propertyId));
    }

    private async Task<int> PropertyOfLocationAsync(int locationId)
        => await TailBiteAreas.Query(db).Where(l => l.Id == locationId && l.WorkflowState != Removed)
               .Select(l => (int?)l.PropertyId).SingleOrDefaultAsync()
           ?? throw TailBiteForbiddenException.NoAccess();

    private async Task<int> PropertyOfRuleAsync(int ruleId)
        => await (from r in db.TailBiteRules
                  join l in TailBiteAreas.Query(db) on r.PropertyLocationId equals l.Id
                  where r.Id == ruleId && r.WorkflowState != Removed
                  select (int?)l.PropertyId).SingleOrDefaultAsync()
           ?? throw TailBiteForbiddenException.NoAccess();

    private async Task<int> PropertyOfActionTypeAsync(int actionTypeId)
        => await db.TailBiteActionTypes.Where(a => a.Id == actionTypeId && a.WorkflowState != Removed)
               .Select(a => (int?)a.PropertyId).SingleOrDefaultAsync()
           ?? throw TailBiteForbiddenException.NoAccess();

    // A live Halebid area (tracked).
    private async Task<PropertyLocation> LiveLocationAsync(int locationId)
    {
        await RequireLiveLocationAsync(locationId);
        return await db.PropertyLocations.SingleAsync(l => l.Id == locationId);
    }

    private async Task RequireLiveLocationAsync(int locationId)
    {
        if (!await TailBiteAreas.Query(db).AnyAsync(l => l.Id == locationId && l.WorkflowState != Removed))
            throw new TailBiteNotFoundException("Location not found.");
    }

    // The parent to store for a live Halebid parent: the root is stored as none.
    private async Task<int?> StoredParentAsync(int propertyId, int parentId)
    {
        await RequireLiveLocationAsync(parentId);
        var root = await TailBiteAreas.RootAsync(db, propertyId);
        return root is null ? parentId : TailBiteAreas.StoredParent(parentId, root.Id);
    }

    /// <summary>
    /// One area per name under the stored parent, in the names' order (spec §2, "same name, same area"). A sibling of
    /// the same name that Halebid does not use is linked: Halebid's row is added (or revived) and it gets a QR code if it
    /// has none. A name Halebid already uses there refuses them all, as before.
    /// </summary>
    private async Task<List<int>> LinkOrAddAreasAsync(int propertyId, int? storedParentId, IReadOnlyList<string> names)
    {
        var siblings = await SharedAreaStore.FindSiblingsAsync(db, propertyId, storedParentId, names, exceptId: null);
        var modules = await LiveModulesAsync(propertyId, siblings.Select(x => x.Id).ToList());
        // A closed area keeps its name and is never linked: reopen it under "Compliance (ny)" › "Områder".
        var taken = siblings.Where(x => x.ClosedAt != null || UsedByHalebid(modules, x.Id)).Select(x => x.Name).ToList();
        if (taken.Count > 0) throw new TailBiteValidationException($"Already exists here: {string.Join(", ", taken.Order())}.");
        var order = await NextSortOrderAsync(propertyId, storedParentId);
        var ids = new List<int>();
        foreach (var name in names)
        {
            var sibling = siblings.FirstOrDefault(x => SharedAreaStore.SameName(x.Name, name));
            ids.Add(sibling is null ? await AddAreaAsync(propertyId, storedParentId, name, order++) : await LinkAreaAsync(sibling.Id));
        }
        return ids;
    }

    private async Task<int> LinkAreaAsync(int areaId)
    {
        var area = await db.PropertyLocations.SingleAsync(l => l.Id == areaId);
        if (string.IsNullOrEmpty(area.QrCode))
        {
            area.QrCode = TailBiteDefaults.NewQrCode();
            await area.Update(db);
        }
        await SharedAreaStore.AddModuleAsync(db, areaId, LocationModule.TailBite);
        return areaId;
    }

    /// <summary>A rename or move of an area another module also uses happens under "Compliance (ny)" › "Områder".</summary>
    private async Task RequireNotSharedAsync(int propertyId, int locationId)
    {
        if (OtherModules(await LiveModulesAsync(propertyId, [locationId]), locationId) is { } others)
            throw new TailBiteSharedAreaException(others);
    }

    /// <summary>
    /// The live module rows of the property's live areas, closed ones too (of <paramref name="areaIds"/> only, when
    /// given), each area's in enum order: a delete of the subtree judges a closed area below as any other.
    /// </summary>
    private async Task<Dictionary<int, List<LocationModule>>> LiveModulesAsync(int propertyId, IReadOnlyCollection<int>? areaIds = null)
    {
        var areas = db.PropertyLocations.Where(a => a.PropertyId == propertyId && a.WorkflowState != Removed);
        if (areaIds is not null)
        {
            var ids = areaIds.ToList();
            areas = areas.Where(a => ids.Contains(a.Id));
        }
        var rows = await (from m in db.PropertyLocationModules
                          join a in areas on m.PropertyLocationId equals a.Id
                          where m.WorkflowState != Removed
                          select new { m.PropertyLocationId, m.Module })
            .TagWith(TailBiteAreas.Tag).AsNoTracking().ToListAsync();
        return rows.GroupBy(r => r.PropertyLocationId)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Module).Distinct().Order().ToList());
    }

    /// <summary>The modules other than Halebid that use the area, or null when none does.</summary>
    private static IReadOnlyList<LocationModule>? OtherModules(Dictionary<int, List<LocationModule>> modules, int areaId)
    {
        if (!modules.TryGetValue(areaId, out var all)) return null;
        var others = all.Where(m => m != LocationModule.TailBite).ToList();
        return others.Count > 0 ? others : null;
    }

    private static bool UsedByHalebid(Dictionary<int, List<LocationModule>> modules, int areaId)
        => modules.TryGetValue(areaId, out var all) && all.Contains(LocationModule.TailBite);

    /// <summary>Halebid uses the area, and so does another module.</summary>
    private static bool IsSharedWithHalebid(Dictionary<int, List<LocationModule>> modules, int areaId)
        => UsedByHalebid(modules, areaId) && OtherModules(modules, areaId) is not null;

    private async Task<int> AddAreaAsync(int propertyId, int? storedParentId, string name, int sortOrder)
    {
        var area = new PropertyLocation { PropertyId = propertyId, ParentId = storedParentId, Kind = TailBiteAreas.KindFor(storedParentId),
            Name = name, SortOrder = sortOrder, QrCode = TailBiteDefaults.NewQrCode() };
        await area.Create(db);
        await SharedAreaStore.AddModuleAsync(db, area.Id, LocationModule.TailBite);
        return area.Id;
    }

    private async Task<TailBiteRule> LiveRuleAsync(int ruleId)
        => await db.TailBiteRules.SingleOrDefaultAsync(r => r.Id == ruleId && r.WorkflowState != Removed)
           ?? throw new TailBiteNotFoundException("Rule not found.");

    private async Task<TailBiteActionType> LiveActionTypeAsync(int actionTypeId)
        => await db.TailBiteActionTypes.SingleOrDefaultAsync(a => a.Id == actionTypeId && a.WorkflowState != Removed)
           ?? throw new TailBiteNotFoundException("Action type not found.");

    private IQueryable<TailBiteActionType> LiveActionTypes(int propertyId)
        => db.TailBiteActionTypes.Where(a => a.PropertyId == propertyId && a.WorkflowState != Removed);

    private IQueryable<TailBiteActionType> OrderedLiveActionTypes(int propertyId)
        => LiveActionTypes(propertyId).AsNoTracking().OrderBy(a => a.SortOrder).ThenBy(a => a.Id);

    // Names are unique among the live areas with the same stored parent, whichever module uses them.
    private async Task RequireFreeLocationNamesAsync(int propertyId, int? storedParentId, IReadOnlyCollection<string> names, int? exceptId)
    {
        var taken = (await SharedAreaStore.FindSiblingsAsync(db, propertyId, storedParentId, names, exceptId))
            .Select(l => l.Name).ToList();
        if (taken.Count > 0) throw new TailBiteValidationException($"Already exists here: {string.Join(", ", taken.Order())}.");
    }

    private async Task RequireFreeActionTypeNameAsync(int propertyId, string name, int? exceptId)
    {
        if (await LiveActionTypes(propertyId).AnyAsync(a => a.Name == name && (exceptId == null || a.Id != exceptId)))
            throw new TailBiteValidationException($"The action '{name}' already exists.");
    }

    // After the live Halebid areas with the same stored parent; the root is no one's sibling.
    private async Task<int> NextSortOrderAsync(int propertyId, int? storedParentId)
        => (await SharedAreaStore.LiveAndOpen(db, propertyId, LocationModule.TailBite)
                .Where(l => l.ParentId == storedParentId && l.Kind != PropertyLocationKind.PropertyRoot)
                .MaxAsync(l => (int?)l.SortOrder) ?? -1) + 1;

    private static string ValidName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed.Length is 0 or > MaxNameLength) throw new TailBiteValidationException($"A name must be 1–{MaxNameLength} characters.");
        return trimmed;
    }

    private static void ValidateRule(EvaluationSnapshot snap, RuleInput input)
    {
        if (input.MinBittenPigs is null && input.MinSevere is null) throw new TailBiteValidationException("Set at least one threshold.");
        if (input.MinBittenPigs is < 1 || input.MinSevere is < 1) throw new TailBiteValidationException("Thresholds must be at least 1.");
        if (input.WindowDays is < 1 or > 90) throw new TailBiteValidationException("The window must be 1–90 days.");
        if (input.CountDepth < OutbreakEvaluator.Depth(snap, input.LocationId)) throw new TailBiteValidationException("A rule cannot sum above its own location.");
    }
}
