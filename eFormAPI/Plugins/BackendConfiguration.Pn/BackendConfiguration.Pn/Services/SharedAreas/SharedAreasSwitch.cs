#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The per-tenant setting "Brug fælles områder i Adhoc og flydelag", a PluginConfigurationValues row read like
/// <see cref="ComplianceModuleSwitch"/>: a missing, removed or unparsable row is off. It counts only while the
/// compliance module is on. In 6a nothing writes it, and only the shared areas' tree reads it.
/// </summary>
public static class SharedAreasSwitch
{
    public const string SettingName = "BackendConfigurationSettings:SharedAreasAdhocAndTanksEnabled";

    public static async Task<bool> IsEnabledAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default)
    {
        if (!await ComplianceModuleSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false))
        {
            return false;
        }

        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == SettingName && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.Id)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return bool.TryParse(value, out var enabled) && enabled;
    }
}
