#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ComplianceWorkers;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRoleRights;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceWorkers;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.ChemicalInventoryService;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRoleRights;
using BackendConfiguration.Pn.Services.ComplianceWorkers;
using BackendConfiguration.Pn.Services.Leder;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// R17a (spec 2026-12-27-compliance-r17-role-rights-design.md): the Rolle-rettigheder switch and the leader rule.
/// A role leader (a live profile whose live role has IsLeader) is a leader in the APP only while the switch is on;
/// every web right stays tick-only (admin-only rule, René 27.12). In the part 8 namespace because it writes
/// WorkerProfiles (PartEightTableGuard). Every test starts with the module on, the switch off and no live tick.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRoleRightsTests : LederWorkerTestBase
{
    private BackendConfigurationPnDbContext Db => BackendConfigurationPnDbContext!;

    [SetUp]
    public async Task ArrangeTenant()
    {
        // The six roles the base migration seeds (EnsureCreated does not run it).
        if (!await Db.WorkerRoles.AnyAsync())
        {
            string[] keys = ["owner", "production-manager", "operations-manager", "section-manager", "employee", "apprentice"];
            for (var i = 0; i < keys.Length; i++)
            {
                await new WorkerRole
                {
                    Key = keys[i], Name = keys[i], SortOrder = i + 1, IsLeader = i < 4,
                    CreatedByUserId = ActorId, UpdatedByUserId = ActorId
                }.Create(Db);
            }
        }

        await Db.PluginConfigurationValues
            .Where(x => x.Name == ComplianceModuleSwitch.SettingName || x.Name == ComplianceRoleRightsSwitch.SettingName)
            .ExecuteDeleteAsync();
        Db.PluginConfigurationValues.Add(new PluginConfigurationValue
            { Name = ComplianceModuleSwitch.SettingName, Value = "true" });
        await Db.SaveChangesAsync();
        // No live tick anywhere: the tenant-wide checks start from "no Leder".
        await Db.LederAssignments.ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
    }

    private Task SwitchAsync(bool on) => ComplianceRoleRightsSwitch.SetAsync(Db, on);

    private Task<int> RoleIdAsync(string key) =>
        Db.WorkerRoles.AsNoTracking().Where(x => x.Key == key).Select(x => x.Id).SingleAsync();

    private async Task<WorkerProfile> ProfileAsync(int siteId, string roleKey)
    {
        var profile = new WorkerProfile
        {
            SiteId = siteId, RoleId = await RoleIdAsync(roleKey), CreatedByUserId = ActorId, UpdatedByUserId = ActorId
        };
        await profile.Create(Db);
        return profile;
    }

    /// <summary>A worker on a new property with a role: the property id and the worker.</summary>
    private async Task<(int PropertyId, Worker Worker)> RoleWorkerAsync(string roleKey)
    {
        var worker = await CreateWorkerAsync();
        var property = await PropertyAsync();
        await LinkAsync(property.Id, worker.SiteId);
        await ProfileAsync(worker.SiteId, roleKey);
        return (property.Id, worker);
    }

    private Task<HashSet<int>> AppAsync(params int[] siteIds) => LederAssignmentStore.AppLederSiteIdsAsync(Db, siteIds);

    // ------------------------------------------------------------------ the app rule

    [Test]
    public async Task App_RoleLeader_CountsOnlyWhileTheSwitchIsOn()
    {
        var (_, leader) = await RoleWorkerAsync("section-manager");

        Assert.That(await AppAsync(leader.SiteId), Is.Empty, "switch off: the role is ignored");
        await SwitchAsync(true);
        Assert.That(await AppAsync(leader.SiteId), Is.EquivalentTo(new[] { leader.SiteId }), "switch on");
        await SwitchAsync(false);
        Assert.That(await AppAsync(leader.SiteId), Is.Empty, "switch off again: the role-derived right ends");
        Assert.That(await IsLederAsync(leader), Is.False, "the role never writes a tick");
    }

    [Test]
    public async Task App_Tick_CountsInBothStates_AndTheRoleNeverClearsIt()
    {
        var (_, ticked) = await RoleWorkerAsync("employee");
        await LederAssignmentStore.GrantSiteAsync(Db, ticked.SiteId, ActorId);

        Assert.That(await AppAsync(ticked.SiteId), Is.EquivalentTo(new[] { ticked.SiteId }), "off");
        await SwitchAsync(true);
        Assert.That(await AppAsync(ticked.SiteId), Is.EquivalentTo(new[] { ticked.SiteId }), "on: a ticked Medarbejder stays Leder");
        await SwitchAsync(false);
        Assert.That(await IsLederAsync(ticked), Is.True, "turning the switch off leaves the tick");
    }

    [TestCase("employee")]
    [TestCase("apprentice")]
    public async Task App_RoleWithoutIsLeader_IsNotALeader(string roleKey)
    {
        var (_, worker) = await RoleWorkerAsync(roleKey);
        await SwitchAsync(true);
        Assert.That(await AppAsync(worker.SiteId), Is.Empty);
    }

    [TestCase("owner")]
    [TestCase("production-manager")]
    [TestCase("operations-manager")]
    [TestCase("section-manager")]
    public async Task App_EveryLeaderRole_IsALeader(string roleKey)
    {
        var (_, worker) = await RoleWorkerAsync(roleKey);
        await SwitchAsync(true);
        Assert.That(await AppAsync(worker.SiteId), Is.EquivalentTo(new[] { worker.SiteId }));
    }

    [Test]
    public async Task App_RemovedProfile_IsNotALeader()
    {
        var worker = await CreateWorkerAsync();
        var profile = await ProfileAsync(worker.SiteId, "owner");
        await profile.Delete(Db);
        await SwitchAsync(true);
        Assert.That(await AppAsync(worker.SiteId), Is.Empty);
    }

    [Test]
    public async Task App_ModuleOff_TheSwitchCountsAsOff()
    {
        var (_, leader) = await RoleWorkerAsync("owner");
        await SwitchAsync(true);
        await Db.PluginConfigurationValues.Where(x => x.Name == ComplianceModuleSwitch.SettingName)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, "false"));

        Assert.That(await ComplianceRoleRightsSwitch.IsEnabledAsync(Db), Is.False);
        Assert.That(await AppAsync(leader.SiteId), Is.Empty);
    }

    [Test]
    public async Task Adhoc_AppActor_RoleLeaderIsLeaderOnTheirProperty_WebActorIsNot()
    {
        var (propertyId, leader) = await RoleWorkerAsync("section-manager");
        await SwitchAsync(true);

        var app = await new AdhocAccessResolver(Db).ResolveAsync(AdhocActor.AppWorker(leader.SiteId));
        var web = await new AdhocAccessResolver(Db).ResolveAsync(
            AdhocActor.WebUser(ActorId, "Jane", isTenantAdmin: false, hasAdhocEnableClaim: false, [leader.SiteId]));

        Assert.That(app.IsLeaderOn(propertyId), Is.True, "in the app the role makes a leader");
        Assert.That(web.LeaderPropertyIds, Is.Empty, "on the web the role grants nothing (tick-only)");
    }

    [Test]
    public async Task Adhoc_AppAudience_IncludesARoleLeaderWithoutTaskManagement_OnlyWhileOn()
    {
        await AdhocTestKit.SetAccessEnforcedAsync(Db, true);
        try
        {
            var (propertyId, leader) = await RoleWorkerAsync("owner");

            Assert.That(await AdhocPropertyWorkers.AppRoleSiteIdsAsync(Db, propertyId), Does.Not.Contain(leader.SiteId));
            await SwitchAsync(true);
            Assert.That(await AdhocPropertyWorkers.AppRoleSiteIdsAsync(Db, propertyId), Does.Contain(leader.SiteId));
        }
        finally
        {
            await AdhocTestKit.SetAccessEnforcedAsync(Db, false);
        }
    }

    // ------------------------------------------------------------------ the web stays tick-only

    [Test]
    public async Task Web_StoreReads_StayTickOnly_WithTheSwitchOn()
    {
        var (_, leader) = await RoleWorkerAsync("owner");
        await SwitchAsync(true);

        Assert.That(await LederAssignmentStore.LiveSiteIdsAsync(Db, [leader.SiteId]), Is.Empty);
        Assert.That(await LederAssignmentStore.AnyLiveSiteAsync(Db, [leader.SiteId]), Is.False, "the web reads stay tick-only");
        Assert.That(await LederAssignmentStore.AnySiteLederAsync(Db), Is.False, "LederService's tenant pre-check");
        Assert.That(await LederAssignmentStore.IsSiteLederAsync(Db, leader.SiteId), Is.False);
    }

    [Test]
    public async Task Web_RoleLeaderLogin_IsNotLeder_WithTheSwitchOn_ButATickedOneIs()
    {
        // A non-admin web login whose worker is an Ejer: no archive management, no worker tags, no web Adhoc leader.
        var login = await LederTestData.LoginAsync(BaseDbContext, UserManager, "eForm users");
        var site = await LederTestData.LiveWorkerAsync(Core, login.Email!);
        await ProfileAsync(site.Id, "owner");
        await SwitchAsync(true);

        Assert.That(await RealLeder(LederTestData.Caller(login.Id)).IsLederOrAdminAsync(), Is.False,
            "the role gives a web login nothing");
        Assert.That(await RealLeder(LederTestData.Caller(login.Id))
                .IsLederOrAdminAsync(new LederLiveness(true, [site.Id])), Is.False, "nor with known liveness");

        await LederAssignmentStore.GrantSiteAsync(Db, site.Id, ActorId);
        Assert.That(await RealLeder(LederTestData.Caller(login.Id)).IsLederOrAdminAsync(), Is.True, "control: a tick does");
    }

    [Test]
    public async Task Web_OldMedarbejderePage_ReadsBackOnlyTheTick()
    {
        var (_, roleLeader) = await RoleWorkerAsync("owner");
        var (_, ticked) = await RoleWorkerAsync("employee");
        await LederAssignmentStore.GrantSiteAsync(Db, ticked.SiteId, ActorId);
        await SwitchAsync(true);

        var rows = await ListAsync();

        Assert.That(Row(rows, roleLeader).IsLeader, Is.False, "the old page's Leder box shows the stored tick only");
        Assert.That(Row(rows, ticked).IsLeader, Is.True);
    }

    // ------------------------------------------------------------------ H2: a role leader's login is protected while on

    [Test]
    public async Task H2_Update_NonAdminChangingARoleLeadersAddress_IsRefusedWhileOn_AndWorksAsTodayWhileOff()
    {
        var (_, protectedLeader) = await RoleWorkerAsync("owner");
        await SwitchAsync(true);

        var refused = await UpdateAsync(protectedLeader, NonAdmin, email: NewEmail("example.org"));

        Assert.That(refused.Success, Is.False);
        Assert.That(refused.Message, Is.EqualTo(LederMessages.LederLoginChangeRequiresAdmin));
        Assert.That((await LoginOfAsync(protectedLeader)).Email, Is.EqualTo(protectedLeader.Email), "the login is unchanged");

        await SwitchAsync(false);
        var saved = await UpdateAsync(protectedLeader, NonAdmin, email: NewEmail("example.org"));
        Assert.That(saved.Success, Is.True, $"switch off: today's behaviour, {saved.Message}");
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task H2_Create_NonAdminLinkingARoleLeadersDriftedLogin_IsRefusedOnlyWhileOn(bool switchOn)
    {
        // A role leader's login (in "Kun arkiv", so a create may link to it) whose UserName drifted to an address no
        // worker has: a create there would link and rename it.
        var leader = await CreateWorkerAsync(web: false, archive: true);
        await ProfileAsync(leader.SiteId, "owner");
        var loginId = await LoginIdOfAsync(leader);
        var drifted = NewEmail();
        var tracked = await UserManager.FindByIdAsync(loginId.ToString());
        tracked!.UserName = drifted;
        Assert.That((await UserManager.UpdateAsync(tracked)).Succeeded, Is.True, "precondition");
        await SwitchAsync(switchOn);
        var lastName = NewLastName();

        var result = await TryCreateAsync(NonAdmin, lastName, drifted, web: false, archive: true);

        if (switchOn)
        {
            Assert.That(result.Success, Is.False);
            Assert.That(result.Message, Is.EqualTo(LederMessages.LederLoginChangeRequiresAdmin));
            Assert.That(await SiteExistsAsync(lastName), Is.False, "nothing is created");
            var login = await LoginByIdAsync(loginId);
            Assert.That((login.Email, login.UserName), Is.EqualTo((leader.Email, drifted)), "the login is unchanged");
        }
        else
        {
            Assert.That(result.Success, Is.True, $"switch off: today's behaviour, {result.Message}");
        }
    }

    // ------------------------------------------------------------------ the switch

    [Test]
    public async Task Switch_OnInsertsOneRowOnce_OffUpdatesIt_AndOffAloneWritesNoRow()
    {
        Task<int> RowsAsync() => Db.PluginConfigurationValues.CountAsync(x => x.Name == ComplianceRoleRightsSwitch.SettingName);

        await SwitchAsync(false);
        Assert.That(await RowsAsync(), Is.Zero, "off on a tenant without a row writes none");
        Assert.That(await ComplianceRoleRightsSwitch.IsEnabledAsync(Db), Is.False);

        await SwitchAsync(true);
        await SwitchAsync(true);
        Assert.That(await RowsAsync(), Is.EqualTo(1));
        Assert.That(await ComplianceRoleRightsSwitch.IsEnabledAsync(Db), Is.True);

        await SwitchAsync(false);
        Assert.That(await RowsAsync(), Is.EqualTo(1));
        Assert.That(await ComplianceRoleRightsSwitch.IsEnabledAsync(Db), Is.False);
    }

    // ------------------------------------------------------------------ the preview and Opsætning

    private ComplianceRoleRightsService PreviewService() => new(AdminService(), Db);

    [Test]
    public async Task Preview_ListsActiveRoleLeadersWithoutATick_WithTheirProperties_AndChangesNothing()
    {
        var (propertyId, leader) = await RoleWorkerAsync("section-manager");
        var (_, ticked) = await RoleWorkerAsync("owner");
        await LederAssignmentStore.GrantSiteAsync(Db, ticked.SiteId, ActorId);
        var (_, employee) = await RoleWorkerAsync("employee");
        var (_, resigned) = await RoleWorkerAsync("owner");
        Assert.That((await UpdateAsync(resigned, Admin, resigned: true)).Success, Is.True, "arrange: resigned");
        var propertyName = await Db.Properties.Where(x => x.Id == propertyId).Select(x => x.Name).SingleAsync();

        var result = await PreviewService().PreviewAsync();

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.Enabled, Is.False);
        var sites = result.Model.Workers.Select(x => x.SiteId).ToList();
        Assert.That(sites, Does.Contain(leader.SiteId));
        Assert.That(sites, Does.Not.Contain(ticked.SiteId), "a ticked worker is a leader already");
        Assert.That(sites, Does.Not.Contain(employee.SiteId));
        Assert.That(sites, Does.Not.Contain(resigned.SiteId), "a resigned worker is not a leader");
        var row = result.Model.Workers.Single(x => x.SiteId == leader.SiteId);
        Assert.That(row.LastName, Is.EqualTo(leader.LastName));
        Assert.That(row.RoleName, Is.EqualTo("section-manager"));
        Assert.That(row.Properties, Is.EqualTo(new[] { propertyName }));
        Assert.That(row.Gains, Is.EqualTo(new[] { RoleRightsGains.AppLeader }));
        Assert.That(await ComplianceRoleRightsSwitch.IsEnabledAsync(Db), Is.False, "the preview writes nothing");
    }

    [Test]
    public async Task Preview_ListsExactlyWhoTheSwitchOnMakesAnAppLeader()
    {
        var (_, leader) = await RoleWorkerAsync("owner");
        var listed = (await PreviewService().PreviewAsync()).Model.Workers.Select(x => x.SiteId).ToHashSet();

        Assert.That(await AppAsync(leader.SiteId), Is.Empty, "before");
        await SwitchAsync(true);
        var gained = await AppAsync([.. listed]);

        Assert.That(gained, Is.EquivalentTo(listed));
        Assert.That((await PreviewService().PreviewAsync()).Model.Enabled, Is.True);
    }

    private ComplianceWorkerFunctionsService FunctionsService()
    {
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(ci => ci.Arg<string>());
        var saves = new ComplianceWorkersService(AdminService(), Db, LederTestData.CoreHelper(Core),
            ServiceCaller(ActorId, isAdmin: true), localization);
        var coverage = new ComplianceWorkerCoverageService(saves, AdminService(), Db, LederTestData.CoreHelper(Core),
            new WorkerTagMembershipService(LederTestData.CoreHelper(Core), Db),
            Substitute.For<ICalendarAssignmentReconciliationService>(), localization,
            TestContextLogger<ComplianceWorkerCoverageService>.Instance);
        var chemicals = new ChemicalInventoryService(Db, new ChemicalPermissionService(Db),
            Substitute.For<IChemicalRegisterReader>(), Substitute.For<IChemicalNameDirectory>(),
            Substitute.For<IAdhocPhotoStorage>(), Substitute.For<IChemicalBaseClient>(), TimeProvider.System,
            new SharedAreaWriter(Db, new TailBitePropertyLock(Db)));
        return new ComplianceWorkerFunctionsService(AdminService(), coverage, chemicals, Db,
            ServiceCaller(ActorId, isAdmin: true), localization, LederTestData.CoreHelper(Core), TimePlanningPnDbContext!);
    }

    private async Task<WorkerFunctionsModel> MatrixAsync()
    {
        var index = await FunctionsService().IndexAsync();
        Assert.That(index.Success, Is.True, index.Message);
        return index.Model;
    }

    [Test]
    public async Task Opsaetning_ShowsLederFromTheRole_OnlyWhileOn_AndNotForATickedWorker()
    {
        var (_, leader) = await RoleWorkerAsync("owner");
        var (_, ticked) = await RoleWorkerAsync("owner");
        await LederAssignmentStore.GrantSiteAsync(Db, ticked.SiteId, ActorId);
        var (_, employee) = await RoleWorkerAsync("employee");

        var off = await MatrixAsync();
        Assert.That(off.RoleRightsEnabled, Is.False);
        Assert.That(off.Rows.Where(x => x.RoleLeader), Is.Empty, "switch off: no role-derived leader");

        await SwitchAsync(true);
        var on = await MatrixAsync();
        Assert.That(on.RoleRightsEnabled, Is.True);
        Assert.That(on.Rows.Single(x => x.SiteId == leader.SiteId).RoleLeader, Is.True);
        Assert.That(on.Rows.Single(x => x.SiteId == ticked.SiteId).RoleLeader, Is.False, "the tick explains it already");
        Assert.That(on.Rows.Single(x => x.SiteId == employee.SiteId).RoleLeader, Is.False);
    }
}
