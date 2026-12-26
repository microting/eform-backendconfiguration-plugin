#nullable enable

namespace BackendConfiguration.Pn.Services.SharedAreas;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfigurationAreaRulesService;
using BackendConfigurationLocalizationService;
using ComplianceTemplates;
using Infrastructure.Helpers;
using Infrastructure.Models.AreaRules;
using Infrastructure.Models.PropertyAreas;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>What "Områder" does to a slurry tank while the shared-areas switch is on (6c, spec §6).</summary>
public interface ITankSharedAreaTasks
{
    /// <summary>
    /// Ticking "Tankopgaver" on a top-level outdoor area with no tank: the tank is made through today's create path
    /// (it needs area 3 on the property) and linked to the area. Runs inside the area write.
    /// </summary>
    Task CreateTankAsync(PropertyLocation area, CancellationToken ct = default);

    /// <summary>
    /// After "Omdøb" on a tank's area: today's update as a name-only edit (every live translation takes the name),
    /// then "rename for workers". Runs after the area write.
    /// </summary>
    Task RenameTankAsync(int ruleId, string name, CancellationToken ct = default);
}

public sealed class TankSharedAreaTasks(
    BackendConfigurationPnDbContext db,
    ItemsPlanningPnDbContext itemsPlanning,
    IEFormCoreService coreHelper,
    IUserService userService,
    IBackendConfigurationAreaRulesService areaRules,
    IBackendConfigurationLocalizationService localization) : ITankSharedAreaTasks
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private static readonly string[] TankLanguages = ["da", "en-US", "de-DE"];

    public async Task CreateTankAsync(PropertyLocation area, CancellationToken ct = default)
    {
        var propertyAreaId = await db.AreaProperties
            .Where(x => x.PropertyId == area.PropertyId && x.WorkflowState != Removed && x.Checked
                        && x.Area.Type == AreaTypesEnum.Type2)
            .OrderBy(x => x.Id)
            .Select(x => (int?)x.Id)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false)
            ?? throw ComplianceRequestException.BadRequest(SharedLocationErrors.TankAreaMissing);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var languages = await core.DbContextHelper.GetDbContext().Languages
            .Where(x => TankLanguages.Contains(x.LanguageCode))
            .Select(x => x.Id)
            .ToListAsync(ct).ConfigureAwait(false);
        var before = await TankAreas.Rules(db, area.PropertyId).Select(r => r.Id).ToListAsync(ct).ConfigureAwait(false);
        using (TankAreas.Silence())
        {
            var result = await BackendConfigurationAreaRulesServiceHelper.Create(new AreaRulesCreateModel
            {
                PropertyAreaId = propertyAreaId,
                AreaRules =
                [
                    new AreaRuleCreateModel
                    {
                        TranslatedNames = languages
                            .Select(id => new CommonDictionaryModel { Id = id, Name = area.Name, Description = "" })
                            .ToList(),
                        TypeSpecificFields = new TypeSpecificFields
                        {
                            Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 1, EformId = 0
                        }
                    }
                ]
            }, core, userService.UserId, db, await userService.GetCurrentUserLanguage().ConfigureAwait(false))
                .ConfigureAwait(false);
            if (!result.Success)
            {
                throw new InvalidOperationException($"The tank of area {area.Id} was not made: {result.Message}");
            }
        }

        var made = await TankAreas.Rules(db, area.PropertyId).Where(r => !before.Contains(r.Id))
            .Select(r => r.Id).SingleAsync(ct).ConfigureAwait(false);
        await TankAreas.LinkRuleAsync(db, made, area.Id, ct).ConfigureAwait(false);
    }

    public async Task RenameTankAsync(int ruleId, string name, CancellationToken ct = default)
    {
        var rule = await db.AreaRules.AsNoTracking().Include(x => x.AreaRuleTranslations)
            .SingleAsync(x => x.Id == ruleId, ct).ConfigureAwait(false);
        var translations = rule.AreaRuleTranslations.Where(x => x.WorkflowState != Removed)
            .Select(x => new CommonTranslationsModel { Id = x.LanguageId, LanguageId = x.LanguageId, Name = name })
            .ToList();
        using (TankAreas.Silence())
        {
            var result = await areaRules.Update(new AreaRuleUpdateModel
            {
                Id = ruleId,
                TranslatedNames = translations,
                Languages = new List<string>(),
                TypeSpecificFields = new TypeSpecificFields
                {
                    Type = rule.Type, Alarm = rule.Alarm, DayOfWeek = rule.DayOfWeek, RepeatEvery = rule.RepeatEvery
                }
            }).ConfigureAwait(false);
            if (!result.Success)
            {
                throw new InvalidOperationException($"Tank {ruleId} was not renamed: {result.Message}");
            }
        }

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        await TankWorkerRename.RunAsync(core, db, itemsPlanning, ruleId, userService.UserId, localization)
            .ConfigureAwait(false);
    }
}
