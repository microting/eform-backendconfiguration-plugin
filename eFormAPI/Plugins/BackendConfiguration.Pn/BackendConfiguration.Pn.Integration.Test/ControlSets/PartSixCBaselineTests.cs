#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.AreaRules;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using BackendConfiguration.Pn.Services.BackendConfigurationAreaRulesService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

/// <summary>
/// Compliance part 6, release 6c (R4, R14), Task 0: the 6a recordings of Adhoc's areas and the slurry-tank area rules
/// (<see cref="PartSixBaselineRecordingTests"/>, whose files this class compares with; do not run it with the rewrite variable) also hold
/// in the two states 6a did not record: the compliance module on with the shared-areas setting off, or with it unset.
/// 6c adds hooks to both paths; with the switch off, each may read the settings and nothing else, so no statement of
/// these paths names a shared-area table or a 6c table. A follow-up from a control without an area is pinned too.
/// The scenarios are copies of 6a's, so that class stays as it is.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartSixCBaselineTests : SharedAreasTestBase
{
    /// <summary>A shared-area table (part 3) or one of 6c's link and run tables.</summary>
    private static readonly Regex SharedAreaTable = new(
        @"(?<![A-Za-z0-9_])(PropertyLocations|PropertyLocationVersions|PropertyLocationModules|PropertyLocationModuleVersions"
        + "|AdhocAreaPlaces|AdhocAreaPlaceVersions|AreaRulePlaces|AreaRulePlaceVersions"
        + "|SharedAreaSwitchRuns|SharedAreaSwitchRunVersions)(?![A-Za-z0-9_])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// The two states 6a did not record: "sharedOffModuleOn" = the module on, the shared-areas setting false;
    /// "sharedUnsetModuleOn" = the module on, no shared-areas row. Any other state is
    /// <see cref="SharedAreasTestBase.SetSwitchStateAsync"/>'s.
    /// </summary>
    private async Task SetStateAsync(string state)
    {
        switch (state)
        {
            case "sharedOffModuleOn":
                await SwitchOnAsync();
                await SetSettingAsync(SharedAreasSettingName, "false");
                break;
            case "sharedUnsetModuleOn":
                await SwitchOnAsync();
                await SetSettingAsync(SharedAreasSettingName, null);
                break;
            default:
                await SetSwitchStateAsync(state);
                break;
        }
    }

    /// <summary>
    /// No statement of the path names a shared-area or 6c table, and every statement that reads
    /// <c>PluginConfigurationValues</c> is a plain settings read (no write).
    /// </summary>
    private void AssertNoSharedAreaAccess(string path)
    {
        var statements = Statements.All;
        Assert.Multiple(() =>
        {
            Assert.That(statements, Is.Not.Empty, $"{path} ran on the recorded context");
            foreach (var statement in statements)
            {
                Assert.That(SharedAreaTable.IsMatch(statement.Text), Is.False,
                    $"{path} names a shared-area table: {statement}");
                if (statement.Text.Contains("PluginConfigurationValues", StringComparison.Ordinal))
                {
                    Assert.That(statement.Text.TrimStart(), Does.StartWith("SELECT"),
                        $"{path} writes a setting: {statement}");
                }
            }
        });
    }

    [TestCase("sharedOffModuleOn")]
    [TestCase("sharedUnsetModuleOn")]
    public async Task AdhocAreas_SwitchOff_ModuleOn_AsRecordedIn6a(string state)
    {
        await SetStateAsync(state);
        var json = await AdhocAreasAsync();

        await AssertRecordingAsync(json, "AdhocAreas_RestAndGrpc");
        AssertNoSharedAreaAccess("the Adhoc path");
    }

    [TestCase("sharedOffModuleOn")]
    [TestCase("sharedUnsetModuleOn")]
    public async Task SlurryTank_SwitchOff_ModuleOn_AsRecordedIn6a(string state)
    {
        await SetStateAsync(state);
        var json = await SlurryTankAsync();

        await AssertRecordingAsync(json, "SlurryTank_CreateRenameDelete", WithoutTodaysDay);
        AssertNoSharedAreaAccess("the tank path");
    }

    /// <summary>A follow-up from a control that names no area has no area, whatever the switch says.</summary>
    [TestCase("off")]
    [TestCase("sharedOffModuleOn")]
    [TestCase("sharedOnModuleOn")]
    public async Task FollowUp_WithoutArea_HasNoArea(string state)
    {
        await SetStateAsync(state);
        var property = await SeedPropertyAsync("Opfølgningsgården " + state);
        var areasBefore = await AdhocAreaCountAsync(property);
        await using var db = CreateRecordedBackendConfigurationDbContext();
        var task = await AdhocTestKit.CreateSut(db).CreateFollowUp(new AdhocFollowUpCreateModel
        {
            SourceRef = "baseline-6c-" + state, PropertyId = property, Title = "Gelænder løst"
        });

        await using var read = CreateFreshBackendConfigurationDbContext();
        var row = await read.AdhocTasks.AsNoTracking().SingleAsync(x => x.Id == task.Id);
        Assert.Multiple(() =>
        {
            Assert.That(task.AreaId, Is.Null);
            Assert.That(row.AreaId, Is.Null);
            Assert.That(row.Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
        });
        Assert.That(await AdhocAreaCountAsync(property), Is.EqualTo(areasBefore), "no Adhoc area is made");
        if (state != "sharedOnModuleOn")
        {
            AssertNoSharedAreaAccess("the follow-up path");
        }
    }

    private async Task<int> AdhocAreaCountAsync(int property)
    {
        await using var read = CreateFreshBackendConfigurationDbContext();
        return await read.AdhocAreas.CountAsync(x => x.PropertyId == property);
    }

    /// <summary>
    /// The owner's REST calls on a property's areas (list, create with a duplicate that is skipped, rename, delete),
    /// then the app's gRPC list as an employee of the property, and the AdhocAreas rows after each step. The calls run
    /// on a recorded context, which holds only their own statements.
    /// </summary>
    private async Task<JsonNode> AdhocAreasAsync()
    {
        var property = await SeedPropertyAsync("Adhocgården");
        var worker = AdhocTestKit.NextSiteId();
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property, worker);

        var recorder = NewRecorder();
        var dump = new RowDump();
        var json = new JsonObject();
        Statements.Clear();
        await using var db = CreateRecordedBackendConfigurationDbContext();
        var actors = Substitute.For<IAdhocActorResolver>();
        actors.ResolveWebAsync().Returns(AdhocTestKit.Owner());
        var rest = new AdhocController(AdhocTestKit.CreateSut(db), actors,
            Substitute.For<IBackendConfigurationLocalizationService>(), new AdhocAdminService(db),
            new AdhocKpiService(db, new AdhocAccessResolver(db)));

        async Task StepAsync(string name, object? result)
        {
            db.ChangeTracker.Clear();
            await using var read = CreateFreshBackendConfigurationDbContext();
            json[name] = new JsonObject
            {
                ["Result"] = recorder.Json(result),
                ["AdhocAreas"] = dump.Rows(await read.AdhocAreas.AsNoTracking().Where(x => x.PropertyId == property)
                    .OrderBy(x => x.Id).ToListAsync())
            };
        }

        await StepAsync("1 ListAreas (empty)", await rest.ListAreas(property));
        await StepAsync("2 CreateAreas", await rest.CreateAreas(
            new AdhocAreaCreateModel { PropertyId = property, Names = ["Stald 1", "Kontor", "Værksted"] }));
        await StepAsync("3 CreateAreas (duplicates skipped)", await rest.CreateAreas(
            new AdhocAreaCreateModel { PropertyId = property, Names = ["stald 1 ", "Vaskehal", "Vaskehal", " "] }));
        List<AdhocArea> areas;
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            areas = await read.AdhocAreas.AsNoTracking().Where(x => x.PropertyId == property).ToListAsync();
        }

        await StepAsync("4 RenameArea", await rest.RenameArea(areas.Single(x => x.Name == "Kontor").Id,
            new AdhocAreaRenameModel { Name = "Kontor 2" }));
        await StepAsync("5 DeleteArea", await rest.DeleteArea(areas.Single(x => x.Name == "Værksted").Id));
        await StepAsync("6 ListAreas", await rest.ListAreas(property));
        await StepAsync("7 gRPC ListAreas", await AdhocTestKit.GrpcAs(db, BaseDbContext, worker).ListAreas(
            new ListAreasRequest { PropertyId = property.ToString(CultureInfo.InvariantCulture) },
            new AdhocCallContext(AdhocTestKit.NewClientVersion)));
        return json;
    }

    /// <summary>
    /// The items planning's DayOfMonth is the day of the month the planning is turned on (the step sends 0), so it is
    /// set to one token in every step, on the result and on the recording alike.
    /// </summary>
    private static void WithoutTodaysDay(JsonNode recording)
    {
        foreach (var step in recording.AsObject())
        {
            if (step.Value?["Rows"]?["Plannings"] is not JsonArray plannings)
            {
                continue;
            }

            foreach (var planning in plannings.OfType<JsonObject>().Where(x => x.ContainsKey("DayOfMonth")))
            {
                planning["DayOfMonth"] = "day the planning was turned on";
            }
        }
    }

    /// <summary>
    /// A slurry tank as the area screens make it on area 3 ("03. Flydelag"): the area rules service creates the rule,
    /// the plannings helper switches its planning on for the tenant's worker, the service renames it and deletes it.
    /// After each step: area 3's rules, their translations and plannings, the items plannings with their names and
    /// tags. The service and the helper run on a recorded context, which holds only their own statements.
    /// </summary>
    private async Task<JsonNode> SlurryTankAsync()
    {
        var core = await SdkAsync();
        var tenantLanguages = await MicrotingDbContext!.Languages.AsNoTracking()
            .Where(x => x.LanguageCode == "da" || x.LanguageCode == "en-US" || x.LanguageCode == "de-DE")
            .ToListAsync();
        var danish = tenantLanguages.Single(x => x.LanguageCode == "da");
        var languages = tenantLanguages.ToDictionary(x => x.LanguageCode, x => x.Id);

        // A name in Danish, English and German, with the language id of each.
        List<(int LanguageId, string Name)> Translations(string da, string en, string de)
        {
            return [(languages["da"], da), (languages["en-US"], en), (languages["de-DE"], de)];
        }

        var property = await SeedPropertyAsync("Gyllegården");

        // The test seed has area 3's translations but not its Areas row. A tenant's database has the row, so it is made
        // here when it is missing.
        var bc = BackendConfigurationPnDbContext!;
        if (!await bc.Areas.AnyAsync(x => x.Id == 3))
        {
            await new Area { Id = 3, Type = AreaTypesEnum.Type2, CreatedByUserId = 1, UpdatedByUserId = 1 }.Create(bc);
        }

        var propertyFolder = await bc.Properties.Where(x => x.Id == property).Select(x => x.FolderId).SingleAsync();
        var areaFolder = await core.FolderCreate(
            Translations("03. Flydelag", "03. Floating layer", "03. Schwimmende Ebene")
                .Select(x => new Microting.eForm.Infrastructure.Models.CommonTranslationsModel
                    { LanguageId = x.LanguageId, Name = x.Name, Description = "" })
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

        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        user.GetCurrentUserLanguage().Returns(Task.FromResult(danish));
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));

        var recorder = NewRecorder();
        var dump = new RowDump();
        var json = new JsonObject();
        Statements.Clear();
        await using var db = CreateRecordedBackendConfigurationDbContext();
        var itemsPlanning = CreateFreshItemsPlanningDbContext();
        await using var _ = itemsPlanning;
        var rules = new BackendConfigurationAreaRulesService(coreHelper, user, db,
            Substitute.For<IBackendConfigurationLocalizationService>(), itemsPlanning);

        async Task StepAsync(string name, object? result)
        {
            db.ChangeTracker.Clear();
            itemsPlanning.ChangeTracker.Clear();
            json[name] = new JsonObject
            {
                ["Result"] = recorder.Json(result),
                ["Rows"] = await TankRowsAsync(dump, property)
            };
        }

        await StepAsync("1 Create", await rules.Create(new AreaRulesCreateModel
        {
            PropertyAreaId = areaProperty.Id,
            AreaRules =
            [
                new()
                {
                    TranslatedNames = Translations("Gylletank 1", "Slurry tank 1", "Güllebehälter 1")
                        .Select(x => new CommonDictionaryModel { Id = x.LanguageId, Name = x.Name, Description = "" })
                        .ToList(),
                    TypeSpecificFields = new TypeSpecificFields
                    {
                        Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 1, EformId = 0
                    }
                }
            ]
        }));
        int ruleId;
        await using (var read = CreateFreshBackendConfigurationDbContext())
        {
            ruleId = await read.AreaRules.AsNoTracking().Where(x => x.PropertyId == property && x.AreaId == 3)
                .Select(x => x.Id).SingleAsync();
        }

        await StepAsync("2 Planning on", await BackendConfigurationAreaRulePlanningsServiceHelper.UpdatePlanning(
            new AreaRulePlanningModel
            {
                RuleId = ruleId, PropertyId = property, Status = true, ComplianceEnabled = true, SendNotifications = true,
                StartDate = DateTime.UtcNow, AssignedSites = [new() { Checked = true, SiteId = SiteId }],
                TypeSpecificFields = new AreaRuleTypePlanningModel
                {
                    Alarm = AreaRuleT2AlarmsEnum.No, Type = AreaRuleT2TypesEnum.Open, DayOfMonth = 0, DayOfWeek = 0,
                    HoursAndEnergyEnabled = false, RepeatEvery = 0, RepeatType = 1
                }
            }, core, 1, db, itemsPlanning, null));

        await StepAsync("3 Rename", await rules.Update(new AreaRuleUpdateModel
        {
            Id = ruleId,
            TranslatedNames = Translations("Gylletank Nord", "Slurry tank North", "Güllebehälter Nord")
                .Select(x => new CommonTranslationsModel
                    { Id = x.LanguageId, LanguageId = x.LanguageId, Name = x.Name, Description = "" })
                .ToList(),
            TypeSpecificFields = new TypeSpecificFields
            {
                Type = AreaRuleT2TypesEnum.Open, Alarm = AreaRuleT2AlarmsEnum.No, DayOfWeek = 0, RepeatEvery = 1
            }
        }));

        await StepAsync("4 Delete", await rules.Delete(ruleId));
        return json;
    }

    /// <summary>Area 3's rows on the property and the items plannings they point at, with names and tags.</summary>
    private async Task<JsonObject> TankRowsAsync(RowDump dump, int property)
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        var rules = await bc.AreaRules.AsNoTracking().Where(x => x.PropertyId == property && x.AreaId == 3)
            .OrderBy(x => x.Id).ToListAsync();
        var ruleIds = rules.Select(x => x.Id).ToList();
        var plannings = await bc.AreaRulePlannings.AsNoTracking().Where(x => ruleIds.Contains(x.AreaRuleId))
            .OrderBy(x => x.Id).ToListAsync();
        var planningIds = plannings.Select(x => x.Id).ToList();
        var itemPlanningIds = plannings.Select(x => x.ItemPlanningId).Where(x => x != 0).ToList();
        var items = await ip.Plannings.AsNoTracking().Where(x => itemPlanningIds.Contains(x.Id)).OrderBy(x => x.Id)
            .ToListAsync();
        var tags = await ip.PlanningsTags.AsNoTracking().Where(x => itemPlanningIds.Contains(x.PlanningId))
            .OrderBy(x => x.Id).ToListAsync();
        var tagIds = tags.Select(x => x.PlanningTagId).Distinct().ToList();
        return new JsonObject
        {
            ["AreaRules"] = dump.Rows(rules),
            ["AreaRuleTranslations"] = dump.Rows(await bc.AreaRuleTranslations.AsNoTracking()
                .Where(x => ruleIds.Contains(x.AreaRuleId)).OrderBy(x => x.Id).ToListAsync()),
            ["AreaRulePlannings"] = dump.Rows(plannings),
            ["PlanningSites"] = dump.Rows(await bc.PlanningSites.AsNoTracking()
                .Where(x => planningIds.Contains(x.AreaRulePlanningsId)).OrderBy(x => x.Id).ToListAsync()),
            ["Plannings"] = dump.Rows(items),
            ["PlanningNameTranslations"] = dump.Rows(await ip.PlanningNameTranslation.AsNoTracking()
                .Where(x => itemPlanningIds.Contains(x.PlanningId)).OrderBy(x => x.Id).ToListAsync()),
            ["PlanningsTags"] = dump.Rows(tags),
            // In the order the links first name them, not by id: a tag such as "Gyllebeholder" is shared by every
            // property, so its id depends on what ran before.
            ["PlanningTags"] = dump.Rows((await ip.PlanningTags.AsNoTracking().Where(x => tagIds.Contains(x.Id))
                .ToListAsync()).OrderBy(x => tagIds.IndexOf(x.Id)))
        };
    }
}
