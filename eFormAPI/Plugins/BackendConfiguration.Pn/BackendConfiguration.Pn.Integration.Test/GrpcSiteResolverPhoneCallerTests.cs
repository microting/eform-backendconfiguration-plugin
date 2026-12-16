using System;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ArchiveAccess;
using BackendConfiguration.Pn.Services.GrpcServices;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// #1562 / Adhoc M6 WS-B (p0-s0-02): a phone-only worker stores the synthetic
/// <c>&lt;digits&gt;@phone.invalid</c> address on <c>Worker.Email</c> and on the login user, and logs
/// in with <c>UserName</c> = E.164. The resolvers match on <c>EformUser.Email</c> only; <c>UserName</c>
/// is never used. So these tests prove that a phone-only user's synthetic e-mail resolves like any
/// other, that an e-mail user is not captured by a phone worker, and that an unknown user gives site 0. The fixture shares one database across its tests, so
/// every test uses its own addresses. Each test seeds a decoy worker with a LOWER id
/// that would win under a "first worker" rule. Runs the real <see cref="GrpcSiteResolver"/> and
/// <see cref="CallerSites"/> against the SDK database; only the current user is stubbed.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class GrpcSiteResolverPhoneCallerTests : TestBaseSetup
{
    private sealed record SeededWorker(string Email, int SiteId, int WorkerId);

    private async Task<SeededWorker> SeedWorkerAsync(string email, string name)
    {
        // Starting Core runs the SDK migrations (see GrpcSiteResolverAccountDisabledTests).
        await GetCore();

        var language = await MicrotingDbContext!.Languages.FirstAsync();
        var site = new Site
        {
            Name = name,
            LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created,
        };
        await MicrotingDbContext.Sites.AddAsync(site);
        await MicrotingDbContext.SaveChangesAsync();

        var worker = new Worker
        {
            FirstName = name,
            LastName = "Test",
            Email = email,
            WorkflowState = Constants.WorkflowStates.Created,
        };
        await MicrotingDbContext.Workers.AddAsync(worker);
        await MicrotingDbContext.SaveChangesAsync();

        await MicrotingDbContext.SiteWorkers.AddAsync(new SiteWorker
        {
            SiteId = site.Id,
            WorkerId = worker.Id,
            WorkflowState = Constants.WorkflowStates.Created,
        });
        await MicrotingDbContext.SaveChangesAsync();

        return new SeededWorker(email, site.Id, worker.Id);
    }

    /// <summary>A decoy seeded first, so it has the lowest worker id of the test.</summary>
    private Task<SeededWorker> SeedDecoyAsync() =>
        SeedWorkerAsync($"4587654321{Guid.NewGuid():N}@phone.invalid", "Decoy");

    private static EformUser CreateUser(string userName, string email) =>
        new() { Id = 1, UserName = userName, Email = email, IsActive = true };

    private async Task<GrpcSiteResolver> CreateResolverAsync(EformUser user)
    {
        var core = await GetCore();
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));

        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(user.Id);
        userService.GetCurrentUserAsync().Returns(Task.FromResult(user));

        return new GrpcSiteResolver(userService, coreHelper, TestContextLogger<GrpcSiteResolver>.Instance);
    }

    [Test]
    public async Task PhoneOnlyWorker_E164Username_ResolvesItsSite()
    {
        // Proves: the synthetic e-mail of a phone-only user resolves its worker's site (UserName is not used).
        var decoy = await SeedDecoyAsync();
        var phone = await SeedWorkerAsync("4512345678@phone.invalid", "Phone worker");
        var user = CreateUser("+4512345678", "4512345678@phone.invalid");
        var resolver = await CreateResolverAsync(user);

        Assert.That(decoy.WorkerId, Is.LessThan(phone.WorkerId), "Guard: the decoy must have the lower worker id");
        Assert.That(await resolver.GetSdkSiteIdAsync(), Is.EqualTo(phone.SiteId));
        Assert.That(await resolver.GetSdkSiteIdForUserAsync(user), Is.EqualTo(phone.SiteId));
        var callerSites = await CallerSites.ResolveAsync(MicrotingDbContext!, user.Email);
        Assert.That(callerSites.AllWorkersResigned, Is.False);
        Assert.That(callerSites.LiveSiteIds, Is.EquivalentTo(new[] { phone.SiteId }));
    }

    [Test]
    public async Task EmailWins_OverPhoneWorker()
    {
        var decoy = await SeedDecoyAsync();
        // The phone worker whose number is this user's UserName is seeded BEFORE the e-mail worker: lower id.
        var phone = await SeedWorkerAsync("4512345679@phone.invalid", "Phone worker");
        var emailWorker = await SeedWorkerAsync("jane.doe@example.org", "E-mail worker");
        var user = CreateUser("+4512345679", "jane.doe@example.org");
        var resolver = await CreateResolverAsync(user);

        Assert.That(decoy.WorkerId, Is.LessThan(emailWorker.WorkerId), "Guard: the decoy must have the lower worker id");
        Assert.That(phone.WorkerId, Is.LessThan(emailWorker.WorkerId), "Guard: the phone worker must have the lower worker id");
        Assert.That(await resolver.GetSdkSiteIdAsync(), Is.EqualTo(emailWorker.SiteId));
        var callerSites = await CallerSites.ResolveAsync(MicrotingDbContext!, user.Email);
        Assert.That(callerSites.LiveSiteIds, Is.EquivalentTo(new[] { emailWorker.SiteId }));
    }

    [Test]
    public async Task UnknownUser_GivesZero()
    {
        await SeedDecoyAsync();
        await SeedWorkerAsync("4512345670@phone.invalid", "Phone worker");
        var user = CreateUser("+4500000000", "4500000000@phone.invalid");
        var resolver = await CreateResolverAsync(user);

        Assert.That(await resolver.GetSdkSiteIdAsync(), Is.EqualTo(0));
        var callerSites = await CallerSites.ResolveAsync(MicrotingDbContext!, user.Email);
        Assert.That(callerSites.AllWorkersResigned, Is.False);
        Assert.That(callerSites.LiveSiteIds, Is.Empty);
    }
}
