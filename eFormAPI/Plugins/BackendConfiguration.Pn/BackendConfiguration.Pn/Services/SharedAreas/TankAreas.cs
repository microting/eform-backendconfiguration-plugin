#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Slurry tanks on the shared areas (6c, p6s3, R14). A tank stays one <see cref="AreaRule"/> of a Type2 area ("03.
/// Flydelag"); while the shared-areas switch is on it is linked through <see cref="AreaRulePlace"/> to a top-level
/// outdoor area used in "Tankopgaver". Nothing on the rule, its planning, tags, folder or cases is written here.
/// Only code that runs while the switch is on calls this.
/// </summary>
public static class TankAreas
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private static readonly AsyncLocal<bool> Quiet = new();

    /// <summary>
    /// True inside <see cref="Silence"/>: the area-rule hooks then do nothing, so a write that "Områder" starts on a
    /// tank (a rename, a tick) does not come back to "Områder" (the loop marker of spec §6).
    /// </summary>
    public static bool Silenced => Quiet.Value;

    /// <summary>Silences the area-rule hooks for the current async flow until disposed.</summary>
    public static IDisposable Silence()
    {
        Quiet.Value = true;
        return new Reset();
    }

    private sealed class Reset : IDisposable
    {
        public void Dispose() => Quiet.Value = false;
    }

    /// <summary>The live links of live tank rules.</summary>
    public static IQueryable<AreaRulePlace> LiveLinks(BackendConfigurationPnDbContext db) =>
        db.AreaRulePlaces.Where(x => x.WorkflowState != Removed
                                     && db.AreaRules.Any(r => r.Id == x.AreaRuleId && r.WorkflowState != Removed));

    /// <summary>The live tank rules of a property (live rules of a Type2 area), oldest first.</summary>
    public static IQueryable<AreaRule> Rules(BackendConfigurationPnDbContext db, int propertyId) =>
        db.AreaRules.Where(r => r.PropertyId == propertyId && r.WorkflowState != Removed
                                && db.Areas.Any(a => a.Id == r.AreaId && a.Type == AreaTypesEnum.Type2))
            .OrderBy(r => r.Id);

    /// <summary>The id of the live tank rule linked to the area, or null.</summary>
    public static Task<int?> RuleOfAsync(BackendConfigurationPnDbContext db, int areaId, CancellationToken ct = default) =>
        LiveLinks(db).Where(x => x.PropertyLocationId == areaId).Select(x => (int?)x.AreaRuleId)
            .FirstOrDefaultAsync(ct);

    /// <summary>The live area the rule is linked to, or null.</summary>
    public static Task<PropertyLocation?> AreaOfAsync(BackendConfigurationPnDbContext db, int ruleId,
        CancellationToken ct = default) =>
        db.AreaRulePlaces.Where(x => x.WorkflowState != Removed && x.AreaRuleId == ruleId)
            .Join(db.PropertyLocations.Where(a => a.WorkflowState != Removed), l => l.PropertyLocationId, a => a.Id,
                (l, a) => a)
            .FirstOrDefaultAsync(ct)!;

    /// <summary>True while a live tank rule is linked to one of the areas.</summary>
    public static Task<bool> HaveRulesAsync(BackendConfigurationPnDbContext db, IReadOnlyCollection<int> areaIds,
        CancellationToken ct = default)
    {
        var ids = areaIds.ToList();
        return LiveLinks(db).AnyAsync(x => ids.Contains(x.PropertyLocationId), ct);
    }

    /// <summary>The tank's name: its first non-empty live translation by language, trimmed; null when it has none.</summary>
    public static async Task<string?> NameAsync(BackendConfigurationPnDbContext db, int ruleId,
        CancellationToken ct = default) =>
        (await db.AreaRuleTranslations
            .Where(t => t.AreaRuleId == ruleId && t.WorkflowState != Removed && t.Name != null && t.Name != "")
            .OrderBy(t => t.LanguageId)
            .Select(t => t.Name)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false))?.Trim();

    /// <summary>What <see cref="LinkAsync"/> would do for each unlinked tank of the property, without writing.</summary>
    public static async Task<List<(int RuleId, PropertyLocation? Target, string Name)>> PlanAsync(
        BackendConfigurationPnDbContext db, int propertyId, CancellationToken ct = default)
    {
        var linked = LiveLinks(db).Select(x => x.AreaRuleId);
        var unlinked = await Rules(db, propertyId).Where(r => !linked.Contains(r.Id)).Select(r => r.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var topLevel = await SharedAreaStore.TopLevel(db, propertyId).AsNoTracking()
            .ToListAsync(ct).ConfigureAwait(false);
        var takenAreas = (await LiveLinks(db).Select(x => x.PropertyLocationId).ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        var takenNames = topLevel.Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var plan = new List<(int, PropertyLocation?, string)>();
        foreach (var ruleId in unlinked)
        {
            var name = await NameAsync(db, ruleId, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var target = topLevel.Where(x => x.Kind == PropertyLocationKind.Outdoor && x.ClosedAt == null
                                             && SharedAreaStore.SameName(x.Name, name) && !takenAreas.Contains(x.Id))
                .OrderBy(x => x.Id).FirstOrDefault();
            if (target is not null)
            {
                takenAreas.Add(target.Id);
                plan.Add((ruleId, target, target.Name));
                continue;
            }

            var free = SharedAreaStore.FreeName(takenNames, name);
            // A name "Områder" would refuse makes no area: the tank stays unlinked.
            if (!SharedAreaStore.IsValidName(free))
            {
                continue;
            }

            takenNames.Add(free);
            plan.Add((ruleId, null, free));
        }

        return plan;
    }

    /// <summary>
    /// Links every unlinked tank of the property: to a live, open, top-level outdoor area of its name that no other
    /// tank has (Linked), or to a new one, named "&lt;navn&gt; (2)" (then 3, …) when the name is taken (Created).
    /// The area gets the Tankopgaver row.
    /// </summary>
    public static async Task<(int Linked, int Created)> LinkAsync(BackendConfigurationPnDbContext db, int propertyId,
        CancellationToken ct = default)
    {
        var linked = 0;
        var created = 0;
        foreach (var (ruleId, target, name) in await PlanAsync(db, propertyId, ct).ConfigureAwait(false))
        {
            var areaId = target?.Id
                         ?? (await SharedAreaStore.CreateTopLevelAsync(db, propertyId, PropertyLocationKind.Outdoor,
                             name, ct).ConfigureAwait(false)).Id;
            await LinkRuleAsync(db, ruleId, areaId, ct).ConfigureAwait(false);
            if (target is null)
            {
                created++;
            }
            else
            {
                linked++;
            }
        }

        return (linked, created);
    }

    /// <summary>Links the rule to the area and gives the area the Tankopgaver row. A removed link row is reused.</summary>
    public static async Task LinkRuleAsync(BackendConfigurationPnDbContext db, int ruleId, int areaId,
        CancellationToken ct = default)
    {
        await SharedAreaStore.AddModuleAsync(db, areaId, LocationModule.TankTasks, ct).ConfigureAwait(false);
        var rows = await db.AreaRulePlaces.Where(x => x.AreaRuleId == ruleId || x.PropertyLocationId == areaId)
            .OrderBy(x => x.Id).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Any(x => x.WorkflowState != Removed && x.AreaRuleId == ruleId && x.PropertyLocationId == areaId))
        {
            return;
        }

        // A live link of a rule deleted meanwhile is dead: it gives its keys up.
        foreach (var row in rows.Where(x => x.WorkflowState != Removed && x.AreaRuleId != ruleId))
        {
            if (await db.AreaRules.AnyAsync(r => r.Id == row.AreaRuleId && r.WorkflowState != Removed, ct)
                    .ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Area {areaId} is already linked to tank {row.AreaRuleId}.");
            }
        }

        if (rows.Count > 0)
        {
            // Dead or removed rows: the spare ones are dropped (their history stays in the Versions table, which has
            // no foreign key to them), so the first can take both keys.
            db.AreaRulePlaces.RemoveRange(rows.Skip(1));
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            var reused = rows[0];
            reused.AreaRuleId = ruleId;
            reused.PropertyLocationId = areaId;
            reused.WorkflowState = Constants.WorkflowStates.Created;
            await reused.Update(db).ConfigureAwait(false);
            return;
        }

        await new AreaRulePlace { AreaRuleId = ruleId, PropertyLocationId = areaId }.Create(db).ConfigureAwait(false);
    }

    /// <summary>
    /// A deleted tank leaves its area: the link is removed, then the Tankopgaver row; the area goes too unless another
    /// module (or an area below it) keeps it.
    /// </summary>
    public static async Task UnlinkAsync(BackendConfigurationPnDbContext db, int ruleId, CancellationToken ct = default)
    {
        var links = await db.AreaRulePlaces.Where(x => x.AreaRuleId == ruleId && x.WorkflowState != Removed)
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var link in links)
        {
            await link.Delete(db).ConfigureAwait(false);
            var area = await db.PropertyLocations.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == link.PropertyLocationId && a.WorkflowState != Removed, ct)
                .ConfigureAwait(false);
            if (area is not null)
            {
                var subtree = await SharedAreaStore.SubtreeAsync(db, area.PropertyId, area.Id, ct).ConfigureAwait(false);
                await SharedAreaStore.SoftDeleteAsync(db, subtree, LocationModule.TankTasks, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// A tank deleted by a caller who may not write areas leaves its link only: the area and its Tankopgaver row stay
    /// for an admin to untick or delete in "Områder".
    /// </summary>
    public static async Task RemoveLinksAsync(BackendConfigurationPnDbContext db, int ruleId,
        CancellationToken ct = default)
    {
        foreach (var link in await db.AreaRulePlaces.Where(x => x.AreaRuleId == ruleId && x.WorkflowState != Removed)
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            await link.Delete(db).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The linked area takes the tank's name (a rename in the area-rule screen). A name another top-level area has
    /// gives "&lt;navn&gt; (2)" (then 3, …), and an Adhoc twin follows. Returns whether the area was renamed.
    /// </summary>
    public static async Task<bool> RenameAreaAsync(BackendConfigurationPnDbContext db, int ruleId,
        CancellationToken ct = default)
    {
        var area = await AreaOfAsync(db, ruleId, ct).ConfigureAwait(false);
        var name = await NameAsync(db, ruleId, ct).ConfigureAwait(false);
        if (area is null || string.IsNullOrEmpty(name) || area.Name == name)
        {
            return false;
        }

        var taken = (await SharedAreaStore.TopLevel(db, area.PropertyId).Where(x => x.Id != area.Id)
                .Select(x => x.Name).ToListAsync(ct).ConfigureAwait(false))
            .Select(x => x.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var free = SharedAreaStore.FreeName(taken, name);
        if (!SharedAreaStore.IsValidName(free))
        {
            return false;
        }

        var tracked = await db.PropertyLocations.SingleAsync(x => x.Id == area.Id, ct).ConfigureAwait(false);
        tracked.Name = free;
        await tracked.Update(db).ConfigureAwait(false);
        // An area Adhoc also uses keeps its twin's name in step, as a rename in "Områder" does.
        await AdhocTwins.RenameAsync(db, tracked.Id, tracked.Name, ct).ConfigureAwait(false);
        return true;
    }

}
