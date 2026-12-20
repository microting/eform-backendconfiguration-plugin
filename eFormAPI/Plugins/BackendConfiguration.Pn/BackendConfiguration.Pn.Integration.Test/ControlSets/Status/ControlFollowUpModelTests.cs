#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>
/// The three optional fields of a control follow-up (p4s4): assignee, deadline date and creator name. With all three
/// null the rows are today's (<c>CreateFollowUp_M6</c> of <see cref="StatusBaselineRecordingTests"/>).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlFollowUpModelTests : ComplianceStatusTestBase
{
    [SetUp]
    public async Task AdhocSettingsAsTheRecordingHasThem()
    {
        await UseRecordedAdhocSettingsAsync();
        await AdhocTestKit.SetDispatchPushAsync(BackendConfigurationPnDbContext!, true);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
    }

    private AdhocFollowUpCreateModel Model(string sourceRef, int? property = null) => new()
    {
        SourceRef = sourceRef, PropertyId = property ?? PropertyId, Title = "Gelænder løst",
        Description = "Fundet ved kontrol"
    };

    [Test]
    public async Task NewFieldsNull_EqualsM6Recording()
    {
        var model = Model("inspection-17");
        model.Photos = [new AdhocFollowUpPhotoModel { ContentType = "image/jpeg", Content = [0xFF, 0xD8, 0xFF, 1] }];
        var task = await (await FollowUpSutAsync()).CreateFollowUp(model);

        await ControlSetsRecording.AssertAsync(await FollowUpRowsAsync(task.Id), "StatusBaseline",
            "CreateFollowUp_M6", RecordingAnchor);
    }

    [Test]
    public async Task WithAssigneeDeadlineAndCreator_StartsNew_Assigned_PushQueued_NotAsap()
    {
        var deadline = new DateOnly(2026, 12, 20);
        var model = Model("office-1");
        model.AssigneeSiteId = SiteId;
        model.DeadlineDate = deadline;
        model.CreatorName = "  Kontoret  ";

        var task = await (await FollowUpSutAsync()).CreateFollowUp(model);

        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That(task.Asap, Is.False);
        Assert.That(task.DeadlineDate, Is.EqualTo(deadline));
        Assert.That(task.AssignedWorkerIds, Is.EqualTo(new[] { SiteId }));
        Assert.That((task.CreatedByKind, task.CreatedByName), Is.EqualTo((AdhocActorKind.System, "Kontoret")));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var row = await db.AdhocTasks.AsNoTracking().SingleAsync(x => x.Id == task.Id);
        Assert.That(row.Deadline, Is.Not.Null, "the legacy Deadline is derived as an ordinary create derives it");
        Assert.That(row.DeadlineDate, Is.EqualTo(deadline));

        var assignments = await db.AdhocTaskAssignments.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(assignments.Select(x => x.WorkerId), Is.EqualTo(new[] { SiteId }));
        var logs = await db.AdhocTaskAssignmentLogs.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(logs, Has.Count.EqualTo(1));
        Assert.That((logs[0].FromWorkerIdsJson, logs[0].ToWorkerIdsJson), Is.EqualTo(("[]", $"[{SiteId}]")));

        var events = await db.AdhocTaskEvents.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).OrderBy(x => x.Id)
            .ToListAsync();
        Assert.That(events.Select(x => x.Type), Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Dispatched }));
        Assert.That(events.Select(x => x.ActorName), Is.All.EqualTo("Kontoret"));

        var pushes = await db.AdhocNotifications.AsNoTracking().Where(x => x.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(pushes.Select(x => (x.Type, x.RecipientSiteId)),
            Is.EqualTo(new[] { (AdhocNotificationType.Assigned, (int?)SiteId) }));
        Assert.That(pushes[0].DedupeKey,
            Is.EqualTo(AdhocNotificationOutbox.DedupeKey(AdhocNotificationType.Assigned, task.Id, SiteId, events[1].Id)),
            "keyed on the Dispatched event");
    }

    [Test]
    public async Task AssigneeNotOnProperty_Refused_NothingWritten()
    {
        var other = await SeedPropertyAsync("Anden gård");
        var stranger = await SeedSiteAsync("Fremmed", PropertyId);
        var model = Model("office-2", other);
        model.AssigneeSiteId = stranger;

        var db = BackendConfigurationPnDbContext!;
        var before = await db.AdhocTasks.CountAsync();
        var sut = await FollowUpSutAsync();
        await Assert.ThatAsync(() => sut.CreateFollowUp(model), Throws.TypeOf<ArgumentException>());

        await using var fresh = CreateFreshBackendConfigurationDbContext();
        Assert.That(await fresh.AdhocTasks.CountAsync(), Is.EqualTo(before));
        Assert.That(await fresh.AdhocTasks.AnyAsync(x => x.SourceRef == "office-2"), Is.False);
        Assert.That(await fresh.AdhocTaskAssignments.CountAsync(x => x.WorkerId == stranger), Is.Zero);
    }

    [Test]
    public async Task Replay_SameSourceRefOtherAssignee_ReturnsFirstTask()
    {
        var other = await SeedSiteAsync("Anden", PropertyId);
        var first = Model("office-3");
        first.AssigneeSiteId = SiteId;
        var firstTask = await (await FollowUpSutAsync()).CreateFollowUp(first);

        var again = Model("office-3");
        again.AssigneeSiteId = other;
        again.CreatorName = "Andre";
        var replay = await (await FollowUpSutAsync()).CreateFollowUp(again);

        Assert.That(replay.Id, Is.EqualTo(firstTask.Id));
        Assert.That(replay.AssignedWorkerIds, Is.EqualTo(new[] { SiteId }));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.AdhocTasks.CountAsync(x => x.SourceRef == "office-3"), Is.EqualTo(1));
        Assert.That(await db.AdhocTaskAssignments.CountAsync(x => x.WorkerId == other), Is.Zero);
        Assert.That(await db.AdhocNotifications.CountAsync(x => x.AdhocTaskId == firstTask.Id), Is.EqualTo(1));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("tooLong")]
    public async Task InvalidCreatorName_Refused_NothingWritten(string name)
    {
        if (name == "tooLong")
        {
            name = new string('x', AdhocFollowUp.CreatorNameMaxLength + 1);
        }

        var model = Model("office-4");
        model.CreatorName = name;
        var sut = await FollowUpSutAsync();
        var before = await RowCountsAsync();

        await Assert.ThatAsync(() => sut.CreateFollowUp(model), Throws.TypeOf<ArgumentException>());

        Assert.That(await RowCountsAsync(), Is.EqualTo(before));
    }

    [Test]
    public async Task CreatorNameAtTheMax_IsAccepted()
    {
        var model = Model("office-5");
        model.CreatorName = new string('x', AdhocFollowUp.CreatorNameMaxLength);
        var task = await (await FollowUpSutAsync()).CreateFollowUp(model);
        Assert.That(task.CreatedByName, Has.Length.EqualTo(AdhocFollowUp.CreatorNameMaxLength));
    }

    [Test]
    public async Task DeadlineOnly_StaysToDistribute_NotAsap_NoAssignmentOrPush()
    {
        var deadline = new DateOnly(2026, 12, 21);
        var model = Model("office-6");
        model.DeadlineDate = deadline;

        var task = await (await FollowUpSutAsync()).CreateFollowUp(model);

        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
        Assert.That((task.Asap, task.DeadlineDate, task.CreatedByName), Is.EqualTo((false, (DateOnly?)deadline,
            AdhocFollowUp.CreatorName)));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That((await db.AdhocTasks.AsNoTracking().SingleAsync(x => x.Id == task.Id)).Deadline, Is.Not.Null);
        Assert.That(await db.AdhocTaskAssignments.CountAsync(x => x.AdhocTaskId == task.Id), Is.Zero);
        Assert.That(await db.AdhocNotifications.CountAsync(x => x.AdhocTaskId == task.Id), Is.Zero);
        Assert.That((await db.AdhocTaskEvents.Where(x => x.AdhocTaskId == task.Id).Select(x => x.Type).ToListAsync()),
            Is.EqualTo(new[] { AdhocEventType.Created }));
    }

    [Test]
    public async Task AssigneeRemovedFromProperty_Refused_NothingWritten()
    {
        var left = await SeedSiteAsync("Fratrådt", PropertyId);
        await BackendConfigurationPnDbContext!.PropertyWorkers
            .Where(x => x.PropertyId == PropertyId && x.WorkerId == left)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));
        var model = Model("office-7");
        model.AssigneeSiteId = left;
        var sut = await FollowUpSutAsync();
        var before = await RowCountsAsync();

        await Assert.ThatAsync(() => sut.CreateFollowUp(model), Throws.TypeOf<ArgumentException>());

        Assert.That(await RowCountsAsync(), Is.EqualTo(before));
    }

    [Test]
    public async Task Replay_WithInvalidCreatorName_ReturnsFirstTask_WritesNothingMore()
    {
        var first = Model("office-8");
        first.AssigneeSiteId = SiteId;
        var firstTask = await (await FollowUpSutAsync()).CreateFollowUp(first);
        var before = await RowCountsAsync();

        var again = Model("office-8");
        again.CreatorName = new string('x', AdhocFollowUp.CreatorNameMaxLength + 1);
        again.AssigneeSiteId = -1;
        var replay = await (await FollowUpSutAsync()).CreateFollowUp(again);

        Assert.That(replay.Id, Is.EqualTo(firstTask.Id));
        Assert.That(await RowCountsAsync(), Is.EqualTo(before));
    }

    /// <summary>Every Adhoc table a follow-up writes, counted on a fresh context.</summary>
    private async Task<(int Tasks, int Assignments, int Logs, int Events, int Pushes)> RowCountsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.AdhocTasks.CountAsync(), await db.AdhocTaskAssignments.CountAsync(),
            await db.AdhocTaskAssignmentLogs.CountAsync(), await db.AdhocTaskEvents.CountAsync(),
            await db.AdhocNotifications.CountAsync());
    }
}
