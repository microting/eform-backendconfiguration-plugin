#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceModule;

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Writes a per-tenant on/off PluginConfigurationValues row of the compliance module (the sub-switches read like
/// <see cref="ComplianceLogbooks.LogbooksSwitch"/>), as <see cref="ComplianceModuleSwitchService"/> writes its flag:
/// on inserts the row at most once (one INSERT ... WHERE NOT EXISTS, as Name has no unique index) and then makes it
/// live and true, in one transaction inside the execution strategy; off only updates, so a tenant that never turned
/// it on keeps having no row. The row is never deleted.
/// </summary>
public static class PluginSwitchRow
{
    public static Task SetAsync(BackendConfigurationPnDbContext db, string settingName, bool enabled,
        CancellationToken ct = default)
    {
        if (!enabled)
        {
            return db.Database.ExecuteSqlRawAsync(
                "UPDATE `PluginConfigurationValues` SET `Value` = 'false', `UpdatedAt` = {1} WHERE `Name` = {0}",
                [settingName, DateTime.UtcNow], ct);
        }

        object[] parameters = [settingName, DateTime.UtcNow, Constants.WorkflowStates.Created];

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
