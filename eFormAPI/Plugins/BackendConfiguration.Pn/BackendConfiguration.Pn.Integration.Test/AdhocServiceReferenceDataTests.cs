/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Drives <see cref="BackendConfigurationAdhocService"/>'s reference-data
/// methods (properties/areas/workers/tags, Task B3). Worker display-name
/// resolution needs a real SDK Core, so tests that exercise
/// <c>ListWorkers</c> use <see cref="TestBaseSetup.GetCore"/> (the same
/// real-Core-over-a-substituted-<c>IEFormCoreService</c> pattern used by
/// <c>CalendarYearlyEnumerateTests</c>); the rest only touch
/// <see cref="TestBaseSetup.BackendConfigurationPnDbContext"/> so a bare
/// substitute is enough.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceReferenceDataTests : TestBaseSetup
{
    // FK-safe cleanup so each test starts fresh (mirrors
    // CalendarUpdateTaskScopeTests / CalendarTaskListIndexTest /
    // TaskListBatchWorkersTest). The Adhoc* tables were added after the raw
    // SQL bootstrap script (SQL/420_eform-backend-configuration-plugin.sql)
    // was last regenerated, so TestBaseSetup.Setup's DROP+CREATE pass never
    // touches them and rows would otherwise accumulate across every test in
    // this fixture.
    [SetUp]
    public async Task CleanAdhocTables()
    {
        BackendConfigurationPnDbContext!.AdhocTaskTags.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskTags);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskAssignments.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskAssignments);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskAssignmentLogs.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskAssignmentLogs);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskComments.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskComments);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTaskPhotos.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTaskPhotos);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTasks.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTasks);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocTags.RemoveRange(
            BackendConfigurationPnDbContext.AdhocTags);
        await BackendConfigurationPnDbContext.SaveChangesAsync();

        BackendConfigurationPnDbContext.AdhocAreas.RemoveRange(
            BackendConfigurationPnDbContext.AdhocAreas);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private BackendConfigurationAdhocService CreateSut(IEFormCoreService? coreHelper = null)
    {
        return AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, coreHelper ?? Substitute.For<IEFormCoreService>());
    }

    private async Task<Property> CreatePropertyAsync(string? name = null)
    {
        var property = new Property
        {
            Name = name ?? Guid.NewGuid().ToString(),
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        await BackendConfigurationPnDbContext!.Properties.AddAsync(property);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return property;
    }

    private async Task GrantPropertyAccessAsync(int propertyId, int workerId)
    {
        var propertyWorker = new PropertyWorker
        {
            PropertyId = propertyId,
            WorkerId = workerId,
            WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        };
        await BackendConfigurationPnDbContext!.PropertyWorkers.AddAsync(propertyWorker);
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    // --- ListProperties ---

    [Test]
    public async Task ListProperties_ReturnsOnlyAccessibleProperties()
    {
        var accessible = await CreatePropertyAsync("Accessible");
        var inaccessible = await CreatePropertyAsync("Inaccessible");
        await GrantPropertyAccessAsync(accessible.Id, 1);
        var sut = CreateSut();

        var result = await sut.ListProperties(AdhocTestKit.Worker(1));

        Assert.That(result.Select(p => p.Id), Does.Contain(accessible.Id));
        Assert.That(result.Single(p => p.Id == accessible.Id).Name, Is.EqualTo("Accessible"));
        Assert.That(result.Select(p => p.Id), Does.Not.Contain(inaccessible.Id));
    }

    [Test]
    public async Task ListProperties_IsAdmin_ReturnsAllProperties()
    {
        var propertyA = await CreatePropertyAsync();
        var propertyB = await CreatePropertyAsync();
        // Deliberately no PropertyWorker rows for worker 1.
        var sut = CreateSut();

        var result = await sut.ListProperties(AdhocTestKit.Owner());

        Assert.That(result.Select(p => p.Id), Is.SupersetOf(new[] { propertyA.Id, propertyB.Id }));
    }

    // --- ListAreas ---

    [Test]
    public async Task ListAreas_ReturnsAreasForProperty()
    {
        var property = await CreatePropertyAsync();
        var otherProperty = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 1);

        var area = new AdhocArea { PropertyId = property.Id, Name = "Barn" };
        await area.Create(BackendConfigurationPnDbContext!);
        var otherArea = new AdhocArea { PropertyId = otherProperty.Id, Name = "Silo" };
        await otherArea.Create(BackendConfigurationPnDbContext!);

        var sut = CreateSut();

        var result = await sut.ListAreas(AdhocTestKit.Worker(1), property.Id);

        Assert.That(result.Select(a => a.Id), Is.EquivalentTo(new[] { area.Id }));
        Assert.That(result.Single().Name, Is.EqualTo("Barn"));
    }

    [Test]
    public async Task ListAreas_Throws_WhenCallerHasNoPropertyAccess()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.ListAreas(AdhocTestKit.Worker(1), property.Id));
    }

    [Test]
    public async Task ListAreas_IsAdmin_BypassesPropertyAccessCheck()
    {
        var property = await CreatePropertyAsync();
        var area = new AdhocArea { PropertyId = property.Id, Name = "Barn" };
        await area.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var result = await sut.ListAreas(AdhocTestKit.Owner(), property.Id);

        Assert.That(result.Select(a => a.Id), Is.EquivalentTo(new[] { area.Id }));
    }

    [Test]
    public async Task ListAreas_ExcludesRemovedAreas()
    {
        var property = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 1);
        var area = new AdhocArea { PropertyId = property.Id, Name = "Removed" };
        await area.Create(BackendConfigurationPnDbContext!);
        await area.Delete(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var result = await sut.ListAreas(AdhocTestKit.Worker(1), property.Id);

        Assert.That(result, Is.Empty);
    }

    // --- ListWorkers ---

    [Test]
    public async Task ListWorkers_ResolvesDisplayNamesFromSdkSites_AndPropertyIds()
    {
        var property = await CreatePropertyAsync();
        var otherProperty = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 1);

        var core = await GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        var language = await sdkDbContext.Languages.FirstAsync();
        var site = new Microting.eForm.Infrastructure.Data.Entities.Site
        {
            Name = "Worker Seven",
            LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created,
        };
        await sdkDbContext.Sites.AddAsync(site);
        await sdkDbContext.SaveChangesAsync();

        await GrantPropertyAccessAsync(property.Id, site.Id);
        await GrantPropertyAccessAsync(otherProperty.Id, site.Id);

        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));
        var sut = CreateSut(coreHelper);

        var result = await sut.ListWorkers(AdhocTestKit.Worker(1), property.Id);

        var worker = result.Single(w => w.WorkerId == site.Id);
        Assert.That(worker.DisplayName, Is.EqualTo("Worker Seven"));
        Assert.That(worker.PropertyIds, Is.EquivalentTo(new[] { property.Id, otherProperty.Id }));
    }

    /// <summary>
    /// Seeds the SDK Site + Worker + SiteWorker triple real device-user creation
    /// leaves behind, through the CORE's own post-migration DbContext (the fixture's
    /// bootstrap SQL creates <c>Workers</c> without <c>Resigned</c>/<c>ResignedAtDate</c>,
    /// so this must run on a context obtained after <see cref="TestBaseSetup.GetCore"/>
    /// — the same kind of context, against the migrated schema, that
    /// <c>ListWorkers</c> opens for itself).
    /// Returns the SITE id, which is what <c>PropertyWorker.WorkerId</c> holds.
    /// </summary>
    private static async Task<int> SeedSdkSiteWithWorkerAsync(
        MicrotingDbContext sdkDbContext, string name, bool resigned)
    {
        var language = await sdkDbContext.Languages.FirstAsync();
        var site = new Microting.eForm.Infrastructure.Data.Entities.Site
        {
            Name = name,
            LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created,
        };
        await sdkDbContext.Sites.AddAsync(site);
        await sdkDbContext.SaveChangesAsync();

        var worker = new Microting.eForm.Infrastructure.Data.Entities.Worker
        {
            FirstName = name,
            LastName = "Worker",
            Email = $"{Guid.NewGuid():N}@example.test",
            Resigned = resigned,
            ResignedAtDate = resigned ? DateTime.UtcNow.AddDays(-1) : default,
            WorkflowState = Constants.WorkflowStates.Created,
        };
        await sdkDbContext.Workers.AddAsync(worker);
        await sdkDbContext.SaveChangesAsync();

        await sdkDbContext.SiteWorkers.AddAsync(
            new Microting.eForm.Infrastructure.Data.Entities.SiteWorker
            {
                SiteId = site.Id,
                WorkerId = worker.Id,
                WorkflowState = Constants.WorkflowStates.Created,
            });
        await sdkDbContext.SaveChangesAsync();

        return site.Id;
    }

    /// <summary>
    /// #1184 — "resigned" lives on the SDK Worker and resigning never removes the
    /// PropertyWorker row, so ListWorkers has to drop those sites itself. Both
    /// workers are assigned to the same property in exactly the same way; only the
    /// SDK Worker's Resigned flag differs. The active worker is asserted present so
    /// the exclusion cannot pass vacuously.
    /// </summary>
    [Test]
    public async Task ListWorkers_ExcludesResignedWorker()
    {
        var property = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 1);

        var core = await GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        var activeSiteId = await SeedSdkSiteWithWorkerAsync(
            sdkDbContext, $"Bente {Guid.NewGuid():N}", resigned: false);
        var resignedSiteId = await SeedSdkSiteWithWorkerAsync(
            sdkDbContext, $"Carl {Guid.NewGuid():N}", resigned: true);

        await GrantPropertyAccessAsync(property.Id, activeSiteId);
        await GrantPropertyAccessAsync(property.Id, resignedSiteId);

        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));
        var sut = CreateSut(coreHelper);

        var result = await sut.ListWorkers(AdhocTestKit.Worker(1), property.Id);

        var workerIds = result.Select(w => w.WorkerId).ToList();
        Assert.That(workerIds, Does.Contain(activeSiteId),
            "an employed PropertyWorker must still be listed by the adhoc worker picker");
        Assert.That(workerIds, Does.Not.Contain(resignedSiteId),
            "a PropertyWorker whose SDK Worker.Resigned is true must be excluded (#1184)");
    }

    /// <summary>
    /// The all-resigned shape: the property's ONLY PropertyWorker is the
    /// resigned one, and isAdmin bypasses the access check so nothing else can
    /// keep the list non-empty. What this pins is the #1184 resigned filter —
    /// that it empties the result outright, not merely that it drops one row
    /// out of a larger list (<c>ListWorkers_ExcludesResignedWorker</c> covers
    /// that). It does NOT discriminate the early return that follows the
    /// filter: with an empty site list the Sites lookup yields an empty
    /// dictionary and the projection an empty result, so deleting that early
    /// return leaves this test green.
    /// </summary>
    [Test]
    public async Task ListWorkers_ReturnsEmpty_WhenEveryAssignedWorkerResigned()
    {
        var property = await CreatePropertyAsync();

        var core = await GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        var resignedSiteId = await SeedSdkSiteWithWorkerAsync(
            sdkDbContext, $"Dorte {Guid.NewGuid():N}", resigned: true);
        await GrantPropertyAccessAsync(property.Id, resignedSiteId);

        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(core));
        var sut = CreateSut(coreHelper);

        var result = await sut.ListWorkers(AdhocTestKit.Owner(), property.Id);

        Assert.That(result, Is.Empty,
            "a property whose only assigned worker has resigned lists nobody (#1184)");
    }

    [Test]
    public async Task ListWorkers_Throws_WhenCallerHasNoPropertyAccess()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.ListWorkers(AdhocTestKit.Worker(1), property.Id));
    }

    [Test]
    public async Task ListWorkers_ReturnsEmpty_WhenNoWorkersAssignedToProperty()
    {
        // isAdmin bypasses the property-access check, so this exercises a
        // property with zero PropertyWorker rows at all (an access check
        // for a non-admin caller would always fail first, since having
        // access itself implies at least one PropertyWorker row exists).
        var property = await CreatePropertyAsync();
        var sut = CreateSut();

        var result = await sut.ListWorkers(AdhocTestKit.Owner(), property.Id);

        Assert.That(result, Is.Empty);
    }

    // --- ListTags / CreateTag / RenameTag / DeleteTag ---

    [Test]
    public async Task ListTags_ReturnsGlobalAndOwnTags_ButNotOthersPersonalTags()
    {
        var globalTag = new AdhocTag { Name = "global" };
        await globalTag.Create(BackendConfigurationPnDbContext!);
        var ownTag = new AdhocTag { Name = "mine", OwnerWorkerId = 1 };
        await ownTag.Create(BackendConfigurationPnDbContext!);
        var othersTag = new AdhocTag { Name = "theirs", OwnerWorkerId = 2 };
        await othersTag.Create(BackendConfigurationPnDbContext!);

        var sut = CreateSut();

        var result = await sut.ListTags(AdhocTestKit.Worker(1));

        Assert.That(result.Select(t => t.Id), Is.EquivalentTo(new[] { globalTag.Id, ownTag.Id }));
        Assert.That(result.Single(t => t.Id == globalTag.Id).IsUserTag, Is.False);
        Assert.That(result.Single(t => t.Id == ownTag.Id).IsUserTag, Is.True);
    }

    [Test]
    public async Task ListTags_IsAdmin_ReturnsEveryWorkersPersonalTags()
    {
        // Regression for microting/flutter-adhoc#43: a tag created on mobile
        // (gRPC CreateTag, always OwnerWorkerId = the caller's real SDK site
        // id) must be visible to a dashboard admin's Etiketter list, which
        // queries through the synthetic DashboardWorkerId (0) - a worker id
        // no mobile-created tag is ever owned by.
        var globalTag = new AdhocTag { Name = "global" };
        await globalTag.Create(BackendConfigurationPnDbContext!);
        var mobileTagWorkerOne = new AdhocTag { Name = "mobile-one", OwnerWorkerId = 1 };
        await mobileTagWorkerOne.Create(BackendConfigurationPnDbContext!);
        var mobileTagWorkerTwo = new AdhocTag { Name = "mobile-two", OwnerWorkerId = 2 };
        await mobileTagWorkerTwo.Create(BackendConfigurationPnDbContext!);

        var sut = CreateSut();

        // DashboardWorkerId (0), mirroring AdhocController.ListTags.
        var result = await sut.ListTags(AdhocTestKit.Owner());

        Assert.That(
            result.Select(t => t.Id),
            Is.EquivalentTo(new[] { globalTag.Id, mobileTagWorkerOne.Id, mobileTagWorkerTwo.Id }));
        Assert.That(result.Single(t => t.Id == globalTag.Id).IsUserTag, Is.False);
        Assert.That(result.Single(t => t.Id == mobileTagWorkerOne.Id).IsUserTag, Is.True);
        Assert.That(result.Single(t => t.Id == mobileTagWorkerTwo.Id).IsUserTag, Is.True);
    }

    [Test]
    public async Task ListTags_NonAdmin_DashboardWorkerId_OnlySeesGlobalTags()
    {
        // Pins ListTags' owner predicate, not a caller: an identity without
        // the admin flag sees global tags plus its own, and worker 0 owns
        // nothing. Since 2026-08-24 the web passes full access here (and so
        // does see every worker's personal tags), and gRPC rejects an
        // unresolvable identity - but this predicate is what keeps a real
        // mobile worker's tag list to global + own.
        var globalTag = new AdhocTag { Name = "global" };
        await globalTag.Create(BackendConfigurationPnDbContext!);
        var mobileTag = new AdhocTag { Name = "mobile-one", OwnerWorkerId = 1 };
        await mobileTag.Create(BackendConfigurationPnDbContext!);

        var sut = CreateSut();

        var result = await sut.ListTags(AdhocTestKit.Worker(0));

        Assert.That(result.Select(t => t.Id), Is.EquivalentTo(new[] { globalTag.Id }));
        Assert.That(result.Select(t => t.Id), Does.Not.Contain(mobileTag.Id));
    }

    [Test]
    public async Task CreateTag_AlwaysCreatesUserTag_OwnedByCaller()
    {
        var sut = CreateSut();

        var created = await sut.CreateTag(AdhocTestKit.Worker(1), "urgent");

        Assert.That(created.Name, Is.EqualTo("urgent"));
        Assert.That(created.IsUserTag, Is.True);

        var row = await BackendConfigurationPnDbContext!.AdhocTags.FirstAsync(t => t.Id == created.Id);
        Assert.That(row.OwnerWorkerId, Is.EqualTo(1));
    }

    [Test]
    public async Task CreateTag_Throws_ForEmptyName()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(async () => await sut.CreateTag(AdhocTestKit.Worker(1), "  "));
    }

    [Test]
    public async Task CreateTag_IsAdmin_CreatesGlobalTag_NotOwnedByCaller()
    {
        var sut = CreateSut();

        // Dashboard caller identity (workerId 0) curating a shared tag.
        var created = await sut.CreateTag(AdhocTestKit.Owner(), "shared");

        Assert.That(created.IsUserTag, Is.False);

        var row = await BackendConfigurationPnDbContext!.AdhocTags.FirstAsync(t => t.Id == created.Id);
        Assert.That(row.OwnerWorkerId, Is.Null);

        // Visible to every worker via ListTags' "global OR own" rule.
        var listedByOtherWorker = await sut.ListTags(AdhocTestKit.Worker(42));
        Assert.That(listedByOtherWorker.Select(t => t.Id), Does.Contain(created.Id));
    }

    [Test]
    public async Task RenameTag_RenamesOwnTag()
    {
        var sut = CreateSut();
        var created = await sut.CreateTag(AdhocTestKit.Worker(1), "old-name");

        var renamed = await sut.RenameTag(AdhocTestKit.Worker(1), created.Id, "new-name");

        Assert.That(renamed.Name, Is.EqualTo("new-name"));
    }

    [Test]
    public async Task RenameTag_Throws_ForGlobalTag()
    {
        var globalTag = new AdhocTag { Name = "global" };
        await globalTag.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.RenameTag(AdhocTestKit.Worker(1), globalTag.Id, "renamed"));
    }

    [Test]
    public async Task RenameTag_Throws_ForAnotherWorkersTag()
    {
        var sut = CreateSut();
        var created = await sut.CreateTag(AdhocTestKit.Worker(1), "mine");

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.RenameTag(AdhocTestKit.Worker(2), created.Id, "stolen"));
    }

    [Test]
    public async Task RenameTag_Throws_NotFound_ForUnknownId()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocTagNotFoundException>(async () =>
            await sut.RenameTag(AdhocTestKit.Worker(1), 987654, "renamed"));
    }

    [Test]
    public async Task DeleteTag_SoftDeletesTagAndItsTaskJoins()
    {
        var property = await CreatePropertyAsync();
        await GrantPropertyAccessAsync(property.Id, 1);
        var sut = CreateSut();
        var tag = await sut.CreateTag(AdhocTestKit.Worker(1), "to-delete");

        var task = new AdhocTaskEntity
        {
            Title = "t",
            Description = "d",
            PropertyId = property.Id,
            CreatedByWorkerId = 1,
        };
        await task.Create(BackendConfigurationPnDbContext!);
        var join = new AdhocTaskTag { AdhocTaskId = task.Id, AdhocTagId = tag.Id };
        await join.Create(BackendConfigurationPnDbContext!);

        await sut.DeleteTag(AdhocTestKit.Worker(1), tag.Id);

        var tagRow = await BackendConfigurationPnDbContext!.AdhocTags
            .IgnoreQueryFilters()
            .FirstAsync(t => t.Id == tag.Id);
        Assert.That(tagRow.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));

        var joinRow = await BackendConfigurationPnDbContext.AdhocTaskTags
            .IgnoreQueryFilters()
            .FirstAsync(tt => tt.Id == join.Id);
        Assert.That(joinRow.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task DeleteTag_Throws_ForAnotherWorkersTag()
    {
        var sut = CreateSut();
        var created = await sut.CreateTag(AdhocTestKit.Worker(1), "mine");

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.DeleteTag(AdhocTestKit.Worker(2), created.Id));
    }

    // --- I1: tag management by the REST caller identity. Admins manage
    // global tags (OwnerWorkerId == null, previously unmanageable by
    // anyone); the non-admin REST pseudo-identity (workerId 0, isAdmin
    // false) is denied create/rename/delete outright - identity 0 owns
    // nothing (same principle as the C1 creator-gate guard). ---

    [Test]
    public async Task RenameTag_IsAdmin_RenamesGlobalTag()
    {
        var globalTag = new AdhocTag { Name = "global" };
        await globalTag.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        var renamed = await sut.RenameTag(AdhocTestKit.Owner(), globalTag.Id, "renamed-global");

        Assert.That(renamed.Name, Is.EqualTo("renamed-global"));
        Assert.That(renamed.IsUserTag, Is.False);
    }

    [Test]
    public async Task DeleteTag_IsAdmin_DeletesGlobalTag()
    {
        var globalTag = new AdhocTag { Name = "global" };
        await globalTag.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await sut.DeleteTag(AdhocTestKit.Owner(), globalTag.Id);

        var tagRow = await BackendConfigurationPnDbContext!.AdhocTags
            .IgnoreQueryFilters()
            .FirstAsync(t => t.Id == globalTag.Id);
        Assert.That(tagRow.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task CreateTag_Throws_ForNonAdminWorkerZero()
    {
        // Pins RequireRealIdentityOrAdmin, not a caller: tag mutations demand a
        // real identity, and worker 0 is not one. No production caller passes
        // (0, false) since 2026-08-24 - see the note on RenameTag below.
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.CreateTag(AdhocTestKit.Worker(0), "not-allowed"));
    }

    [Test]
    public async Task RenameTag_Throws_ForNonAdminWorkerZero_EvenOnAWorkerZeroOwnedTag()
    {
        // A tag stamped OwnerWorkerId = 0 (e.g. created before the C1/I1
        // guards existed) must still not be manageable through the shared
        // pseudo-identity without the full-access flag.
        //
        // Pins the predicate, not a caller: since 2026-08-24 nothing in
        // production passes (0, false) - AdhocController passes full access and
        // AdhocGrpcService rejects an unresolvable identity with Unauthenticated
        // before the service is reached. The guard is kept, and asserted, so a
        // later edit cannot widen the gRPC path unnoticed.
        var zeroOwnedTag = new AdhocTag { Name = "zero-owned", OwnerWorkerId = 0 };
        await zeroOwnedTag.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.RenameTag(AdhocTestKit.Worker(0), zeroOwnedTag.Id, "renamed"));
    }

    // --- Accepted consequence of the "web is unrestricted" decision
    // (2026-08-24): a full-access caller does not only manage the global tags
    // nobody owns (above) - it reaches into another worker's personal,
    // phone-created tag, renaming it and deleting it off other people's
    // tasks. These pin that DECISION, not the wiring: if it is ever judged
    // wrong it has to be changed here deliberately rather than drifting. ---

    [Test]
    public async Task RenameTag_FullAccess_RenamesAnotherWorkersPersonalTag()
    {
        var sut = CreateSut();
        // Worker 7's own tag, created exactly as the phone creates one
        // (isAdmin false => OwnerWorkerId = 7).
        var phoneTag = await sut.CreateTag(AdhocTestKit.Worker(7), "phone-tag");

        var renamed = await sut.RenameTag(AdhocTestKit.Owner(), phoneTag.Id, "web-renamed");

        Assert.That(renamed.Name, Is.EqualTo("web-renamed"));
        // Still worker 7's personal tag - the rename does not re-own it.
        Assert.That(renamed.IsUserTag, Is.True);

        var tagRow = await BackendConfigurationPnDbContext!.AdhocTags
            .IgnoreQueryFilters()
            .FirstAsync(t => t.Id == phoneTag.Id);
        Assert.That(tagRow.Name, Is.EqualTo("web-renamed"));
        Assert.That(tagRow.OwnerWorkerId, Is.EqualTo(7));
    }

    [Test]
    public async Task DeleteTag_FullAccess_DeletesAnotherWorkersPersonalTag_AndCascadesOffTheirTask()
    {
        var property = await CreatePropertyAsync();
        var sut = CreateSut();
        var phoneTag = await sut.CreateTag(AdhocTestKit.Worker(7), "phone-tag");

        // Worker 7's own task, carrying worker 7's own tag.
        var task = new AdhocTaskEntity
        {
            Title = "t",
            Description = "d",
            PropertyId = property.Id,
            CreatedByWorkerId = 7,
        };
        await task.Create(BackendConfigurationPnDbContext!);
        var join = new AdhocTaskTag { AdhocTaskId = task.Id, AdhocTagId = phoneTag.Id };
        await join.Create(BackendConfigurationPnDbContext!);

        await sut.DeleteTag(AdhocTestKit.Owner(), phoneTag.Id);

        var tagRow = await BackendConfigurationPnDbContext!.AdhocTags
            .IgnoreQueryFilters()
            .FirstAsync(t => t.Id == phoneTag.Id);
        Assert.That(tagRow.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));

        // ...and the tag disappears from worker 7's task, not just from the
        // web caller's own view.
        var joinRow = await BackendConfigurationPnDbContext.AdhocTaskTags
            .IgnoreQueryFilters()
            .FirstAsync(tt => tt.Id == join.Id);
        Assert.That(joinRow.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task DeleteTag_Throws_ForNonAdminWorkerZero_EvenOnAWorkerZeroOwnedTag()
    {
        // Same predicate as RenameTag above: worker 0 without the full-access
        // flag owns nothing. Kept for the same reason - see the note there.
        var zeroOwnedTag = new AdhocTag { Name = "zero-owned", OwnerWorkerId = 0 };
        await zeroOwnedTag.Create(BackendConfigurationPnDbContext!);
        var sut = CreateSut();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(async () =>
            await sut.DeleteTag(AdhocTestKit.Worker(0), zeroOwnedTag.Id));
    }
}
