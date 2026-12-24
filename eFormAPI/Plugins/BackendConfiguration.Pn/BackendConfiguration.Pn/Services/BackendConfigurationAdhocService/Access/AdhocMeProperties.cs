#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// The properties an actor works with in Adhoc: <c>AdhocMeModel.PropertyIds</c>, and the adhoc property groups a web
/// user may join on the live hub (<see cref="LiveSync.AdhocLivePropertyAccess"/>). One rule for both.
/// </summary>
internal static class AdhocMeProperties
{
    /// <summary>Every live property for Owner / Web Adhoc; otherwise the leader's and employee's properties (unordered).</summary>
    public static async Task<List<int>> IdsAsync(BackendConfigurationPnDbContext db, AdhocAccess access) =>
        access.LeaderScopePropertyIds == null
            ? await db.Properties.Where(p => p.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(p => p.Id).ToListAsync()
            : access.LeaderPropertyIds.Union(access.EmployeePropertyIds).ToList();
}
