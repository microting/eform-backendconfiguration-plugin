namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>Per-tenant Adhoc switches. Read with safe defaults; never seeded.</summary>
public static class AdhocSettings
{
    public const string AccessEnforcedName = "BackendConfigurationSettings:AdhocAccessEnforced";

    /// <summary>§7.4: false when the row is missing, removed or unparsable.</summary>
    public static async Task<bool> IsAccessEnforcedAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default)
    {
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == AccessEnforcedName && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct);
        return bool.TryParse(value?.Trim(), out var enforced) && enforced;
    }
}
