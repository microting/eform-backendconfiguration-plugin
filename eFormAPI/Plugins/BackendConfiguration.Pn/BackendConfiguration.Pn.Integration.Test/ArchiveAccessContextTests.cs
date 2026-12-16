#nullable enable
using BackendConfiguration.Pn.Services.ArchiveAccess;
using BackendConfiguration.Pn.Services.Leder;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// D7 and userGroups against the real SDK database: who is disabled (same choice as GrpcSiteResolver, #1326) and
/// which medarbejdergrupper a user is in (live membership, #1213). Only the current user is stubbed.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ArchiveAccessContextTests : TestBaseSetup
{
    private Core _core = null!;

    [SetUp]
    public async Task StartCore() => _core = await GetCore();

    private MicrotingDbContext Sdk() => _core.DbContextHelper.GetDbContext();

    private async Task<int> TagAsync(string name)
    {
        var sdk = Sdk();
        var tag = new Tag { Name = name, WorkflowState = Constants.WorkflowStates.Created };
        await sdk.Tags.AddAsync(tag);
        await sdk.SaveChangesAsync();
        return tag.Id;
    }

    private async Task<int> WorkerAsync(string email, int[]? tagIds = null, bool resigned = false)
    {
        var sdk = Sdk();
        var language = await sdk.Languages.FirstAsync();
        var site = new Site { Name = $"site-{Guid.NewGuid():N}", LanguageId = language.Id, WorkflowState = Constants.WorkflowStates.Created };
        await sdk.Sites.AddAsync(site);
        await sdk.SaveChangesAsync();
        var worker = new Worker
        {
            FirstName = "Jane", LastName = "Doe", Email = email, Resigned = resigned,
            ResignedAtDate = resigned ? DateTime.UtcNow.AddDays(-1) : default,
            WorkflowState = Constants.WorkflowStates.Created
        };
        await sdk.Workers.AddAsync(worker);
        await sdk.SaveChangesAsync();
        await sdk.SiteWorkers.AddAsync(new SiteWorker { SiteId = site.Id, WorkerId = worker.Id, WorkflowState = Constants.WorkflowStates.Created });
        foreach (var tagId in tagIds ?? [])
        {
            await sdk.SiteTags.AddAsync(new SiteTag { SiteId = site.Id, TagId = tagId, WorkflowState = Constants.WorkflowStates.Created });
        }

        await sdk.SaveChangesAsync();
        return site.Id;
    }

    private ArchiveAccessService Service(string? email, bool isActive = true, bool isAdmin = false,
        ILederService? leder = null)
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(_core));
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(1);
        userService.IsAdmin().Returns(isAdmin);
        userService.GetCurrentUserAsync().Returns(Task.FromResult(new EformUser { Id = 1, Email = email, IsActive = isActive }));
        return new ArchiveAccessService(BackendConfigurationPnDbContext!, userService, coreHelper,
            new WorkerTagMembershipService(coreHelper, BackendConfigurationPnDbContext),
            leder ?? LederTestData.Leder(isAdmin),
            TestContextLogger<ArchiveAccessService>.Instance);
    }

    private static string Email() => $"{Guid.NewGuid():N}@example.test";

    [Test]
    public async Task Context_LiveWorkerInGroup_HasTheGroup()
    {
        var ledelse = await TagAsync("Ledelse");
        var email = Email();
        await WorkerAsync(email, [ledelse]);

        var ctx = await Service(email).GetContextAsync();

        Assert.That(ctx.IsDisabled, Is.False);
        Assert.That(ctx.IsAdmin, Is.False);
        Assert.That(ctx.UserGroupIds, Is.EquivalentTo(new[] { ledelse }));
    }

    [Test]
    public async Task Context_Leder_CanManage_ButIsNotAdmin()
    {
        var email = Email();
        await WorkerAsync(email);

        var ctx = await Service(email, leder: LederTestData.Leder(true)).GetContextAsync();

        Assert.That(ctx.CanManage, Is.True);
        Assert.That(ctx.IsAdmin, Is.False);
        Assert.That(ctx.IsDisabled, Is.False);
    }

    [Test]
    public async Task Context_ActiveDelegatedPrincipal_CanManage_AndIsNotDisabled()
    {
        using var userManager = IdentityTestUtils.CreateRealUserManager(BaseDbContext);
        await IdentityTestUtils.ReserveEformUserId1Async(BaseDbContext);
        var login = await LederTestData.DelegateAsync(BaseDbContext, userManager,
            DelegatedPrincipal.DelegatedLoginProvider);
        var coreHelper = LederTestData.CoreHelper(_core);
        var userService = LederTestData.Caller(login.Id);
        userService.GetCurrentUserAsync().Returns(Task.FromResult(
            new EformUser { Id = login.Id, Email = $"delegated-{Guid.NewGuid():N}@delegated.invalid", IsActive = true }));
        var service = new ArchiveAccessService(BackendConfigurationPnDbContext!, userService, coreHelper,
            new WorkerTagMembershipService(coreHelper, BackendConfigurationPnDbContext),
            new LederService(userService, BaseDbContext, BackendConfigurationPnDbContext!, coreHelper),
            TestContextLogger<ArchiveAccessService>.Instance);

        var ctx = await service.GetContextAsync();

        Assert.That(ctx.IsDisabled, Is.False);
        Assert.That(ctx.CanManage, Is.True);
    }

    [Test]
    public async Task Context_NormalUser_CannotManage()
    {
        var ctx = await Service(Email()).GetContextAsync();

        Assert.That(ctx.CanManage, Is.False);
    }

    [TestCase(true, true, TestName = "Context_LiveWorker_PassesItsLiveSiteToTheLederCheck")]
    [TestCase(false, true, TestName = "Context_NoLinkedWorker_PassesNoSite")]
    [TestCase(false, false, TestName = "Context_NoEmail_PassesNoSite")]
    public async Task Context_PassesTheLivenessItResolved_SoTheLederCheckAddsNoSdkQuery(bool liveSite, bool hasEmail)
    {
        var email = hasEmail ? Email() : null;
        int[] expectedSites = [];
        if (hasEmail && liveSite)
        {
            expectedSites = [await WorkerAsync(email!)];
        }

        var leder = LederTestData.Leder(true);
        var ctx = await Service(email, leder: leder).GetContextAsync();

        await leder.Received(1).IsLederOrAdminAsync(Arg.Is<LederLiveness?>(l =>
            l != null && l.IsActive && l.LiveSiteIds.OrderBy(x => x).SequenceEqual(expectedSites)));
        Assert.That(ctx.CanManage, Is.True, "the Leder answer is passed through");
    }

    [Test]
    public async Task Context_DisabledLeder_CannotManage_AndTheCheckIsNotAsked()
    {
        // A resigned Leder is disabled and manages nothing; the Leder flag is kept for a rehire.
        var email = Email();
        await WorkerAsync(email, resigned: true);
        var leder = LederTestData.Leder(true);

        var ctx = await Service(email, leder: leder).GetContextAsync();

        Assert.That(ctx.IsDisabled, Is.True);
        Assert.That(ctx.CanManage, Is.False);
        await leder.DidNotReceive().IsLederOrAdminAsync(Arg.Any<LederLiveness?>());
    }

    [Test]
    public async Task Context_AdminComesFromTheUserService()
    {
        var ctx = await Service(Email(), isAdmin: true).GetContextAsync();

        Assert.That(ctx.IsAdmin, Is.True);
        Assert.That(ctx.IsDisabled, Is.False);
    }

    [Test]
    public async Task Context_IsActiveFalse_IsDisabledEvenForAdmin()
    {
        var email = Email();
        await WorkerAsync(email);

        var ctx = await Service(email, isActive: false, isAdmin: true).GetContextAsync();

        Assert.That(ctx.IsDisabled, Is.True);
    }

    [Test]
    public async Task Context_ResignedWorker_IsDisabled()
    {
        var email = Email();
        await WorkerAsync(email, resigned: true);

        var ctx = await Service(email, isAdmin: true).GetContextAsync();

        Assert.That(ctx.IsDisabled, Is.True);
    }

    [Test]
    public async Task Context_ReHiredWorker_IsNotDisabled_AndGetsTheLiveSitesGroups()
    {
        var bogholderi = await TagAsync("Bogholderi");
        var email = Email();
        await WorkerAsync(email, resigned: true);
        await WorkerAsync(email, [bogholderi]);

        var ctx = await Service(email).GetContextAsync();

        Assert.That(ctx.IsDisabled, Is.False);
        Assert.That(ctx.UserGroupIds, Is.EquivalentTo(new[] { bogholderi }));
    }

    [Test]
    public async Task Context_NoLinkedWorker_HasNoGroups_IsNotDisabled()
    {
        var ctx = await Service(Email()).GetContextAsync();

        Assert.That(ctx.IsDisabled, Is.False);
        Assert.That(ctx.UserGroupIds, Is.Empty);
    }

    [Test]
    public async Task Context_RemovedSiteTag_IsNotAGroup()
    {
        var tagId = await TagAsync("Udgået gruppe");
        var email = Email();
        var siteId = await WorkerAsync(email, [tagId]);
        var sdk = Sdk();
        var link = await sdk.SiteTags.SingleAsync(st => st.SiteId == siteId && st.TagId == tagId);
        link.WorkflowState = Constants.WorkflowStates.Removed;
        await sdk.SaveChangesAsync();

        var ctx = await Service(email).GetContextAsync();

        Assert.That(ctx.UserGroupIds, Is.Empty);
    }

    [Test]
    public async Task Context_IsResolvedOncePerService()
    {
        var service = Service(Email());

        var first = await service.GetContextAsync();
        var second = await service.GetContextAsync();

        Assert.That(second, Is.SameAs(first));
    }

    [Test]
    public async Task GroupNames_AndLiveGroups_ComeFromTheSdk()
    {
        var drift = await TagAsync("Drift");
        var empty = await TagAsync("Uden medlemmer");
        // A colleague in Drift makes Drift live; the caller is someone else and plays no part.
        await WorkerAsync(Email(), [drift]);
        var service = Service(Email());

        var names = await service.GetGroupNamesAsync([drift, empty]);
        var live = await service.GetLiveGroupIdsAsync();

        Assert.That(names[drift], Is.EqualTo("Drift"));
        Assert.That(live, Does.Contain(drift));
        Assert.That(live, Does.Not.Contain(empty));
        Assert.That(await service.AreAssignableGroupsAsync([drift, empty], [empty]), Is.True);
        Assert.That(await service.AreAssignableGroupsAsync([empty], []), Is.False);
    }
}
