#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using ChemicalInventoryService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using TailBite;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Adhoc's own area dialogs while the shared-areas switch is on (6c, p6s4, spec §2 and §7). They keep their permission
/// (anyone with a role on the property) and their answers: a duplicate create is skipped silently, a refusal is an
/// <see cref="ArgumentException"/> (REST: success=false with the message; gRPC: InvalidArgument). Adhoc has full power
/// over areas only it uses; on an area another module also uses, rename is refused and delete means "untick".
/// </summary>
public static class AdhocSharedAreaWrites
{
    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// Each new name (trimmed; empty ones, repeats and names of a live Adhoc area are skipped) becomes a top-level
    /// area used in Adhoc with its twin: a same-named open top-level area gets the Adhoc row (same name, same area),
    /// a closed one keeps its name and the name is skipped, otherwise a new room is made.
    /// </summary>
    public static async Task CreateAsync(BackendConfigurationPnDbContext db, int propertyId, IEnumerable<string?> names)
    {
        var wanted = names.Select(n => n?.Trim() ?? "").Where(n => n.Length > 0).ToList();
        await Writer(db).RunAsync(propertyId, async () =>
        {
            var seen = new HashSet<string>(await db.AdhocAreas
                .Where(a => a.PropertyId == propertyId && a.WorkflowState != Removed)
                .Select(a => a.Name).ToListAsync().ConfigureAwait(false), StringComparer.OrdinalIgnoreCase);
            foreach (var name in wanted.Where(seen.Add))
            {
                var sibling = await SharedAreaStore.FindSiblingAsync(db, propertyId, null, name, null)
                    .ConfigureAwait(false);
                if (sibling is { ClosedAt: not null })
                {
                    continue;
                }

                var area = sibling ?? await AdhocTwins.CreateRoomAsync(db, propertyId, name).ConfigureAwait(false);
                await SharedAreaStore.AddModuleAsync(db, area.Id, LocationModule.Adhoc).ConfigureAwait(false);
                await AdhocTwins.EnsureTwinAsync(db, area).ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Renames a twin together with its area; null when <paramref name="twin"/> is an ordinary Adhoc area (the caller
    /// renames it as before).
    /// </summary>
    public static async Task<AdhocArea?> RenameAsync(BackendConfigurationPnDbContext db, AdhocArea twin, string name)
    {
        if (await AdhocTwins.AreaOfAsync(db, twin.Id).ConfigureAwait(false) is not { } area)
        {
            return null;
        }

        return await Writer(db).RunAsync(area.PropertyId, async () =>
        {
            var tracked = await db.PropertyLocations.SingleAsync(x => x.Id == area.Id).ConfigureAwait(false);
            RequireOnlyAdhoc(await OtherModulesAsync(db, tracked.Id).ConfigureAwait(false));
            if (await SharedAreaStore.FindSiblingAsync(db, tracked.PropertyId, tracked.ParentId, name, tracked.Id)
                    .ConfigureAwait(false) is not null
                || await db.AdhocAreas.AnyAsync(a => a.Id != twin.Id && a.PropertyId == tracked.PropertyId
                                                     && a.WorkflowState != Removed && a.Name.ToLower() == name.ToLower())
                    .ConfigureAwait(false))
            {
                throw new ArgumentException($"An area named '{name}' already exists on this property.", nameof(name));
            }

            tracked.Name = name;
            await tracked.Update(db).ConfigureAwait(false);
            await AdhocTwins.RenameAsync(db, tracked.Id, name).ConfigureAwait(false);
            return await db.AdhocAreas.AsNoTracking().SingleAsync(a => a.Id == twin.Id).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes a twin; false when <paramref name="twin"/> is an ordinary Adhoc area (the caller deletes it as before).
    /// On an area only Adhoc uses, the twin goes as today (its tasks keep their AreaId) and so does the area, unless an
    /// area below it is still used in Adhoc. On a shared area it only unticks Adhoc, which is refused while a task
    /// points at the twin.
    /// </summary>
    public static async Task<bool> DeleteAsync(BackendConfigurationPnDbContext db, AdhocArea twin)
    {
        if (await AdhocTwins.AreaOfAsync(db, twin.Id).ConfigureAwait(false) is not { } area)
        {
            return false;
        }

        await Writer(db).RunAsync(area.PropertyId, async () =>
        {
            var subtree = await SharedAreaStore.SubtreeAsync(db, area.PropertyId, area.Id).ConfigureAwait(false);
            var below = subtree.Skip(1).ToList();
            if (await db.PropertyLocationModules.AnyAsync(m => below.Contains(m.PropertyLocationId)
                                                               && m.Module == LocationModule.Adhoc
                                                               && m.WorkflowState != Removed).ConfigureAwait(false))
            {
                throw new ArgumentException(
                    "Et område under dette bruges også i Adhoc. Fjern det først.", nameof(twin));
            }

            if ((await OtherModulesAsync(db, area.Id).ConfigureAwait(false)).Count > 0
                && await AdhocTwins.HaveTasksAsync(db, [area.Id]).ConfigureAwait(false))
            {
                throw new ArgumentException(
                    "Området bruges også i et andet modul og har opgaver. Det kan ikke fjernes fra Adhoc.",
                    nameof(twin));
            }

            await AdhocTwins.RemoveAsync(db, [area.Id]).ConfigureAwait(false);
            await SharedAreaStore.SoftDeleteAsync(db, subtree, LocationModule.Adhoc).ConfigureAwait(false);
        }).ConfigureAwait(false);
        return true;
    }

    /// <summary>The live modules on the area other than Adhoc.</summary>
    public static Task<List<LocationModule>> OtherModulesAsync(BackendConfigurationPnDbContext db, int areaId) =>
        db.PropertyLocationModules.AsNoTracking()
            .Where(m => m.PropertyLocationId == areaId && m.WorkflowState != Removed && m.Module != LocationModule.Adhoc)
            .Select(m => m.Module).Distinct().OrderBy(m => m)
            .ToListAsync();

    /// <summary>"Området bruges også i …": a shared area is renamed or deleted only in "Områder".</summary>
    private static void RequireOnlyAdhoc(IReadOnlyCollection<LocationModule> others)
    {
        if (others.Count > 0)
        {
            throw new ArgumentException(
                $"Området bruges også i {string.Join(", ", others.Select(ChemicalPlaces.ModuleName))}. " +
                "Omdøb eller slet det under Compliance (ny) › Områder.");
        }
    }

    private static SharedAreaWriter Writer(BackendConfigurationPnDbContext db) =>
        new(db, new TailBitePropertyLock(db));
}
