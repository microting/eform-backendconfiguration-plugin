#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;

/// <inheritdoc />
public sealed class MiljoetilsynVersionService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper) : IMiljoetilsynVersionService
{
    /// <summary>The <c>SourceKey</c> of Microting's locked Miljøtilsyn set (<c>Resources/ComplianceSets/miljoetilsyn.json</c>).</summary>
    public const string SetKey = "miljoetilsyn";

    /// <summary>The version the customer answered "Ikke relevant for os" to; the same table as the module switch.</summary>
    public const string DismissedSettingName = "BackendConfigurationSettings:ComplianceMiljoetilsynVersionDismissed";

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// Shown when all hold: the set's Miljøtilsyn rollout has run at least once; its version is above the dismissed
    /// one; the version added set rows (<c>AddedInVersion</c> = the version); and no property's Miljøtilsyn setup has
    /// one of those rows switched on yet (a live <c>ControlSetupElements</c> row of the rollout, E3), so ticking a new
    /// row for any property hides it.
    /// </summary>
    public async Task<OperationDataResult<MiljoetilsynVersionModel>> GetAsync(CancellationToken ct = default)
    {
        var set = await FindSetAsync(ct).ConfigureAwait(false);
        var version = set?.Version ?? 0;
        var result = new OperationDataResult<MiljoetilsynVersionModel>(true,
            new MiljoetilsynVersionModel { Version = version });
        if (set == null || version <= await DismissedVersionAsync(ct).ConfigureAwait(false))
        {
            return result;
        }

        var rolloutIds = await dbContext.ControlRollouts.AsNoTracking()
            .Where(x => x.ControlSetId == set.Value.Id && x.WorkflowState != Removed)
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var hasRun = await dbContext.ControlRolloutRuns.AsNoTracking()
            .AnyAsync(x => rolloutIds.Contains(x.ControlRolloutId) && x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);
        if (!hasRun)
        {
            return result;
        }

        var newRows = await dbContext.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == set.Value.Id && x.AddedInVersion == version && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.ControlTemplateId })
            .ToListAsync(ct).ConfigureAwait(false);
        if (newRows.Count == 0)
        {
            return result;
        }

        var newRowIds = newRows.Select(x => x.Id).ToList();
        var switchedOn = await dbContext.ControlSetupElements.AsNoTracking()
            .AnyAsync(x => rolloutIds.Contains(x.ControlRolloutId) && newRowIds.Contains(x.ControlSetTemplateId) &&
                           x.WorkflowState != Removed, ct)
            .ConfigureAwait(false);
        if (switchedOn)
        {
            return result;
        }

        var newTemplateIds = newRows.Select(x => x.ControlTemplateId).Distinct().ToList();
        var checkListIds = await dbContext.ControlTemplates.AsNoTracking()
            .Where(x => newTemplateIds.Contains(x.Id))
            .Select(x => new { x.Id, x.CheckListId })
            .ToDictionaryAsync(x => x.Id, x => x.CheckListId, ct).ConfigureAwait(false);
        var names = await LogbookNames.DanishAsync(coreHelper, checkListIds.Values, ct).ConfigureAwait(false);
        result.Model.Show = true;
        result.Model.NewTemplateNames = newTemplateIds
            .Select(id => names.GetValueOrDefault(checkListIds.GetValueOrDefault(id)))
            .OfType<string>()
            .Where(name => name.Length > 0)
            .ToList();
        return result;
    }

    public async Task<OperationResult> DismissAsync(CancellationToken ct = default)
    {
        var version = (await FindSetAsync(ct).ConfigureAwait(false))?.Version ?? 0;
        if (version <= await DismissedVersionAsync(ct).ConfigureAwait(false))
        {
            return new OperationResult(true);
        }

        object[] parameters =
        [
            DismissedSettingName, version.ToString(CultureInfo.InvariantCulture), DateTime.UtcNow,
            Constants.WorkflowStates.Created
        ];
        await dbContext.Database.ExecuteSqlRawAsync(
            @"INSERT INTO `PluginConfigurationValues`
                  (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`,
                   `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
              SELECT {0}, {1}, {2}, {2}, 1, {3}, 0, 0 FROM DUAL
              WHERE NOT EXISTS (
                  SELECT 1 FROM `PluginConfigurationValues` `existing`
                  WHERE `existing`.`Name` = {0})",
            parameters, ct).ConfigureAwait(false);
        await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE `PluginConfigurationValues` SET `Value` = {1}, `WorkflowState` = {3}, `UpdatedAt` = {2} "
            + "WHERE `Name` = {0}",
            parameters, ct).ConfigureAwait(false);
        return new OperationResult(true);
    }

    /// <summary>Microting's live locked Miljøtilsyn set and its published version, or null.</summary>
    private async Task<(int Id, int Version)?> FindSetAsync(CancellationToken ct)
    {
        var set = await dbContext.ControlSets.AsNoTracking()
            .Where(x => x.SourceKey == SetKey && x.IsLocked && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .Select(x => new { x.Id, x.SourceVersion })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return set == null ? null : (set.Id, set.SourceVersion ?? 0);
    }

    private async Task<int> DismissedVersionAsync(CancellationToken ct)
    {
        var value = await dbContext.PluginConfigurationValues.AsNoTracking()
            .Where(x => x.Name == DismissedSettingName && x.WorkflowState != Removed)
            .OrderBy(x => x.Id)
            .Select(x => x.Value)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var dismissed) ? dismissed : 0;
    }
}
