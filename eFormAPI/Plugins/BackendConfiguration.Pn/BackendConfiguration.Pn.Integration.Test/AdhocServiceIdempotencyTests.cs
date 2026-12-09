#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.GrpcServices;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using AdhocEventType = Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocEventType;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// <c>client_request_id</c> idempotency (spec §10.2, WS-G Task 1): an outbox retry after a lost response must not
/// create a second task, comment or photo; a call without a key keeps today's behaviour.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceIdempotencyTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    // SDK site ids no seeded PropertyWorker row uses.
    private const int Creator = 71001;
    private const int OtherCreator = 71003;
    private const int WebUserA = 71501;
    private const int WebUserB = 71503;

    private static AdhocTaskCreateModel Draft(int propertyId, string? key, List<int>? assigned = null) => new()
    {
        Title = "Fix the leak",
        Description = "Kitchen sink",
        PropertyId = propertyId,
        AssignedWorkerIds = assigned ?? [],
        PhotoIds = [],
        ClientRequestId = key,
    };

    private Task<int> PropertyWithAsync(params int[] siteIds) =>
        AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, siteIds);

    private static IEFormCoreService CoreHelperFor(eFormCore.Core core) => AdhocTestKit.CoreHelperFor(core);

    private static string NewKey() => Guid.NewGuid().ToString();

    // --- CreateTask ---

    [Test]
    public async Task CreateTask_SameClientRequestIdTwice_GivesOneTask()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var key = NewKey();

        var first = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, key, [Creator]));
        var replay = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, key, [Creator]));

        Assert.That(replay.Id, Is.EqualTo(first.Id));
        var db = BackendConfigurationPnDbContext!;
        Assert.That(await db.AdhocTasks.CountAsync(t => t.PropertyId == propertyId), Is.EqualTo(1));
        Assert.That(await db.AdhocTaskAssignmentLogs.CountAsync(l => l.AdhocTaskId == first.Id), Is.EqualTo(1));
        Assert.That(await db.AdhocTaskAssignments.CountAsync(a => a.AdhocTaskId == first.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task CreateTask_SameKeyDifferentCreators_GivesTwoTasks()
    {
        var propertyId = await PropertyWithAsync(Creator, OtherCreator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var key = NewKey();

        var a = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, key));
        var b = await sut.CreateTask(AdhocTestKit.Worker(OtherCreator), Draft(propertyId, key));

        Assert.That(b.Id, Is.Not.EqualTo(a.Id));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(t => t.PropertyId == propertyId),
            Is.EqualTo(2));
    }

    [Test]
    public async Task CreateTask_NoKey_GivesTwoTasks()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

        var a = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null));
        var b = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, ""));

        Assert.That(b.Id, Is.Not.EqualTo(a.Id));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(t => t.PropertyId == propertyId),
            Is.EqualTo(2));
    }

    [Test]
    public async Task CreateTask_ConcurrentReplay_GivesOneTask()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var key = NewKey();
        await using var dbA = CreateFreshBackendConfigurationDbContext();
        await using var dbB = CreateFreshBackendConfigurationDbContext();
        var sutA = AdhocTestKit.CreateSut(dbA);
        var sutB = AdhocTestKit.CreateSut(dbB);

        var results = await Task.WhenAll(
            sutA.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, key, [Creator])),
            sutB.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, key, [Creator])));

        Assert.That(results[1].Id, Is.EqualTo(results[0].Id));
        var db = BackendConfigurationPnDbContext!;
        Assert.That(await db.AdhocTasks.CountAsync(t => t.PropertyId == propertyId), Is.EqualTo(1));
        Assert.That(await db.AdhocTaskAssignmentLogs.CountAsync(l => l.AdhocTaskId == results[0].Id), Is.EqualTo(1));
    }

    [Test]
    public async Task CreateTask_ReplayOfADeletedTask_IsNotFound()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var key = NewKey();
        var created = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, key));
        await sut.Delete(AdhocTestKit.Worker(Creator), created.Id);

        await Assert.ThrowsAsync<AdhocTaskNotFoundException>(() =>
            sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, key)));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(t => t.PropertyId == propertyId),
            Is.EqualTo(1));
    }

    // --- AddComment ---

    [Test]
    public async Task AddComment_SameKeyTwice_GivesOneComment()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null));
        var key = NewKey();

        await sut.AddComment(AdhocTestKit.Worker(Creator), task.Id, "hi", key);
        var replay = await sut.AddComment(AdhocTestKit.Worker(Creator), task.Id, "hi", key);
        await sut.AddComment(AdhocTestKit.Worker(Creator), task.Id, "hi", null);

        Assert.That(replay.Comments, Has.Count.EqualTo(1));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskComments.CountAsync(c => c.AdhocTaskId == task.Id),
            Is.EqualTo(2), "the keyless comment is a new one");
    }

    [Test]
    public async Task AddComment_TouchesTheTask()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null));
        var db = BackendConfigurationPnDbContext!;
        var past = DateTime.UtcNow.AddHours(-1);
        await db.AdhocTasks.Where(t => t.Id == task.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, past));
        var before = await db.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);

        var response = await sut.AddComment(AdhocTestKit.Worker(Creator), task.Id, "hi", NewKey());

        var after = await db.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);
        Assert.That(after.UpdatedAt, Is.GreaterThan(past.AddMinutes(30)));
        Assert.That(response.UpdatedAt, Is.GreaterThan(past.AddMinutes(30)), "the response carries the touch");
        Assert.That(after.EditVersion, Is.EqualTo(before.EditVersion));
        Assert.That(after.Version, Is.EqualTo(before.Version));
    }

    // --- SavePhoto ---

    [Test]
    public async Task SavePhoto_SameKeyTwice_ReturnsTheSamePhotoId_AndStoresOneBlob()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var photos = new FakeAdhocPhotoStorage();
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, CoreHelperFor(await GetCore()), photos);
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null));
        var key = NewKey();
        var bytes = Encoding.UTF8.GetBytes("photo-bytes");

        var first = await sut.SavePhoto(AdhocTestKit.Worker(Creator), task.Id, bytes, "image/jpeg", key);
        var replay = await sut.SavePhoto(AdhocTestKit.Worker(Creator), task.Id, bytes, "image/jpeg", key);

        Assert.That(replay, Is.EqualTo(first));
        Assert.That(photos.PutCount, Is.EqualTo(1));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskPhotos.CountAsync(p => p.AdhocTaskId == task.Id),
            Is.EqualTo(1));
    }

    [Test]
    public async Task SavePhoto_StampsTheUploader_AndWritesPhotoAdded()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, CoreHelperFor(await GetCore()));
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null));
        var key = NewKey();

        var photoId = await sut.SavePhoto(AdhocTestKit.Worker(Creator), task.Id, Encoding.UTF8.GetBytes("x"),
            "image/png", key);

        var db = BackendConfigurationPnDbContext!;
        var photo = await db.AdhocTaskPhotos.AsNoTracking().SingleAsync(p => p.Id == photoId);
        Assert.That(photo.UploadedByWorkerId, Is.EqualTo(Creator));
        Assert.That(photo.UploadedByUserId, Is.Null);
        var evt = await db.AdhocTaskEvents.AsNoTracking().SingleAsync(e => e.AdhocTaskId == task.Id && e.Type == AdhocEventType.PhotoAdded);
        Assert.That(evt.Type, Is.EqualTo(AdhocEventType.PhotoAdded));
        Assert.That(evt.ClientRequestId, Is.EqualTo(key));
        Assert.That(evt.PayloadJson, Is.EqualTo($"{{\"photoId\":{photoId}}}"));
    }

    // --- Replays are bound to the actor (security review) ---

    [Test]
    public async Task CreateTask_SameKeyByAnotherWebUser_IsNotAReplay()
    {
        var propertyId = await PropertyWithAsync();
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var key = NewKey();
        var userA = AdhocTestKit.WebUser(WebUserA, adhocEnable: true);
        var userB = AdhocTestKit.WebUser(WebUserB, adhocEnable: true);

        var first = await sut.CreateTask(userA, Draft(propertyId, key));
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => sut.CreateTask(userB, Draft(propertyId, key)));
        var replay = await sut.CreateTask(userA, Draft(propertyId, key));

        Assert.That(ex!.Message, Does.Contain("already used"), "web users share creator site 0: refused, not replayed");
        Assert.That(replay.Id, Is.EqualTo(first.Id), "a web user's replay is keyed by its user id");
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(t => t.PropertyId == propertyId),
            Is.EqualTo(1));
    }

    [Test]
    public async Task AddComment_SameKeyDifferentWorker_IsANewComment()
    {
        var propertyId = await PropertyWithAsync(Creator, OtherCreator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null, [OtherCreator]));
        var key = NewKey();

        await sut.AddComment(AdhocTestKit.Worker(Creator), task.Id, "mine", key);
        var other = await sut.AddComment(AdhocTestKit.Worker(OtherCreator), task.Id, "theirs", key);

        Assert.That(other.Comments.Select(c => c.Text), Is.EquivalentTo(new[] { "mine", "theirs" }));
    }

    [Test]
    public async Task AddComment_WebUsers_AreKeyedByUserId()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null));
        var key = NewKey();
        var userA = AdhocTestKit.WebUser(WebUserA, adhocEnable: true);
        var userB = AdhocTestKit.WebUser(WebUserB, adhocEnable: true);

        await sut.AddComment(userA, task.Id, "hi", key);
        var replay = await sut.AddComment(userA, task.Id, "hi", key);
        var ex = await Assert.ThrowsAsync<ArgumentException>(() => sut.AddComment(userB, task.Id, "hi", key));

        Assert.That(replay.Comments, Has.Count.EqualTo(1));
        Assert.That(ex!.Message, Does.Contain("already used"));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskComments.CountAsync(c => c.AdhocTaskId == task.Id),
            Is.EqualTo(1));
    }

    [Test]
    public async Task SavePhoto_SameKeyDifferentActor_IsNotAReplay()
    {
        var propertyId = await PropertyWithAsync(Creator, OtherCreator);
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, CoreHelperFor(await GetCore()));
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null, [OtherCreator]));
        var key = NewKey();
        var bytes = Encoding.UTF8.GetBytes("x");

        var mine = await sut.SavePhoto(AdhocTestKit.Worker(Creator), task.Id, bytes, "image/png", key);
        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            sut.SavePhoto(AdhocTestKit.Worker(OtherCreator), task.Id, bytes, "image/png", key));

        Assert.That(ex!.Message, Does.Contain("already used"), "never the other actor's photo id");
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking()
            .Where(p => p.AdhocTaskId == task.Id).Select(p => p.Id).ToListAsync(), Is.EqualTo(new[] { mine }));
    }

    [Test]
    public async Task SavePhoto_WebUser_IsKeyedByUserId()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var photos = new FakeAdhocPhotoStorage();
        var sut = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, CoreHelperFor(await GetCore()), photos);
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator), Draft(propertyId, null));
        var key = NewKey();
        var user = AdhocTestKit.WebUser(WebUserA, adhocEnable: true);

        var first = await sut.SavePhoto(user, task.Id, Encoding.UTF8.GetBytes("x"), "image/png", key);
        var replay = await sut.SavePhoto(user, task.Id, Encoding.UTF8.GetBytes("x"), "image/png", key);

        Assert.That(replay, Is.EqualTo(first));
        Assert.That(photos.PutCount, Is.EqualTo(1));
        var photo = await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking().SingleAsync(p => p.Id == first);
        Assert.That(photo.UploadedByUserId, Is.EqualTo(WebUserA));
        Assert.That(photo.UploadedByWorkerId, Is.Null);
    }

    // --- gRPC ---

    [Test]
    public async Task ClientRequestId_LongerThan64_IsInvalidArgument()
    {
        var propertyId = await PropertyWithAsync(Creator);
        var grpc = AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, Creator);

        var request = new CreateTaskRequest
        {
            Title = "Fix the leak",
            PropertyId = propertyId.ToString(),
            ClientRequestId = new string('k', 65),
        };
        var ex = await Assert.ThrowsAsync<RpcException>(() => grpc.CreateTask(request, Substitute.For<ServerCallContext>()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(t => t.PropertyId == propertyId),
            Is.EqualTo(0));
    }
}
