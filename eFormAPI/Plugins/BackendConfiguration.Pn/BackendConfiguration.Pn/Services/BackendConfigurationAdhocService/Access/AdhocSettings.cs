#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using MySqlConnector;

/// <summary>Per-tenant Adhoc switches. Read with safe defaults; never seeded.</summary>
public static class AdhocSettings
{
    public const string AccessEnforcedName = "BackendConfigurationSettings:AdhocAccessEnforced";

    /// <summary>
    /// Where a web create without recipients lands (spec §5.2, decision H3, WS-O O7). True (the default since the
    /// side panel ships Udsend): "fordel". A tenant row "false" rolls back to "ny".
    /// The app's submit-only path (locked rules) uses "fordel" regardless.
    /// </summary>
    public const string WebCreateWithoutRecipientsToDistributeName =
        "BackendConfigurationSettings:AdhocWebCreateWithoutRecipientsToDistribute";

    /// <summary>§10.5: the lowest flutter-adhoc build allowed after the cutoff ("2.0.0" or "2.0.0+5"). Empty = none.</summary>
    public const string MinClientVersionName = "BackendConfigurationSettings:AdhocMinClientVersion";

    /// <summary>§10.5: ISO-8601 UTC instant from which builds below the minimum get client_unsupported. Empty = never.</summary>
    public const string ClientCutoffUtcName = "BackendConfigurationSettings:AdhocClientCutoffUtc";

    /// <summary>§15: queue dispatch/reassign/completion pushes in AdhocNotifications. On unless a row says "false".</summary>
    public const string DispatchPushEnabledName = "BackendConfigurationSettings:AdhocDispatchPushEnabled";

    /// <summary>
    /// Leader e-mails for a submission to Til fordeling (immediate and daily summary). Off unless a row says "true":
    /// the push default-on switch-on copies today's value here first, so no tenant starts getting e-mail.
    /// </summary>
    public const string DispatchEmailEnabledName = "BackendConfigurationSettings:AdhocDispatchEmailEnabled";

    /// <summary>Visible reminder pushes (read by the service's reminder job). On unless a row says "false".</summary>
    public const string ReminderPushEnabledName = "BackendConfigurationSettings:AdhocReminderPushEnabled";

    /// <summary>Marker: the one-off switch-on of both visible push flags ran (UTC ISO-8601 "O"). See AdhocPushDefaults.</summary>
    public const string PushDefaultsAppliedAtName = "BackendConfigurationSettings:AdhocPushDefaultsAppliedAt";

    /// <summary>The Firebase service-account JSON of the adhoc app's sender. Never seeded; written out of band.</summary>
    public const string FirebaseServiceAccountJsonName = "BackendConfigurationSettings:AdhocFirebaseServiceAccountJson";

    /// <summary>Live sync: send live-update hints for adhoc changes. False (default) = no audience queries, no hints.</summary>
    public const string LiveSyncEnabledName = "BackendConfigurationSettings:AdhocLiveSyncEnabled";

    /// <summary>
    /// Set by phase 5 once the tenant's legacy task-management tasks are migrated to Adhoc; until then the KPIs and the
    /// compliance stats count the legacy tasks too. False when missing.
    /// </summary>
    public const string LegacyMigratedName = "BackendConfigurationSettings:AdhocLegacyMigrated";

    /// <summary>Phase 5 trigger: "dryRun" or "run" asks the worker for a legacy migration pass; cleared on pickup.</summary>
    public const string LegacyMigrationRequestName = "BackendConfigurationSettings:AdhocLegacyMigrationRequest";

    /// <summary>Phase 5: the last migration pass's report as JSON (counts and legacy row ids only).</summary>
    public const string LegacyMigrationReportName = "BackendConfigurationSettings:AdhocLegacyMigrationReport";

    public const string LegacyMigrationDryRunRequest = "dryRun";
    public const string LegacyMigrationRunRequest = "run";

    /// <summary>
    /// §9.4: the first upgraded flutter-adhoc release; installs below it count as old in the Regler tab while
    /// <see cref="MinClientVersionName"/> is unset. Missing or unparsable = <see cref="AdhocClientVersion.FirstM6Release"/>.
    /// </summary>
    public const string FirstUpgradedClientVersionName = "BackendConfigurationSettings:AdhocFirstUpgradedClientVersion";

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

