#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>Who works on a property for adhoc: one query shared by the recipient rule and the live-sync audience.</summary>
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
}
