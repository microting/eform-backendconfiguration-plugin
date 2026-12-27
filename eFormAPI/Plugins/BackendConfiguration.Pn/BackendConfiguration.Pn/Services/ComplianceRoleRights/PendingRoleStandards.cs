#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// R17b: a role save whose standards sync has not finished. The role commits before the sync writes the flags (the
/// writes span the SDK, Kemi and TimePlanning, so one transaction cannot hold both); this PluginConfigurationValues row
/// keeps the role key the flags still follow until the sync is done. The next role save reads it as the old key, so a
/// sync that failed, was cancelled or found the lock busy is run again. Written only while the switch is on.
/// </summary>
internal static class PendingRoleStandards
{
    /// <summary>The value for "no role" (a null key).</summary>
    private const string NoRole = "";

    private const string Prefix = "ComplianceRoleStandardsPending:";

    private static string Name(int siteId) => Prefix + siteId;

    /// <summary>Whether a sync is pending for the site, and the role key its flags still follow.</summary>
    public static async Task<(bool Pending, string? OldKey)> TryGetOldKeyAsync(BackendConfigurationPnDbContext db, int siteId,
        CancellationToken ct)
    {
        var name = Name(siteId);
        var value = await db.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == name && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.Id)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return value == null ? (false, null) : (true, value == NoRole ? null : value);
    }

    /// <summary>
    /// Marks a sync pending from <paramref name="oldKey"/>. A pending mark keeps its first old key. Written as
    /// <see cref="ComplianceRoleRightsSwitch.SetAsync"/> writes its row (Name has no unique index).
    /// </summary>
    public static Task MarkAsync(BackendConfigurationPnDbContext db, int siteId, string? oldKey, CancellationToken ct)
    {
        object[] parameters =
            [Name(siteId), oldKey ?? NoRole, DateTime.UtcNow, Constants.WorkflowStates.Created, Constants.WorkflowStates.Removed];
        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(
                @"INSERT INTO `PluginConfigurationValues`
                      (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`,
                       `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
                  SELECT {0}, {1}, {2}, {2}, 1, {3}, 0, 0 FROM DUAL
                  WHERE NOT EXISTS (
                      SELECT 1 FROM `PluginConfigurationValues` `existing`
                      WHERE `existing`.`Name` = {0})",
                parameters, ct).ConfigureAwait(false);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE `PluginConfigurationValues` SET `Value` = {1}, `WorkflowState` = {3}, `UpdatedAt` = {2} "
                + "WHERE `Name` = {0} AND `WorkflowState` = {4}",
                parameters, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        });
    }

    /// <summary>The sync is done: the mark is removed.</summary>
    public static Task ClearAsync(BackendConfigurationPnDbContext db, int siteId, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            "UPDATE `PluginConfigurationValues` SET `WorkflowState` = {1}, `UpdatedAt` = {2} "
            + "WHERE `Name` = {0} AND `WorkflowState` <> {1}",
            [Name(siteId), Constants.WorkflowStates.Removed, DateTime.UtcNow], ct);

    /// <summary>
    /// Switch-on: every mark is removed. The switch-on sync sets every worker's flags from the current role, and a mark
    /// left from before the switch was turned off names a role the flags no longer follow.
    /// </summary>
    public static Task ClearAllAsync(BackendConfigurationPnDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(
            "UPDATE `PluginConfigurationValues` SET `WorkflowState` = {1}, `UpdatedAt` = {2} "
            + "WHERE `Name` LIKE {0} AND `WorkflowState` <> {1}",
            [Prefix + "%", Constants.WorkflowStates.Removed, DateTime.UtcNow], ct);
}
