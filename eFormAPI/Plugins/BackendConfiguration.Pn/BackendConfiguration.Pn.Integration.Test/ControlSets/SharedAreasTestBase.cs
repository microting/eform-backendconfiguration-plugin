#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models;
using BackendConfiguration.Pn.Infrastructure.Models.AreaRules;
using BackendConfiguration.Pn.Infrastructure.Models.AssignmentWorker;
using BackendConfiguration.Pn.Infrastructure.Models.Properties;
using BackendConfiguration.Pn.Infrastructure.Models.PropertyAreas;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

/// <summary>
/// The tenant of the part 6 (shared areas) fixtures: part 3's (<see cref="ControlSetsTestBase"/>) plus the legacy
/// Halebid flow (area "05. Halebid", the eForm with OriginalId 1412 and <c>AreaRule.TailBite</c>), the new Halebid,
/// the settings rows and a recorder of every statement a context sends. The legacy seeding is copied from
/// <see cref="BackendConfigurationAreaRulePlanningsServiceHelperTestTailBites"/>, not referenced, so that class stays
/// as it is. A fixture of this class lives in the part 3 namespace, which keeps the new-table guard quiet about it.
/// </summary>
public abstract class SharedAreasTestBase : ControlSetsTestBase
{
    /// <summary>The part 6 setting. In 6a nothing writes it, and only the shared areas' tree reads it.</summary>
    public const string SharedAreasSettingName = "BackendConfigurationSettings:SharedAreasAdhocAndTanksEnabled";

    /// <summary>Every command (text and parameters) of the contexts made by <see cref="CreateRecordedBackendConfigurationDbContext"/>.</summary>
    protected readonly StatementRecorder Statements = new();

    [SetUp]
    public void ForgetStatements()
    {
        Statements.Clear();
    }

