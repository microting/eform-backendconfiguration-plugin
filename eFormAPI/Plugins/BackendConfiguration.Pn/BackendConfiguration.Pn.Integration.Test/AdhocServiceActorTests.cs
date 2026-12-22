#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// S1 (p1-s1-01): writes carry the real actor (§6.1), web reach is scoped by role behind AdhocAccessEnforced (§6.2,
/// §7.4), labels follow §6.3 / Q15 with old app clients keeping personal tags (F6), and GET me reports the role.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceActorTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    private static int _nextSite = 83000;

    private static int NewSite() => Interlocked.Increment(ref _nextSite);

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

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

    private static AdhocTaskCreateModel Model(int propertyId, string? title = null, params int[] assigned) => new()
    {
        Title = title ?? Guid.NewGuid().ToString("N"),
        PropertyId = propertyId,
        AssignedWorkerIds = [.. assigned],
    };

    private Task<AdhocTaskEntity> RowAsync(int id) =>
        BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == id);

    private static AdhocActor JaneOnTheWeb(int userId = 7) => AdhocActor.WebUser(userId, "Jane Doe", false, false);

    // ------------------------------------------------------------------
    // Stamping
    // ------------------------------------------------------------------

    [Test]
    public async Task WebComment_GetsTheRealAuthor()
    {
        await Enforce(false);
        var property = await PropertyAsync();
        var sut = Sut();
        var task = await sut.CreateTask(AdhocTestKit.Owner(), Model(property));

        var model = await sut.AddComment(JaneOnTheWeb(), task.Id, "Looked at it");

        var row = await BackendConfigurationPnDbContext!.AdhocTaskComments.AsNoTracking()
            .SingleAsync(c => c.AdhocTaskId == task.Id);
        Assert.That(row.AuthorKind, Is.EqualTo(AdhocActorKind.User));
        Assert.That(row.AuthorUserId, Is.EqualTo(7));
        Assert.That(row.AuthorName, Is.EqualTo("Jane Doe"));
        Assert.That(row.AuthorWorkerId, Is.Zero);
        Assert.That(model.Comments.Single().AuthorName, Is.EqualTo("Jane Doe"));
    }

    [Test]
    public async Task AppComment_StampsTheSite()
    {
        await Enforce(false);
        var site = NewSite();
        var property = await PropertyAsync(site);
        var sut = Sut();
        var task = await sut.CreateTask(AdhocTestKit.Worker(site), Model(property));

        await sut.AddComment(AdhocTestKit.Worker(site), task.Id, "On it");

        var row = await BackendConfigurationPnDbContext!.AdhocTaskComments.AsNoTracking()
            .SingleAsync(c => c.AdhocTaskId == task.Id);
        Assert.That(row.AuthorKind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(row.AuthorWorkerId, Is.EqualTo(site));
        Assert.That(row.AuthorUserId, Is.Null);
        Assert.That(row.AuthorName, Is.EqualTo($"Worker {site}"));
    }

    [Test]
    public async Task WebCreate_StampsUserKindAndName_AndSourceWeb()
    {
        await Enforce(false);
        var property = await PropertyAsync();

        var created = await Sut().CreateTask(JaneOnTheWeb(), Model(property));

        var row = await RowAsync(created.Id);
        Assert.That(row.CreatedByKind, Is.EqualTo(AdhocActorKind.User));
        Assert.That(row.CreatedByEformUserId, Is.EqualTo(7));
        Assert.That(row.CreatedByName, Is.EqualTo("Jane Doe"));
        Assert.That(row.CreatedByWorkerId, Is.Zero);
        Assert.That(row.Source, Is.EqualTo(AdhocTaskSource.Web));
        Assert.That(created.CreatedByName, Is.EqualTo("Jane Doe"));
        Assert.That(created.CreatedByKind, Is.EqualTo(AdhocActorKind.User));
    }

    [Test]
    public async Task AppCreate_StampsSiteAndSiteName_AndSourceApp()
    {
        await Enforce(false);
        var site = NewSite();
        var property = await PropertyAsync(site);

        var created = await Sut().CreateTask(AdhocTestKit.Worker(site), Model(property, null, site));

        var row = await RowAsync(created.Id);
        Assert.That(row.CreatedByKind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(row.CreatedByWorkerId, Is.EqualTo(site));
        Assert.That(row.CreatedByEformUserId, Is.Null);
        Assert.That(row.CreatedByName, Is.EqualTo($"Worker {site}"));
        Assert.That(row.Source, Is.EqualTo(AdhocTaskSource.App));
        var log = await BackendConfigurationPnDbContext!.AdhocTaskAssignmentLogs.AsNoTracking()
            .SingleAsync(l => l.AdhocTaskId == created.Id);
        Assert.That(log.ChangedByWorkerId, Is.EqualTo(site));
    }

    [Test]
    public async Task CreateTask_MultiSiteWorker_StampsTheSiteWithAccess()
    {
        await Enforce(false);
        var first = NewSite();
        var second = NewSite();
        var property = await PropertyAsync(second);
        var worker = AdhocActor.AppWorker(first, "Jane Doe", allSiteIds: [first, second]);
        var sut = Sut();

        var created = await sut.CreateTask(worker, Model(property));

        Assert.That((await RowAsync(created.Id)).CreatedByWorkerId, Is.EqualTo(second));
        // The creator check accepts either of the worker's sites.
        var again = AdhocActor.AppWorker(first, "Jane Doe", allSiteIds: [first, second]);
        Assert.That((await sut.Archive(again, created.Id)).Archived, Is.True);
    }

    [Test]
    public async Task OldRow_WithoutCreatedByName_ReadsTheSiteName_WithoutWritingIt()
    {
        await Enforce(false);
        var core = await GetCore();
        var site = await LederTestData.LiveWorkerAsync(core, $"{Guid.NewGuid():N}@example.com");
        await using var sdk = core.DbContextHelper.GetDbContext();
        var siteName = await sdk.Sites.Where(s => s.Id == site.Id).Select(s => s.Name).SingleAsync();
        var property = await PropertyAsync(site.Id);
        var legacy = new AdhocTaskEntity
        {
            Title = "Legacy", Description = "", PropertyId = property, CreatedByWorkerId = site.Id,
            CreatedByUserId = 1, UpdatedByUserId = 1,
        };
        await legacy.Create(BackendConfigurationPnDbContext!);
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == legacy.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(t => t.CreatedByName, (string?)null));

        var read = await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, LederTestData.CoreHelper(core))
            .GetTask(AdhocTestKit.Owner(), legacy.Id);

        Assert.That(read.CreatedByName, Is.EqualTo(siteName));
        Assert.That((await RowAsync(legacy.Id)).CreatedByName, Is.Null);
    }

    // ------------------------------------------------------------------
    // Web scope
    // ------------------------------------------------------------------

    /// <summary>Two tasks, on a leader property A and another property B, with a shared searchable title prefix.</summary>
    private async Task<(int Leader, int TaskOnA, int TaskOnB, string Prefix)> LeaderScenarioAsync()
    {
        var leader = NewSite();
        var a = await PropertyAsync(leader);
        var b = await PropertyAsync(NewSite());
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, leader);
        var prefix = Guid.NewGuid().ToString("N");
        var sut = Sut();
        var onA = await sut.CreateTask(AdhocTestKit.Owner(), Model(a, $"{prefix} A"));
        var onB = await sut.CreateTask(AdhocTestKit.Owner(), Model(b, $"{prefix} B"));
        return (leader, onA.Id, onB.Id, prefix);
    }

    private async Task<List<int>> IndexIdsAsync(AdhocActor actor, string prefix) =>
        (await Sut().IndexTasks(actor, new AdhocTaskFiltersModel { SearchText = prefix, PageSize = 100 }))
        .Entities.Select(t => t.Id).ToList();

    [Test]
    public async Task Enforced_LeaderSeesOnlyTheirPropertiesOnTheWeb()
    {
        await Enforce(true);
        var s = await LeaderScenarioAsync();
        await Sut().SetCompleted(AdhocTestKit.Owner(), s.TaskOnA, true);
        await Sut().SetCompleted(AdhocTestKit.Owner(), s.TaskOnB, true);

        var ids = await IndexIdsAsync(AdhocTestKit.WebUser(42, false, s.Leader), s.Prefix);

        Assert.That(ids, Is.EquivalentTo(new[] { s.TaskOnA }));
        var history = await Sut().ListHistory(AdhocTestKit.WebUser(42, false, s.Leader), new AdhocHistoryFiltersModel());
        Assert.That(history.Entities.Select(r => r.TaskId), Does.Contain(s.TaskOnA).And.Not.Contain(s.TaskOnB));
    }

    [Test]
    public async Task Enforced_WebAdhocSeesAll()
    {
        await Enforce(true);
        var s = await LeaderScenarioAsync();

        var ids = await IndexIdsAsync(AdhocTestKit.WebUser(42, adhocEnable: true), s.Prefix);

        Assert.That(ids, Is.EquivalentTo(new[] { s.TaskOnA, s.TaskOnB }));
    }

    [Test]
    public async Task NotEnforced_EveryWebUserSeesAll()
    {
        await Enforce(false);
        var s = await LeaderScenarioAsync();

        var ids = await IndexIdsAsync(AdhocTestKit.WebUser(42), s.Prefix);

        Assert.That(ids, Is.EquivalentTo(new[] { s.TaskOnA, s.TaskOnB }));
    }

    [Test]
    public async Task Enforced_UserWithoutRole_IsRefusedByTheService()
    {
        await Enforce(false);
        var property = await PropertyAsync();
        var task = await Sut().CreateTask(AdhocTestKit.Owner(), Model(property));
        await Enforce(true);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => Sut().GetTask(AdhocTestKit.WebUser(42), task.Id));
        Assert.That(await IndexIdsAsync(AdhocTestKit.WebUser(42), task.Title), Is.Empty);
    }

    [Test]
    public async Task TaskManagementDisabled_Enforced_WorkerCannotCreate()
    {
        var site = NewSite();
        var property = await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property.Id, site, false);

        await Enforce(true);
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().CreateTask(AdhocTestKit.Worker(site), Model(property.Id)));

        await Enforce(false);
        Assert.That((await Sut().CreateTask(AdhocTestKit.Worker(site), Model(property.Id))).Id, Is.Positive);
    }

    [Test]
    public async Task NewClient_RecipientUpdate_IsPermissionDenied_OldClientIsIgnored()
    {
        await Enforce(false);
        var creator = NewSite();
        var recipient = NewSite();
        var property = await PropertyAsync(creator, recipient);
        var sut = Sut();
        var task = await sut.CreateTask(AdhocTestKit.Worker(creator), Model(property, "Original", recipient));
        var edit = Model(property, "Changed by the recipient", recipient);

        var ignored = await sut.UpdateTask(AdhocTestKit.Worker(recipient), task.Id, edit);
        Assert.That(ignored.Title, Is.EqualTo("Original"));

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            sut.UpdateTask(AdhocTestKit.Worker(recipient, newClient: true), task.Id, edit));
        Assert.That((await RowAsync(task.Id)).Title, Is.EqualTo("Original"));
    }

    // ------------------------------------------------------------------
    // Labels (§6.3, Q15, F6)
    // ------------------------------------------------------------------

    [Test]
    public async Task WebLeader_CreatesGlobalLabel()
    {
        await Enforce(true);
        var leader = NewSite();
        await PropertyAsync(leader);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, leader);

        var tag = await Sut().CreateTag(AdhocTestKit.WebUser(42, false, leader), "Roof");

        Assert.That(tag.IsUserTag, Is.False);
        var row = await BackendConfigurationPnDbContext!.AdhocTags.AsNoTracking().SingleAsync(t => t.Id == tag.Id);
        Assert.That(row.OwnerWorkerId, Is.Null);
    }

    [Test]
    public async Task WebEmployeeOnly_CannotCreateLabel()
    {
        await Enforce(true);
        var site = NewSite();
        await PropertyAsync(site);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().CreateTag(AdhocTestKit.WebUser(42, false, site), "Roof"));
    }

    [Test]
    public async Task NewAppClient_Employee_CannotCreateLabel_Leader_Can()
    {
        await Enforce(false);
        var employee = NewSite();
        var leader = NewSite();
        await PropertyAsync(employee, leader);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, leader);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().CreateTag(AdhocTestKit.Worker(employee, newClient: true), "Roof"));
        var tag = await Sut().CreateTag(AdhocTestKit.Worker(leader, newClient: true), "Roof");
        Assert.That(tag.IsUserTag, Is.False);
    }

    [Test]
    public async Task OldAppClient_KeepsPersonalTags()
    {
        await Enforce(true);
        var site = NewSite();
        await PropertyAsync(site);
        var sut = Sut();
        var global = await sut.CreateTag(AdhocTestKit.Owner(), "Shared");

        var own = await sut.CreateTag(AdhocTestKit.Worker(site), "Mine");

        Assert.That(own.IsUserTag, Is.True);
        var row = await BackendConfigurationPnDbContext!.AdhocTags.AsNoTracking().SingleAsync(t => t.Id == own.Id);
        Assert.That(row.OwnerWorkerId, Is.EqualTo(site));
        Assert.That((await sut.RenameTag(AdhocTestKit.Worker(site), own.Id, "Mine too")).Name, Is.EqualTo("Mine too"));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            sut.RenameTag(AdhocTestKit.Worker(site), global.Id, "Taken over"));
        var listed = (await sut.ListTags(AdhocTestKit.Worker(site))).Select(t => t.Id).ToList();
        Assert.That(listed, Does.Contain(own.Id).And.Contain(global.Id));
    }

    // ------------------------------------------------------------------
    // GET me
    // ------------------------------------------------------------------

    [Test]
    public async Task Me_reports_live_sync_from_the_gate()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LiveSyncEnabledName, null);
        Assert.That((await Sut().GetMe(AdhocTestKit.Owner())).LiveSync, Is.False, "off by default");

        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LiveSyncEnabledName, "true");
        Assert.That((await Sut().GetMe(AdhocTestKit.Owner())).LiveSync, Is.True);
    }

    [Test]
    public async Task GetMe_ReportsRoleAndProperties()
    {
        await Enforce(true);
        var leader = NewSite();
        var mine = await PropertyAsync(leader);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, leader);
        var sut = Sut();

        var owner = await sut.GetMe(AdhocTestKit.Owner());
        Assert.That(owner.Role, Is.EqualTo("owner"));
        Assert.That(owner.PropertyIds, Does.Contain(mine));
        Assert.That(owner.PropertyIds.Count,
            Is.EqualTo(await BackendConfigurationPnDbContext!.Properties
                .CountAsync(p => p.WorkflowState != Constants.WorkflowStates.Removed)));

        var me = await sut.GetMe(AdhocActor.WebUser(42, "Jane Doe", false, false, [leader]));
        Assert.That(me.Role, Is.EqualTo("leader"));
        Assert.That(me.PropertyIds, Is.EqualTo(new[] { mine }));
        Assert.That(me.SiteId, Is.EqualTo(leader));
        Assert.That(me.ActorKind, Is.EqualTo(AdhocActorKind.Worker));
        Assert.That(me.Name, Is.EqualTo("Jane Doe"));

        var nobody = await sut.GetMe(AdhocTestKit.WebUser(43));
        Assert.That(nobody.Role, Is.EqualTo("none"));
        Assert.That(nobody.PropertyIds, Is.Empty);
        Assert.That(nobody.UserId, Is.EqualTo(43));
    }

    // ------------------------------------------------------------------
    // Group recipients are property-scoped (D-12)
    // ------------------------------------------------------------------

    [Test]
    public async Task GroupMember_WithoutAccessToTheTasksProperty_DoesNotSeeIt()
    {
        await Enforce(true);
        const int tagId = 912345;
        var member = NewSite();
        var propertyA = await PropertyAsync(member);
        var propertyB = await PropertyAsync(NewSite());
        // T's member is linked to A only, so T has no live member on B.
        var tags = Substitute.For<IWorkerTagMembershipService>();
        tags.GetTagIdsForSitesByPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, HashSet<int>> { [propertyA] = [tagId] });
        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), propertyA, Arg.Any<CancellationToken>())
            .Returns(new HashSet<int> { member });
        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), propertyB, Arg.Any<CancellationToken>())
            .Returns(new HashSet<int>());
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, tags: tags);
        var prefix = Guid.NewGuid().ToString("N");
        var onA = await sut.CreateTask(AdhocTestKit.Owner(), Model(propertyA, $"{prefix} A"));
        var onB = await sut.CreateTask(AdhocTestKit.Owner(), Model(propertyB, $"{prefix} B"));
        foreach (var taskId in new[] { onA.Id, onB.Id })
        {
            await new AdhocTaskGroupAssignment { AdhocTaskId = taskId, WorkerTagId = tagId }
                .Create(BackendConfigurationPnDbContext!);
            await sut.SetCompleted(AdhocTestKit.Owner(), taskId, true);
        }

        var web = AdhocTestKit.WebUser(42, false, member);
        var index = (await sut.IndexTasks(web, new AdhocTaskFiltersModel { SearchText = prefix, PageSize = 100 }))
            .Entities.Select(t => t.Id).ToList();
        var history = (await sut.ListHistory(web, new AdhocHistoryFiltersModel { PageSize = 100 }))
            .Entities.Select(r => r.TaskId).ToList();
        var app = (await sut.ListTasks(AdhocTestKit.Worker(member), TaskScopeFilter.All, null))
            .Select(t => t.Id).ToList();

        Assert.That(index, Is.EquivalentTo(new[] { onA.Id }));
        Assert.That(history, Does.Contain(onA.Id).And.Not.Contain(onB.Id));
        Assert.That(app, Does.Contain(onA.Id).And.Not.Contain(onB.Id));
        // The policy agrees with the SQL rule.
        Assert.That((await sut.GetTask(web, onA.Id)).Id, Is.EqualTo(onA.Id));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => sut.GetTask(web, onB.Id));
    }

    [Test]
    public async Task TwoSiteWorker_TagMemberOnlyThroughTheOtherSite_DoesNotSeeTheGroupTask()
    {
        await Enforce(true);
        const int tagId = 912346;
        var inTag = NewSite();
        var notInTag = NewSite();
        var propertyA = await PropertyAsync(inTag);
        var propertyB = await PropertyAsync(notInTag);
        // Site inTag is in T and linked to A; site notInTag is linked to B and is not in T.
        var tags = Substitute.For<IWorkerTagMembershipService>();
        tags.GetTagIdsForSitesByPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(new Dictionary<int, HashSet<int>> { [propertyA] = [tagId] });
        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), propertyA, Arg.Any<CancellationToken>())
            .Returns(new HashSet<int> { inTag });
        tags.GetLiveMemberSiteIdsOnPropertyAsync(Arg.Any<IReadOnlyCollection<int>>(), propertyB, Arg.Any<CancellationToken>())
            .Returns(new HashSet<int>());
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, tags: tags);
        var prefix = Guid.NewGuid().ToString("N");
        var onA = await sut.CreateTask(AdhocTestKit.Owner(), Model(propertyA, $"{prefix} A"));
        var onB = await sut.CreateTask(AdhocTestKit.Owner(), Model(propertyB, $"{prefix} B"));
        foreach (var taskId in new[] { onA.Id, onB.Id })
        {
            await new AdhocTaskGroupAssignment { AdhocTaskId = taskId, WorkerTagId = tagId }
                .Create(BackendConfigurationPnDbContext!);
            await sut.SetCompleted(AdhocTestKit.Owner(), taskId, true);
        }

        var web = AdhocTestKit.WebUser(42, false, inTag, notInTag);
        var app = AdhocActor.AppWorker(inTag, "Jane Doe", allSiteIds: [inTag, notInTag]);
        var index = (await sut.IndexTasks(web, new AdhocTaskFiltersModel { SearchText = prefix, PageSize = 100 }))
            .Entities.Select(t => t.Id).ToList();
        var history = (await sut.ListHistory(web, new AdhocHistoryFiltersModel { PageSize = 100 }))
            .Entities.Select(r => r.TaskId).ToList();
        var listed = (await sut.ListTasks(app, TaskScopeFilter.All, null)).Select(t => t.Id).ToList();

        Assert.That(index, Is.EquivalentTo(new[] { onA.Id }));
        Assert.That(history, Does.Contain(onA.Id).And.Not.Contain(onB.Id));
        Assert.That(listed, Does.Contain(onA.Id).And.Not.Contain(onB.Id));
        Assert.That((await sut.GetTask(web, onA.Id)).Id, Is.EqualTo(onA.Id));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => sut.GetTask(web, onB.Id));
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => sut.GetTask(app, onB.Id));
    }

    // ------------------------------------------------------------------
    // Review fixes: old app clients, performer select, web labels
    // ------------------------------------------------------------------

    [Test]
    public async Task Uncomplete_OldAppClientWithoutTheRight_IsAcceptedAndIgnored_WithTheRightReopens()
    {
        await Enforce(false);
        var creator = NewSite();
        var completer = NewSite();
        var other = NewSite();
        var property = await PropertyAsync(creator, completer, other);
        var sut = Sut();
        var task = await sut.CreateTask(AdhocTestKit.Worker(creator), Model(property, null, completer, other));
        await sut.SetCompleted(AdhocTestKit.Worker(completer), task.Id, true);

        // Omitting the version header grants nothing: success, but the task stays completed.
        var ignored = await sut.SetCompleted(AdhocTestKit.Worker(other), task.Id, false);
        Assert.That(ignored.Completed, Is.True);
        Assert.That((await RowAsync(task.Id)).Completed, Is.True);
        Assert.That((await RowAsync(task.Id)).CompletedByWorkerId, Is.EqualTo(completer));

        // A new client without the right is refused.
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            sut.SetCompleted(AdhocTestKit.Worker(other, newClient: true), task.Id, false));

        // An old client WITH the right (the completer) reopens.
        var reopened = await sut.SetCompleted(AdhocTestKit.Worker(completer), task.Id, false);
        Assert.That(reopened.Completed, Is.False);
        Assert.That((await RowAsync(task.Id)).Completed, Is.False);
    }

    [Test]
    public async Task OldAppClient_StampsItsPrimarySite_WhenLinked_NewClientTheLowest()
    {
        await Enforce(false);
        var lowest = NewSite();
        var primary = NewSite();
        var property = await PropertyAsync(lowest, primary);
        var sut = Sut();
        AdhocActor Phone(bool newClient) =>
            AdhocActor.AppWorker(primary, "Jane Doe", newClient ? AdhocTestKit.NewClientVersion : null, [lowest, primary]);

        var byOld = await sut.CreateTask(Phone(false), Model(property));
        await sut.AddComment(Phone(false), byOld.Id, "old");
        await sut.SetCompleted(Phone(false), byOld.Id, true);
        var byNew = await sut.CreateTask(Phone(true), Model(property));

        var oldRow = await RowAsync(byOld.Id);
        Assert.That(oldRow.CreatedByWorkerId, Is.EqualTo(primary), "the id GetCurrentWorker returned to the old app");
        Assert.That(oldRow.CompletedByWorkerId, Is.EqualTo(primary));
        var comment = await BackendConfigurationPnDbContext!.AdhocTaskComments.AsNoTracking()
            .SingleAsync(c => c.AdhocTaskId == byOld.Id);
        Assert.That(comment.AuthorWorkerId, Is.EqualTo(primary));
        Assert.That((await RowAsync(byNew.Id)).CreatedByWorkerId, Is.EqualTo(lowest), "R-3 for new clients");
    }

    [Test]
    public async Task PerformerSelect_OnlyTheLeaderColumnMayNameAnother()
    {
        await Enforce(false);
        var recipient = NewSite();
        var colleague = NewSite();
        var property = await PropertyAsync(recipient, colleague);
        var sut = Sut();
        var first = await sut.CreateTask(AdhocTestKit.Owner(), Model(property, null, recipient));
        var second = await sut.CreateTask(AdhocTestKit.Owner(), Model(property, null, recipient));

        var asSelf = await sut.SetCompleted(AdhocTestKit.Worker(recipient), first.Id, true, colleague);
        var named = await sut.SetCompleted(AdhocTestKit.Owner(), second.Id, true, colleague);

        Assert.That(asSelf.CompletedByWorkerId, Is.EqualTo(recipient), "an employee completes as themselves");
        Assert.That(named.CompletedByWorkerId, Is.EqualTo(colleague));
    }

    [Test]
    public async Task WebLabels_ListAndManageGlobalLabelsOnly()
    {
        await Enforce(false);
        var site = NewSite();
        var sut = Sut();
        var personal = await sut.CreateTag(AdhocTestKit.Worker(site), "Mine");
        var global = await sut.CreateTag(AdhocTestKit.Owner(), "Shared");

        var listed = (await sut.ListTags(AdhocTestKit.Owner())).Select(t => t.Id).ToList();

        Assert.That(listed, Does.Contain(global.Id).And.Not.Contain(personal.Id));
        await Assert.ThrowsAsync<AdhocTagNotFoundException>(() => sut.RenameTag(AdhocTestKit.Owner(), personal.Id, "x"));
        await Assert.ThrowsAsync<AdhocTagNotFoundException>(() => sut.DeleteTag(AdhocTestKit.Owner(), personal.Id));
        Assert.That((await sut.RenameTag(AdhocTestKit.Owner(), global.Id, "Shared 2")).Name, Is.EqualTo("Shared 2"));
    }
}
