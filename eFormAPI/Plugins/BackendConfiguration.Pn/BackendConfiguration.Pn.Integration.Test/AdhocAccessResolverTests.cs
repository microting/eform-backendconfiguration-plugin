#nullable enable
using System.Security.Claims;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.GrpcServices;
using eFormCore;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// §6.2 roles from the real tables (PropertyWorkers, LederAssignments, the enforcement switch), and §6.1 actors from a
/// real SDK (CallerSites, Sites.Name) behind substituted login services.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocAccessResolverTests : TestBaseSetup
{
    // Site ids no seeded PropertyWorker row uses.
    private static int _nextSite = 81000;

    private static int NewSite() => Interlocked.Increment(ref _nextSite);

    private AdhocAccessResolver Resolver() => new(BackendConfigurationPnDbContext!);

    private Task Enforce(bool on) => AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, on);

    private async Task<int> PropertyAsync(params int[] siteIds)
    {
        var property = await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!);
        foreach (var siteId in siteIds)
        {
            await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property.Id, siteId);
        }

        return property.Id;
    }

    // ------------------------------------------------------------------
    // Access
    // ------------------------------------------------------------------

    [Test]
    public async Task Worker_IsEmployeeOnItsPropertyWorkersProperties()
    {
        await Enforce(true);
        var site = NewSite();
        var mine = await PropertyAsync(site);
        var other = await PropertyAsync(NewSite());

        var access = await Resolver().ResolveAsync(AdhocTestKit.Worker(site));

        Assert.That(access.RoleOn(mine), Is.EqualTo(AdhocRole.Employee));
        Assert.That(access.RoleOn(other), Is.EqualTo(AdhocRole.None));
        Assert.That(access.EmployeePropertyIds, Is.EquivalentTo(new[] { mine }));
        Assert.That(access.StampSiteFor(mine), Is.EqualTo(site));
    }

    [Test]
    public async Task TaskManagementDisabled_BlocksOnlyWhenEnforced()
    {
        var site = NewSite();
        var property = await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property.Id, site, false);

        await Enforce(false);
        Assert.That((await Resolver().ResolveAsync(AdhocTestKit.Worker(site))).RoleOn(property.Id),
            Is.EqualTo(AdhocRole.Employee));

        await Enforce(true);
        Assert.That((await Resolver().ResolveAsync(AdhocTestKit.Worker(site))).RoleOn(property.Id),
            Is.EqualTo(AdhocRole.None));
    }

    [Test]
    public async Task NullTaskManagementEnabled_CountsAsEnabled()
    {
        await Enforce(true);
        var site = NewSite();
        var property = await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property.Id, site, null);

        Assert.That((await Resolver().ResolveAsync(AdhocTestKit.Worker(site))).RoleOn(property.Id),
            Is.EqualTo(AdhocRole.Employee));
    }

    [Test]
    public async Task LederSite_IsLeaderOnItsSitesProperties_NotOthers()
    {
        await Enforce(true);
        var leaderSite = NewSite();
        var otherLeader = NewSite();
        var mine = await PropertyAsync(leaderSite);
        var theirs = await PropertyAsync(otherLeader);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, leaderSite);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, otherLeader);

        var access = await Resolver().ResolveAsync(AdhocTestKit.WebUser(42, false, leaderSite));

        Assert.That(access.RoleOn(mine), Is.EqualTo(AdhocRole.Leader));
        Assert.That(access.RoleOn(theirs), Is.EqualTo(AdhocRole.None));
        Assert.That(access.LeaderScopePropertyIds, Is.EquivalentTo(new[] { mine }));
        Assert.That(access.IsLeaderAnywhere, Is.True);
    }

    [Test]
    public async Task Web_NotEnforced_IsOwnerEverywhere()
    {
        await Enforce(false);
        var access = await Resolver().ResolveAsync(AdhocTestKit.WebUser(42));

        Assert.That(access.RoleOn(await PropertyAsync()), Is.EqualTo(AdhocRole.Owner));
        Assert.That(access.LeaderScopePropertyIds, Is.Null);
    }

    [Test]
    public async Task Web_Enforced_NoClaimNoSite_HasNoRole()
    {
        await Enforce(true);
        var access = await Resolver().ResolveAsync(AdhocTestKit.WebUser(42));

        Assert.That(access.HasAnyRole, Is.False);
        Assert.That(access.RoleOn(await PropertyAsync()), Is.EqualTo(AdhocRole.None));
    }

    [Test]
    public async Task Web_Enforced_AdhocEnable_IsWebAdhoc()
    {
        await Enforce(true);
        var access = await Resolver().ResolveAsync(AdhocTestKit.WebUser(42, adhocEnable: true));

        Assert.That(access.RoleOn(await PropertyAsync()), Is.EqualTo(AdhocRole.WebAdhoc));
        Assert.That(access.LeaderScopePropertyIds, Is.Null);
    }

    [Test]
    public async Task Web_Enforced_TenantAdmin_IsOwner()
    {
        await Enforce(true);
        var access = await Resolver().ResolveAsync(AdhocTestKit.Owner());

        Assert.That(access.RoleOn(await PropertyAsync()), Is.EqualTo(AdhocRole.Owner));
    }

    [Test]
    public async Task RemovedPropertyWorkerRow_GrantsNothing()
    {
        await Enforce(false);
        var site = NewSite();
        var property = await PropertyAsync(site);
        var row = BackendConfigurationPnDbContext!.PropertyWorkers.First(pw => pw.WorkerId == site);
        await row.Delete(BackendConfigurationPnDbContext);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext, site);

        var access = await Resolver().ResolveAsync(AdhocTestKit.Worker(site));

        Assert.That(access.RoleOn(property), Is.EqualTo(AdhocRole.None));
        Assert.That(access.HasAnyRole, Is.False);
    }

    [Test]
    public async Task SameActor_IsResolvedOnce()
    {
        await Enforce(false);
        var resolver = Resolver();
        var actor = AdhocTestKit.Worker(NewSite());

        Assert.That(await resolver.ResolveAsync(actor), Is.SameAs(await resolver.ResolveAsync(actor)));
    }

    // ------------------------------------------------------------------
    // Actor
    // ------------------------------------------------------------------

    private Core _core = null!;

    [SetUp]
    public async Task StartCore() => _core = await GetCore();

    private static IUserService Login(int userId, string? email, string fullName = "Jane Doe", bool isAdmin = false)
    {
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(userId);
        userService.IsAdmin().Returns(isAdmin);
        userService.GetCurrentUserAsync().Returns(Task.FromResult(email == null
            ? null!
            : new EformUser { Id = userId, Email = email, UserName = email, IsActive = true }));
        userService.GetCurrentUserFullName().Returns(Task.FromResult(fullName));
        return userService;
    }

    private AdhocActorResolver ActorResolver(IUserService userService, IGrpcSiteResolver? siteResolver = null,
        params Claim[] claims)
    {
        var http = Substitute.For<IHttpContextAccessor>();
        http.HttpContext.Returns(new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) });
        var coreHelper = LederTestData.CoreHelper(_core);
        return new AdhocActorResolver(userService, coreHelper,
            siteResolver ?? new GrpcSiteResolver(userService, coreHelper, NullLogger<GrpcSiteResolver>.Instance),
            BaseDbContext, http, NullLogger<AdhocActorResolver>.Instance, BackendConfigurationPnDbContext!);
    }

    private static ServerCallContext Call(string? clientVersion = null) => new AdhocCallContext(clientVersion);

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    [Test]
    public async Task ResolveGrpc_PrimaryIsTheSiteResolversSite_AndAllLiveSitesAreListed()
    {
        var email = NewEmail();
        var first = await LederTestData.LiveWorkerAsync(_core, email);
        var second = await LederTestData.LiveWorkerAsync(_core, email);

        var actor = await ActorResolver(Login(990001, email)).ResolveGrpcAsync(Call());

        Assert.That(actor.Kind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(actor.Channel, Is.EqualTo(AdhocChannel.App));
        Assert.That(actor.PrimarySiteId, Is.EqualTo(first.Id));
        Assert.That(actor.SiteIds, Is.EqualTo(new[] { first.Id, second.Id }.Order().ToArray()));
        Assert.That(actor.UserId, Is.EqualTo(990001));
        Assert.That(actor.HasAdhocEnableClaim, Is.False);
    }

    [Test]
    public async Task ResolveGrpc_ReadsTheClientVersionHeader()
    {
        var email = NewEmail();
        await LederTestData.LiveWorkerAsync(_core, email);
        var resolver = ActorResolver(Login(990002, email));

        Assert.That((await resolver.ResolveGrpcAsync(Call("2.0.0+14"))).ClientVersion, Is.EqualTo("2.0.0+14"));
        Assert.That((await resolver.ResolveGrpcAsync(Call())).ClientVersion, Is.Null);
        Assert.That((await resolver.ResolveGrpcAsync(Call())).IsNewClient, Is.False);
    }

    [Test]
    public async Task ResolveGrpc_NoSite_IsUnauthenticated()
    {
        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            ActorResolver(Login(990003, NewEmail())).ResolveGrpcAsync(Call()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.Unauthenticated));
        Assert.That(ex.Status.Detail, Is.EqualTo("Caller has no resolvable SDK worker/site identity."));
    }

    [Test]
    public async Task ResolveGrpc_PhoneOnlyWorker_NameIsTheSiteName()
    {
        var phoneEmail = $"45{Random.Shared.Next(10_000_000, 99_999_999)}@phone.invalid";
        var site = await LederTestData.LiveWorkerAsync(_core, phoneEmail);
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var siteName = sdk.Sites.Where(s => s.Id == site.Id).Select(s => s.Name).Single();

        var actor = await ActorResolver(Login(990004, phoneEmail)).ResolveGrpcAsync(Call());

        Assert.That(actor.PrimarySiteId, Is.EqualTo(site.Id));
        Assert.That(actor.Name, Is.EqualTo(siteName));
        Assert.That(actor.Name, Does.Not.Contain("@"));
    }

    [Test]
    public async Task ResolveWeb_UserWithoutSite_IsUserKindWithFullName()
    {
        var actor = await ActorResolver(Login(990005, NewEmail(), "Jane Doe")).ResolveWebAsync();

        Assert.That(actor.Kind, Is.EqualTo(AdhocActorKind.User));
        Assert.That(actor.Channel, Is.EqualTo(AdhocChannel.Web));
        Assert.That(actor.UserId, Is.EqualTo(990005));
        Assert.That(actor.Name, Is.EqualTo("Jane Doe"));
        Assert.That(actor.SiteIds, Is.Empty);
        Assert.That(actor.PrimarySiteId, Is.Null);
        Assert.That(actor.IsTenantAdmin, Is.False);
    }

    [Test]
    public async Task ResolveWeb_UserWithSite_IsWorkerKindNamedAfterTheSite()
    {
        var email = NewEmail();
        var site = await LederTestData.LiveWorkerAsync(_core, email);
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var siteName = sdk.Sites.Where(s => s.Id == site.Id).Select(s => s.Name).Single();

        var actor = await ActorResolver(Login(990006, email, "Someone Else")).ResolveWebAsync();

        Assert.That(actor.Kind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(actor.SiteIds, Is.EqualTo(new[] { site.Id }));
        Assert.That(actor.PrimarySiteId, Is.EqualTo(site.Id));
        Assert.That(actor.Name, Is.EqualTo(siteName));
    }

    [Test]
    public async Task ResolveWeb_AdhocEnableClaim_IsRead()
    {
        var withClaim = await ActorResolver(Login(990007, NewEmail()), null,
            new Claim("adhoc_enable", AuthConsts.ClaimDefaultValue)).ResolveWebAsync();
        var without = await ActorResolver(Login(990008, NewEmail())).ResolveWebAsync();

        Assert.That(withClaim.HasAdhocEnableClaim, Is.True);
        Assert.That(without.HasAdhocEnableClaim, Is.False);
    }

    [Test]
    public async Task ResolveWeb_JwtAdmin_IsTenantAdmin()
    {
        var actor = await ActorResolver(Login(990009, NewEmail(), isAdmin: true)).ResolveWebAsync();

        Assert.That(actor.IsTenantAdmin, Is.True);
    }
}
