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

    /// <summary>
    /// Where a web create without recipients lands (spec §5.2, decision H3). False (the default): "ny", because the
    /// web cannot dispatch a "fordel" task before the phase-2 Udsend UI exists. Phase 2 turns it on: "fordel".
    /// The app's submit-only path (locked rules) uses "fordel" regardless.
    /// </summary>
    public const string WebCreateWithoutRecipientsToDistributeName =
        "BackendConfigurationSettings:AdhocWebCreateWithoutRecipientsToDistribute";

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

    /// <summary><see cref="WebCreateWithoutRecipientsToDistributeName"/>: false when missing, removed or unparsable.</summary>
    public static Task<bool> IsWebCreateWithoutRecipientsToDistributeAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default) => ReadFlagAsync(db, WebCreateWithoutRecipientsToDistributeName, ct);

    private static async Task<bool> ReadFlagAsync(BackendConfigurationPnDbContext db, string name, CancellationToken ct)
    {
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == name && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct);
        return bool.TryParse(value?.Trim(), out var on) && on;
    }
}
