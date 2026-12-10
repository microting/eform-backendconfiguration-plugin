#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using SdkSite = Microting.eForm.Infrastructure.Data.Entities.Site;
using SdkTag = Microting.eForm.Infrastructure.Data.Entities.Tag;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Udsend / Udsend igen (spec §13.1, decisions J7-J9): POST {id}/dispatch.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceDispatchTests : TestBaseSetup
{
    private const int Team = 7201;
    private const int OtherTeam = 7202;
    private const int LeaderUser = 31;

    private int _property;
    private int _a;
    private int _b;
    private int _c;
    private int _leader;
    private int _departed;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, true);
        await AdhocTestKit.SetDispatchPushAsync(db, true);
        (_a, _b, _c, _leader, _departed) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(),
            AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _a, _b, _c, _leader);
    }

    /// <summary>Team: the leader, B and a member who has left the property (no PropertyWorkers row any more).</summary>
    private BackendConfigurationAdhocService Sut(Microting.eFormApi.BasePn.Abstractions.IEFormCoreService? core = null,
        Dictionary<int, int[]>? groups = null) =>
        AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, core, tags: AdhocTestKit.Groups(_property,
            groups ?? new Dictionary<int, int[]> { [Team] = [_leader, _b, _departed], [OtherTeam] = [_c] }));

    /// <summary>A web leader working on the property: its events carry its site (J18).</summary>
    private Services.BackendConfigurationAdhocService.Access.AdhocActor Leader() =>
        AdhocTestKit.WebUser(LeaderUser, false, _leader);

    private AdhocTaskCreateModel Model(List<int>? assigned = null, List<int>? groups = null) => new()
    {
        Title = "Skift filter",
        PropertyId = _property,
        AssignedWorkerIds = assigned ?? [],
        GroupIds = groups ?? [],
    };

    /// <param name="version">The EditVersion the leader read, as the web panel sends it (0 is checked too, #1599).</param>
    private static AdhocDispatchModel To(List<int>? sites = null, List<int>? groups = null, string? key = null,
        int version = 0) => new()
    {
        SiteIds = sites ?? [],
        GroupIds = groups ?? [],
        ClientRequestId = key,
        ExpectedEditVersion = version,
    };

    private async Task<List<AdhocTaskEvent>> EventsAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == taskId).OrderBy(e => e.Id).ToListAsync();

    private async Task<AdhocTaskEntity> RowAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);

    private async Task<List<AdhocNotification>> PushesAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocNotifications.AsNoTracking()
            .Where(n => n.AdhocTaskId == taskId).OrderBy(n => n.Id).ToListAsync();

    private async Task<AdhocTaskModel> ToDistributeAsync() => await Sut().CreateTask(Leader(), Model());

    [Test]
    public async Task Dispatch_FromToDistribute_IsNew_WithOneDispatchedEvent_AndEditVersionBumped()
    {
        var task = await ToDistributeAsync();
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));

        var result = await Sut().Dispatch(Leader(), task.Id, To([_a]));

        var row = await RowAsync(task.Id);
        Assert.That((row.Status, row.EditVersion, row.ExecutionRule),
            Is.EqualTo((AdhocTaskStatus.New, task.EditVersion + 1, 0)));
        Assert.That((await EventsAsync(task.Id)).Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Dispatched }));
        Assert.That(result.Task.AssignedWorkerIds, Is.EqualTo(new[] { _a }));
    }

    [Test]
    public async Task Redispatch_FromInProgress_StaysInProgress()
    {
        var task = await Sut().CreateTask(Leader(), Model([_a]));
        await Sut().AddComment(AdhocTestKit.Worker(_a), task.Id, "On it");
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.InProgress));

        await Sut().Dispatch(Leader(), task.Id, To([_a, _c]));

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.InProgress));
        Assert.That((await EventsAsync(task.Id))[^1].Type, Is.EqualTo(AdhocEventType.Redispatched));
    }

    [Test]
    public async Task Redispatch_FromDone_IsNew_CompletionCleared()
    {
        var task = await Sut().CreateTask(Leader(), Model([_a]));
        await Sut().SetCompleted(AdhocTestKit.Worker(_a), task.Id, true);

        await Sut().Dispatch(Leader(), task.Id, To([_a]));

        var row = await RowAsync(task.Id);
        Assert.That((row.Status, row.Completed, row.CompletedAt, row.CompletedByWorkerId),
            Is.EqualTo((AdhocTaskStatus.New, false, (DateTime?)null, (int?)null)));
    }

    [Test]
    public async Task Dispatch_OnArchived_IsInvalidTransition()
    {
        var task = await Sut().CreateTask(Leader(), Model([_a]));
        await Sut().Archive(Leader(), task.Id);

        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() =>
            Sut().Dispatch(Leader(), task.Id, To([_a])));
        Assert.That(ex!.Reason, Is.EqualTo(AdhocPreconditionException.InvalidTransition));
    }

    [Test]
    public async Task Dispatch_ByCreatorNonLeader_IsRefused()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_a), Model([_b]));

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Dispatch(AdhocTestKit.Worker(_a), task.Id, To([_c])));
    }

    [Test]
    public async Task Dispatch_NoRecipients_IsRefused()
    {
        var task = await ToDistributeAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => Sut().Dispatch(Leader(), task.Id, To()));
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
    }

    [Test]
    public async Task Dispatch_FullReplace_PayloadHasTheDiff_AndAssignmentLogRow()
    {
        var db = BackendConfigurationPnDbContext!;
        var task = await Sut().CreateTask(Leader(), Model([_a, _b], [Team]));
        var logsBefore = await db.AdhocTaskAssignmentLogs.CountAsync(l => l.AdhocTaskId == task.Id);

        var result = await Sut().Dispatch(Leader(), task.Id, To([_b, _c], [OtherTeam]));

        using var payload = JsonDocument.Parse((await EventsAsync(task.Id))[^1].PayloadJson);
        int[] Ids(string name) => payload.RootElement.GetProperty(name).EnumerateArray().Select(e => e.GetInt32()).ToArray();
        Assert.That(Ids("addedSites"), Is.EqualTo(new[] { _c }));
        Assert.That(Ids("removedSites"), Is.EqualTo(new[] { _a }));
        Assert.That(Ids("addedGroups"), Is.EqualTo(new[] { OtherTeam }));
        Assert.That(Ids("removedGroups"), Is.EqualTo(new[] { Team }));
        Assert.That(result.Task.GroupIds, Is.EqualTo(new[] { OtherTeam }));
        Assert.That(result.Task.AssignedWorkerIds, Is.EquivalentTo(new[] { _b, _c }));
        Assert.That(await db.AdhocTaskAssignmentLogs.CountAsync(l => l.AdhocTaskId == task.Id),
            Is.EqualTo(logsBefore + 1), "old apps keep showing their assignment log");
    }

    [Test]
    public async Task Dispatch_StaleVersion_IsEditConflict()
    {
        var task = await ToDistributeAsync();
        var model = To([_a]);
        model.ExpectedEditVersion = task.EditVersion + 5;

        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() => Sut().Dispatch(Leader(), task.Id, model));
        Assert.That(ex!.Reason, Is.EqualTo(AdhocPreconditionException.EditConflict));
    }

    /// <summary>#1599: a never-dispatched task is at version 0, and the web's 0 is checked like any other version.</summary>
    [Test]
    public async Task Dispatch_ExpectedZero_OnAFreshTask_Applies_ThenASecondZeroIsEditConflict()
    {
        var task = await ToDistributeAsync();
        Assert.That(task.EditVersion, Is.Zero);

        var first = await Sut().Dispatch(Leader(), task.Id, To([_a]));
        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() =>
            Sut().Dispatch(Leader(), task.Id, To([_a, _c])));

        Assert.That(first.Task.EditVersion, Is.EqualTo(1));
        Assert.That(ex!.Reason, Is.EqualTo(AdhocPreconditionException.EditConflict));
        Assert.That((await RowAsync(task.Id)).EditVersion, Is.EqualTo(1));
    }

    [Test]
    public async Task Dispatch_Replay_WithStaleVersion_ReturnsTask_NoSecondEventOrPush()
    {
        var task = await ToDistributeAsync();
        var model = To([_a], key: "dispatch-1");
        model.ExpectedEditVersion = task.EditVersion;

        await Sut().Dispatch(Leader(), task.Id, model);
        var events = (await EventsAsync(task.Id)).Count;
        var pushes = (await PushesAsync(task.Id)).Count;
        var replay = await Sut().Dispatch(Leader(), task.Id, model);

        Assert.That(replay.Task.Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That(replay.Toast.Key, Is.EqualTo(BackendConfigurationAdhocService.ToastDispatchedNoDeadline));
        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(events));
        Assert.That(await PushesAsync(task.Id), Has.Count.EqualTo(pushes));
        Assert.That(pushes, Is.EqualTo(1));
    }

    [Test]
    public async Task Dispatch_KeyOfAnotherLeader_IsRefused()
    {
        var task = await ToDistributeAsync();
        await Sut().Dispatch(Leader(), task.Id, To([_a], key: "dispatch-2"));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Sut().Dispatch(AdhocTestKit.Owner(99), task.Id, To([_b], key: "dispatch-2")));
    }

    [Test]
    public async Task Dispatch_GroupRecipients_AreLiveMembersOnProperty_MinusActor()
    {
        var task = await ToDistributeAsync();

        await Sut().Dispatch(Leader(), task.Id, To(groups: [Team]));

        Assert.That((await PushesAsync(task.Id)).Select(p => (p.Type, p.RecipientSiteId)),
            Is.EqualTo(new[] { (AdhocNotificationType.Assigned, (int?)_b) }),
            "not the leader who dispatched, not the member who left the property");
    }

    [Test]
    public async Task Redispatch_ResentOnlyWhenDeadlineOrCommentChanged()
    {
        var task = await ToDistributeAsync();
        var dispatched = await Sut().Dispatch(Leader(), task.Id, To([_a]));

        var plain = await Sut().Dispatch(Leader(), task.Id, To([_a, _c], version: dispatched.Task.EditVersion));
        var afterPlain = await PushesAsync(task.Id);
        Assert.That(afterPlain.Select(p => (p.Type, p.RecipientSiteId)), Is.EqualTo(new[]
        {
            (AdhocNotificationType.Assigned, (int?)_a),
            (AdhocNotificationType.Assigned, (int?)_c),
        }), "only the added worker is told; the kept one hears nothing");

        var withComment = To([_a, _c], version: plain.Task.EditVersion);
        withComment.Comment = "Husk stigen";
        var commented = await Sut().Dispatch(Leader(), task.Id, withComment);
        var resent = (await PushesAsync(task.Id)).Skip(afterPlain.Count).ToList();
        Assert.That(resent.Select(p => (p.Type, p.RecipientSiteId)), Is.EquivalentTo(new[]
        {
            (AdhocNotificationType.Resent, (int?)_a),
            (AdhocNotificationType.Resent, (int?)_c),
        }));

        var withDeadline = To([_a, _c], version: commented.Task.EditVersion);
        withDeadline.DeadlineDate = new DateOnly(2027, 1, 15);
        await Sut().Dispatch(Leader(), task.Id, withDeadline);
        Assert.That((await PushesAsync(task.Id)).Count, Is.EqualTo(afterPlain.Count + 4));
    }

    [Test]
    public async Task Dispatch_Toast_KeysAndTenantZoneDeadline()
    {
        var core = await GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var site = new SdkSite { Name = "Jane Doe", WorkflowState = Constants.WorkflowStates.Created };
        var tag = new SdkTag { Name = "Teknik", WorkflowState = Constants.WorkflowStates.Created };
        await sdk.Sites.AddAsync(site);
        await sdk.Tags.AddAsync(tag);
        await sdk.SaveChangesAsync();
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, _property, site.Id);
        var sut = Sut(AdhocTestKit.CoreHelperFor(core), new Dictionary<int, int[]> { [tag.Id] = [_b] });

        var task = await sut.CreateTask(Leader(), Model());
        var model = To([site.Id], [tag.Id]);
        model.DeadlineDate = new DateOnly(2027, 1, 15);
        model.DeadlineTimeMinutes = 870;
        var toast = (await sut.Dispatch(Leader(), task.Id, model)).Toast;

        Assert.That((toast.Key, toast.Title, toast.List, toast.Deadline), Is.EqualTo((
            BackendConfigurationAdhocService.ToastDispatched, "Skift filter", "Teknik, Jane Doe",
            "15.01.2027 kl. 14.30")));

        var plain = await sut.CreateTask(Leader(), Model());
        var firstPlain = await sut.Dispatch(Leader(), plain.Id, To([_a]));
        Assert.That(firstPlain.Toast.Key, Is.EqualTo(BackendConfigurationAdhocService.ToastDispatchedNoDeadline));
        Assert.That((await sut.Dispatch(Leader(), plain.Id, To([_a], version: firstPlain.Task.EditVersion))).Toast.Key,
            Is.EqualTo(BackendConfigurationAdhocService.ToastRedispatched));
    }

    [Test]
    public async Task Dispatch_ClearDeadline_RemovesTheDeadline()
    {
        var task = await ToDistributeAsync();
        var first = To([_a]);
        first.DeadlineDate = new DateOnly(2027, 1, 15);
        first.DeadlineTimeMinutes = 870;
        var dispatched = await Sut().Dispatch(Leader(), task.Id, first);

        var clear = To([_a], version: dispatched.Task.EditVersion);
        clear.ClearDeadline = true;
        var result = await Sut().Dispatch(Leader(), task.Id, clear);

        var row = await RowAsync(task.Id);
        Assert.That((row.DeadlineDate, row.DeadlineTimeMinutes, row.Deadline), Is.EqualTo(((DateOnly?)null, (int?)null, (DateTime?)null)));
        Assert.That(result.Task.DeadlineDate, Is.Null);
        Assert.That(result.Toast.Key, Is.EqualTo(BackendConfigurationAdhocService.ToastRedispatched));
        using var payload = JsonDocument.Parse((await EventsAsync(task.Id)).Last().PayloadJson);
        Assert.That(payload.RootElement.GetProperty("deadlineCleared").GetBoolean(), Is.True);
        var events = (await Sut().GetTask(Leader(), task.Id)).Events;
        Assert.That(events.Last().DeadlineCleared, Is.True, "Historik can say the deadline went");
        Assert.That(events.Single(e => e.Type == AdhocEventType.Dispatched).DeadlineCleared, Is.False);
    }

    [Test]
    public async Task Dispatch_NullDeadline_WithoutClear_KeepsTheDeadline()
    {
        var task = await ToDistributeAsync();
        var first = To([_a]);
        first.DeadlineDate = new DateOnly(2027, 1, 15);
        var dispatched = await Sut().Dispatch(Leader(), task.Id, first);

        await Sut().Dispatch(Leader(), task.Id, To([_a], version: dispatched.Task.EditVersion));

        Assert.That((await RowAsync(task.Id)).DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
    }

    [Test]
    public async Task Dispatch_Comment_IsWrittenWithTheLeaderAsAuthor()
    {
        var task = await ToDistributeAsync();
        var model = To([_a]);
        model.Comment = "  Husk stigen  ";

        var result = await Sut().Dispatch(Leader(), task.Id, model);

        var comment = result.Task.Comments.Single();
        Assert.That((comment.Text, comment.AuthorWorkerId, comment.AuthorName),
            Is.EqualTo(("Husk stigen", _leader, "Jane Doe")));
        using var payload = JsonDocument.Parse((await EventsAsync(task.Id))[^1].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("comment").GetString(), Is.EqualTo("Husk stigen"));
    }
}
