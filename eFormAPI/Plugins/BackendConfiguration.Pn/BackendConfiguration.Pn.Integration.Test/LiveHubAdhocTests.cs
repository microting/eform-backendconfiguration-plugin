using System.Security.Claims;
using System.Text.Encodings.Web;
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.LiveNotifier;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Connections.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using BackendConfigurationClaims = Microting.EformBackendConfigurationBase.Infrastructure.Const.BackendConfigurationClaims;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Adhoc live sync, phase 1: the adhoc-only joins of the live hub. A caller
/// with a web adhoc role (worker logins included) joins <c>adhoc-property-{id}</c> through
/// <c>JoinAdhocProperty</c> (never eform's <c>property-{id}</c>); an app worker
/// joins <c>adhoc-site-{id}</c> for every live site of its login through
/// <c>JoinAdhocSite</c>. The hub is called directly with fake caller contexts
/// (as LiveHubCalendarTests); the adhoc access rule runs against the MariaDB
/// container with enforcement on, and the login's live sites are faked.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class LiveHubAdhocTests : TestBaseSetup
{
    private const int WorkerUserId = 5;
    private const int AdhocWebUserId = 6;
    private const int PlainWebUserId = 10;
    private const int AdminWebUserId = 11;
    private const int TwoSiteUserId = 12;
    private const int WorkerSite = 9301;
    private const int TwoSitePrimary = 9302;
    private const int TwoSiteSecond = 9303;

    private static readonly DateTimeOffset Now = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset TokenExpiry = Now.AddHours(1);

    private FakeTimeProvider _clock = null!;
    private LiveHubAuthenticator _authenticator = null!;
    private LiveConnectionRegistry _registry = null!;
    private IUserService _users = null!;
    private IGrpcSiteResolver _sites = null!;
    private ILiveCallerSites _callerSites = null!;
    private readonly Dictionary<string, FakeCallerContext> _contexts = new();

    [SetUp]
    public async Task HubSetup()
    {
        _clock = new FakeTimeProvider(Now);
        _registry = new LiveConnectionRegistry(_clock);
        _contexts.Clear();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthentication()
            .AddScheme<AuthenticationSchemeOptions, FakeBearerHandler>(LiveHubAuthenticator.BearerScheme, _ => { });
        _authenticator = new LiveHubAuthenticator(services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            _clock, NullLogger<LiveHubAuthenticator>.Instance);

        _users = Substitute.For<IUserService>();
        foreach (var id in new[] { WorkerUserId, AdhocWebUserId, PlainWebUserId, AdminWebUserId, TwoSiteUserId })
        {
            var userId = id;
            _users.GetByIdAsync(userId).Returns(_ => Task.FromResult(new EformUser
                { Id = userId, Email = $"u{userId}@example.test", IsActive = true }));
        }

        _sites = Substitute.For<IGrpcSiteResolver>();
        _sites.GetSdkSiteIdForUserAsync(Arg.Any<EformUser>()).Returns(Task.FromResult(0));
        _sites.GetSdkSiteIdForUserAsync(Arg.Is<EformUser>(u => u.Id == WorkerUserId)).Returns(Task.FromResult(WorkerSite));
        _sites.GetSdkSiteIdForUserAsync(Arg.Is<EformUser>(u => u.Id == TwoSiteUserId)).Returns(Task.FromResult(TwoSitePrimary));

        _callerSites = Substitute.For<ILiveCallerSites>();
        _callerSites.GetLiveSiteIdsAsync(Arg.Any<int>()).Returns(Task.FromResult<IReadOnlyList<int>>([]));
        _callerSites.GetLiveSiteIdsAsync(WorkerUserId).Returns(Task.FromResult<IReadOnlyList<int>>([WorkerSite]));
        _callerSites.GetLiveSiteIdsAsync(TwoSiteUserId)
            .Returns(Task.FromResult<IReadOnlyList<int>>([TwoSitePrimary, TwoSiteSecond]));

        // Enforcement on: a web user without the claim or the admin role has no adhoc role.
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
    }

    private AdhocLivePropertyAccess AdhocAccess() =>
        new(new AdhocAccessResolver(BackendConfigurationPnDbContext!), BackendConfigurationPnDbContext!, BaseDbContext,
            _callerSites);

    private BackendConfigurationHub Hub(string token, string connectionId)
    {
        var http = new DefaultHttpContext();
        var response = new StartedResponseFeature { Headers = new HeaderDictionary { IsReadOnly = true } };
        http.Features.Set<IHttpResponseFeature>(response);
        http.Request.QueryString = new QueryString("?access_token=" + token);
        var clients = Substitute.For<IHubCallerClients>();
        ((IHubCallerClients<IClientProxy>)clients).Caller.Returns(Substitute.For<IClientProxy>());
        var context = new FakeCallerContext(http, connectionId);
        _contexts[connectionId] = context;
        return new BackendConfigurationHub(_authenticator, new LiveCallerResolver(_users, _sites),
            new WorkerLivePropertyAccess(new BackendConfigurationUserPropertyAccess(BackendConfigurationPnDbContext!)),
            _registry, NullLogger<BackendConfigurationHub>.Instance,
            new CalendarLivePropertyAccess(BackendConfigurationPnDbContext!), AdhocAccess(), _callerSites)
        {
            Context = context,
            Clients = clients,
        };
    }

    private async Task<BackendConfigurationHub> ConnectedAsync(string token, string connectionId)
    {
        var hub = Hub(token, connectionId);
        await hub.OnConnectedAsync();
        Assert.That(_contexts[connectionId].Aborted, Is.False, $"{token} is accepted");
        return hub;
    }

    private async Task<int> PropertyAsync(string workflowState = Constants.WorkflowStates.Created)
    {
        var property = new Property
        {
            Name = $"live-adhoc-{Guid.NewGuid():N}", ItemPlanningTagId = 0,
            WorkflowState = workflowState, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return property.Id;
    }

    private async Task<List<int>> PropertiesAsync(int count)
    {
        var properties = Enumerable.Range(0, count).Select(_ => new Property
        {
            Name = $"live-adhoc-{Guid.NewGuid():N}", ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        }).ToList();
        await BackendConfigurationPnDbContext!.Properties.AddRangeAsync(properties);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return properties.Select(p => p.Id).ToList();
    }

    private static async Task<string> CodeOf(Task<JoinPropertyResult> join) => (await join).Code;

    private static string Id(int id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------
    // JoinAdhocProperty
    // ------------------------------------------------------------------

    [Test]
    public async Task Web_user_with_adhoc_role_joins_adhoc_property()
    {
        var property = await PropertyAsync();
        var hub = await ConnectedAsync("adhoc-web-token", "web1");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.Multiple(() =>
        {
            Assert.That(_registry.IsIn("web1", LiveHubContract.AdhocPropertyGroup(property)), Is.True);
            Assert.That(_registry.IsIn("web1", LiveHubContract.PropertyGroup(property)), Is.False, "never eform's group");
            Assert.That(_registry.CountGroups("web1", ""), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Admin_web_user_joins_adhoc_property()
    {
        var property = await PropertyAsync();
        var hub = await ConnectedAsync("admin-web-token", "web1");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.That(_registry.IsIn("web1", LiveHubContract.AdhocPropertyGroup(property)), Is.True);
    }

    [Test]
    public async Task Web_user_without_adhoc_access_is_refused()
    {
        var property = await PropertyAsync();
        var hub = await ConnectedAsync("plain-web-token", "web1");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Errors.PropertyNotAvailable));
        Assert.That(_registry.CountGroups("web1", ""), Is.Zero);
    }

    [Test]
    public async Task Removed_unknown_and_malformed_properties_get_the_uniform_refusal()
    {
        var removed = await PropertyAsync(Constants.WorkflowStates.Removed);
        var hub = await ConnectedAsync("adhoc-web-token", "web1");

        var codes = new List<string>();
        foreach (var id in new[] { Id(removed), "987654321", "abc", "-1", "0", "", " 1" })
            codes.Add(await CodeOf(hub.JoinAdhocProperty(id)));

        Assert.That(codes, Is.All.EqualTo(LiveHubContract.Errors.PropertyNotAvailable));
        Assert.That(_registry.CountGroups("web1", ""), Is.Zero);
    }

    [Test]
    public async Task Leader_with_a_worker_login_joins_adhoc_property()
    {
        var property = await AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, WorkerSite);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, WorkerSite);
        var hub = await ConnectedAsync("worker-token", "w1");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.Multiple(() =>
        {
            Assert.That(_registry.IsIn("w1", LiveHubContract.AdhocPropertyGroup(property)), Is.True);
            Assert.That(_registry.IsIn("w1", LiveHubContract.PropertyGroup(property)), Is.False, "never eform's group");
        });
    }

    [Test]
    public async Task Worker_login_without_plugin_permission_is_refused_with_enforcement_off()
    {
        // Enforcement off makes every web actor Owner; the plugin permission still has to be there.
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, false);
        var property = await AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, WorkerSite);
        var hub = await ConnectedAsync("app-worker-token", "w1");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Errors.PropertyNotAvailable));
        Assert.That(_registry.CountGroups("w1", LiveHubContract.AdhocPropertyGroupPrefix), Is.Zero);
    }

    [Test]
    public async Task Access_without_the_plugin_permission_is_refused_even_with_the_adhoc_claim()
    {
        var live = await PropertyAsync();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(AdhocActorResolver.AdhocEnableClaim, AuthConsts.ClaimDefaultValue),
             new Claim(ClaimTypes.Role, EformRole.Admin)], "test"));

        Assert.That(await AdhocAccess().CanJoinAdhocPropertyAsync(new LiveCaller(79, 0), principal, live), Is.False);
    }

    [Test]
    public async Task Worker_login_is_refused_a_property_outside_its_web_access()
    {
        var property = await PropertyAsync();
        var hub = await ConnectedAsync("worker-token", "w1");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Errors.PropertyNotAvailable));
        Assert.That(_registry.CountGroups("w1", LiveHubContract.AdhocPropertyGroupPrefix), Is.Zero);
    }

    [Test]
    public async Task LeaveAdhocProperty_leaves_and_is_idempotent()
    {
        var property = await PropertyAsync();
        var hub = await ConnectedAsync("adhoc-web-token", "web1");
        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));

        await hub.LeaveAdhocProperty(Id(property));
        await hub.LeaveAdhocProperty(Id(property));
        await hub.LeaveAdhocProperty("abc");

        Assert.That(_registry.IsIn("web1", LiveHubContract.AdhocPropertyGroup(property)), Is.False);
    }

    [Test]
    public async Task Adhoc_property_cap_is_separate()
    {
        var properties = await PropertiesAsync(LiveHubLimits.MaxPropertyGroupsPerConnection + 1);
        var hub = await ConnectedAsync("adhoc-web-token", "web1");
        foreach (var property in properties.Take(LiveHubLimits.MaxPropertyGroupsPerConnection))
            Assert.That(await CodeOf(hub.JoinCalendarProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));

        foreach (var property in properties.Take(LiveHubLimits.MaxPropertyGroupsPerConnection))
            Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok),
                "the eform property groups do not count against the adhoc cap");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(properties[^1]))),
            Is.EqualTo(LiveHubContract.Errors.TooManyProperties));
        Assert.Multiple(() =>
        {
            Assert.That(_registry.CountGroups("web1", LiveHubContract.AdhocPropertyGroupPrefix),
                Is.EqualTo(LiveHubLimits.MaxPropertyGroupsPerConnection));
            Assert.That(_registry.CountGroups("web1", LiveHubContract.PropertyGroupPrefix),
                Is.EqualTo(LiveHubLimits.MaxPropertyGroupsPerConnection));
            // Re-joining a held group is not a new one.
            Assert.That(_registry.IsIn("web1", LiveHubContract.AdhocPropertyGroup(properties[0])), Is.True);
        });
        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(properties[0]))), Is.EqualTo(LiveHubContract.Results.Ok));
    }

    // ------------------------------------------------------------------
    // JoinAdhocSite
    // ------------------------------------------------------------------

    [Test]
    public async Task Worker_joins_own_adhoc_site()
    {
        var hub = await ConnectedAsync("worker-token", "w1");

        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.Multiple(() =>
        {
            Assert.That(_registry.IsIn("w1", LiveHubContract.AdhocSiteGroup(WorkerSite)), Is.True);
            Assert.That(_registry.IsIn("w1", LiveHubContract.SiteGroup(WorkerSite)), Is.True, "eform's site group stays");
            Assert.That(_registry.CountGroups("w1", ""), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task A_login_with_two_sites_joins_both_adhoc_site_groups()
    {
        var hub = await ConnectedAsync("two-site-token", "w2");

        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.Multiple(() =>
        {
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSitePrimary)), Is.True);
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSiteSecond)), Is.True);
            Assert.That(_registry.CountGroups("w2", "adhoc-site-"), Is.EqualTo(2));
        });
    }

    [Test]
    public async Task LeaveAdhocSite_leaves_every_adhoc_site_group_and_is_idempotent()
    {
        var hub = await ConnectedAsync("two-site-token", "w2");
        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Results.Ok));

        await hub.LeaveAdhocSite();
        await hub.LeaveAdhocSite();

        Assert.Multiple(() =>
        {
            Assert.That(_registry.CountGroups("w2", "adhoc-site-"), Is.Zero);
            Assert.That(_registry.IsIn("w2", LiveHubContract.SiteGroup(TwoSitePrimary)), Is.True, "eform's site group stays");
        });
    }

    [Test]
    public async Task JoinAdhocSite_again_follows_the_logins_current_sites()
    {
        var hub = await ConnectedAsync("two-site-token", "w2");
        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Results.Ok));
        _callerSites.GetLiveSiteIdsAsync(TwoSiteUserId).Returns(Task.FromResult<IReadOnlyList<int>>([TwoSitePrimary]));

        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.Multiple(() =>
        {
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSitePrimary)), Is.True);
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSiteSecond)), Is.False);
        });
    }

    [Test]
    public async Task Web_user_cannot_join_adhoc_site()
    {
        var hub = await ConnectedAsync("adhoc-web-token", "web1");

        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Errors.PropertyNotAvailable));
        Assert.That(_registry.CountGroups("web1", ""), Is.Zero);
    }

    // ------------------------------------------------------------------
    // Revocation of the adhoc groups
    // ------------------------------------------------------------------

    private LiveNotifier Notifier() =>
        new(Substitute.For<IHubContext<BackendConfigurationHub>>(), _registry, NullLogger<LiveNotifier>.Instance);

    [Test]
    public async Task A_removed_secondary_site_leaves_its_adhoc_site_group()
    {
        var hub = await ConnectedAsync("two-site-token", "w2");
        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Results.Ok));

        await Notifier().RevokeSiteAsync(TwoSiteSecond);

        Assert.Multiple(() =>
        {
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSiteSecond)), Is.False);
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSitePrimary)), Is.True);
            Assert.That(_contexts["w2"].Aborted, Is.False, "the connection was opened for the other site");
        });
    }

    [Test]
    public async Task A_property_revoked_for_everyone_has_no_adhoc_members()
    {
        var property = await PropertyAsync();
        var web = await ConnectedAsync("adhoc-web-token", "web1");
        var admin = await ConnectedAsync("admin-web-token", "web2");
        Assert.That(await CodeOf(web.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.That(await CodeOf(admin.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));

        await Notifier().RevokePropertyForEveryoneAsync(property);

        Assert.That(_registry.EligibleMembers(LiveHubContract.AdhocPropertyGroup(property)), Is.Empty);
    }

    /// <summary>A property assigned to the two-site login's SECOND site only, where that site is Leder (a web role).</summary>
    private async Task<int> SecondSiteLeaderPropertyAsync()
    {
        var property = await AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, TwoSiteSecond);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, TwoSiteSecond);
        return property;
    }

    [Test]
    public async Task A_multi_site_web_login_losing_a_secondary_sites_assignment_leaves_the_adhoc_property()
    {
        var property = await SecondSiteLeaderPropertyAsync();
        var hub = await ConnectedAsync("two-site-token", "web2");
        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.That(_registry.CountGroups("web2", "adhoc-site-"), Is.Zero, "the web page never joins adhoc site groups");

        await Notifier().RevokePropertyAccessAsync(TwoSiteSecond, property);

        Assert.That(_registry.IsIn("web2", LiveHubContract.AdhocPropertyGroup(property)), Is.False);
    }

    [Test]
    public async Task JoinAdhocProperty_racing_a_secondary_sites_revocation_is_undone()
    {
        var property = await SecondSiteLeaderPropertyAsync();
        var hub = await ConnectedAsync("two-site-token", "web2");
        var notifier = Notifier();
        var access = Substitute.For<ILiveAdhocPropertyAccess>();
        access.CanJoinAdhocPropertyAsync(Arg.Any<LiveCaller>(), Arg.Any<ClaimsPrincipal>(), property).Returns(async _ =>
        {
            // The second site's assignment is removed after the join read the revocations.
            await notifier.RevokePropertyAccessAsync(TwoSiteSecond, property);
            return true;
        });
        var racing = new BackendConfigurationHub(_authenticator, new LiveCallerResolver(_users, _sites),
            new WorkerLivePropertyAccess(new BackendConfigurationUserPropertyAccess(BackendConfigurationPnDbContext!)),
            _registry, NullLogger<BackendConfigurationHub>.Instance,
            new CalendarLivePropertyAccess(BackendConfigurationPnDbContext!), access, _callerSites)
        {
            Context = _contexts["web2"],
            Clients = hub.Clients,
        };

        Assert.That(await CodeOf(racing.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Errors.PropertyNotAvailable));
        Assert.That(_registry.IsIn("web2", LiveHubContract.AdhocPropertyGroup(property)), Is.False);
    }

    [Test]
    public async Task JoinAdhocSite_racing_a_site_revocation_is_undone_for_that_site()
    {
        var hub = await ConnectedAsync("two-site-token", "w2");
        var notifier = Notifier();
        _callerSites.GetLiveSiteIdsAsync(TwoSiteUserId).Returns(async _ =>
        {
            // The second site is removed after the join read the revocations, before it joins.
            await notifier.RevokeSiteAsync(TwoSiteSecond);
            return (IReadOnlyList<int>)[TwoSitePrimary, TwoSiteSecond];
        });

        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Results.Ok));
        Assert.Multiple(() =>
        {
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSiteSecond)), Is.False);
            Assert.That(_registry.IsIn("w2", LiveHubContract.AdhocSiteGroup(TwoSitePrimary)), Is.True);
        });
    }

    [Test]
    public async Task JoinAdhocProperty_racing_a_property_removal_is_undone()
    {
        var property = await PropertyAsync();
        var hub = await ConnectedAsync("adhoc-web-token", "web1");
        var notifier = Notifier();
        var access = Substitute.For<ILiveAdhocPropertyAccess>();
        access.CanJoinAdhocPropertyAsync(Arg.Any<LiveCaller>(), Arg.Any<ClaimsPrincipal>(), property).Returns(async _ =>
        {
            await notifier.RevokePropertyForEveryoneAsync(property);
            return true;
        });
        var racing = new BackendConfigurationHub(_authenticator, new LiveCallerResolver(_users, _sites),
            new WorkerLivePropertyAccess(new BackendConfigurationUserPropertyAccess(BackendConfigurationPnDbContext!)),
            _registry, NullLogger<BackendConfigurationHub>.Instance,
            new CalendarLivePropertyAccess(BackendConfigurationPnDbContext!), access, _callerSites)
        {
            Context = _contexts["web1"],
            Clients = hub.Clients,
        };

        Assert.That(await CodeOf(racing.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Errors.PropertyNotAvailable));
        Assert.That(_registry.IsIn("web1", LiveHubContract.AdhocPropertyGroup(property)), Is.False);
    }

    // ------------------------------------------------------------------
    // Shared per-join checks
    // ------------------------------------------------------------------

    [TestCase("adhoc-web-token", true)]
    [TestCase("worker-token", false)]
    public async Task Expired_token_is_refused_and_aborted(string token, bool propertyJoin)
    {
        var property = await PropertyAsync();
        var hub = await ConnectedAsync(token, "c1");
        _clock.SetUtcNow(TokenExpiry + LiveHubAuthenticator.ClockSkew);

        var code = propertyJoin ? await CodeOf(hub.JoinAdhocProperty(Id(property))) : await CodeOf(hub.JoinAdhocSite());

        Assert.That(code, Is.EqualTo(LiveHubContract.Errors.NotAuthenticated));
        Assert.That(_contexts["c1"].Aborted, Is.True);
    }

    [Test]
    public async Task Joins_before_connect_are_not_authenticated()
    {
        var property = await PropertyAsync();
        var hub = Hub("adhoc-web-token", "never");

        Assert.That(await CodeOf(hub.JoinAdhocProperty(Id(property))), Is.EqualTo(LiveHubContract.Errors.NotAuthenticated));
        Assert.That(await CodeOf(hub.JoinAdhocSite()), Is.EqualTo(LiveHubContract.Errors.NotAuthenticated));
    }

    // ------------------------------------------------------------------
    // AdhocLivePropertyAccess: the AdhocMeModel.PropertyIds set
    // ------------------------------------------------------------------

    [Test]
    public async Task Access_for_an_employee_web_login_is_its_own_properties_only()
    {
        const int site = 9310;
        var own = await AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, site);
        var other = await PropertyAsync();
        _callerSites.GetLiveSiteIdsAsync(77).Returns(Task.FromResult<IReadOnlyList<int>>([site]));
        var principal = new ClaimsPrincipal(new ClaimsIdentity([PluginClaim], "test"));
        var caller = new LiveCaller(77, 0);

        Assert.That(await AdhocAccess().CanJoinAdhocPropertyAsync(caller, principal, own), Is.True);
        Assert.That(await AdhocAccess().CanJoinAdhocPropertyAsync(caller, principal, other), Is.False);
    }

    [Test]
    public async Task Access_for_a_web_adhoc_user_is_every_live_property()
    {
        var live = await PropertyAsync();
        var removed = await PropertyAsync(Constants.WorkflowStates.Removed);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [PluginClaim, new Claim(AdhocActorResolver.AdhocEnableClaim, AuthConsts.ClaimDefaultValue)], "test"));
        var caller = new LiveCaller(78, 0);

        Assert.That(await AdhocAccess().CanJoinAdhocPropertyAsync(caller, principal, live), Is.True);
        Assert.That(await AdhocAccess().CanJoinAdhocPropertyAsync(caller, principal, removed), Is.False);
    }

    // ------------------------------------------------------------------
    // Fakes (as LiveHubCalendarTests)
    // ------------------------------------------------------------------

    /// <summary>The backend-configuration plugin permission AdhocController's policy requires.</summary>
    private static readonly Claim PluginClaim =
        new(BackendConfigurationClaims.AccessBackendConfigurationPlugin, AuthConsts.ClaimDefaultValue);

    private static Claim Exp(DateTimeOffset at) =>
        new("exp", at.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));

    private sealed class FakeCallerContext : HubCallerContext
    {
        private readonly FeatureCollection _features = new();
        private readonly string _connectionId;

        public FakeCallerContext(HttpContext http, string connectionId)
        {
            _connectionId = connectionId;
            _features.Set<IHttpContextFeature>(new HttpContextFeature { HttpContext = http });
        }

        public override string ConnectionId => _connectionId;
        public override string? UserIdentifier => null;
        public override ClaimsPrincipal? User { get; } = new(new ClaimsIdentity());
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features => _features;
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public bool Aborted { get; private set; }
        public override void Abort() => Aborted = true;
    }

    private sealed class HttpContextFeature : IHttpContextFeature
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }

    /// <summary>Stands in for the host's JwtBearer: one token per test user, all with the host's claims.</summary>
    private sealed class FakeBearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        private static Claim[] For(int userId, params Claim[] extra) =>
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new Claim("updated_at", "638000000000000000"), Exp(TokenExpiry), ..extra
        ];

        private static readonly Dictionary<string, Claim[]> Tokens = new()
        {
            ["worker-token"] = For(WorkerUserId, PluginClaim),
            ["app-worker-token"] = For(WorkerUserId),
            ["two-site-token"] = For(TwoSiteUserId, PluginClaim),
            ["adhoc-web-token"] = For(AdhocWebUserId, PluginClaim,
                new Claim(AdhocActorResolver.AdhocEnableClaim, AuthConsts.ClaimDefaultValue)),
            ["admin-web-token"] = For(AdminWebUserId, PluginClaim, new Claim(ClaimTypes.Role, EformRole.Admin)),
            ["plain-web-token"] = For(PlainWebUserId, PluginClaim),
        };

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var header = Request.Headers.Authorization.ToString();
            if (!header.StartsWith("Bearer ") || !Tokens.TryGetValue(header["Bearer ".Length..], out var claims))
                return Task.FromResult(AuthenticateResult.NoResult());
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
