#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The per-tenant "Rolle-rettigheder" switch (R17a), a PluginConfigurationValues row read like
/// <see cref="ComplianceLogbooks.LogbooksSwitch"/>: a missing, removed or unparsable row is off, and it counts only
/// while the compliance module is on. Never seeded; an admin writes it in Medarbejdere › Opsætning. While it is on, a
/// worker whose role has IsLeader is a Leder on their site as if ticked (<see cref="Leder.LederAssignmentStore"/>).
/// </summary>
public static class ComplianceRoleRightsSwitch
{
    public const string SettingName = "BackendConfigurationSettings:ComplianceRoleRightsEnabled";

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

    /// <summary>Written by <see cref="PluginSwitchRow"/>.</summary>
    public static Task SetAsync(BackendConfigurationPnDbContext db, bool enabled, CancellationToken ct = default) =>
        PluginSwitchRow.SetAsync(db, SettingName, enabled, ct);
}
