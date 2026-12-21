#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>
/// The per-tenant gate of control reminders, a PluginConfigurationValues row read as
/// <see cref="ComplianceModuleSwitch"/> reads its row: on only for a live row whose value is <c>true</c> (any case);
/// a missing, removed or unparsable row is off. A deployed plugin can meet a service that does not know
/// <c>control_reminder</c> yet, so a tenant gets this row only once it runs the service that delivers them. No seed,
/// no migration.
/// </summary>
public static class ControlRemindersSwitch
{
    public const string SettingName = "BackendConfigurationSettings:ControlRemindersEnabled";

    public static async Task<bool> IsEnabledAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default)
    {
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == SettingName && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.Id)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return bool.TryParse(value, out var enabled) && enabled;
    }
}