    /// <summary><see cref="WebCreateWithoutRecipientsToDistributeName"/>: true when missing, removed or unparsable.</summary>
    public static Task<bool> IsWebCreateWithoutRecipientsToDistributeAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default) =>
        ReadFlagAsync(db, WebCreateWithoutRecipientsToDistributeName, ct, whenMissing: true);

    /// <summary><see cref="LegacyMigratedName"/>: false when missing, removed or unparsable.</summary>
    public static Task<bool> IsLegacyMigratedAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default) =>
        ReadFlagAsync(db, LegacyMigratedName, ct);

    /// <summary><see cref="DispatchPushEnabledName"/>: true when missing, removed or unparsable.</summary>
    public static Task<bool> IsDispatchPushEnabledAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default) => ReadFlagAsync(db, DispatchPushEnabledName, ct, whenMissing: true);

    /// <summary><see cref="DispatchEmailEnabledName"/>: false when missing, removed or unparsable.</summary>
    public static Task<bool> IsDispatchEmailEnabledAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default) => ReadFlagAsync(db, DispatchEmailEnabledName, ct);

    /// <summary><see cref="LiveSyncEnabledName"/>: false when missing, removed or unparsable.</summary>
    public static Task<bool> IsLiveSyncEnabledAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default) => ReadFlagAsync(db, LiveSyncEnabledName, ct);

    /// <summary>
    /// The minimum version (trimmed; null when empty) and the cutoff (null when empty or not an ISO-8601 instant).
    /// </summary>
    public static async Task<(string? MinVersion, DateTime? CutoffUtc)> ClientCutoffAsync(
        BackendConfigurationPnDbContext db, CancellationToken ct = default)
    {
        var min = await ReadValueAsync(db, MinClientVersionName, ct);
        var cutoff = await ReadValueAsync(db, ClientCutoffUtcName, ct);
        DateTime? cutoffUtc = DateTime.TryParse(cutoff, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : null;
        return (min, cutoffUtc);
    }

    /// <summary>The version installs are compared with for oldClientInstalls30d (J14 + the owner's setting).</summary>
    public static async Task<AdhocClientVersion> OldClientThresholdAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default)
    {
        var (min, _) = await ClientCutoffAsync(db, ct);
        if (AdhocClientVersion.TryParse(min, out var minVersion))
        {
            return minVersion;
        }

        var first = await ReadValueAsync(db, FirstUpgradedClientVersionName, ct);
        return AdhocClientVersion.TryParse(first, out var firstVersion)
            ? firstVersion
            : AdhocClientVersion.FirstM6ReleaseVersion;
    }

    /// <summary>The pending request ("dryRun", "run" or anything else a script wrote); null when none or blank.</summary>
    public static Task<string?> ReadLegacyMigrationRequestAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default) => ReadValueAsync(db, LegacyMigrationRequestName, ct);

    /// <summary>The report JSON; null when none.</summary>
    public static Task<string?> ReadLegacyMigrationReportAsync(BackendConfigurationPnDbContext db,
        CancellationToken ct = default) => ReadValueAsync(db, LegacyMigrationReportName, ct);

    public static Task WriteLegacyMigrationRequestAsync(BackendConfigurationPnDbContext db, string value,
        CancellationToken ct = default) => WriteValueAsync(db, LegacyMigrationRequestName, value, ct);

    public static Task WriteLegacyMigrationReportAsync(BackendConfigurationPnDbContext db, string json,
        CancellationToken ct = default) => WriteValueAsync(db, LegacyMigrationReportName, json, ct);

    /// <summary>
    /// Replaces the report only while it still holds <paramref name="expectedJson"/> (what this pass last wrote), so a
    /// pass never overwrites a report another pod has since changed. False when it no longer matches.
    /// </summary>
    public static async Task<bool> TryReplaceLegacyMigrationReportAsync(BackendConfigurationPnDbContext db,
        string expectedJson, string newJson, CancellationToken ct = default) =>
        await db.Database.ExecuteSqlRawAsync(
            @"UPDATE `PluginConfigurationValues`
              SET `Value` = {2}, `UpdatedAt` = {3}, `Version` = `Version` + 1
              WHERE `Name` = {0} AND `Value` = {1} AND `WorkflowState` <> {4}",
            new object[] { LegacyMigrationReportName, expectedJson, newJson, DateTime.UtcNow,
                Constants.WorkflowStates.Removed }, ct) == 1;

    public static Task MarkLegacyMigratedAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default) =>
        WriteValueAsync(db, LegacyMigratedName, "true", ct);

    /// <summary>
    /// Takes the request in one statement: clears it only while it still holds <paramref name="observed"/>. True for
    /// exactly one of any number of callers (pods) racing for it; the row stays, with an empty value.
    /// </summary>
    public static async Task<bool> TryClaimLegacyMigrationRequestAsync(BackendConfigurationPnDbContext db,
        string observed, CancellationToken ct = default) =>
        await db.Database.ExecuteSqlRawAsync(
            @"UPDATE `PluginConfigurationValues`
              SET `Value` = '', `UpdatedAt` = {2}, `Version` = `Version` + 1
              WHERE `Name` = {0} AND TRIM(`Value`) = {1} AND `WorkflowState` <> {3}",
            new object[] { LegacyMigrationRequestName, observed, DateTime.UtcNow, Constants.WorkflowStates.Removed },
            ct) == 1;

    /// <summary>Writes one setting row (see <see cref="WriteValueAsync"/>): update in place, or one conditional insert.</summary>
    internal static Task WriteSettingAsync(BackendConfigurationPnDbContext db, string name, string value,
        CancellationToken ct = default) => WriteValueAsync(db, name, value, ct);

    /// <summary>
    /// Updates the setting's rows, or inserts one when none exists. The insert is one conditional statement:
    /// PluginConfigurationValues.Name has no unique index and a duplicate name breaks the plugin settings load.
    /// <para>
    /// Two writers inserting the same missing name at once (two pods starting) deadlock on the table's locks, and
    /// MariaDB ends one insert with ER_AUTOINC_READ_FAILED (1467) or ER_LOCK_DEADLOCK (1213). The other writer's row
    /// is then there, so the loser writes its value into that row instead of failing.
    /// </para>
    /// </summary>
    private static async Task WriteValueAsync(BackendConfigurationPnDbContext db, string name, string value,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        if (await UpdateValueAsync(db, name, value, now, ct) > 0)
        {
            return;
        }

        try
        {
            await db.Database.ExecuteSqlRawAsync(
                @"INSERT INTO `PluginConfigurationValues`
                      (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`, `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
                  SELECT {0}, {1}, {2}, {2}, 1, {3}, 1, 0 FROM DUAL
                  WHERE NOT EXISTS (SELECT 1 FROM `PluginConfigurationValues` `existing` WHERE `existing`.`Name` = {0})",
                new object[] { name, value, now, Constants.WorkflowStates.Created }, ct);
        }
        catch (MySqlException e) when (e.ErrorCode is MySqlErrorCode.AutoIncrementReadFailed
                                           or MySqlErrorCode.LockDeadlock)
        {
            if (await UpdateValueAsync(db, name, value, now, ct) == 0)
            {
                throw;
            }
        }
    }

    private static Task<int> UpdateValueAsync(BackendConfigurationPnDbContext db, string name, string value,
        DateTime now, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            @"UPDATE `PluginConfigurationValues`
              SET `Value` = {1}, `UpdatedAt` = {2}, `Version` = `Version` + 1, `WorkflowState` = {3}
              WHERE `Name` = {0}", new object[] { name, value, now, Constants.WorkflowStates.Created }, ct);

    private static async Task<string?> ReadValueAsync(BackendConfigurationPnDbContext db, string name,
        CancellationToken ct)
    {
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == name && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>The row parsed as a bool; <paramref name="whenMissing"/> when it is missing, removed or unparsable.</summary>
    internal static async Task<bool> ReadFlagAsync(BackendConfigurationPnDbContext db, string name, CancellationToken ct,
        bool whenMissing = false)
    {
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == name && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct);
        return bool.TryParse(value?.Trim(), out var on) ? on : whenMissing;
    }
}
