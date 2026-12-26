#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Access;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// One-off switch-on of adhoc visible push (D3): both flags are written "true" once per tenant, overwriting a stored
/// "false", and a marker records it. With the marker present nothing is written, so a later manual "false" sticks.
/// </summary>
public static class AdhocPushDefaults
{
    /// <summary>True when it applied the defaults, false when the marker was already there.</summary>
    public static async Task<bool> RunIfNeededAsync(BackendConfigurationPnDbContext db, TimeProvider time,
        CancellationToken ct = default)
    {
        // Any row counts, in any WorkflowState: the marker is never removed by anything but a deliberate reset.
        if (await db.PluginConfigurationValues.AsNoTracking()
                .AnyAsync(x => x.Name == AdhocSettings.PushDefaultsAppliedAtName, ct))
        {
            return false;
        }

        // Leader e-mails used to ride on the push flag. Freeze today's effective value in their own switch first, so
        // turning push on does not start e-mail anywhere.
        if (!await db.PluginConfigurationValues.AsNoTracking().AnyAsync(
                x => x.Name == AdhocSettings.DispatchEmailEnabledName
                     && x.WorkflowState != Constants.WorkflowStates.Removed, ct))
        {
            var pushIsOn = await AdhocSettings.ReadFlagAsync(db, AdhocSettings.DispatchPushEnabledName, ct);
            await AdhocSettings.WriteSettingAsync(db, AdhocSettings.DispatchEmailEnabledName,
                pushIsOn ? "true" : "false", ct);
        }

        await AdhocSettings.WriteSettingAsync(db, AdhocSettings.DispatchPushEnabledName, "true", ct);
        await AdhocSettings.WriteSettingAsync(db, AdhocSettings.ReminderPushEnabledName, "true", ct);
        await AdhocSettings.WriteSettingAsync(db, AdhocSettings.PushDefaultsAppliedAtName,
            time.GetUtcNow().UtcDateTime.ToString("O", CultureInfo.InvariantCulture), ct);
        return true;
    }
}
