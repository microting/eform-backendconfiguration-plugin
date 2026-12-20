#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// The two optional fields part 4b adds to a control follow-up: a worker group and urgency. With both null the rows
/// are 4a's recording (<c>CreateFollowUp_M6</c>).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpModelPartTwoTests : ControlFollowUpTestBase
{
    [SetUp]
    public async Task AdhocSettingsAsTheRecordingHasThem()
    {
        await UseRecordedAdhocSettingsAsync();
        await AdhocTestKit.SetDispatchPushAsync(BackendConfigurationPnDbContext!, true);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
    }

    private AdhocFollowUpCreateModel Model(string sourceRef) => new()
    {
        SourceRef = sourceRef, PropertyId = PropertyId, Title = "Gelænder løst", Description = "Fundet ved kontrol"
    };

    [Test]
    public async Task FollowUp_AllOptionalNull_EqualsM6Recording()
    {
        var model = Model("inspection-17");
        model.Photos = [new AdhocFollowUpPhotoModel { ContentType = "image/jpeg", Content = [0xFF, 0xD8, 0xFF, 1] }];
        var task = await (await FollowUpSutAsync()).CreateFollowUp(model);

        await ControlSetsRecording.AssertAsync(await FollowUpRowsAsync(task.Id), "StatusBaseline",
            "CreateFollowUp_M6", RecordingAnchor);
    }

    [Test]
    public async Task FollowUp_WorkerTagAndUrgent_NewWithGroupRow_PushesQueuedForMembers()
    {
        var member = await SeedSiteAsync("Medlem", PropertyId);
        var tag = await SeedWorkerTagAsync("Hold", PropertyId, SiteId, member);
        var model = Model("office-g1");
        model.WorkerTagId = tag;
        model.Urgent = true;

        var task = await (await GroupSutAsync(PropertyId, new() { [tag] = [SiteId, member] })).CreateFollowUp(model);

        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That(task.Urgent, Is.True);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var groups = await db.AdhocTaskGroupAssignments.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(groups.Select(x => x.WorkerTagId), Is.EqualTo(new[] { tag }));
        Assert.That(await db.AdhocTaskAssignments.CountAsync(x => x.AdhocTaskId == task.Id), Is.Zero);

        var events = await db.AdhocTaskEvents.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).OrderBy(x => x.Id)
            .ToListAsync();
        Assert.That(events.Select(x => x.Type), Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Dispatched }));
        var pushes = await db.AdhocNotifications.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(pushes.Select(x => (x.Type, x.RecipientSiteId)),
            Is.EquivalentTo(new[] { (AdhocNotificationType.Assigned, (int?)SiteId), (AdhocNotificationType.Assigned, member) }));
    }

    [Test]
    public async Task FollowUp_AssigneeAndWorkerTag_BothRowsWritten_PushesForAssigneeAndGroupMembers()
    {
        var m1 = await SeedSiteAsync("Medlem 1", PropertyId);
        var m2 = await SeedSiteAsync("Medlem 2", PropertyId);
        var tag = await SeedWorkerTagAsync("Hold", PropertyId, m1, m2);
        var model = Model("office-g3");
        model.AssigneeSiteId = SiteId;
        model.WorkerTagId = tag;

        var task = await (await GroupSutAsync(PropertyId, new() { [tag] = [m1, m2] })).CreateFollowUp(model);

        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.New));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.AdhocTaskAssignments.Where(x => x.AdhocTaskId == task.Id).Select(x => x.WorkerId)
            .ToListAsync(), Is.EqualTo(new[] { SiteId }));
        Assert.That(await db.AdhocTaskGroupAssignments.Where(x => x.AdhocTaskId == task.Id).Select(x => x.WorkerTagId)
            .ToListAsync(), Is.EqualTo(new[] { tag }));
        var pushes = await db.AdhocNotifications.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(pushes.Select(x => (x.Type, x.RecipientSiteId)),
            Is.EquivalentTo(new[]
            {
                (AdhocNotificationType.Assigned, (int?)SiteId), (AdhocNotificationType.Assigned, m1),
                (AdhocNotificationType.Assigned, m2)
            }));
    }

    [Test]
    public async Task FollowUp_UrgentFalse_LeavesTheDefault()
    {
        var model = Model("office-u1");
        model.Urgent = false;

        var task = await (await FollowUpSutAsync()).CreateFollowUp(model);

        Assert.That(task.Urgent, Is.False);
        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
    }

    [Test]
    public async Task FollowUp_Replay_NewWorkerTagAndUrgent_ReturnsFirstTask_WritesNothing()
    {
        var member = await SeedSiteAsync("Medlem", PropertyId);
        var tag = await SeedWorkerTagAsync("Hold", PropertyId, member);
        var firstTask = await (await FollowUpSutAsync()).CreateFollowUp(Model("office-g4"));
        var before = await CountsAsync();

        var again = Model("office-g4");
        again.WorkerTagId = tag;
        again.Urgent = true;
        var replay = await (await GroupSutAsync(PropertyId, new() { [tag] = [member] })).CreateFollowUp(again);

        Assert.That(replay.Id, Is.EqualTo(firstTask.Id));
        Assert.That((replay.Urgent, replay.Status), Is.EqualTo((false, AdhocTaskStatus.ToDistribute)));
        Assert.That(await CountsAsync(), Is.EqualTo(before));
    }

    [Test]
    public async Task FollowUp_WorkerTagWithoutMembersOnProperty_Refused_NothingWritten()
    {
        var other = await SeedPropertyAsync("Anden gård");
        var otherSite = await SeedSiteAsync("Anden", other);
        var tag = await SeedWorkerTagAsync("Andet hold", other, otherSite);
        var model = Model("office-g2");
        model.WorkerTagId = tag;
        model.Urgent = true;
        var sut = await GroupSutAsync(PropertyId, new() { [tag] = [] });
        var before = await CountsAsync();

        await Assert.ThatAsync(() => sut.CreateFollowUp(model), Throws.TypeOf<ArgumentException>());

        Assert.That(await CountsAsync(), Is.EqualTo(before));
    }

    /// <summary>The Adhoc service as <see cref="ControlFollowUpTestBase.FollowUpSutAsync"/> builds it, with worker groups.</summary>
    private async Task<BackendConfigurationAdhocService>
        GroupSutAsync(int propertyId, Dictionary<int, int[]> membersByTag) =>
        AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, AdhocTestKit.CoreHelperFor(await SdkAsync()),
            new FakeAdhocPhotoStorage(), AdhocTestKit.Groups(propertyId, membersByTag),
            new FakeTimeProvider(FollowUpNow));

    private async Task<(int Tasks, int Groups, int Events, int Pushes)> CountsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.AdhocTasks.CountAsync(), await db.AdhocTaskGroupAssignments.CountAsync(),
            await db.AdhocTaskEvents.CountAsync(), await db.AdhocNotifications.CountAsync());
    }
}