    /// <summary>A plugin context of its own, as a request has, whose every command <see cref="Statements"/> keeps.</summary>
    protected BackendConfigurationPnDbContext CreateRecordedBackendConfigurationDbContext()
    {
        var options = new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                new MariaDbServerVersion(new Version(11, 2)), x => x.EnableRetryOnFailure())
            .AddInterceptors(Statements)
            .Options;
        var context = new BackendConfigurationPnDbContext(options);
        context.Database.SetCommandTimeout(300);
        return context;
    }

    /// <summary>A recorder for one recording: ids by first-seen order, dates against Monday of week 1.</summary>
    internal ControlSetsRecorder NewRecorder()
    {
        return new ControlSetsRecorder(Names, Day(1, DayOfWeek.Monday));
    }

    /// <summary>Compares with <c>TestData/PartSixBaseline/&lt;name&gt;.json</c> (see <see cref="ControlSetsRecording"/>).</summary>
    protected static Task AssertRecordingAsync(JsonNode? actual, string name)
    {
        return ControlSetsRecording.AssertAsync(actual, "PartSixBaseline", name);
    }

    /// <summary>As <see cref="AssertRecordingAsync(JsonNode?, string)"/>, with <paramref name="normalise"/> run on both
    /// sides first.</summary>
    protected static Task AssertRecordingAsync(JsonNode? actual, string name, Action<JsonNode> normalise)
    {
        return ControlSetsRecording.AssertAsync(actual, "PartSixBaseline", name, normalise);
    }

    /// <summary>Replaces the <c>PluginConfigurationValues</c> row <paramref name="name"/>; null removes it.</summary>
    protected async Task SetSettingAsync(string name, string? value)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await AdhocTestKit.SetSettingAsync(db, name, value);
    }

    /// <summary>
    /// The switch states of the part 6 recordings, named by what they switch: "off" = neither setting has a row;
    /// "sharedOnModuleOff" = the shared-areas setting is true while the compliance module is off; "sharedOnModuleOn" =
    /// both are on.
    /// </summary>
    protected async Task SetSwitchStateAsync(string state)
    {
        switch (state)
        {
            case "off":
                await SetSettingAsync(ComplianceModuleSwitch.SettingName, null);
                await SetSettingAsync(SharedAreasSettingName, null);
                break;
            case "sharedOnModuleOff":
                await SetSettingAsync(ComplianceModuleSwitch.SettingName, "false");
                await SetSettingAsync(SharedAreasSettingName, "true");
                break;
            case "sharedOnModuleOn":
                await SwitchOnAsync();
                await SetSettingAsync(SharedAreasSettingName, "true");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(state), state, "off, sharedOnModuleOff or sharedOnModuleOn");
        }
    }

    // ------------------------------------------------------------------ the legacy Halebid flow

    /// <summary>
    /// The legacy Halebid flow as a tenant has it: a property made by the properties helper, a device user assigned to
    /// it, area "05. Halebid" switched on (its folder, its eForm "05. Halebid og risikovurdering" with OriginalId 1412
    /// and its default rule), the rule's planning with that site, <c>AreaRule.TailBite = true</c> and one SDK case of
    /// the eForm.
    /// </summary>
    protected async Task<LegacyHalebidSeed> SeedLegacyHalebidAsync(string propertyName = "Halebidgården")
    {
        var core = await SdkAsync();
        var bc = BackendConfigurationPnDbContext!;
        var created = await BackendConfigurationPropertiesServiceHelper.Create(new PropertyCreateModel
        {
            Address = "Grisevej 5", Chr = "105105", IndustryCode = "014610", Cvr = "10510510", IsFarm = true,
            LanguagesIds = [1], MainMailAddress = "halebid@example.test", Name = propertyName, WorkorderEnable = false
        }, core, 1, bc, ItemsPlanningPnDbContext!, 1000, 1000);
        Assert.That(created.Success, Is.True, created.Message);
        var propertyId = await bc.Properties.Where(x => x.Name == propertyName).Select(x => x.Id).SingleAsync();

        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(1);
        var device = await BackendConfigurationAssignmentWorkerServiceHelper.CreateDeviceUser(new DeviceUserModel
        {
            CustomerNo = 0, HasWorkOrdersAssigned = false, IsBackendUser = false, IsLocked = false,
            LanguageCode = "da", TimeRegistrationEnabled = false, UserFirstName = "Hanne", UserLastName = "Halebid",
            // The Angular base database is not reset between tests, so its login must be new every time.
            WorkerEmail = $"hanne.halebid.{Guid.NewGuid():N}@example.test"
        }, core, 1, TimePlanningPnDbContext!, BaseDbContext, userService,
            IdentityTestUtils.CreateRealUserManager(BaseDbContext));
        Assert.That(device.Success, Is.True, device.Message);
        var siteId = await MicrotingDbContext!.Sites.AsNoTracking().Where(x => x.Name == "Hanne Halebid")
            .Select(x => x.Id).SingleAsync();

        var assigned = await BackendConfigurationAssignmentWorkerServiceHelper.Create(new PropertyAssignWorkersModel
        {
            Assignments = [new() { PropertyId = propertyId, IsChecked = true }], SiteId = siteId
        }, core, userService, bc, CaseTemplatePnDbContext!, null);
        Assert.That(assigned.Success, Is.True, assigned.Message);

        var areaId = await bc.AreaTranslations.Where(x => x.Name == "05. Halebid").Select(x => x.AreaId).FirstAsync();
        var areas = await BackendConfigurationPropertyAreasServiceHelper.Update(new PropertyAreasUpdateModel
        {
            Areas = [new() { AreaId = areaId, Activated = true }], PropertyId = propertyId
        }, core, bc, ItemsPlanningPnDbContext!, 1);
        Assert.That(areas.Success, Is.True, areas.Message);

        var rule = await bc.AreaRules.SingleAsync(x => x.PropertyId == propertyId && x.AreaId == areaId);
        var planned = await BackendConfigurationAreaRulePlanningsServiceHelper.UpdatePlanning(new AreaRulePlanningModel
        {
            AssignedSites = [new() { Checked = true, SiteId = siteId }],
            RuleId = rule.Id, ComplianceEnabled = true, PropertyId = propertyId, Status = true, SendNotifications = true,
            StartDate = DateTime.UtcNow,
            TypeSpecificFields = new AreaRuleTypePlanningModel { DayOfMonth = 0, DayOfWeek = 0, RepeatEvery = 0, RepeatType = 1 }
        }, core, 1, bc, ItemsPlanningPnDbContext!, null);
        Assert.That(planned.Success, Is.True, planned.Message);

        // The flag of the rows older tenants carry; no code of today sets it, so it is written here.
        await bc.AreaRules.Where(x => x.Id == rule.Id).ExecuteUpdateAsync(x => x.SetProperty(r => r.TailBite, true));

        var eformId = rule.EformId ?? 0;
        var sdk = MicrotingDbContext!;
        Assert.That(await sdk.CheckLists.AnyAsync(x => x.Id == eformId && x.OriginalId == "1412"), Is.True,
            "the legacy Halebid eForm carries OriginalId 1412");
        var halebidCase = new Case
        {
            CheckListId = eformId, SiteId = siteId, Status = 100, Type = "", WorkflowState = Constants.WorkflowStates.Created
        };
        await halebidCase.Create(sdk);

        bc.ChangeTracker.Clear();
        return new LegacyHalebidSeed(propertyId, areaId, rule.Id, eformId, siteId, halebidCase.Id);
    }

    /// <summary>
    /// The rows of the legacy flow on the seed's property, each table ordered by id, with every date and time left
    /// out and every id written as its kind and first-seen order (<see cref="RowDump"/>).
    /// </summary>
    protected async Task<JsonNode> DumpLegacyHalebidAsync(LegacyHalebidSeed seed)
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        var property = seed.PropertyId;
        var rules = await bc.AreaRules.AsNoTracking().Where(x => x.PropertyId == property).OrderBy(x => x.Id).ToListAsync();
        var ruleIds = rules.Select(x => x.Id).ToList();
        var plannings = await bc.AreaRulePlannings.AsNoTracking().Where(x => x.PropertyId == property)
            .OrderBy(x => x.Id).ToListAsync();
        var planningIds = plannings.Select(x => x.Id).ToList();
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();

        var dump = new RowDump();
        return new JsonObject
        {
            ["AreaRules"] = dump.Rows(rules),
            ["AreaRuleTranslations"] = dump.Rows(await bc.AreaRuleTranslations.AsNoTracking()
                .Where(x => ruleIds.Contains(x.AreaRuleId)).OrderBy(x => x.Id).ToListAsync()),
            ["AreaRulePlannings"] = dump.Rows(plannings),
            ["PlanningSites"] = dump.Rows(await bc.PlanningSites.AsNoTracking()
                .Where(x => planningIds.Contains(x.AreaRulePlanningsId)).OrderBy(x => x.Id).ToListAsync()),
            ["Compliances"] = dump.Rows(await bc.Compliances.AsNoTracking().Where(x => x.PropertyId == property)
                .OrderBy(x => x.Id).ToListAsync()),
            ["AreaProperties"] = dump.Rows(await bc.AreaProperties.AsNoTracking().Where(x => x.PropertyId == property)
                .OrderBy(x => x.Id).ToListAsync()),
            ["Cases"] = dump.Rows(await sdk.Cases.AsNoTracking().Where(x => x.CheckListId == seed.EformId)
                .OrderBy(x => x.Id).ToListAsync())
        };
    }

    // ------------------------------------------------------------------ the new Halebid

    /// <summary>Switches the new Halebid on for the property, as the web admin does (<see cref="TailBiteSetupService.EnableAsync"/>).</summary>
    protected async Task SeedHalebidPropertyAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await TailBiteSetup(db).EnableAsync(0, propertyId);
    }

    /// <summary>
    /// The new Halebid on the property with one stable under the root and one pen in it, made by a TailBite manager
    /// (the tenant's worker, as a new PropertyWorker row) through the setup service. Returns the pen's id.
    /// </summary>
    protected async Task<int> SeedHalebidLocationsAsync(int propertyId, string stableName, string penName)
    {
        await SeedHalebidPropertyAsync(propertyId);
        await new PropertyWorker
        {
            PropertyId = propertyId, WorkerId = SiteId, TailBiteManager = true, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(BackendConfigurationPnDbContext!);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var setup = TailBiteSetup(db);
        var root = (await setup.GetTreeAsync(SiteId, propertyId)).Locations.Single(x => x.ParentId == null).Id;
        var stable = await setup.CreateLocationAsync(SiteId, root, stableName);
        return await setup.CreateLocationAsync(SiteId, stable, penName);
    }

    /// <summary>The new Halebid's setup service over <paramref name="db"/>, with the real access rules.</summary>
    protected static TailBiteSetupService TailBiteSetup(BackendConfigurationPnDbContext db)
    {
        return new TailBiteSetupService(db, new TailBitePropertyLock(db), TailBiteAccessOver(db),
            new TailBiteSnapshotLoader(db), TimeProvider.System);
    }

    /// <summary>The new Halebid's registration service over <paramref name="db"/>, with the real access rules.</summary>
    protected TailBiteRegistrationService TailBiteRegistrations(BackendConfigurationPnDbContext db)
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(_ => SdkAsync());
        return new TailBiteRegistrationService(db, new TailBitePropertyLock(db), new TailBiteSnapshotLoader(db),
            new TailBiteDecisionWriter(db), TailBiteAccessOver(db),
            new TailBitePhotoStorage(new FakeAdhocPhotoStorage(), coreHelper), new TailBitePhotoQuery(db),
            TimeProvider.System);
    }

    private static TailBiteAccess TailBiteAccessOver(BackendConfigurationPnDbContext db)
    {
        return new TailBiteAccess(db, Substitute.For<IGrpcSiteResolver>(), Substitute.For<ITailBiteWorkerEmailCounter>());
    }
}
