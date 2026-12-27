#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLogbooks;

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ComplianceModule;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The per-tenant logbook switch (phase 10, "Logbog"), a PluginConfigurationValues row read like
/// <see cref="SharedAreas.SharedAreasSwitch"/>: a missing, removed or unparsable row is off, and it counts only while
/// the compliance module is on. Nothing in the UI writes it: Microting sets the row for a pilot tenant.
/// </summary>
public static class LogbooksSwitch
{
    public const string SettingName = "BackendConfigurationSettings:ComplianceLogbooksEnabled";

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
