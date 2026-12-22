#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using eFormCore;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Live sync phase 1: the app sites that see a task are exactly the sites whose app list (ListTasksDelta) shows it.
/// One property with A (assignee), B (employee only), C (member of an assigned group), D (creator), F (site of a web
/// user who created a task before having a site); E works on another property only.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocAudienceResolverTests : TestBaseSetup
{
    private const int Team = 7301;

    private Core _core = null!;
    private int _property;
    private int _a, _b, _c, _d, _e, _f;
    private EformUser _webCreator = null!;
    private int _t1, _t2, _t3, _t4, _t5, _t6;

    [SetUp]
    public async Task SeedAsync()
    {
        var db = BackendConfigurationPnDbContext!;
        _core = await GetCore();
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);

        (_a, _b, _c, _d, _e) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(),
            AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        using var userManager = IdentityTestUtils.CreateRealUserManager(BaseDbContext);
        await IdentityTestUtils.ReserveEformUserId1Async(BaseDbContext);
        _webCreator = await LederTestData.LoginAsync(BaseDbContext, userManager);

        _property = await AdhocTestKit.PropertyWithAsync(db, _a, _b, _c, _d);
        await AdhocTestKit.PropertyWithAsync(db, _e);

        var sut = Service();
        _t1 = (await sut.CreateTask(AdhocTestKit.Worker(_d), Model(assigned: [_a]))).Id;
        _t2 = (await sut.CreateTask(AdhocTestKit.Owner(), Model(everyone: true))).Id;
        _t3 = (await sut.CreateTask(AdhocTestKit.Owner(), Model(groups: [Team]))).Id;
        _t4 = (await sut.CreateTask(AdhocTestKit.Worker(_d), Model())).Id;
        _t5 = (await sut.CreateTask(AdhocTestKit.Owner(), Model(assigned: [_a]))).Id;
        await sut.Delete(AdhocTestKit.Owner(), _t5);
        // Created on the web while the login had no site; the login's site joins the property afterwards.
        _t6 = (await sut.CreateTask(AdhocActor.WebUser(_webCreator.Id, "Jane Doe", false, false), Model())).Id;
        _f = (await LederTestData.LiveWorkerAsync(_core, _webCreator.Email!)).Id;
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property, _f);
    }

    private IWorkerTagMembershipService Tags() =>
        AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [Team] = [_c] });

    private BackendConfigurationAdhocService Service() =>
        AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, tags: Tags());

    private AdhocAudienceResolver Resolver() =>
        new(BackendConfigurationPnDbContext!, Tags(), LederTestData.CoreHelper(_core), BaseDbContext);

    private AdhocTaskCreateModel Model(List<int>? assigned = null, List<int>? groups = null, bool everyone = false) =>
        new()
        {
            Title = Guid.NewGuid().ToString("N"),
            PropertyId = _property,
            AssignedWorkerIds = assigned ?? [],
            GroupIds = groups ?? [],
            ExecutionRule = everyone ? 1 : 0,
        };

    /// <summary>The app actor for <paramref name="siteId"/> the way gRPC resolves it (F: through its real login).</summary>
    private async Task<AdhocActor> AppActorAsync(int siteId)
    {
        if (siteId != _f)
        {
            return AdhocTestKit.Worker(siteId);
        }

        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(_webCreator.Id);
        userService.GetCurrentUserAsync().Returns(Task.FromResult(_webCreator));
        var coreHelper = LederTestData.CoreHelper(_core);
        var actor = await new AdhocActorResolver(userService, coreHelper,
                new GrpcSiteResolver(userService, coreHelper, NullLogger<GrpcSiteResolver>.Instance), BaseDbContext,
                Substitute.For<IHttpContextAccessor>(), NullLogger<AdhocActorResolver>.Instance,
                BackendConfigurationPnDbContext!)
            .ResolveGrpcAsync(new AdhocCallContext());
        Assert.That(actor.SiteIds, Is.EqualTo(new[] { _f }));
        return actor;
    }

    private async Task<IReadOnlyDictionary<int, AdhocAudience>> ResolveAllAsync() =>
        await Resolver().ResolveAsync([_t1, _t2, _t3, _t4, _t5, _t6]);

    [Test]
    public async Task Explicit_assignee_and_creator()
    {
        var audience = await ResolveAllAsync();

        Assert.That(audience[_t1].SiteIds, Is.EquivalentTo(new[] { _a, _d }));
        Assert.That(audience[_t1].PropertyId, Is.EqualTo(_property));
        Assert.That(audience[_t1].TaskId, Is.EqualTo(_t1));
        Assert.That(audience[_t1].SiteIds, Does.Not.Contain(_e));
        Assert.That(audience[_t4].SiteIds, Is.EquivalentTo(new[] { _d }));
    }

    [Test]
    public async Task Everyone_reaches_every_property_worker()
    {
        var audience = await ResolveAllAsync();

        Assert.That(audience[_t2].SiteIds, Is.EquivalentTo(new[] { _a, _b, _c, _d, _f }));
    }

    [Test]
    public async Task Group_member_is_included()
    {
        var audience = await ResolveAllAsync();

        Assert.That(audience[_t3].SiteIds, Does.Contain(_c));
        Assert.That(audience[_t3].SiteIds, Does.Not.Contain(_a));
    }

    [Test]
    public async Task Web_creator_reaches_the_sites_of_their_login()
    {
        var audience = await ResolveAllAsync();

        Assert.That(audience[_t6].SiteIds, Is.EquivalentTo(new[] { _f }));
    }

    [Test]
    public async Task Removed_task_has_empty_audience()
    {
        var audience = await ResolveAllAsync();

        Assert.That(audience[_t5].SiteIds, Is.Empty);
        Assert.That(audience[_t5].PropertyId, Is.EqualTo(_property));
    }

    [Test]
    public async Task Unknown_id_is_absent()
    {
        var audience = await Resolver().ResolveAsync([_t1, int.MaxValue]);

        Assert.That(audience.Keys, Is.EquivalentTo(new[] { _t1 }));
    }

    [Test]
    public Task Parity_with_ListTasksDelta() => AssertParityAsync(_a, _b, _c, _d, _e, _f);

    /// <summary>
    /// Under enforcement a leader site with TaskManagementEnabled = false still has the app's Employee-or-higher role
    /// on the property (AdhocAccessResolver), so it sees an everyone task and must hear about it.
    /// </summary>
    [Test]
    public async Task Enforced_leader_without_task_management_is_in_the_audience()
    {
        var db = BackendConfigurationPnDbContext!;
        var leader = AdhocTestKit.NextSiteId();
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property, leader, taskManagementEnabled: false);
        await AdhocTestKit.MakeLeaderAsync(db, leader);
        await AdhocTestKit.SetAccessEnforcedAsync(db, true);

        var audience = await ResolveAllAsync();

        Assert.That(audience[_t2].SiteIds, Does.Contain(leader));
        await AssertParityAsync(_a, _b, _c, _d, _e, _f, leader);
    }

    /// <summary>For every live task and every site: in the audience exactly when the site's app list shows it.</summary>
    private async Task AssertParityAsync(params int[] sites)
    {
        var audience = await ResolveAllAsync();
        var sut = Service();

        foreach (var site in sites)
        {
            var visible = (await sut.ListTasksDelta(await AppActorAsync(site), TaskScopeFilter.All, null, ""))
                .VisibleTaskIds;
            foreach (var task in new[] { _t1, _t2, _t3, _t4, _t6 })
            {
                Assert.That(audience[task].SiteIds.Contains(site), Is.EqualTo(visible.Contains(task)),
                    $"task {task}, site {site}");
            }
        }
    }
}
