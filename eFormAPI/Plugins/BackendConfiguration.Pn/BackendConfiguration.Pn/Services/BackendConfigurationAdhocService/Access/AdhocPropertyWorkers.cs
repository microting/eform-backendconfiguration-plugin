#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Leder;

/// <summary>Who works on a property for adhoc: who may receive tasks, and who holds a role there in the app.</summary>
internal static class AdhocPropertyWorkers
{
    /// <summary>The live sites of the property that may receive tasks (TaskManagementEnabled when enforced).</summary>
    public static async Task<HashSet<int>> SiteIdsAsync(BackendConfigurationPnDbContext db, int propertyId,
        CancellationToken ct = default)
    {
        var enforced = await AdhocSettings.IsAccessEnforcedAsync(db, ct);
        return (await db.PropertyWorkers.AsNoTracking()
                .Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != Constants.WorkflowStates.Removed
                             && (!enforced || pw.TaskManagementEnabled != false))
                .Select(pw => pw.WorkerId)
                .ToListAsync(ct))
            .ToHashSet();
    }

    /// <summary>
    /// The sites with the app's Employee-or-higher role on the property, the rule of <see cref="AdhocAccessResolver"/>:
    /// <see cref="SiteIdsAsync"/> plus, while access is enforced, live leader sites whose row has
    /// TaskManagementEnabled = false (a leader's role does not depend on that flag). Wider than who may receive tasks.
    /// </summary>
    public static async Task<HashSet<int>> AppRoleSiteIdsAsync(BackendConfigurationPnDbContext db, int propertyId,
        CancellationToken ct = default)
    {
        var rows = await db.PropertyWorkers.AsNoTracking()
            .Where(pw => pw.PropertyId == propertyId && pw.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(pw => new { pw.WorkerId, pw.TaskManagementEnabled })
            .ToListAsync(ct);
        var enforced = await AdhocSettings.IsAccessEnforcedAsync(db, ct);
        var sites = rows.Where(r => !enforced || r.TaskManagementEnabled != false).Select(r => r.WorkerId).ToHashSet();
        var withoutTaskManagement = rows.Select(r => r.WorkerId).Where(id => !sites.Contains(id)).ToList();
        // The app audience: a role leader counts while the Rolle-rettigheder switch is on (R17a).
        sites.UnionWith(await LederAssignmentStore.AppLederSiteIdsAsync(db, withoutTaskManagement));
        return sites;
    }
}
