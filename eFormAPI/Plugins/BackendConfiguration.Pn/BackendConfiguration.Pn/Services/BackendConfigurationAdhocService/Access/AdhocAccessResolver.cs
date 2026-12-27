#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Leder;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// Employee properties = live PropertyWorkers rows of the actor's sites (when enforced, only rows with
/// TaskManagementEnabled not false); Leader properties = live PropertyWorkers rows of the actor's sites that carry a
/// live Leder flag (LederAssignmentStore, decision F4). Web roles that hold everywhere (Owner, Web Adhoc) are decided by
/// <see cref="AdhocAccess"/> itself from the actor's flags.
/// </summary>
public sealed class AdhocAccessResolver(BackendConfigurationPnDbContext db) : IAdhocAccessResolver
{
    private readonly Dictionary<AdhocActor, AdhocAccess> _cache = new(ReferenceEqualityComparer.Instance);

    public async Task<AdhocAccess> ResolveAsync(AdhocActor actor, CancellationToken ct = default)
    {
        if (_cache.TryGetValue(actor, out var cached))
        {
            return cached;
        }

        var enforced = await AdhocSettings.IsAccessEnforcedAsync(db, ct);
        var siteIds = actor.SiteIds.ToList();

        var rows = siteIds.Count == 0
            ? []
            : await db.PropertyWorkers.AsNoTracking()
                .Where(pw => siteIds.Contains(pw.WorkerId) && pw.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(pw => new { pw.PropertyId, SiteId = pw.WorkerId, pw.TaskManagementEnabled })
                .ToListAsync(ct);

        // R17a: a role leader is a leader in the app only; a web user's leader rights stay tick-only.
        var leaderSites = actor.Channel == AdhocChannel.App
            ? await LederAssignmentStore.AppLederSiteIdsAsync(db, siteIds)
            : await LederAssignmentStore.LiveSiteIdsAsync(db, siteIds);

        var employeeRows = rows.Where(r => !enforced || r.TaskManagementEnabled != false).ToList();
        var siteIdsByProperty = employeeRows
            .GroupBy(r => r.PropertyId)
            .ToDictionary(g => g.Key, IReadOnlyList<int> (g) => g.Select(r => r.SiteId).Distinct().Order().ToList());
        var leaderPropertyIds = rows.Where(r => leaderSites.Contains(r.SiteId)).Select(r => r.PropertyId).ToHashSet();

        var access = new AdhocAccess(actor, enforced, siteIdsByProperty.Keys.ToHashSet(), leaderPropertyIds,
            siteIdsByProperty);
        _cache[actor] = access;
        return access;
    }
}
