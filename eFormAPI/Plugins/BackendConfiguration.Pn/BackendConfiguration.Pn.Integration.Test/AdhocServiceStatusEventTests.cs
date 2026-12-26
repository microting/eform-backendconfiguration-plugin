#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SetCompletedRequest = BackendConfiguration.Pn.Grpc.Adhoc.SetCompletedRequest;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.GrpcServices;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// WS-H Task 2: every mutation goes through <see cref="AdhocTransitions"/>, keeps the legacy booleans in sync and
/// writes its <see cref="AdhocTaskEvent"/> (spec §5.2, §14).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceStatusEventTests : TestBaseSetup
{
    private const int Creator = 81001;
    private const int Recipient = 81002;
    private const int Other = 81003;
    private const int LeaderSite = 81004;

    private BackendConfigurationAdhocService _sut = null!;
    private Property _property = null!;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        _sut = AdhocTestKit.CreateSut(db);
        _property = await AdhocTestKit.CreatePropertyAsync(db);
        foreach (var site in new[] { Creator, Recipient, Other, LeaderSite })
        {
            await AdhocTestKit.GrantPropertyAccessAsync(db, _property.Id, site);
        }
    }

    private AdhocTaskCreateModel Model(List<int>? assigned = null, int rule = 0, List<int>? groups = null) => new()
    {
        Title = "Leaking tap",
        Description = "Kitchen",
        PropertyId = _property.Id,
        AssignedWorkerIds = assigned ?? [],
        GroupIds = groups ?? [],
        ExecutionRule = rule,
    };

    /// <summary>Group 55 has a live member (Other) on the property, so a create with it is valid (J5).</summary>
    private BackendConfigurationAdhocService WithGroup55() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!,
        tags: AdhocTestKit.Groups(_property.Id, new Dictionary<int, int[]> { [55] = [Other] }));

    private Task<AdhocTaskModel> AppCreateAsync() =>
        _sut.CreateTask(AdhocTestKit.Worker(Creator), Model([Recipient]));

    private async Task<List<AdhocTaskEvent>> EventsAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == taskId).OrderBy(e => e.Id).ToListAsync();

    private async Task<AdhocTaskEntity> RowAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);

    /// <summary>Asserts that <paramref name="action"/> adds exactly one event of <paramref name="type"/>.</summary>
    private async Task AssertOneEventAsync(int taskId, AdhocEventType type, Func<Task> action)
    {
        var before = (await EventsAsync(taskId)).Count;
        await action();
        var after = await EventsAsync(taskId);
        Assert.That(after, Has.Count.EqualTo(before + 1));
        Assert.That(after[^1].Type, Is.EqualTo(type));
    }

    // --- create ---

    [Test]
    public async Task AppCreate_IsNew()
    {
        var task = await AppCreateAsync();

        var row = await RowAsync(task.Id);
        Assert.That((row.Status, row.Completed, row.Archived), Is.EqualTo((AdhocTaskStatus.New, false, false)));
        Assert.That((await EventsAsync(task.Id)).Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Created }));
    }

    [TestCase(false, AdhocTaskStatus.New, Description = "the tenant rolled back: today's web can complete it")]
    [TestCase(true, AdhocTaskStatus.ToDistribute, Description = "waits for Udsend")]
    public async Task WebCreate_NoRecipients_FollowsTheSwitch(bool toDistribute, AdhocTaskStatus expected)
    {
        await AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, toDistribute);

        var task = await _sut.CreateTask(AdhocTestKit.Owner(), Model());
        var copy = await _sut.CopyTask(AdhocTestKit.Owner(), task.Id, false);

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(expected));
        Assert.That((await RowAsync(copy.Id)).Status, Is.EqualTo(expected), "a copy follows the same rule");
        Assert.That((await EventsAsync(task.Id)).Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Created }),
            "no Dispatched without recipients");
    }

    [Test]
    public async Task WebCreateNoRecipients_SettingMissing_LandsInToDistribute()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!,
            AdhocSettings.WebCreateWithoutRecipientsToDistributeName, null);

        var task = await _sut.CreateTask(AdhocTestKit.Owner(), Model());

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
        Assert.That((await EventsAsync(task.Id)).Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Created }),
            "no Dispatched without recipients");
    }

    [Test]
    public async Task WebCreateNoRecipients_SettingFalse_LandsInNew()
    {
        await AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

        var task = await _sut.CreateTask(AdhocTestKit.Owner(), Model());

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
    }

    [Test]
    public async Task WebCreateNoRecipients_SettingUnparsable_LandsInToDistribute()
    {
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!,
            AdhocSettings.WebCreateWithoutRecipientsToDistributeName, "maybe");

        var task = await _sut.CreateTask(AdhocTestKit.Owner(), Model());

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
    }

    [Test]
    public async Task WebCreate_NoRecipients_SwitchOff_CanBeCompleted()
    {
        var task = await _sut.CreateTask(AdhocTestKit.Owner(), Model());

        var done = await _sut.SetCompleted(AdhocTestKit.Owner(), task.Id, true);

        Assert.That((done.Status, done.Completed), Is.EqualTo((AdhocTaskStatus.Done, true)));
    }

    [Test]
    public async Task WebCreate_WithRecipients_IsNew_WithCreatedAndDispatched()
    {
        var task = await WithGroup55().CreateTask(AdhocTestKit.Owner(), Model([Recipient], groups: [55]));

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        var events = await EventsAsync(task.Id);
        Assert.That(events.Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Dispatched }));
        using var payload = JsonDocument.Parse(events[1].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("addedSites")[0].GetInt32(), Is.EqualTo(Recipient));
        Assert.That(payload.RootElement.GetProperty("addedGroups")[0].GetInt32(), Is.EqualTo(55));
        Assert.That(payload.RootElement.GetProperty("removedSites").GetArrayLength(), Is.Zero);
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskGroupAssignments
            .CountAsync(g => g.AdhocTaskId == task.Id && g.WorkerTagId == 55), Is.EqualTo(1));
    }

    [Test]
    public async Task WebCopy_WithRecipients_WritesCreatedAndDispatched()
    {
        var source = await WithGroup55().CreateTask(AdhocTestKit.Owner(), Model([Recipient], groups: [55]));

        var copy = await _sut.CopyTask(AdhocTestKit.Owner(), source.Id, false);

        var events = await EventsAsync(copy.Id);
        Assert.That(events.Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Dispatched }));
        using var payload = JsonDocument.Parse(events[1].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("addedSites").EnumerateArray().Select(e => e.GetInt32()),
            Is.EqualTo(new[] { Recipient }));
        Assert.That(payload.RootElement.GetProperty("addedGroups").GetArrayLength(), Is.Zero, "group assignments are not copied");
    }

    [Test]
    public async Task WebCreate_Everyone_CountsAsRecipients()
    {
        var task = await _sut.CreateTask(AdhocTestKit.Owner(), Model(rule: 1));

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
    }

    [Test]
    public async Task NewClientCreate_NobodyChosen_IsEveryone_OldClientKeepsItsRule()
    {
        var fromNew = await _sut.CreateTask(AdhocTestKit.Worker(Creator, newClient: true), Model());
        var fromOld = await _sut.CreateTask(AdhocTestKit.Worker(Creator), Model());

        Assert.That(fromNew.ExecutionRule, Is.EqualTo(1));
        Assert.That(fromOld.ExecutionRule, Is.EqualTo(0));
        Assert.That((await RowAsync(fromOld.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
    }

    // --- one event per action ---

    [Test]
    public async Task EveryMutation_WritesExactlyOneEvent()
    {
        var creator = AdhocTestKit.Worker(Creator);
        var owner = AdhocTestKit.Owner();
        var task = await AppCreateAsync();
        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(1), "create");

        var edit = Model([Recipient]);
        edit.Title = "Leaking tap, hot water";
        await AssertOneEventAsync(task.Id, AdhocEventType.Edited, () => _sut.UpdateTask(creator, task.Id, edit));
        await AssertOneEventAsync(task.Id, AdhocEventType.Completed, () => _sut.SetCompleted(creator, task.Id, true));
        await AssertOneEventAsync(task.Id, AdhocEventType.Uncompleted, () => _sut.SetCompleted(creator, task.Id, false));
        await AssertOneEventAsync(task.Id, AdhocEventType.Archived, () => _sut.Archive(creator, task.Id));
        await AssertOneEventAsync(task.Id, AdhocEventType.Restored, () => _sut.Restore(owner, task.Id));
        await AssertOneEventAsync(task.Id, AdhocEventType.Completed, () => _sut.SetCompleted(creator, task.Id, true));
        await AssertOneEventAsync(task.Id, AdhocEventType.Uncompleted, () => _sut.Reopen(creator, task.Id));

        var copy = await _sut.CopyTask(creator, task.Id, false);
        Assert.That((await EventsAsync(copy.Id)).Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Created }), "copy");

        await AssertOneEventAsync(task.Id, AdhocEventType.Deleted, () => _sut.Delete(creator, task.Id));
    }

    [Test]
    public async Task EveryMutation_PhotosAndFolderMoves_WriteExactlyOneEventEach()
    {
        // Photos (WS-G) write PhotoAdded/PhotoRemoved; a folder move (WS-I) writes MovedToFolder - one each, no
        // Edited or Started next to them when the creator acts.
        var db = BackendConfigurationPnDbContext!;
        var core = Substitute.For<Microting.eFormApi.BasePn.Abstractions.IEFormCoreService>();
        core.GetCore().Returns(GetCore());
        var sut = AdhocTestKit.CreateSut(db, core);
        var creator = AdhocTestKit.Worker(Creator);
        var task = await sut.CreateTask(creator, Model([Recipient]));

        var photoId = 0;
        await AssertOneEventAsync(task.Id, AdhocEventType.PhotoAdded,
            async () => photoId = await sut.SavePhoto(creator, task.Id, [1, 2, 3], "image/png"));
        await AssertOneEventAsync(task.Id, AdhocEventType.PhotoRemoved, () => sut.RemovePhoto(creator, task.Id, photoId));

        var folders = new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders.AdhocFolderService(
            db, new AdhocAccessResolver(db));
        var folder = await folders.Create(AdhocTestKit.Owner(), new AdhocFolderCreateModel { Name = "Stald" });
        await AssertOneEventAsync(task.Id, AdhocEventType.MovedToFolder, () => folders.MoveTasks(AdhocTestKit.Owner(),
            new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = folder.Id }));

        // An edit that only drops a photo writes that photo's PhotoRemoved, not an Edited next to it.
        var second = await sut.SavePhoto(creator, task.Id, [4, 5, 6], "image/png");
        var edit = Model([Recipient]);
        edit.PhotoIds = [];
        await AssertOneEventAsync(task.Id, AdhocEventType.PhotoRemoved, () => sut.UpdateTask(creator, task.Id, edit));
        Assert.That(second, Is.Positive);
    }

    [Test]
    public async Task Edit_PayloadNamesTheChangedFields_AndANoChangeSaveWritesNothing()
    {
        var creator = AdhocTestKit.Worker(Creator);
        var task = await AppCreateAsync();

        var unchanged = Model([Recipient]);
        await _sut.UpdateTask(creator, task.Id, unchanged);
        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(1));

        var edit = Model([Recipient, Other]);
        edit.Urgent = true;
        await _sut.UpdateTask(creator, task.Id, edit);

        using var payload = JsonDocument.Parse((await EventsAsync(task.Id))[^1].PayloadJson);
        var fields = payload.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetString()).ToList();
        Assert.That(fields, Is.EquivalentTo(new[] { "urgent", "assignees" }));
    }

    // --- transitions ---

    [Test]
    public async Task Complete_OnToDistribute_IsInvalidTransition()
    {
        await AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, true);
        var task = await _sut.CreateTask(AdhocTestKit.Owner(), Model());

        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() => _sut.SetCompleted(AdhocTestKit.Owner(), task.Id, true));
        Assert.That(ex!.Reason, Is.EqualTo("invalid_transition"));
        var row = await RowAsync(task.Id);
        Assert.That((row.Status, row.Completed, row.CompletedAt), Is.EqualTo((AdhocTaskStatus.ToDistribute, false, (DateTime?)null)));
    }

    [Test]
    public async Task Complete_OnToDistribute_OverGrpc_IsFailedPreconditionInvalidTransition()
    {
        // An old phone's creator row that a web leader sent back to "fordel" (Q13).
        var row = new AdhocTaskEntity
        {
            Title = "Submitted", Description = "", PropertyId = _property.Id, CreatedByWorkerId = Creator,
            Status = AdhocTaskStatus.ToDistribute,
        };
        await row.Create(BackendConfigurationPnDbContext!);

        var actorResolver = Substitute.For<IAdhocActorResolver>();
        actorResolver.ResolveGrpcAsync(Arg.Any<ServerCallContext>()).Returns(AdhocTestKit.Worker(Creator));
        var grpc = new AdhocGrpcService(_sut, actorResolver, new AdhocAccessResolver(BackendConfigurationPnDbContext!),
            AdhocTestKit.LiveSyncGate(BackendConfigurationPnDbContext!), NullLogger<AdhocGrpcService>.Instance);

        var ex = await Assert.ThrowsAsync<RpcException>(() => grpc.SetCompleted(
            new SetCompletedRequest { TaskId = row.Id.ToString(), Completed = true }, new AdhocCallContext()));
        Assert.That((ex!.StatusCode, ex.Status.Detail), Is.EqualTo((StatusCode.FailedPrecondition, "invalid_transition")));
        Assert.That((await RowAsync(row.Id)).Completed, Is.False);
    }

    [Test]
    public async Task Complete_Twice_IsANoOp_WithOneEvent()
    {
        var task = await AppCreateAsync();
        var first = await _sut.SetCompleted(AdhocTestKit.Worker(Recipient), task.Id, true);
        var second = await _sut.SetCompleted(AdhocTestKit.Worker(Creator), task.Id, true);

        Assert.That(second.CompletedByWorkerId, Is.EqualTo(Recipient), "the second call changes nothing");
        Assert.That(second.CompletedAt, Is.EqualTo(first.CompletedAt));
        Assert.That((await EventsAsync(task.Id)).Count(e => e.Type == AdhocEventType.Completed), Is.EqualTo(1));
    }

    [Test]
    public async Task OldClientUncomplete_WithoutTheRight_IsIgnoredWithoutAnEvent_WithTheRightWritesUncompleted()
    {
        // #1582: an old app client that may See but not Uncomplete is accepted and ignored - no state change, no event.
        var task = await AppCreateAsync();
        await _sut.SetCompleted(AdhocTestKit.Worker(Creator), task.Id, true);
        var before = (await EventsAsync(task.Id)).Count;

        var ignored = await _sut.SetCompleted(AdhocTestKit.Worker(Recipient), task.Id, false);

        Assert.That((ignored.Status, ignored.Completed), Is.EqualTo((AdhocTaskStatus.Done, true)));
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.Done));
        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(before));

        await AssertOneEventAsync(task.Id, AdhocEventType.Uncompleted,
            () => _sut.SetCompleted(AdhocTestKit.Worker(Creator), task.Id, false));
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
    }

    /// <summary>Two services on their own contexts (connections), as two concurrent requests would have.</summary>
    private (BackendConfigurationAdhocService A, BackendConfigurationAdhocService B, BackendConfigurationPnDbContext DbA,
        BackendConfigurationPnDbContext DbB) TwoRequests()
    {
        var options = (DbContextOptions<BackendConfigurationPnDbContext>)BackendConfigurationPnDbContext!
            .GetService<IDbContextOptions>();
        var dbA = new BackendConfigurationPnDbContext(options);
        var dbB = new BackendConfigurationPnDbContext(options);
        return (AdhocTestKit.CreateSut(dbA), AdhocTestKit.CreateSut(dbB), dbA, dbB);
    }

    [Test]
    public async Task ConcurrentCompletes_WriteExactlyOneCompletedEvent()
    {
        var task = await AppCreateAsync();
        var (a, b, dbA, dbB) = TwoRequests();
        await using (dbA)
        await using (dbB)
        {
            var results = await Task.WhenAll(
                a.SetCompleted(AdhocTestKit.Worker(Creator), task.Id, true),
                b.SetCompleted(AdhocTestKit.Worker(Recipient), task.Id, true));

            Assert.That(results.All(r => r.Status == AdhocTaskStatus.Done), Is.True);
        }

        Assert.That((await EventsAsync(task.Id)).Count(e => e.Type == AdhocEventType.Completed), Is.EqualTo(1));
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.Done));
    }

    [Test]
    public async Task ConcurrentFirstComments_WriteExactlyOneStartedEvent()
    {
        var task = await _sut.CreateTask(AdhocTestKit.Worker(Creator), Model([Recipient, Other]));
        var (a, b, dbA, dbB) = TwoRequests();
        await using (dbA)
        await using (dbB)
        {
            await Task.WhenAll(
                a.AddComment(AdhocTestKit.Worker(Recipient), task.Id, "On it"),
                b.AddComment(AdhocTestKit.Worker(Other), task.Id, "Me too"));
        }

        Assert.That((await EventsAsync(task.Id)).Count(e => e.Type == AdhocEventType.Started), Is.EqualTo(1));
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.InProgress));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskComments.CountAsync(c => c.AdhocTaskId == task.Id),
            Is.EqualTo(2));
    }

    [Test]
    public async Task Replays_OnATaskArchivedSinceTheFirstCall_ReturnTheOriginalAnswer()
    {
        var db = BackendConfigurationPnDbContext!;
        var core = Substitute.For<Microting.eFormApi.BasePn.Abstractions.IEFormCoreService>();
        core.GetCore().Returns(GetCore());
        var sut = AdhocTestKit.CreateSut(db, core);
        var creator = AdhocTestKit.Worker(Creator);
        var task = await sut.CreateTask(creator, Model([Recipient]));
        var commentKey = Guid.NewGuid().ToString();
        var photoKey = Guid.NewGuid().ToString();
        await sut.AddComment(creator, task.Id, "Before archive", commentKey);
        var photoId = await sut.SavePhoto(creator, task.Id, [1, 2, 3], "image/png", photoKey);
        var removedId = await sut.SavePhoto(creator, task.Id, [4, 5, 6], "image/png");
        await sut.RemovePhoto(creator, task.Id, removedId);
        await sut.Archive(creator, task.Id);

        // The outbox retries all three after the archive: each gets the answer its first call got.
        var comment = await sut.AddComment(creator, task.Id, "Before archive", commentKey);
        var photoAgain = await sut.SavePhoto(creator, task.Id, [1, 2, 3], "image/png", photoKey);
        var removedAgain = await sut.RemovePhoto(creator, task.Id, removedId);

        Assert.That(comment.Comments.Count(c => c.Text == "Before archive"), Is.EqualTo(1));
        Assert.That(photoAgain, Is.EqualTo(photoId));
        Assert.That(removedAgain.Photos.Select(p => p.Id), Does.Not.Contain(removedId));
        // A new comment or photo is still refused.
        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() => sut.AddComment(creator, task.Id, "After"));
        Assert.That(ex!.Reason, Is.EqualTo("invalid_transition"));
    }

    [Test]
    public async Task Archive_OnArchived_IsANoOp()
    {
        var task = await AppCreateAsync();
        await _sut.Archive(AdhocTestKit.Worker(Creator), task.Id);
        var before = await RowAsync(task.Id);

        await _sut.Archive(AdhocTestKit.Worker(Creator), task.Id);

        Assert.That((await RowAsync(task.Id)).ArchivedAt, Is.EqualTo(before.ArchivedAt));
        Assert.That((await EventsAsync(task.Id)).Count(e => e.Type == AdhocEventType.Archived), Is.EqualTo(1));
    }

    [Test]
    public async Task Restore_ArchivedCompleted_IsDone_ArchivedOpen_IsNew()
    {
        var creator = AdhocTestKit.Worker(Creator);
        var done = await AppCreateAsync();
        await _sut.SetCompleted(creator, done.Id, true);
        await _sut.Archive(creator, done.Id);
        var open = await AppCreateAsync();
        await _sut.Archive(creator, open.Id);

        var restoredDone = await _sut.Restore(AdhocTestKit.Owner(), done.Id);
        var restoredOpen = await _sut.Restore(AdhocTestKit.Owner(), open.Id);

        Assert.That((restoredDone.Status, restoredDone.Completed, restoredDone.Archived, restoredDone.ArchivedAt),
            Is.EqualTo((AdhocTaskStatus.Done, true, false, (DateTime?)null)));
        Assert.That(restoredDone.CompletedAt, Is.Not.Null, "Gendan keeps the completion");
        Assert.That((restoredOpen.Status, restoredOpen.Completed, restoredOpen.Archived),
            Is.EqualTo((AdhocTaskStatus.New, false, false)));
    }

    [Test]
    public async Task Restore_ByCreatorNonLeader_IsRefused()
    {
        var task = await AppCreateAsync();
        await _sut.Archive(AdhocTestKit.Worker(Creator), task.Id);
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => _sut.Restore(AdhocTestKit.Worker(Creator), task.Id));
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.Archived));
    }

    [Test]
    public async Task Restore_OnAnOpenTask_IsInvalidTransition()
    {
        var task = await AppCreateAsync();

        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() => _sut.Restore(AdhocTestKit.Owner(), task.Id));
        Assert.That(ex!.Reason, Is.EqualTo("invalid_transition"));
    }

    [Test]
    public async Task Reopen_KeepsTodaysSemantics()
    {
        var creator = AdhocTestKit.Worker(Creator);
        var done = await AppCreateAsync();
        await _sut.SetCompleted(creator, done.Id, true);
        var archived = await AppCreateAsync();
        await _sut.SetCompleted(creator, archived.Id, true);
        await _sut.Archive(creator, archived.Id);

        foreach (var (id, eventType) in new[] { (done.Id, AdhocEventType.Uncompleted), (archived.Id, AdhocEventType.Restored) })
        {
            var reopened = await _sut.Reopen(creator, id);
            Assert.That((reopened.Status, reopened.Completed, reopened.Archived, reopened.CompletedAt, reopened.ArchivedAt,
                    reopened.CompletedByWorkerId, reopened.CompletedByName),
                Is.EqualTo((AdhocTaskStatus.New, false, false, (DateTime?)null, (DateTime?)null, (int?)null, (string?)null)));
            Assert.That((await EventsAsync(id))[^1].Type, Is.EqualTo(eventType));
        }
    }

    // --- completion stamp (D-13) ---

    [Test]
    public async Task WebComplete_WithoutPerformer_CreditsTheLeader()
    {
        var task = await AppCreateAsync();

        var done = await _sut.SetCompleted(AdhocTestKit.Owner(7), task.Id, true);

        var row = await RowAsync(task.Id);
        Assert.That((row.CompletedByKind, row.CompletedByUserId, row.CompletedByWorkerId, row.CompletedByName),
            Is.EqualTo((AdhocActorKind.User, (int?)7, (int?)null, "Owner")));
        Assert.That(done.CompletedByName, Is.EqualTo("Owner"));
        using var payload = JsonDocument.Parse((await EventsAsync(task.Id))[^1].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("performerName").GetString(), Is.EqualTo("Owner"));
    }

    [Test]
    public async Task WebComplete_WithPerformer_CreditsThePerformer()
    {
        var task = await AppCreateAsync();

        await _sut.SetCompleted(AdhocTestKit.Owner(7), task.Id, true, Recipient);

        var row = await RowAsync(task.Id);
        Assert.That((row.CompletedByKind, row.CompletedByWorkerId, row.CompletedByUserId),
            Is.EqualTo((AdhocActorKind.Worker, (int?)Recipient, (int?)null)));
        using var payload = JsonDocument.Parse((await EventsAsync(task.Id))[^1].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("performerSiteId").GetInt32(), Is.EqualTo(Recipient));
    }

    [Test]
    public async Task AppComplete_CreditsTheWorkerSite()
    {
        var task = await AppCreateAsync();

        await _sut.SetCompleted(AdhocTestKit.Worker(Recipient), task.Id, true);

        var row = await RowAsync(task.Id);
        Assert.That((row.CompletedByKind, row.CompletedByWorkerId, row.CompletedByName),
            Is.EqualTo((AdhocActorKind.Worker, (int?)Recipient, $"Worker {Recipient}")));
    }

    // --- auto-start ---

    [Test]
    public async Task FirstCommentByARecipient_StartsTheTask()
    {
        var task = await AppCreateAsync();

        var after = await _sut.AddComment(AdhocTestKit.Worker(Recipient), task.Id, "On it");

        Assert.That(after.Status, Is.EqualTo(AdhocTaskStatus.InProgress));
        Assert.That((await RowAsync(task.Id)).Completed, Is.False);
        Assert.That((await EventsAsync(task.Id)).Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Started }));
    }

    [Test]
    public async Task CommentByTheCreator_DoesNotStart()
    {
        var task = await AppCreateAsync();

        await _sut.AddComment(AdhocTestKit.Worker(Creator), task.Id, "Any news?");

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(1));
    }

    [Test]
    public async Task SecondComment_DoesNotStartAgain()
    {
        var task = await AppCreateAsync();
        await _sut.AddComment(AdhocTestKit.Worker(Recipient), task.Id, "On it");

        await _sut.AddComment(AdhocTestKit.Worker(Recipient), task.Id, "Almost done");

        Assert.That((await EventsAsync(task.Id)).Count(e => e.Type == AdhocEventType.Started), Is.EqualTo(1));
    }

    [Test]
    public async Task Archived_RefusesEditCommentAndPhoto()
    {
        var creator = AdhocTestKit.Worker(Creator);
        var task = await AppCreateAsync();
        await _sut.Archive(creator, task.Id);

        var edit = Model([Recipient]);
        edit.Title = "Changed";
        foreach (var action in new Func<Task>[]
                 {
                     () => _sut.UpdateTask(creator, task.Id, edit),
                     () => _sut.AddComment(creator, task.Id, "Hello"),
                     () => _sut.SavePhoto(creator, task.Id, [1, 2, 3], "image/png"),
                 })
        {
            var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() => action());
            Assert.That(ex!.Reason, Is.EqualTo("invalid_transition"));
        }

        Assert.That((await RowAsync(task.Id)).Title, Is.EqualTo("Leaking tap"));
    }

    [Test]
    public async Task Delete_SetsPurgeAfter30Days_AndWritesDeleted()
    {
        var task = await AppCreateAsync();
        var before = DateTime.UtcNow;

        await _sut.Delete(AdhocTestKit.Worker(Creator), task.Id);

        var row = await RowAsync(task.Id);
        Assert.That(row.PurgeAfter, Is.InRange(before.AddDays(30).AddMinutes(-1), DateTime.UtcNow.AddDays(30).AddMinutes(1)));
        Assert.That((await EventsAsync(task.Id))[^1].Type, Is.EqualTo(AdhocEventType.Deleted));
    }

    [Test]
    public async Task BooleansFollowStatus_OnEveryTransition()
    {
        var creator = AdhocTestKit.Worker(Creator);
        var task = await AppCreateAsync();

        async Task Expect(AdhocTaskStatus status, bool completed, bool archived)
        {
            var row = await RowAsync(task.Id);
            Assert.That((row.Status, row.Completed, row.Archived), Is.EqualTo((status, completed, archived)));
        }

        await _sut.AddComment(AdhocTestKit.Worker(Recipient), task.Id, "On it");
        await Expect(AdhocTaskStatus.InProgress, false, false);
        await _sut.SetCompleted(creator, task.Id, true);
        await Expect(AdhocTaskStatus.Done, true, false);
        await _sut.Archive(creator, task.Id);
        await Expect(AdhocTaskStatus.Archived, true, true);
        await _sut.Restore(AdhocTestKit.Owner(), task.Id);
        await Expect(AdhocTaskStatus.Done, true, false);
        await _sut.SetCompleted(creator, task.Id, false);
        await Expect(AdhocTaskStatus.New, false, false);
        await _sut.Archive(creator, task.Id);
        await Expect(AdhocTaskStatus.Archived, false, true);
        await _sut.Reopen(creator, task.Id);
        await Expect(AdhocTaskStatus.New, false, false);
    }
}
