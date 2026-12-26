using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.GrpcServices;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using NSubstitute;
using NUnit.Framework;

using AdhocTaskSource = Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskSource;

namespace BackendConfiguration.Pn.Test.GrpcServices;

/// <summary>
/// Pure mapping tests for <see cref="AdhocGrpcService"/>: <see cref="IBackendConfigurationAdhocService"/>,
/// <see cref="IGrpcSiteResolver"/> and <see cref="IAdhocAccessResolver"/> are faked (NSubstitute) behind a real
/// <see cref="AdhocActorResolver"/> (a caller without an e-mail, so its only site is the resolver's), so these
/// exercise only the wire &lt;-&gt; domain-model translation and the RPC
/// status-code mapping for the service's typed exceptions — no DB, no S3.
/// </summary>
[TestFixture]
public class AdhocGrpcServiceMappingTests
{
    private static AdhocGrpcService CreateSut(
        IBackendConfigurationAdhocService adhocService = null,
        IGrpcSiteResolver resolver = null,
        IAdhocAccessResolver accessResolver = null)
    {
        adhocService ??= Substitute.For<IBackendConfigurationAdhocService>();
        resolver ??= Substitute.For<IGrpcSiteResolver>();
        if (accessResolver == null)
        {
            accessResolver = Substitute.For<IAdhocAccessResolver>();
            accessResolver.ResolveAsync(Arg.Any<AdhocActor>(), Arg.Any<System.Threading.CancellationToken>())
                .Returns(ci => NoRoles(ci.Arg<AdhocActor>()));
        }

        var actorResolver = new AdhocActorResolver(Substitute.For<IUserService>(), Substitute.For<IEFormCoreService>(),
            resolver, null, Substitute.For<IHttpContextAccessor>(), NullLogger<AdhocActorResolver>.Instance, null);
        return new AdhocGrpcService(adhocService, actorResolver, accessResolver,
            Substitute.For<BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync.IAdhocLiveSyncGate>(),
            NullLogger<AdhocGrpcService>.Instance);
    }

    private static AdhocAccess NoRoles(AdhocActor actor, params int[] leaderPropertyIds) =>
        new(actor, false, new HashSet<int>(), leaderPropertyIds.ToHashSet(), new Dictionary<int, IReadOnlyList<int>>());

    /// <summary>Matches the actor of a caller on SDK site 7 (an old client: no version header).</summary>
    private static AdhocActor Site7() =>
        Arg.Is<AdhocActor>(a => a.PrimarySiteId == 7 && a.Channel == Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocChannel.App);

