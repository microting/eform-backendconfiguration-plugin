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
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>One module's part of turning the shared-areas switch on, per property (spec §6, §7).</summary>
public interface ISharedAreasSwitchStep
{
    /// <summary>What <see cref="RunAsync"/> would do now, without writing.</summary>
    Task<(int Linked, int Created)> PreviewAsync(int propertyId, CancellationToken ct = default);

    /// <summary>Links what is still unlinked; runs inside the property's shared-area write.</summary>
    Task<(int Linked, int Created)> RunAsync(int propertyId, CancellationToken ct = default);
}

/// <summary>
/// Adhoc's part (spec §7): each live Adhoc area without a link gets a top-level area of its name, an open one that
/// exists (Linked) or a new room (Created), with the Adhoc row and the link. <c>AdhocTaskEntity.AreaId</c> and the
/// Adhoc area itself are not written. A name taken by a closed area, or by an area that already has a twin, gets
/// "&lt;navn&gt; (2)" (then 3, …).
/// </summary>
public sealed class AdhocSwitchStep(BackendConfigurationPnDbContext db) : ISharedAreasSwitchStep
{
    private const string Removed = Constants.WorkflowStates.Removed;

    public async Task<(int Linked, int Created)> PreviewAsync(int propertyId, CancellationToken ct = default)
    {
        var plan = await PlanAsync(propertyId, ct).ConfigureAwait(false);
        return (plan.Count(x => x.Target is not null), plan.Count(x => x.Target is null));
    }

    public async Task<(int Linked, int Created)> RunAsync(int propertyId, CancellationToken ct = default)
    {
        var linked = 0;
        var created = 0;
        foreach (var (adhocArea, target, name) in await PlanAsync(propertyId, ct).ConfigureAwait(false))
        {
            var areaId = target?.Id
                         ?? (await AdhocTwins.CreateRoomAsync(db, propertyId, name, ct).ConfigureAwait(false)).Id;
            await SharedAreaStore.AddModuleAsync(db, areaId, LocationModule.Adhoc, ct).ConfigureAwait(false);
            await AdhocTwins.LinkAsync(db, adhocArea.Id, areaId, ct).ConfigureAwait(false);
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

    /// <summary>Each unlinked Adhoc area, the open top-level area it joins (null: a new one), and the new one's name.</summary>
    private async Task<List<(AdhocArea AdhocArea, PropertyLocation? Target, string Name)>> PlanAsync(int propertyId,
        CancellationToken ct)
    {
        var liveLinked = AdhocTwins.LiveLinks(db)
            .Where(l => db.AdhocAreas.Any(a => a.Id == l.AdhocAreaId && a.WorkflowState != Removed));
        var linkedTwins = await liveLinked.Select(l => l.AdhocAreaId).ToListAsync(ct).ConfigureAwait(false);
        var linkedAreas = (await liveLinked.Select(l => l.PropertyLocationId).ToListAsync(ct).ConfigureAwait(false))
            .ToHashSet();
        var unlinked = await db.AdhocAreas.AsNoTracking()
            .Where(a => a.PropertyId == propertyId && a.WorkflowState != Removed && !linkedTwins.Contains(a.Id))
            .OrderBy(a => a.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var topLevel = await db.PropertyLocations.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.ParentId == null && x.WorkflowState != Removed
                        && x.Kind != PropertyLocationKind.PropertyRoot)
            .ToListAsync(ct).ConfigureAwait(false);
        var takenNames = topLevel.Select(x => x.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var plan = new List<(AdhocArea, PropertyLocation?, string)>();
        foreach (var adhocArea in unlinked)
        {
            var name = adhocArea.Name.Trim();
            var target = topLevel.Where(x => SharedAreaStore.SameName(x.Name, name)).OrderBy(x => x.Id)
                .FirstOrDefault(x => x.ClosedAt is null && !linkedAreas.Contains(x.Id));
            if (target is not null)
            {
                linkedAreas.Add(target.Id);
                plan.Add((adhocArea, target, target.Name));
                continue;
            }

            var free = name;
            for (var n = 2; takenNames.Contains(free); n++)
            {
                free = $"{name} ({n})";
            }

            takenNames.Add(free);
            plan.Add((adhocArea, null, free));
        }

        return plan;
    }
}
