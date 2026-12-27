#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System;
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

    /// <summary>
    /// As <see cref="ComplianceModuleSwitchService"/> writes its flag: on inserts the row at most once (one INSERT ... WHERE NOT
    /// EXISTS, as Name has no unique index) and then makes it live and true, in one transaction inside the execution
    /// strategy; off only updates, so a tenant that never turned it on keeps having no row.
    /// </summary>
    public static Task SetAsync(BackendConfigurationPnDbContext db, bool enabled, CancellationToken ct = default)
    {
        if (!enabled)
        {
            return db.Database.ExecuteSqlRawAsync(
                "UPDATE `PluginConfigurationValues` SET `Value` = 'false', `UpdatedAt` = {1} WHERE `Name` = {0}",
                [SettingName, DateTime.UtcNow], ct);
        }

        object[] parameters = [SettingName, DateTime.UtcNow, Constants.WorkflowStates.Created];

        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlRawAsync(
                @"INSERT INTO `PluginConfigurationValues`
                      (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`,
                       `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
                  SELECT {0}, 'true', {1}, {1}, 1, {2}, 0, 0 FROM DUAL
                  WHERE NOT EXISTS (
                      SELECT 1 FROM `PluginConfigurationValues` `existing`
                      WHERE `existing`.`Name` = {0})",
                parameters, ct);
            await db.Database.ExecuteSqlRawAsync(
                "UPDATE `PluginConfigurationValues` SET `Value` = 'true', `WorkflowState` = {2}, `UpdatedAt` = {1} "
                + "WHERE `Name` = {0}",
                parameters, ct);
            await transaction.CommitAsync(ct);
        });
    }
}
