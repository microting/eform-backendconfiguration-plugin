#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceModule;

/// <summary>
/// The per-tenant switch of the compliance module, a PluginConfigurationValues row. On only for a live row whose
/// value is <c>true</c> (any case); a missing, removed or unparsable row is off. Every new path of the module reads
/// it first, so a tenant with the switch off sees nothing new.
/// </summary>
public static class ComplianceModuleSwitch
{
    public const string SettingName = "BackendConfigurationSettings:ComplianceModuleEnabled";

    public static async Task<bool> IsEnabledAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default)
    {
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == SettingName && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.Id)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct);
        return bool.TryParse(value, out var enabled) && enabled;
    }
}
