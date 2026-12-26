#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.AreaRules;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;
using BackendConfiguration.Pn.Services.BackendConfigurationAreaRulesService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using NSubstitute;
using NUnit.Framework;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// 6c, slurry tanks on shared areas (spec §6; R14): the switch-on run links tanks to top-level outdoor areas, the tank
/// screen's create, rename and delete reach "Områder", "Områder" renames a tank (asking first) and ticks Tankopgaver,
/// and a rename reaches the workers' planning (folder, planning names, name tag). Nothing on a tank is written by the
/// run.
/// </summary>
[TestFixture]
public class SharedAreasTankTests : SharedAreasTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private sealed record Farm(int PropertyId, int PropertyAreaId, Dictionary<string, int> Languages);

    private async Task<Farm> FarmAsync(string name)
    {
        var languages = await MicrotingDbContext!.Languages.AsNoTracking()
            .Where(x => x.LanguageCode == "da" || x.LanguageCode == "en-US" || x.LanguageCode == "de-DE")
            .ToDictionaryAsync(x => x.LanguageCode, x => x.Id);
        var core = await SdkAsync();
        var property = await SeedPropertyAsync(name);
        var bc = BackendConfigurationPnDbContext!;
        if (!await bc.Areas.AnyAsync(x => x.Id == 3))
        {
            await new Area { Id = 3, Type = AreaTypesEnum.Type2, CreatedByUserId = 1, UpdatedByUserId = 1 }.Create(bc);
        }

        var propertyFolder = await bc.Properties.Where(x => x.Id == property).Select(x => x.FolderId).SingleAsync();
        var areaFolder = await core.FolderCreate(
            new[] { ("da", "03. Flydelag"), ("en-US", "03. Floating layer"), ("de-DE", "03. Schwimmende Ebene") }
                .Select(x => new Microting.eForm.Infrastructure.Models.CommonTranslationsModel
                    { LanguageId = languages[x.Item1], Name = x.Item2, Description = "" })
                .ToList(), propertyFolder);
        var areaProperty = new AreaProperty
        {
            PropertyId = property, AreaId = 3, Checked = true, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await areaProperty.Create(bc);
        await new ProperyAreaFolder
        {
            ProperyAreaAsignmentId = areaProperty.Id, FolderId = areaFolder, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(bc);
        return new Farm(property, areaProperty.Id, languages);
    }

    private async Task<IUserService> UserAsync(bool admin)
    {
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        user.IsAdmin().Returns(admin);
        user.GetCurrentUserLanguage().Returns(Task.FromResult(danish));
        return user;
    }

    private async Task<IEFormCoreService> CoreHelperAsync()
    {
        var core = await SdkAsync();
        var helper = Substitute.For<IEFormCoreService>();
        helper.GetCore().Returns(Task.FromResult(core));
        return helper;
    }

    /// <summary>The services of one request, on one context of each kind, as a request has them.</summary>
    private async Task<(BackendConfigurationAreaRulesService Rules, SharedLocationService Areas,
        BackendConfigurationPnDbContext Db, ItemsPlanningPnDbContext ItemsPlanning)> RequestAsync(bool admin = true)
    {
        var db = CreateFreshBackendConfigurationDbContext();
        var ip = CreateFreshItemsPlanningDbContext();
        var user = await UserAsync(admin);
        var coreHelper = await CoreHelperAsync();
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(x => x.Arg<string>());
        var rules = new BackendConfigurationAreaRulesService(coreHelper, user, db, localization, ip);
        var tanks = new TankSharedAreaTasks(db, ip, coreHelper, user, rules, localization);
        var areas = new SharedLocationService(db, new TailBiteAreaGuard(db), new TailBitePropertyLock(db), null, null,
            user, null, tanks);
        return (rules, areas, db, ip);
    }

    private static List<CommonDictionaryModel> Names(Farm farm, string da, string en, string de) =>
    [
        new() { Id = farm.Languages["da"], Name = da, Description = "" },
        new() { Id = farm.Languages["en-US"], Name = en, Description = "" },
        new() { Id = farm.Languages["de-DE"], Name = de, Description = "" }
    ];

    private async Task<int> CreateTankAsync(Farm farm, string da, string en, string de, bool admin = true)
    {
        var (rules, _, db, ip) = await RequestAsync(admin);
        await using var _db = db;
        await using var _ip = ip;
        var before = await db.AreaRules.Where(x => x.PropertyId == farm.PropertyId).Select(x => x.Id).ToListAsync();
        var result = await rules.Create(new AreaRulesCreateModel
        {
            PropertyAreaId = farm.PropertyAreaId,
            AreaRules =
            [
                new()
                {
                    TranslatedNames = Names(farm, da, en, de),
                    TypeSpecificFields = new TypeSpecificFields
                    {
                        Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 1, EformId = 0
                    }
                }
            ]
        });
        Assert.That(result.Success, Is.True, result.Message);
        await using var read = CreateFreshBackendConfigurationDbContext();
        return await read.AreaRules.Where(x => x.PropertyId == farm.PropertyId && !before.Contains(x.Id))
            .Select(x => x.Id).SingleAsync();
    }

    private async Task PlanningOnAsync(Farm farm, int ruleId, bool on = true)
    {
        var core = await SdkAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        var result = await BackendConfigurationAreaRulePlanningsServiceHelper.UpdatePlanning(new AreaRulePlanningModel
        {
            RuleId = ruleId, PropertyId = farm.PropertyId, Status = on, ComplianceEnabled = true,
            SendNotifications = true, StartDate = DateTime.UtcNow,
            AssignedSites = [new() { Checked = true, SiteId = SiteId }],
            TypeSpecificFields = new AreaRuleTypePlanningModel
            {
                Alarm = AreaRuleT2AlarmsEnum.No, Type = AreaRuleT2TypesEnum.Open, DayOfMonth = 0, DayOfWeek = 0,
                HoursAndEnergyEnabled = false, RepeatEvery = 0, RepeatType = 1
            }
        }, core, 1, db, ip, null);
        Assert.That(result.Success, Is.True, result.Message);
    }

    private async Task<PropertyLocation?> AreaOfAsync(int ruleId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await TankAreas.AreaOfAsync(db, ruleId);
    }

    private async Task<List<LocationModule>> LiveModulesAsync(int areaId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.PropertyLocationModules.AsNoTracking()
            .Where(x => x.PropertyLocationId == areaId && x.WorkflowState != Removed)
            .Select(x => x.Module).OrderBy(x => x).ToListAsync();
    }

    private async Task<int> LocationAsync(int propertyId, string name, PropertyLocationKind kind,
        params LocationModule[] modules)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var area = new PropertyLocation { PropertyId = propertyId, Kind = kind, Name = name, SortOrder = 1 };
        await area.Create(db);
        foreach (var module in modules)
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = module }.Create(db);
        }

        return area.Id;
    }

    private async Task SwitchOnRunAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        var result = await new SharedAreasSwitchService(db, [new AdhocSwitchStep(db), new TankSwitchStep(db)], user)
            .SetAsync(true);
        Assert.That(result.LastRun!.Failed, Is.Zero, result.LastRun.ErrorText);
    }

    private static async Task<TException> RefusedAsync<TException>(Func<Task> call) where TException : Exception
    {
        try
        {
            await call();
        }
        catch (TException e)
        {
            return e;
        }

        Assert.Fail($"expected {typeof(TException).Name}");
        throw new InvalidOperationException();
    }

    [Test]
    public async Task SwitchOn_LinksTanksToOutdoorAreas_WithoutWritingTheTanks()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, null);
        var farm = await FarmAsync("Tankgården");
        var nord = await CreateTankAsync(farm, "Gylletank Nord", "Slurry tank North", "Güllebehälter Nord");
        var twin1 = await CreateTankAsync(farm, "Tank", "Tank", "Tank");
        var twin2 = await CreateTankAsync(farm, "tank", "tank", "tank");
        var outdoor = await LocationAsync(farm.PropertyId, "Gylletank Nord", PropertyLocationKind.Outdoor,
            LocationModule.Compliance);
        Assert.That(await AreaOfAsync(nord), Is.Null, "no link while the switch is off");
        DateTime nordUpdatedAt;
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            nordUpdatedAt = (await read.AreaRules.SingleAsync(x => x.Id == nord)).UpdatedAt!.Value;
        }

        await SwitchOnRunAsync();

        Assert.That((await AreaOfAsync(nord))!.Id, Is.EqualTo(outdoor));
        Assert.That(await LiveModulesAsync(outdoor),
            Is.EqualTo(new[] { LocationModule.Compliance, LocationModule.TankTasks }));
        var first = await AreaOfAsync(twin1);
        var second = await AreaOfAsync(twin2);
        Assert.That((first!.Name, second!.Name), Is.EqualTo(("Tank", "tank (2)")));
        Assert.That(first.Kind, Is.EqualTo(PropertyLocationKind.Outdoor));
        Assert.That(first.ParentId, Is.Null);
        await using var after = CreateFreshBackendConfigurationDbContext();
        Assert.That((await after.AreaRules.SingleAsync(x => x.Id == nord)).UpdatedAt, Is.EqualTo(nordUpdatedAt),
            "the run writes nothing on a tank");
    }

    [Test]
    public async Task TankScreen_CreateAndDelete_WithSwitchOn_ReachOmraader()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Opretgylle");
        var tank = await CreateTankAsync(farm, "Beholder 1", "Tank 1", "Behälter 1");
        var area = await AreaOfAsync(tank);
        Assert.That(area, Is.Not.Null, "a new tank gets its area");
        Assert.That(area!.Name, Is.EqualTo("Beholder 1"));
        Assert.That(await LiveModulesAsync(area.Id), Is.EqualTo(new[] { LocationModule.TankTasks }));

        var (rules, _, db, ip) = await RequestAsync();
        await using (db)
        await using (ip)
        {
            Assert.That((await rules.Delete(tank)).Success, Is.True);
        }

        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That((await read.PropertyLocations.SingleAsync(x => x.Id == area.Id)).WorkflowState,
            Is.EqualTo(Removed), "an area only the tank used goes with it");
        Assert.That(await read.AreaRulePlaces.AnyAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed),
            Is.False);
    }

    [Test]
    public async Task TankScreen_Delete_KeepsAnAreaAnotherModuleUses()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Delgylle");
        var outdoor = await LocationAsync(farm.PropertyId, "Beholder 2", PropertyLocationKind.Outdoor,
            LocationModule.Compliance);
        var tank = await CreateTankAsync(farm, "Beholder 2", "Tank 2", "Behälter 2");
        Assert.That((await AreaOfAsync(tank))!.Id, Is.EqualTo(outdoor));

        var (rules, _, db, ip) = await RequestAsync();
        await using (db)
        await using (ip)
        {
            Assert.That((await rules.Delete(tank)).Success, Is.True);
        }

        Assert.That(await LiveModulesAsync(outdoor), Is.EqualTo(new[] { LocationModule.Compliance }));
    }

    [Test]
    public async Task TankScreen_Rename_RenamesTheAreaAndTheWorkersPlanning()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Omdøbgylle");
        var tank = await CreateTankAsync(farm, "Gylle Syd", "Slurry South", "Gülle Süd");
        await PlanningOnAsync(farm, tank);
        int oldTag;
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            oldTag = (await read.AreaRulePlannings.SingleAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed))
                .ItemPlanningTagId!.Value;
        }

        var (rules, _, db, ip) = await RequestAsync();
        await using (db)
        await using (ip)
        {
            var result = await rules.Update(new AreaRuleUpdateModel
            {
                Id = tank,
                TranslatedNames = Names(farm, "Gylle Vest", "Slurry West", "Gülle West")
                    .Select(x => new CommonTranslationsModel
                        { Id = x.Id!.Value, LanguageId = x.Id!.Value, Name = x.Name, Description = "" })
                    .ToList(),
                TypeSpecificFields = new TypeSpecificFields
                {
                    Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 0, RepeatEvery = 1
                }
            });
            Assert.That(result.Success, Is.True, result.Message);
        }

        Assert.That((await AreaOfAsync(tank))!.Name, Is.EqualTo("Gylle Vest"));
        await AssertPlanningNamedAsync(farm, tank, "Gylle Vest", "Slurry West", "Gülle West", oldTag);
    }

    [Test]
    public async Task TankScreen_RenameOfAnInactiveTank_RenamesItsFolderAndTags()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Hvilegylle");
        var tank = await CreateTankAsync(farm, "Gammel tank", "Old tank", "Alter Tank");
        await PlanningOnAsync(farm, tank);
        await PlanningOnAsync(farm, tank, on: false);
        int folderId;
        int oldTag;
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            var arp = await read.AreaRulePlannings.SingleAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed);
            Assert.That(arp.ItemPlanningId, Is.Zero, "the tank is inactive");
            folderId = arp.FolderId;
            oldTag = arp.ItemPlanningTagId!.Value;
        }

        var (rules, _, db, ip) = await RequestAsync();
        await using (db)
        await using (ip)
        {
            var result = await rules.Update(new AreaRuleUpdateModel
            {
                Id = tank,
                TranslatedNames = Names(farm, "Ny tank", "New tank", "Neuer Tank")
                    .Select(x => new CommonTranslationsModel
                        { Id = x.Id!.Value, LanguageId = x.Id!.Value, Name = x.Name, Description = "" })
                    .ToList(),
                TypeSpecificFields = new TypeSpecificFields
                {
                    Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 0, RepeatEvery = 1
                }
            });
            Assert.That(result.Success, Is.True, result.Message);
        }

        Assert.That((await AreaOfAsync(tank))!.Name, Is.EqualTo("Ny tank"));
        var folderName = await MicrotingDbContext!.FolderTranslations.AsNoTracking()
            .Where(x => x.FolderId == folderId && x.LanguageId == farm.Languages["da"])
            .Select(x => x.Name).SingleAsync();
        Assert.That(folderName, Is.EqualTo("Ny tank"));
        await using var after = CreateFreshBackendConfigurationDbContext();
        await using var ipRead = CreateFreshItemsPlanningDbContext();
        var arpAfter = await after.AreaRulePlannings.Include(x => x.AreaRulePlanningTags)
            .SingleAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed);
        var tag = await ipRead.PlanningTags.AsNoTracking().SingleAsync(x => x.Id == arpAfter.ItemPlanningTagId);
        Assert.That(tag.Name, Is.EqualTo("Ny tank"));
        Assert.That(arpAfter.AreaRulePlanningTags.Where(x => x.WorkflowState != Removed)
            .Select(x => x.ItemPlanningTagId), Does.Not.Contain(oldTag));
    }

    [Test]
    public async Task Omraader_RenameOfATankArea_AsksFirst_ThenRenamesTheTankForWorkers()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Spørgylle");
        var tank = await CreateTankAsync(farm, "Østtank", "East tank", "Osttank");
        await PlanningOnAsync(farm, tank);
        var area = (await AreaOfAsync(tank))!;
        int oldTag;
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            oldTag = (await read.AreaRulePlannings.SingleAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed))
                .ItemPlanningTagId!.Value;
        }

        var update = new PropertyLocationUpdateModel { ParentId = null, Name = "Nordtank", SortOrder = area.SortOrder };
        var (_, areas, db, ip) = await RequestAsync();
        await using (db)
        await using (ip)
        {
            var refused = await RefusedAsync<ComplianceRequestException>(() => areas.UpdateAsync(area.Id, update));
            Assert.That(refused.ErrorKeys, Does.Contain(SharedLocationErrors.ConfirmTaskRename));
        }

        Assert.That((await AreaOfAsync(tank))!.Name, Is.EqualTo("Østtank"), "a refused rename writes nothing");

        update.ConfirmTaskRename = true;
        var second = await RequestAsync();
        await using (second.Db)
        await using (second.ItemsPlanning)
        {
            Assert.That((await second.Areas.UpdateAsync(area.Id, update)).Success, Is.True);
        }

        Assert.That((await AreaOfAsync(tank))!.Name, Is.EqualTo("Nordtank"));
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            var names = await read.AreaRuleTranslations
                .Where(x => x.AreaRuleId == tank && x.WorkflowState != Removed).Select(x => x.Name).ToListAsync();
            Assert.That(names, Is.All.EqualTo("Nordtank"), "a name-only edit sets every translation");
        }

        await AssertPlanningNamedAsync(farm, tank, "Nordtank", "Nordtank", "Nordtank", oldTag);
    }

    [Test]
    public async Task Omraader_UntickAndDelete_AreRefusedWhileATankIsLinked()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Fastgylle");
        var tank = await CreateTankAsync(farm, "Vesttank", "West tank", "Westtank");
        var area = (await AreaOfAsync(tank))!;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new PropertyLocationModule { PropertyLocationId = area.Id, Module = LocationModule.Compliance }
                .Create(db);
        }

        var (_, areas, rdb, ip) = await RequestAsync();
        await using (rdb)
        await using (ip)
        {
            var untick = await RefusedAsync<ComplianceRequestException>(() => areas.SetModulesAsync(area.Id,
                new SharedLocationModulesModel { Modules = [LocationModule.Compliance] }));
            Assert.That(untick.ErrorKeys, Does.Contain(SharedLocationErrors.ModuleInUse));
            var delete = await RefusedAsync<ComplianceRequestException>(() => areas.DeleteAsync(area.Id, false));
            Assert.That(delete.ErrorKeys, Does.Contain(SharedLocationErrors.LiveTank));
        }
    }

    [Test]
    public async Task Omraader_TickTankTasks_OnATopLevelOutdoorArea_MakesTheTank()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Tikgylle");
        var outdoor = await LocationAsync(farm.PropertyId, "Ny beholder", PropertyLocationKind.Outdoor,
            LocationModule.Compliance);
        var stable = await LocationAsync(farm.PropertyId, "Stald", PropertyLocationKind.Stable,
            LocationModule.Compliance);

        var (_, areas, db, ip) = await RequestAsync();
        await using (db)
        await using (ip)
        {
            var result = await areas.SetModulesAsync(outdoor, new SharedLocationModulesModel
            {
                Modules = [LocationModule.Compliance, LocationModule.TankTasks]
            });
            Assert.That(result.Success, Is.True, result.Message);
            var refused = await RefusedAsync<ComplianceRequestException>(() => areas.SetModulesAsync(stable,
                new SharedLocationModulesModel { Modules = [LocationModule.Compliance, LocationModule.TankTasks] }));
            Assert.That(refused.ErrorKeys, Does.Contain(SharedLocationErrors.TankAreaNotOutdoor));
        }

        await using var read = CreateFreshBackendConfigurationDbContext();
        var ruleId = await read.AreaRulePlaces.Where(x => x.PropertyLocationId == outdoor && x.WorkflowState != Removed)
            .Select(x => x.AreaRuleId).SingleAsync();
        var rule = await read.AreaRules.Include(x => x.AreaRuleTranslations).SingleAsync(x => x.Id == ruleId);
        Assert.That(rule.AreaId, Is.EqualTo(3));
        Assert.That(rule.AreaRuleTranslations.Select(x => x.Name), Is.All.EqualTo("Ny beholder"));
    }

    [Test]
    public async Task TankScreen_WithSwitchOff_LinksNothing()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "false");
        var farm = await FarmAsync("Slukgylle");
        var tank = await CreateTankAsync(farm, "Lukket tank", "Closed tank", "Geschlossen");
        Assert.That(await AreaOfAsync(tank), Is.Null);
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That(await read.PropertyLocations.AnyAsync(x => x.PropertyId == farm.PropertyId
                                                               && x.Name == "Lukket tank"), Is.False);
    }

    private async Task<OperationResult> RenameTankAsync(Farm farm, int tank, string da, string en, string de,
        bool admin)
    {
        var (rules, _, db, ip) = await RequestAsync(admin);
        await using (db)
        await using (ip)
        {
            return await rules.Update(new AreaRuleUpdateModel
            {
                Id = tank,
                TranslatedNames = Names(farm, da, en, de)
                    .Select(x => new CommonTranslationsModel
                        { Id = x.Id!.Value, LanguageId = x.Id!.Value, Name = x.Name, Description = "" })
                    .ToList(),
                TypeSpecificFields = new TypeSpecificFields
                {
                    Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 0, RepeatEvery = 1
                }
            });
        }
    }

    private async Task<OperationResult> DeleteTankAsync(int tank, bool admin)
    {
        var (rules, _, db, ip) = await RequestAsync(admin);
        await using (db)
        await using (ip)
        {
            return await rules.Delete(tank);
        }
    }

    /// <summary>
    /// The tank screen is open to every signed-in user, but only admins write shared areas: with the switch on, a
    /// caller who is not an admin creates, renames and deletes tanks as today, the rename still reaches the workers,
    /// and no area is made, renamed or removed; a delete only drops the link.
    /// </summary>
    [Test]
    public async Task TankScreen_NonAdmin_SwitchOn_WritesNoArea()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Brugergylle");

        var unlinked = await CreateTankAsync(farm, "Brugertank", "User tank", "Benutzertank", admin: false);
        Assert.That(await AreaOfAsync(unlinked), Is.Null, "a non-admin's new tank stays unlinked");
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await read.PropertyLocations.AnyAsync(x => x.PropertyId == farm.PropertyId
                                                                   && x.Name == "Brugertank"), Is.False);
        }

        var tank = await CreateTankAsync(farm, "Admintank", "Admin tank", "Admintank");
        await PlanningOnAsync(farm, tank);
        var area = (await AreaOfAsync(tank))!;
        int oldTag;
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            oldTag = (await read.AreaRulePlannings.SingleAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed))
                .ItemPlanningTagId!.Value;
        }

        var renamed = await RenameTankAsync(farm, tank, "Omdøbt", "Renamed", "Umbenannt", admin: false);
        Assert.That(renamed.Success, Is.True, renamed.Message);
        Assert.That((await AreaOfAsync(tank))!.Name, Is.EqualTo("Admintank"), "the area keeps its name");
        await AssertPlanningNamedAsync(farm, tank, "Omdøbt", "Renamed", "Umbenannt", oldTag);

        var deleted = await DeleteTankAsync(tank, admin: false);
        Assert.That(deleted.Success, Is.True, deleted.Message);
        await using var after = CreateFreshBackendConfigurationDbContext();
        Assert.That((await after.PropertyLocations.SingleAsync(x => x.Id == area.Id)).WorkflowState,
            Is.Not.EqualTo(Removed), "the area stays");
        Assert.That(await LiveModulesAsync(area.Id), Is.EqualTo(new[] { LocationModule.TankTasks }));
        Assert.That(await after.AreaRulePlaces.AnyAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed),
            Is.False, "the link goes");
    }

    /// <summary>With the switch off a non-admin's tank screen is today's: the writes succeed and no area is touched.</summary>
    [Test]
    public async Task TankScreen_NonAdmin_SwitchOff_AsToday()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "false");
        var farm = await FarmAsync("Brugerslukket");
        var tank = await CreateTankAsync(farm, "Slukket", "Off", "Aus", admin: false);
        Assert.That((await RenameTankAsync(farm, tank, "Slukket 2", "Off 2", "Aus 2", admin: false)).Success, Is.True);
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await read.AreaRuleTranslations
                .Where(x => x.AreaRuleId == tank && x.WorkflowState != Removed).Select(x => x.Name).ToListAsync(),
                Is.EquivalentTo(new[] { "Slukket 2", "Off 2", "Aus 2" }));
        }

        Assert.That((await DeleteTankAsync(tank, admin: false)).Success, Is.True);
        await using var after = CreateFreshBackendConfigurationDbContext();
        Assert.That(await after.PropertyLocations.CountAsync(x => x.PropertyId == farm.PropertyId
                                                                  && x.Kind != PropertyLocationKind.PropertyRoot),
            Is.Zero, "no area is made");
        Assert.That(await after.AreaRulePlaces.CountAsync(x => x.AreaRuleId == tank), Is.Zero);
    }

    /// <summary>
    /// A name "Områder" would refuse makes no area: a 250-character tank name taken by another top-level area would
    /// become "&lt;navn&gt; (2)", 254 characters, so the tank is made and stays unlinked.
    /// </summary>
    [Test]
    public async Task TankScreen_NameTooLongForAnArea_MakesNoArea()
    {
        await SwitchOnAsync();
        await SetSettingAsync(SharedAreasSettingName, "true");
        var farm = await FarmAsync("Langgylle");
        var longName = new string('x', 250);
        await LocationAsync(farm.PropertyId, longName, PropertyLocationKind.Room, LocationModule.Compliance);
        var tank = await CreateTankAsync(farm, longName, longName, longName);
        Assert.That(await AreaOfAsync(tank), Is.Null);
        await using var read = CreateFreshBackendConfigurationDbContext();
        Assert.That(await read.PropertyLocations.CountAsync(x => x.PropertyId == farm.PropertyId
                                                                 && x.Name.StartsWith(longName)), Is.EqualTo(1));
    }

    /// <summary>The planning of the tank carries what a fresh deploy would: names with suffixes and the new name tag.</summary>
    private async Task AssertPlanningNamedAsync(Farm farm, int tank, string da, string en, string de, int oldTag)
    {
        await using var read = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        var arp = await read.AreaRulePlannings.Include(x => x.AreaRulePlanningTags)
            .SingleAsync(x => x.AreaRuleId == tank && x.WorkflowState != Removed);
        var names = await ip.PlanningNameTranslation.AsNoTracking()
            .Where(x => x.PlanningId == arp.ItemPlanningId && x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.LanguageId, x => x.Name);
        Assert.Multiple(() =>
        {
            Assert.That(names[farm.Languages["da"]], Is.EqualTo(da + ": Flydelag"));
            Assert.That(names[farm.Languages["en-US"]], Is.EqualTo(en + ": Floating layer"));
            Assert.That(names[farm.Languages["de-DE"]], Is.EqualTo(de + ": Schwimmende Ebene"));
        });
        var newTag = await ip.PlanningTags.AsNoTracking().SingleAsync(x => x.Id == arp.ItemPlanningTagId);
        var planning = await ip.Plannings.AsNoTracking().SingleAsync(x => x.Id == arp.ItemPlanningId);
        Assert.Multiple(() =>
        {
            Assert.That(newTag.Name, Is.EqualTo(da));
            Assert.That(planning.ReportGroupPlanningTagId, Is.EqualTo(newTag.Id));
            Assert.That(arp.AreaRulePlanningTags.Where(x => x.WorkflowState != Removed).Select(x => x.ItemPlanningTagId),
                Does.Contain(newTag.Id).And.Not.Contain(oldTag));
        });
        Assert.That(await ip.PlanningTags.AsNoTracking().AnyAsync(x => x.Id == oldTag && x.WorkflowState != Removed),
            Is.True, "the old tag is never renamed or removed");
    }
}
