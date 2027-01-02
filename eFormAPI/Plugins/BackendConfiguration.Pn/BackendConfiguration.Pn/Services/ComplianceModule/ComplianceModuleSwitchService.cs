#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformAngularFrontendBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Sentry;

namespace BackendConfiguration.Pn.Services.ComplianceModule;

/// <summary>
/// Turns the compliance module on or off for this tenant. The order of the writes is what keeps a failure safe:
/// <list type="bullet">
/// <item>On: the module's menu entries first (Egenkontrol, Tjeklister, Ejendomme ▸, Medarbejdere ▸), all created with
/// their "eForm admins" security group in one transaction that also removes the old single "Compliance (ny)" link (so
/// no non-admin ever sees them, not even before the next restart), then the flag, then the activation steps. Without
/// the admin group nothing is written. The same transaction gives the old entries the module covers " (gammel)"
/// (M2).</item>
/// <item>Off: the entries' menu items and templates are deleted first, in one transaction that also takes " (gammel)"
/// off the old entries' names, then the flag. If the delete fails the flag stays on; if the flag write fails a
/// repeated off completes it (the delete finds nothing).</item>
/// </list>
/// The flag row is inserted at most once (one INSERT ... WHERE NOT EXISTS, as PluginMenuSyncService's marker) and
/// is otherwise only updated; off never inserts, so a tenant that never had the module keeps having no row.
/// </summary>
public class ComplianceModuleSwitchService(
    BackendConfigurationPnDbContext dbContext,
    BaseDbContext baseDbContext,
    IEnumerable<IComplianceModuleActivationStep> activationSteps) : IComplianceModuleSwitchService
{
    public async Task<OperationDataResult<ComplianceModuleStatusModel>> GetStatusAsync(CancellationToken ct = default) =>
        new(true, new ComplianceModuleStatusModel
        {
            Enabled = await ComplianceModuleSwitch.IsEnabledAsync(dbContext, ct),
            LogbooksEnabled = await LogbooksSwitch.IsEnabledAsync(dbContext, ct)
        });

    public async Task<OperationResult> SetAsync(bool enabled, CancellationToken ct = default) =>
        enabled ? await TurnOnAsync(ct) : await TurnOffAsync(ct);

    public async Task<OperationResult> SetLogbooksAsync(bool enabled, CancellationToken ct = default)
    {
        try
        {
            await LogbooksSwitch.SetAsync(dbContext, enabled, ct);
            return new OperationResult(true);
        }
        catch (Exception e)
        {
            return Failure("Writing the logbook switch failed; try again.", e);
        }
    }

    private async Task<OperationResult> TurnOnAsync(CancellationToken ct)
    {
        try
        {
            var pluginRowId = await baseDbContext.EformPlugins.AsNoTracking()
                                  .Where(x => x.PluginId == EformBackendConfigurationPlugin.Id)
                                  .Select(x => (int?)x.Id)
                                  .FirstOrDefaultAsync(ct)
                              ?? throw new InvalidOperationException("The plugin is not installed");
            var sync = new PluginMenuSyncService.PluginMenuSyncService(baseDbContext);
            // The module's menu, and the old single "Compliance (ny)" link gone (a tenant switched on before M1).
            sync.EnsureAdminOnlyEntries(pluginRowId, EformBackendConfigurationPlugin.ComplianceModuleMenuEntries(),
                EformBackendConfigurationPlugin.ComplianceModuleMenuIcons, [EformBackendConfigurationPlugin.LegacyComplianceModuleMenuE2EId],
                EformBackendConfigurationPlugin.LegacyMenuSuffix);
            // R17-menu A: an entry left from before keeps the "eForm admins" group alone.
            sync.KeepOnlyAdminGroup(EformBackendConfigurationPlugin.ComplianceModuleMenuE2EIds());
            await WriteOnAsync(ct);
        }
        catch (Exception e)
        {
            return Failure("Turning the compliance module on failed; turn it on again to retry.", e);
        }

        foreach (var step in activationSteps.OrderBy(x => x.Order))
        {
            try
            {
                await step.RunAsync(ct);
            }
            catch (Exception e)
            {
                return Failure($"The compliance module is on, but its activation step {step.GetType().Name} failed. "
                               + "Turn it on again to retry.", e);
            }
        }

        return new OperationResult(true);
    }

    private async Task<OperationResult> TurnOffAsync(CancellationToken ct)
    {
        try
        {
            new PluginMenuSyncService.PluginMenuSyncService(baseDbContext).RemoveEntries(
                [.. EformBackendConfigurationPlugin.ComplianceModuleMenuE2EIds(), EformBackendConfigurationPlugin.LegacyComplianceModuleMenuE2EId],
                EformBackendConfigurationPlugin.LegacyMenuSuffix);
        }
        catch (Exception e)
        {
            return Failure("Removing the compliance module's menu entry failed; the module stays on.", e);
        }

        try
        {
            await dbContext.Database.ExecuteSqlRawAsync(
                "UPDATE `PluginConfigurationValues` SET `Value` = 'false', `UpdatedAt` = {1} WHERE `Name` = {0}",
                [ComplianceModuleSwitch.SettingName, DateTime.UtcNow], ct);
        }
        catch (Exception e)
        {
            return Failure("The compliance module's menu entry was removed, but writing the switch failed; "
                           + "turn it off again to complete it.", e);
        }

        return new OperationResult(true);
    }

    /// <summary>
    /// Insert unless a row exists (a single statement: Name has no unique index), then make the row live and true;
    /// both in one transaction, inside the execution strategy because the context retries on failure.
    /// </summary>
    private Task WriteOnAsync(CancellationToken ct) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            object[] parameters = [ComplianceModuleSwitch.SettingName, DateTime.UtcNow, Constants.WorkflowStates.Created];
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);
            await dbContext.Database.ExecuteSqlRawAsync(
                @"INSERT INTO `PluginConfigurationValues`
                      (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`,
                       `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
                  SELECT {0}, 'true', {1}, {1}, 1, {2}, 0, 0 FROM DUAL
                  WHERE NOT EXISTS (
                      SELECT 1 FROM `PluginConfigurationValues` `existing`
                      WHERE `existing`.`Name` = {0})",
                parameters, ct);
            await dbContext.Database.ExecuteSqlRawAsync(
                "UPDATE `PluginConfigurationValues` SET `Value` = 'true', `WorkflowState` = {2}, `UpdatedAt` = {1} "
                + "WHERE `Name` = {0}",
                parameters, ct);
            await transaction.CommitAsync(ct);
        });

    private static OperationResult Failure(string message, Exception e)
    {
        Console.WriteLine($"{message} {e}");
        SentrySdk.CaptureException(new InvalidOperationException(message, e));
        return new OperationResult(false, message);
    }
}