    /// <summary>A SUT whose caller resolves to SDK site 7, with the faked service and resolver for stubbing and asserting.</summary>
    private static (AdhocGrpcService Sut, IBackendConfigurationAdhocService Service, IGrpcSiteResolver Resolver) NewSut()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        adhocService.SeenTaskIds(Arg.Any<AdhocActor>(), Arg.Any<IReadOnlyCollection<int>>())
            .Returns(new HashSet<int>());
        return (CreateSut(adhocService, resolver), adhocService, resolver);
    }

    private static AdhocTaskModel SampleTask(int id = 42) => new()
    {
        Id = id,
        CreatedByWorkerId = 7,
        CreatedAt = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc),
        Title = "Fix the leak",
        Description = "Kitchen sink",
        Urgent = true,
        PropertyId = 10,
        AreaId = 3,
        TagIds = [1, 2],
        Photos = [new AdhocTaskPhotoModel { Id = 99, ContentType = "image/jpeg" }],
        VisibleReminder = true,
        DeadlineReminder = false,
        DeadlineReminderRepeat = 1,
        VisibleReminderTimeMinutes = 480,
        DeadlineReminderTimeMinutes = 600,
        ExecutionRule = 1,
        AssignedWorkerIds = [7, 8],
        Completed = false,
        Archived = false,
        Comments = [new AdhocCommentModel { AuthorWorkerId = 7, CreatedAt = new DateTime(2026, 6, 1, 11, 0, 0, DateTimeKind.Utc), Text = "hi" }]
    };

    // ---- worker resolution ----

    [Test]
    public async Task ListTasks_NoResolvableWorker_ThrowsUnauthenticated()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(0);
        var sut = CreateSut(resolver: resolver);

        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.ListTasks(new ListTasksRequest(), Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.Unauthenticated));
    }

    [Test]
    public async Task GetCurrentWorker_MapsWorkerIdDisplayNameAndPropertyIds()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        resolver.GetDisplayNameAsync(7).Returns("Alice's Phone");
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListProperties(Site7()).Returns([
            new AdhocPropertyModel { Id = 10, Name = "Prop A" },
            new AdhocPropertyModel { Id = 12, Name = "Prop B" }
        ]);

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.GetCurrentWorker(new GetCurrentWorkerRequest(), Substitute.For<ServerCallContext>());

        Assert.That(response.WorkerId, Is.EqualTo("7"));
        Assert.That(response.DisplayName, Is.EqualTo("Alice's Phone"));
        Assert.That(response.PropertyIds, Is.EquivalentTo(new[] { "10", "12" }));
    }

    // ---- ListTasks ----

    [Test]
    public async Task ListTasks_MapsScopeAndPropertyId_ForwardsToService()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListTasks(Site7(), TaskScopeFilter.Mine, 10).Returns([SampleTask()]);

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.ListTasks(
            new ListTasksRequest { Scope = TaskScope.Mine, PropertyId = "10" },
            Substitute.For<ServerCallContext>());

        Assert.That(response.Tasks, Has.Count.EqualTo(1));
        Assert.That(response.Tasks[0].Id, Is.EqualTo("42"));
    }

    [Test]
    public async Task ListTasks_UnspecifiedScope_MapsToAll_EmptyPropertyId_MapsToNull()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListTasks(Site7(), TaskScopeFilter.All, null).Returns([]);

        var sut = CreateSut(adhocService, resolver);
        await sut.ListTasks(new ListTasksRequest { PropertyId = "" }, Substitute.For<ServerCallContext>());

        await adhocService.Received(1).ListTasks(Site7(), TaskScopeFilter.All, null);
    }

    [TestCase(TaskScope.Everyone, TaskScopeFilter.Everyone)]
    [TestCase(TaskScope.Completed, TaskScopeFilter.Completed)]
    [TestCase(TaskScope.CreatedByMe, TaskScopeFilter.CreatedByMe)]
    public async Task ListTasks_MapsEveryScopeValue(TaskScope wire, TaskScopeFilter expected)
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListTasks(Site7(), expected, null).Returns([]);

        var sut = CreateSut(adhocService, resolver);
        await sut.ListTasks(new ListTasksRequest { Scope = wire }, Substitute.For<ServerCallContext>());

        await adhocService.Received(1).ListTasks(Site7(), expected, null);
    }

    // ---- GetTask / exception mapping ----

    [Test]
    public async Task GetTask_MapsFullTaskShape_IncludingUtcTimestamps()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var model = SampleTask();
        model.VisibleFrom = new DateTime(2026, 6, 2, 8, 0, 0, DateTimeKind.Unspecified);
        adhocService.GetTask(Site7(), 42).Returns(model);

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Substitute.For<ServerCallContext>());

        var task = response.Task;
        Assert.That(task.Id, Is.EqualTo("42"));
        Assert.That(task.CreatedBy, Is.EqualTo("7"));
        Assert.That(task.PropertyId, Is.EqualTo("10"));
        Assert.That(task.AreaId, Is.EqualTo("3"));
        Assert.That(task.TagIds, Is.EquivalentTo(new[] { "1", "2" }));
        Assert.That(task.AssignedWorkerIds, Is.EquivalentTo(new[] { "7", "8" }));
        Assert.That(task.Photos, Has.Count.EqualTo(1));
        Assert.That(task.Photos[0].Id, Is.EqualTo("99"));
        Assert.That(task.Comments, Has.Count.EqualTo(1));
        Assert.That(task.DeadlineReminderRepeat, Is.EqualTo(ReminderRepeat.Weekdays));
        Assert.That(task.ExecutionRule, Is.EqualTo(ExecutionRule.Everyone));
        Assert.That(task.CreatedAt, Is.EqualTo(Timestamp.FromDateTime(model.CreatedAt)));
        Assert.That(task.VisibleFrom, Is.EqualTo(
            Timestamp.FromDateTime(DateTime.SpecifyKind(model.VisibleFrom.Value, DateTimeKind.Utc))));
        // Unset optional timestamps stay null on the wire.
        Assert.That(task.Deadline, Is.Null);
        Assert.That(task.CompletedAt, Is.Null);
        Assert.That(task.ArchivedAt, Is.Null);
    }

    [Test]
    public async Task MapTask_MapsGroupIds()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var model = SampleTask();
        model.GroupIds = [55, 56];
        adhocService.GetTask(Site7(), 42).Returns(model);

        var response = await CreateSut(adhocService, resolver)
            .GetTask(new GetTaskRequest { TaskId = "42" }, Substitute.For<ServerCallContext>());

        Assert.That(response.Task.GroupIds, Is.EqualTo(new[] { "55", "56" }));
    }

    [Test]
    public async Task Reassign_MapsRequestToTheService()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.Reassign(Site7(), 42, Arg.Any<AdhocReassignModel>()).Returns(SampleTask());
        var request = new ReassignRequest { TaskId = "42", ClientRequestId = "key-1" };
        request.SiteIds.AddRange(["8", "x", "9"]);
        request.GroupIds.Add("55");

        var response = await CreateSut(adhocService, resolver).Reassign(request, Substitute.For<ServerCallContext>());

        Assert.That(response.Task.Id, Is.EqualTo("42"));
        await adhocService.Received(1).Reassign(Site7(), 42, Arg.Is<AdhocReassignModel>(m =>
            m.SiteIds.SequenceEqual(new[] { 8, 9 }) && m.GroupIds.SequenceEqual(new[] { 55 })
            && m.ClientRequestId == "key-1"));
    }

    /// <summary>Phase 6: AdhocTask.source (39) is the AdhocTaskSource number, asap (40) the "Snarest" flag.</summary>
    [TestCase(AdhocTaskSource.Control, true, 4)]
    [TestCase(AdhocTaskSource.Web, false, 2)]
    public async Task GetTask_MapsSourceAndAsap(
        AdhocTaskSource source, bool asap, int wire)
    {
        var (sut, adhocService, _) = NewSut();
        var model = SampleTask();
        model.Source = source;
        model.Asap = asap;
        adhocService.GetTask(Site7(), 42).Returns(model);

        var task = (await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Substitute.For<ServerCallContext>())).Task;

        Assert.That((task.Source, task.Asap), Is.EqualTo((wire, asap)));
    }

    [Test]
    public async Task GetTask_NotFound_MapsToRpcNotFound()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.GetTask(Site7(), 42)
            .Returns<AdhocTaskModel>(_ => throw new AdhocTaskNotFoundException(42));

        var sut = CreateSut(adhocService, resolver);
        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    [Test]
    public async Task GetTask_Unauthorized_MapsToRpcPermissionDenied()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.GetTask(Site7(), 42)
            .Returns<AdhocTaskModel>(_ => throw new AdhocTaskUnauthorizedException("no access"));

        var sut = CreateSut(adhocService, resolver);
        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.PermissionDenied));
    }

    [Test]
    public async Task GetTask_NonNumericTaskId_ThrowsInvalidArgument()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);

        var sut = CreateSut(resolver: resolver);
        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.GetTask(new GetTaskRequest { TaskId = "not-a-number" }, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
    }

    // ---- CreateTask / UpdateTask model mapping ----

    [Test]
    public async Task CreateTask_MapsRequestIntoCreateModel()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        AdhocTaskCreateModel captured = null;
        adhocService.CreateTask(Site7(), Arg.Do<AdhocTaskCreateModel>(m => captured = m)).Returns(SampleTask());

        var request = new CreateTaskRequest
        {
            Title = "Title",
            Description = "Desc",
            Urgent = true,
            PropertyId = "10",
            AreaId = "3",
            ExecutionRule = ExecutionRule.Everyone,
            DeadlineReminderRepeat = ReminderRepeat.Weekdays,
            VisibleReminderMinutes = 100,
            DeadlineReminderMinutes = 200
        };
        request.TagIds.AddRange(["1", "2", "not-a-number"]);
        request.AssignedWorkerIds.AddRange(["7", "8"]);

        var sut = CreateSut(adhocService, resolver);
        await sut.CreateTask(request, Substitute.For<ServerCallContext>());

        Assert.That(captured, Is.Not.Null);
        Assert.That(captured.Title, Is.EqualTo("Title"));
        Assert.That(captured.PropertyId, Is.EqualTo(10));
        Assert.That(captured.AreaId, Is.EqualTo(3));
        // Non-numeric ids in a repeated field are skipped, not all-or-nothing.
        Assert.That(captured.TagIds, Is.EquivalentTo(new[] { 1, 2 }));
        Assert.That(captured.AssignedWorkerIds, Is.EquivalentTo(new[] { 7, 8 }));
        Assert.That(captured.ExecutionRule, Is.EqualTo(1));
        Assert.That(captured.DeadlineReminderRepeat, Is.EqualTo(1));
        Assert.That(captured.VisibleFrom, Is.Null);
        Assert.That(captured.Deadline, Is.Null);
    }

    [Test]
    public async Task UpdateTask_ParsesIdAndForwardsModel()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.UpdateTask(Site7(), 42, Arg.Any<AdhocTaskCreateModel>()).Returns(SampleTask());

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.UpdateTask(
            new UpdateTaskRequest { Id = "42", PropertyId = "10" },
            Substitute.For<ServerCallContext>());

        Assert.That(response.Task.Id, Is.EqualTo("42"));
        await adhocService.Received(1).UpdateTask(Site7(), 42, Arg.Any<AdhocTaskCreateModel>());
    }

    // ---- lifecycle RPCs ----

    [Test]
    public async Task SetCompleted_ForwardsCompletedFlag()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.SetCompleted(Site7(), 42, true).Returns(SampleTask());

        var sut = CreateSut(adhocService, resolver);
        await sut.SetCompleted(
            new SetCompletedRequest { TaskId = "42", Completed = true },
            Substitute.For<ServerCallContext>());

        await adhocService.Received(1).SetCompleted(Site7(), 42, true);
    }

    [Test]
    public async Task Delete_ReturnsEmptyResponse_AndForwardsToService()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.Delete(new DeleteRequest { TaskId = "42" }, Substitute.For<ServerCallContext>());

        Assert.That(response, Is.Not.Null);
        await adhocService.Received(1).Delete(Site7(), 42);
    }

    [Test]
    public async Task Delete_NotFound_MapsToRpcNotFound()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.Delete(Site7(), 42).Returns(_ => throw new AdhocTaskNotFoundException(42));

        var sut = CreateSut(adhocService, resolver);
        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.Delete(new DeleteRequest { TaskId = "42" }, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    // ---- reference data ----

    [Test]
    public async Task ListProperties_MapsToPropertyRef()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListProperties(Site7()).Returns([new AdhocPropertyModel { Id = 10, Name = "Prop A" }]);

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.ListProperties(new ListAdhocPropertiesRequest(), Substitute.For<ServerCallContext>());

        Assert.That(response.Properties, Has.Count.EqualTo(1));
        Assert.That(response.Properties[0].Id, Is.EqualTo("10"));
        Assert.That(response.Properties[0].Name, Is.EqualTo("Prop A"));
    }

    [Test]
    public async Task ListAreas_Unauthorized_MapsToRpcPermissionDenied()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListAreas(Site7(), 10)
            .Returns<List<AdhocAreaModel>>(_ => throw new AdhocTaskUnauthorizedException("no access"));

        var sut = CreateSut(adhocService, resolver);
        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.ListAreas(new ListAreasRequest { PropertyId = "10" }, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.PermissionDenied));
    }

    [Test]
    public async Task ListWorkers_MapsToWorkerRef()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListWorkers(Site7(), 10)
            .Returns([new AdhocWorkerModel { WorkerId = 8, DisplayName = "Bob" }]);

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.ListWorkers(new ListWorkersRequest { PropertyId = "10" }, Substitute.For<ServerCallContext>());

        Assert.That(response.Workers, Has.Count.EqualTo(1));
        Assert.That(response.Workers[0].Id, Is.EqualTo("8"));
        Assert.That(response.Workers[0].DisplayName, Is.EqualTo("Bob"));
    }

    // ---- tags ----

    [Test]
    public async Task ListTags_MapsIsUserTag()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.ListTags(Site7()).Returns([
            new AdhocTagModel { Id = 1, Name = "Global", IsUserTag = false },
            new AdhocTagModel { Id = 2, Name = "Mine", IsUserTag = true }
        ]);

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.ListTags(new ListTagsRequest(), Substitute.For<ServerCallContext>());

        Assert.That(response.Tags, Has.Count.EqualTo(2));
        Assert.That(response.Tags[0].IsUserTag, Is.False);
        Assert.That(response.Tags[1].IsUserTag, Is.True);
    }

    [Test]
    public async Task CreateTag_EmptyName_MapsToRpcInvalidArgument()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.CreateTag(Site7(), "")
            .Returns<AdhocTagModel>(_ => throw new ArgumentException("Tag name must not be empty.", "name"));

        var sut = CreateSut(adhocService, resolver);
        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.CreateTag(new CreateTagRequest { Name = "" }, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
    }

    [Test]
    public async Task RenameTag_NotFound_MapsToRpcNotFound()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.RenameTag(Site7(), 99, "New")
            .Returns<AdhocTagModel>(_ => throw new AdhocTagNotFoundException(99));

        var sut = CreateSut(adhocService, resolver);
        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.RenameTag(new RenameTagRequest { Id = "99", Name = "New" }, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    [Test]
    public async Task DeleteTag_ForwardsToService()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();

        var sut = CreateSut(adhocService, resolver);
        await sut.DeleteTag(new DeleteTagRequest { Id = "5" }, Substitute.For<ServerCallContext>());

        await adhocService.Received(1).DeleteTag(Site7(), 5);
    }

    // ---- photos ----

    [Test]
    public async Task UploadPhoto_StreamNotStartingWithMeta_ThrowsInvalidArgument()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var sut = CreateSut(resolver: resolver);

        var reader = new FakeAsyncStreamReader<UploadPhotoChunk>([
            new UploadPhotoChunk { Chunk = ByteString.CopyFrom([1, 2, 3]) }
        ]);

        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.UploadPhoto(reader, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
    }

    [Test]
    public async Task UploadPhoto_EmptyStream_ThrowsInvalidArgument()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var sut = CreateSut(resolver: resolver);

        var reader = new FakeAsyncStreamReader<UploadPhotoChunk>([]);

        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.UploadPhoto(reader, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
    }

    [Test]
    public async Task UploadPhoto_AssemblesChunksAndForwardsToSavePhoto()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.SavePhoto(Site7(), 42, Arg.Any<byte[]>(), "image/jpeg").Returns(101);

        var reader = new FakeAsyncStreamReader<UploadPhotoChunk>([
            new UploadPhotoChunk { Meta = new UploadPhotoMeta { TaskId = "42", ContentType = "image/jpeg" } },
            new UploadPhotoChunk { Chunk = ByteString.CopyFrom([1, 2, 3]) },
            new UploadPhotoChunk { Chunk = ByteString.CopyFrom([4, 5]) }
        ]);

        var sut = CreateSut(adhocService, resolver);
        var response = await sut.UploadPhoto(reader, Substitute.For<ServerCallContext>());

        Assert.That(response.PhotoId, Is.EqualTo("101"));
        await adhocService.Received(1).SavePhoto(Site7(), 42,
            Arg.Is<byte[]>(b => b.Length == 5 && b[0] == 1 && b[4] == 5), "image/jpeg");
    }

    [Test]
    public async Task GetPhoto_WritesMetaThenChunks()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var bytes = new byte[] { 9, 8, 7 };
        adhocService.GetPhoto(Site7(), 101).Returns((new System.IO.MemoryStream(bytes), "image/png"));

        var sut = CreateSut(adhocService, resolver);
        var writer = new FakeServerStreamWriter<PhotoChunk>();

        await sut.GetPhoto(new GetPhotoRequest { PhotoId = "101" }, writer, Substitute.For<ServerCallContext>());

        Assert.That(writer.Written, Has.Count.EqualTo(2));
        Assert.That(writer.Written[0].KindCase, Is.EqualTo(PhotoChunk.KindOneofCase.Meta));
        Assert.That(writer.Written[0].Meta.ContentType, Is.EqualTo("image/png"));
        Assert.That(writer.Written[1].KindCase, Is.EqualTo(PhotoChunk.KindOneofCase.Chunk));
        Assert.That(writer.Written[1].Chunk.ToByteArray(), Is.EqualTo(bytes));
    }

    [Test]
    public async Task GetPhoto_NotFound_MapsToRpcNotFound()
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.GetPhoto(Site7(), 101)
            .Returns<(System.IO.Stream Content, string ContentType)>(_ => throw new AdhocTaskPhotoNotFoundException(101));

        var sut = CreateSut(adhocService, resolver);
        var writer = new FakeServerStreamWriter<PhotoChunk>();

        var ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await sut.GetPhoto(new GetPhotoRequest { PhotoId = "101" }, writer, Substitute.For<ServerCallContext>()));
        Assert.That(ex.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    // ---- M6 contract (spec §17.2, #1569): new fields at defaults ----

    private static ServerCallContext Ctx() => Substitute.For<ServerCallContext>();

    // ---- MarkSeen and seen_by_me (WS-K) ----

    [Test]
    public async Task MarkSeen_ForwardsTheId_AndAnswersEmpty()
    {
        var (sut, adhocService, _) = NewSut();

        var response = await sut.MarkSeen(new MarkSeenRequest { TaskId = "42" }, Ctx());

        await adhocService.Received(1).MarkSeen(Site7(), 42);
        Assert.That(response, Is.EqualTo(new MarkSeenResponse()));
    }

    [Test]
    public async Task MarkSeen_Unauthorized_MapsToNotFound()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.MarkSeen(Site7(), 42).Returns(_ => throw new AdhocTaskUnauthorizedException("refused"));

        var ex = await Assert.ThrowsAsync<RpcException>(() => sut.MarkSeen(new MarkSeenRequest { TaskId = "42" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    [Test]
    public async Task MarkSeen_TaskNotFound_MapsToNotFound()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.MarkSeen(Site7(), 42).Returns(_ => throw new AdhocTaskNotFoundException(42));

        var ex = await Assert.ThrowsAsync<RpcException>(() => sut.MarkSeen(new MarkSeenRequest { TaskId = "42" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    [Test]
    public async Task MarkSeen_BadId_IsInvalidArgument_AndDoesNotReachTheService()
    {
        var (sut, adhocService, _) = NewSut();

        var ex = await Assert.ThrowsAsync<RpcException>(() => sut.MarkSeen(new MarkSeenRequest { TaskId = "abc" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
        await adhocService.DidNotReceive().MarkSeen(Arg.Any<AdhocActor>(), Arg.Any<int>());
    }

    // ---- ListGroups (WS-K K7) ----

    [Test]
    public async Task ListGroups_MapsIdsNamesAndMembers_InServiceOrder()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.ListGroups(Site7(), 10).Returns([
            new AdhocGroupModel { Id = 7, Name = "Teknik", MemberSiteIds = [3, 5] },
            new AdhocGroupModel { Id = 2, Name = "Øst", MemberSiteIds = [] },
        ]);

        var response = await sut.ListGroups(new ListGroupsRequest { PropertyId = "10" }, Ctx());

        Assert.That(response.Groups.Select(g => g.Id), Is.EqualTo(new[] { "7", "2" }));
        Assert.That(response.Groups.Select(g => g.Name), Is.EqualTo(new[] { "Teknik", "Øst" }));
        Assert.That(response.Groups[0].MemberSiteIds, Is.EqualTo(new[] { "3", "5" }));
        Assert.That(response.Groups[1].MemberSiteIds, Is.Empty);
    }

    [Test]
    public async Task ListGroups_BadPropertyId_IsInvalidArgument()
    {
        var (sut, adhocService, _) = NewSut();

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.ListGroups(new ListGroupsRequest { PropertyId = "x" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
        await adhocService.DidNotReceive().ListGroups(Arg.Any<AdhocActor>(), Arg.Any<int>());
    }

    [Test]
    public async Task ListGroups_Unauthorized_IsPermissionDenied()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.ListGroups(Site7(), 10)
            .Returns<List<AdhocGroupModel>>(_ => throw new AdhocTaskUnauthorizedException("refused"));

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.ListGroups(new ListGroupsRequest { PropertyId = "10" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.PermissionDenied));
    }

    // ---- GetCreatePolicy (WS-K K6) ----

    [Test]
    public async Task GetCreatePolicy_MapsTheModel()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.GetCreatePolicy(Site7(), 10)
            .Returns(new AdhocCreatePolicyModel { Locked = true, IsLeader = true, Reason = "submit_only" });

        var policy = await sut.GetCreatePolicy(new GetCreatePolicyRequest { PropertyId = "10" }, Ctx());

        Assert.That((policy.Locked, policy.IsLeader, policy.Reason), Is.EqualTo((true, true, "submit_only")));
    }

    [Test]
    public async Task GetCreatePolicy_BadPropertyId_IsInvalidArgument()
    {
        var (sut, adhocService, _) = NewSut();

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.GetCreatePolicy(new GetCreatePolicyRequest { PropertyId = "" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
        await adhocService.DidNotReceive().GetCreatePolicy(Arg.Any<AdhocActor>(), Arg.Any<int>());
    }

    [Test]
    public async Task GetCreatePolicy_Unauthorized_IsPermissionDenied()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.GetCreatePolicy(Site7(), 10)
            .Returns<AdhocCreatePolicyModel>(_ => throw new AdhocTaskUnauthorizedException("refused"));

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.GetCreatePolicy(new GetCreatePolicyRequest { PropertyId = "10" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.PermissionDenied));
    }

    [Test]
    public async Task ListTasks_SeenByMe_ComesFromOneSeenTaskIdsCall()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.ListTasks(Site7(), TaskScopeFilter.All, null).Returns([SampleTask(1), SampleTask(2)]);
        adhocService.SeenTaskIds(Site7(), Arg.Any<IReadOnlyCollection<int>>()).Returns(new HashSet<int> { 1 });

        var response = await sut.ListTasks(new ListTasksRequest(), Ctx());

        Assert.That(response.Tasks.Select(t => t.SeenByMe), Is.EqualTo(new[] { true, false }));
        await adhocService.Received(1).SeenTaskIds(Site7(),
            Arg.Is<IReadOnlyCollection<int>>(ids => ids.OrderBy(i => i).SequenceEqual(new[] { 1, 2 })));
    }

    [Test]
    public async Task GetTask_SeenByMe_IsMapped()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.GetTask(Site7(), 42).Returns(SampleTask());
        adhocService.SeenTaskIds(Site7(), Arg.Any<IReadOnlyCollection<int>>()).Returns(new HashSet<int> { 42 });

        var task = (await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Ctx())).Task;

        Assert.That(task.SeenByMe, Is.True);
    }

    [Test]
    public async Task RemovePhoto_MapsIdsAndReturnsTheTask()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.RemovePhoto(Site7(), 42, 99).Returns(SampleTask());

        var response = await sut.RemovePhoto(new RemoveTaskPhotoRequest { TaskId = "42", PhotoId = "99" }, Ctx());

        await adhocService.Received(1).RemovePhoto(Site7(), 42, 99);
        Assert.That(response.Task.Id, Is.EqualTo("42"));
    }

    [Test]
    public async Task RemovePhoto_PhotoNotFound_MapsToRpcNotFound()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.RemovePhoto(Site7(), 42, 99).Returns<AdhocTaskModel>(_ => throw new AdhocTaskPhotoNotFoundException(99));

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.RemovePhoto(new RemoveTaskPhotoRequest { TaskId = "42", PhotoId = "99" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.NotFound));
    }

    [Test]
    public async Task MapTask_MapsTheS1Fields_AndLeavesEventsGroupsSeenAtDefault()
    {
        var (sut, adhocService, _) = NewSut();
        var model = SampleTask();
        model.CreatedByName = "Jane Doe";
        model.CompletedByName = "John Doe";
        model.EditVersion = 3;
        model.DeadlineDate = new DateOnly(2027, 1, 15);
        model.DeadlineTimeMinutes = 870;
        model.FolderId = 4;
        model.UpdatedAt = new DateTime(2026, 12, 8, 9, 30, 0, DateTimeKind.Utc);
        model.Comments[0].AuthorName = "Jane Doe";
        adhocService.GetTask(Site7(), 42).Returns(model);

        var task = (await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Ctx())).Task;

        Assert.That(task.CreatedByName, Is.EqualTo("Jane Doe"));
        Assert.That(task.CompletedByName, Is.EqualTo("John Doe"));
        Assert.That(task.EditVersion, Is.EqualTo(3));
        Assert.That(task.DeadlineDate, Is.EqualTo("2027-01-15"));
        Assert.That(task.HasDeadlineTimeMinutes, Is.True);
        Assert.That(task.DeadlineTimeMinutes, Is.EqualTo(870));
        Assert.That(task.FolderId, Is.EqualTo("4"));
        Assert.That(task.UpdatedAt, Is.EqualTo(Timestamp.FromDateTime(model.UpdatedAt)));
        Assert.That(task.Comments[0].AuthorName, Is.EqualTo("Jane Doe"));
        Assert.That(task.GroupIds, Is.Empty);
        Assert.That(task.Events, Is.Empty);
        Assert.That(task.SeenByMe, Is.False);
    }

    [TestCase(Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskStatus.ToDistribute, AdhocStatus.ToDistribute)]
    [TestCase(Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskStatus.New, AdhocStatus.New)]
    [TestCase(Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskStatus.InProgress, AdhocStatus.InProgress)]
    [TestCase(Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskStatus.Done, AdhocStatus.Done)]
    [TestCase(Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskStatus.Archived, AdhocStatus.Archived)]
    public async Task MapTask_MapsStatus(Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocTaskStatus status, AdhocStatus wire)
    {
        var (sut, adhocService, _) = NewSut();
        var model = SampleTask();
        model.Status = status;
        adhocService.GetTask(Site7(), 42).Returns(model);

        var task = (await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Ctx())).Task;

        Assert.That(task.Status, Is.EqualTo(wire));
    }

    [Test]
    public async Task MapTask_MapsEvents()
    {
        var (sut, adhocService, _) = NewSut();
        var model = SampleTask();
        var at = new DateTime(2027, 1, 15, 9, 30, 0, DateTimeKind.Utc);
        model.Events =
        [
            new AdhocEventModel
            {
                Id = 0, Type = Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocEventType.Created,
                ActorName = "Jane Doe", OccurredAt = at, Synthesized = true,
            },
            new AdhocEventModel
            {
                Id = 12, Type = Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocEventType.Redispatched,
                ActorSiteId = 7, ActorName = "John Doe", OccurredAt = at, AddedSiteIds = [8], RemovedSiteIds = [9],
                AddedGroupIds = [3], RemovedGroupIds = [4], Comment = "Please hurry",
            },
        ];
        adhocService.GetTask(Site7(), 42).Returns(model);

        var events = (await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Ctx())).Task.Events;

        Assert.That((events[0].Id, events[0].Type, events[0].ActorId, events[0].ActorName, events[0].Text),
            Is.EqualTo(("", AdhocEventType.Created, "", "Jane Doe", "")));
        Assert.That((events[1].Id, events[1].Type, events[1].ActorId, events[1].Text),
            Is.EqualTo(("12", AdhocEventType.Redispatched, "7", "Please hurry")));
        Assert.That(events[1].At, Is.EqualTo(Timestamp.FromDateTime(at)));
        Assert.That((events[1].AddedSiteIds.Single(), events[1].RemovedSiteIds.Single(),
                events[1].AddedGroupIds.Single(), events[1].RemovedGroupIds.Single()),
            Is.EqualTo(("8", "9", "3", "4")));
    }

    [Test]
    public async Task GetCurrentWorker_SendsTheTenantZone()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.ListProperties(Site7()).Returns([]);
        adhocService.GetMe(Site7()).Returns(new AdhocMeModel { TimeZone = "Europe/London" });

        var worker = await sut.GetCurrentWorker(new GetCurrentWorkerRequest(), Ctx());

        Assert.That(worker.TimeZone, Is.EqualTo("Europe/London"));
    }

    [Test]
    public async Task MapTask_NoDeadlineDateNorTime_StaysUnset()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.GetTask(Site7(), 42).Returns(SampleTask());

        var task = (await sut.GetTask(new GetTaskRequest { TaskId = "42" }, Ctx())).Task;

        Assert.That(task.DeadlineDate, Is.Empty);
        Assert.That(task.HasDeadlineTimeMinutes, Is.False);
        Assert.That(task.FolderId, Is.Empty);
        Assert.That(task.CompletedByName, Is.Empty);
    }

    [Test]
    public async Task GetCurrentWorker_FillsSiteIdsAndIsLeader_LeavesTheRestDefault()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(7);
        resolver.GetDisplayNameAsync(7).Returns("Jane Doe");
        var accessResolver = Substitute.For<IAdhocAccessResolver>();
        accessResolver.ResolveAsync(Arg.Any<AdhocActor>(), Arg.Any<System.Threading.CancellationToken>())
            .Returns(ci => NoRoles(ci.Arg<AdhocActor>(), 10));
        adhocService.ListProperties(Site7()).Returns([new AdhocPropertyModel { Id = 10, Name = "Prop A" }]);

        var worker = await CreateSut(adhocService, resolver, accessResolver)
            .GetCurrentWorker(new GetCurrentWorkerRequest(), Ctx());

        Assert.That(worker.WorkerId, Is.EqualTo("7"));
        Assert.That(worker.DisplayName, Is.EqualTo("Jane Doe"));
        Assert.That(worker.SiteIds, Is.EqualTo(new[] { "7" }));
        Assert.That(worker.IsLeader, Is.True);
        Assert.That(worker.MinClientVersion, Is.Empty);
        Assert.That(worker.ClientUnsupportedAfter, Is.Null);
        Assert.That(worker.TimeZone, Is.Empty);
    }

    [Test]
    public async Task GetCurrentWorker_NotALeader_IsLeaderFalse()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.ListProperties(Site7()).Returns([]);

        var worker = await sut.GetCurrentWorker(new GetCurrentWorkerRequest(), Ctx());

        Assert.That(worker.IsLeader, Is.False);
    }

    [Test]
    public async Task ListTasks_WithACursor_UsesTheDelta_AndMapsEveryDeltaField()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.ListTasksDelta(Site7(), TaskScopeFilter.Mine, 10, "638000000000000000").Returns(
            new AdhocTaskDeltaModel
            {
                Tasks = [SampleTask(42)],
                RemovedTaskIds = [44],
                VisibleTaskIds = [42, 43],
                NextCursor = "638000000000000099",
                FullResync = true,
            });

        var response = await sut.ListTasks(
            new ListTasksRequest { Scope = TaskScope.Mine, PropertyId = "10", Cursor = "638000000000000000" }, Ctx());

        await adhocService.DidNotReceiveWithAnyArgs().ListTasks(default!, default, default);
        Assert.That(response.Tasks.Select(t => t.Id), Is.EqualTo(new[] { "42" }));
        Assert.That(response.RemovedTaskIds, Is.EqualTo(new[] { "44" }));
        Assert.That(response.VisibleTaskIds, Is.EqualTo(new[] { "42", "43" }));
        Assert.That(response.NextCursor, Is.EqualTo("638000000000000099"));
        Assert.That(response.FullResync, Is.True);
    }

    [Test]
    public async Task ListTasks_WithoutACursor_IsTheFullList_AndNoDeltaFields()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.ListTasks(Site7(), TaskScopeFilter.All, null).Returns([SampleTask(42), SampleTask(43)]);

        var response = await sut.ListTasks(new ListTasksRequest(), Ctx());

        await adhocService.DidNotReceiveWithAnyArgs().ListTasksDelta(default!, default, default, default!);
        Assert.That(response.Tasks.Select(t => t.Id), Is.EqualTo(new[] { "42", "43" }));
        Assert.That(response.RemovedTaskIds, Is.Empty);
        Assert.That(response.VisibleTaskIds, Is.Empty);
        Assert.That(response.NextCursor, Is.Empty);
        Assert.That(response.FullResync, Is.False);
    }

    [Test]
    public async Task NewRequestFields_AreMappedIntoTheModel()
    {
        var (sut, adhocService, _) = NewSut();
        AdhocTaskCreateModel created = null;
        AdhocTaskCreateModel updated = null;
        adhocService.CreateTask(Site7(), Arg.Do<AdhocTaskCreateModel>(m => created = m)).Returns(SampleTask());
        adhocService.UpdateTask(Site7(), 42, Arg.Do<AdhocTaskCreateModel>(m => updated = m)).Returns(SampleTask());
        adhocService.AddComment(Site7(), 42, "hi", "req-2").Returns(SampleTask());
        adhocService.SavePhoto(Site7(), 42, Arg.Any<byte[]>(), "image/jpeg", "req-3").Returns(101);

        var create = new CreateTaskRequest { Title = "Fix the leak", PropertyId = "10", ClientRequestId = "req-1" };
        create.GroupIds.AddRange(["3", "not-a-number"]);
        create.DeadlineDate = "2027-01-15";
        create.DeadlineTimeMinutes = 870;
        await sut.CreateTask(create, Ctx());

        var update = new UpdateTaskRequest { Id = "42", Title = "Fix the leak", PropertyId = "10" };
        update.SkipPhotoReconcile = true;
        update.SkipAssigneeReconcile = true;
        update.ExpectedEditVersion = 5;
        update.DeadlineDate = "2027-01-15";
        update.DeadlineTimeMinutes = 0;
        await sut.UpdateTask(update, Ctx());

        await sut.AddComment(new AddCommentRequest { TaskId = "42", Text = "hi", ClientRequestId = "req-2" }, Ctx());

        var upload = new FakeAsyncStreamReader<UploadPhotoChunk>([
            new UploadPhotoChunk { Meta = new UploadPhotoMeta { TaskId = "42", ContentType = "image/jpeg", ClientRequestId = "req-3" } },
            new UploadPhotoChunk { Chunk = ByteString.CopyFrom([1, 2, 3]) }
        ]);
        var uploaded = await sut.UploadPhoto(upload, Ctx());

        Assert.That(created.ClientRequestId, Is.EqualTo("req-1"));
        Assert.That(created.GroupIds, Is.EqualTo(new[] { 3 }));
        Assert.That(created.DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
        Assert.That(created.DeadlineTimeMinutes, Is.EqualTo(870));
        Assert.That(updated.SkipPhotoReconcile, Is.True);
        Assert.That(updated.SkipAssigneeReconcile, Is.True);
        Assert.That(updated.ExpectedEditVersion, Is.EqualTo(5));
        Assert.That(updated.DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
        Assert.That(updated.DeadlineTimeMinutes, Is.EqualTo(0), "an explicit 0 (midnight) is a time, not 'unset'");
        await adhocService.Received(1).AddComment(Site7(), 42, "hi", "req-2");
        Assert.That(uploaded.PhotoId, Is.EqualTo("101"));
    }

    [Test]
    public async Task OldRequest_LeavesTheNewModelFieldsAtTheirDefaults()
    {
        var (sut, adhocService, _) = NewSut();
        AdhocTaskCreateModel created = null;
        adhocService.CreateTask(Site7(), Arg.Do<AdhocTaskCreateModel>(m => created = m)).Returns(SampleTask());
        adhocService.AddComment(Site7(), 42, "hi", null).Returns(SampleTask());

        await sut.CreateTask(new CreateTaskRequest { Title = "Fix the leak", PropertyId = "10" }, Ctx());
        await sut.AddComment(new AddCommentRequest { TaskId = "42", Text = "hi" }, Ctx());

        Assert.That(created.ClientRequestId, Is.Null);
        Assert.That(created.GroupIds, Is.Empty);
        Assert.That(created.DeadlineDate, Is.Null);
        Assert.That(created.DeadlineTimeMinutes, Is.Null);
        Assert.That(created.ExpectedEditVersion, Is.Zero);
        await adhocService.Received(1).AddComment(Site7(), 42, "hi", null);
    }

    [TestCase("15-01-2027")]
    [TestCase("2027-1-15")]
    [TestCase("tomorrow")]
    public async Task UpdateTask_BadDeadlineDate_IsInvalidArgument(string raw)
    {
        var (sut, adhocService, _) = NewSut();

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.UpdateTask(new UpdateTaskRequest { Id = "42", PropertyId = "10", DeadlineDate = raw }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
        Assert.That(ex.Status.Detail, Is.EqualTo("deadline_date must be yyyy-MM-dd."));
        Assert.That(adhocService.ReceivedCalls(), Is.Empty);
    }

    [Test]
    public async Task Precondition_MapsToFailedPrecondition_WithTheReason()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.GetTask(Site7(), 42)
            .Returns<AdhocTaskModel>(_ => throw new AdhocPreconditionException(AdhocPreconditionException.InvalidTransition));

        var ex = await Assert.ThrowsAsync<RpcException>(() => sut.GetTask(new GetTaskRequest { TaskId = "42" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.FailedPrecondition));
        Assert.That(ex.Status.Detail, Is.EqualTo("invalid_transition"));
    }

    // ---- NotFound gaps (spec §17.2 error mapping, #1569): a parked row instead of endless retries ----

    [Test]
    public async Task CreateTask_AreaNotFound_ThrowsNotFound()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.CreateTask(Site7(), Arg.Any<AdhocTaskCreateModel>())
            .Returns<AdhocTaskModel>(_ => throw new AdhocAreaNotFoundException(3));

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.CreateTask(new CreateTaskRequest { PropertyId = "10", AreaId = "3" }, Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.NotFound));
        Assert.That(ex.Status.Detail, Is.EqualTo("Adhoc area 3 was not found."));
    }

    [Test]
    public async Task GetPhoto_FileMissing_ThrowsNotFound()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.GetPhoto(Site7(), 99)
            .Returns<(System.IO.Stream Content, string ContentType)>(_ => throw new System.IO.FileNotFoundException("photo blob missing"));

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            sut.GetPhoto(new GetPhotoRequest { PhotoId = "99" }, new FakeServerStreamWriter<PhotoChunk>(), Ctx()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.NotFound));
        Assert.That(ex.Status.Detail, Is.EqualTo("Adhoc task photo 99 was not found."));
    }

    /// <summary>A FileNotFoundException counts as a missing photo only on the GetPhoto path; elsewhere it stays unmapped (UNKNOWN).</summary>
    [Test]
    public async Task CreateTask_UnrelatedFileNotFound_StillUnknown()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.CreateTask(Site7(), Arg.Any<AdhocTaskCreateModel>())
            .Returns<AdhocTaskModel>(_ => throw new System.IO.FileNotFoundException("some other file"));

        await Assert.ThrowsAsync<System.IO.FileNotFoundException>(() =>
            sut.CreateTask(new CreateTaskRequest { PropertyId = "10" }, Ctx()));
    }

    /// <summary>The mapping stays narrow: an unrelated failure still surfaces unmapped (UNKNOWN on the wire).</summary>
    [Test]
    public async Task GetTask_OtherException_StillUnknown()
    {
        var (sut, adhocService, _) = NewSut();
        adhocService.GetTask(Site7(), 42)
            .Returns<AdhocTaskModel>(_ => throw new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sut.GetTask(new GetTaskRequest { TaskId = "42" }, Ctx()));
    }
}
