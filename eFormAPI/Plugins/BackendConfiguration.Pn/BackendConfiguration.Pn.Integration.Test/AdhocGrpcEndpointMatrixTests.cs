#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The gap cells of the per-endpoint matrix (ENDPOINT-COVERAGE.md, p1-s0-02) for the Adhoc gRPC RPCs, through the real
/// service and database as a NEW app client (x-adhoc-client-version set, access enforced): a real non-leader worker who
/// is on the property but neither created nor received the task ("stranger"), a worker with no property ("outsider"),
/// the leader, a recipient and the creator. Cells already pinned elsewhere are listed in the matrix, not repeated.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocGrpcEndpointMatrixTests : TestBaseSetup
{
    private int _property;
    private int _leader;
    private int _creator;
    private int _recipient;
    private int _stranger;
    private int _outsider;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, true);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_leader, _creator, _recipient, _stranger, _outsider) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(),
            AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _leader, _creator, _recipient, _stranger);
        await AdhocTestKit.MakeLeaderAsync(db, _leader);
    }

    private static AdhocCallContext Ctx() => new(AdhocTestKit.NewClientVersion);

    private BackendConfiguration.Pn.Services.GrpcServices.AdhocGrpcService As(int site) =>
        AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, site);

    private async Task<AdhocTask> SeedAsync()
    {
        var request = new CreateTaskRequest { Title = "Skift filter", PropertyId = _property.ToString() };
        request.AssignedWorkerIds.Add(_recipient.ToString());
        return (await As(_creator).CreateTask(request, Ctx())).Task;
    }

    private static async Task<RpcException> Thrown(Func<Task> call) =>
        (await Assert.ThrowsAsync<RpcException>(async () => await call()))!;

    private static async Task AssertStatus(StatusCode expected, Func<Task> call) =>
        Assert.That((await Thrown(call)).StatusCode, Is.EqualTo(expected));

    private Task<AdhocTaskEntity> RowAsync(string id) =>
        BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == int.Parse(id));

    // ------------------------------------------------------------------ ListTasks

    [Test]
    public async Task ListTasks_Outsider_SeesNothing_AStrangerOnTheProperty_AlsoNothing()
    {
        await SeedAsync();

        foreach (var site in new[] { _outsider, _stranger })
        {
            var response = await As(site).ListTasks(new ListTasksRequest(), Ctx());
            Assert.That(response.Tasks, Is.Empty, $"site {site}");
        }
    }

    /// <summary>property_id is an optional filter: an unparseable value is ignored (no filter), not an error.</summary>
    [Test]
    public async Task ListTasks_NonNumericPropertyId_IsIgnoredAsNoFilter()
    {
        var task = await SeedAsync();

        var response = await As(_creator).ListTasks(new ListTasksRequest { PropertyId = "abc" }, Ctx());

        Assert.That(response.Tasks.Select(t => t.Id), Is.EqualTo(new[] { task.Id }));
    }

    // ------------------------------------------------------------------ GetTask

    [Test]
    public async Task GetTask_Stranger_IsPermissionDenied()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).GetTask(new GetTaskRequest { TaskId = task.Id }, Ctx()));
    }

    [Test]
    public async Task GetTask_Recipient_ReturnsTheTask()
    {
        var task = await SeedAsync();

        var response = await As(_recipient).GetTask(new GetTaskRequest { TaskId = task.Id }, Ctx());

        Assert.That((response.Task.Id, response.Task.Title), Is.EqualTo((task.Id, "Skift filter")));
    }

    [Test]
    public async Task GetTask_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument()
    {
        await AssertStatus(StatusCode.NotFound,
            () => As(_creator).GetTask(new GetTaskRequest { TaskId = "987654" }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_creator).GetTask(new GetTaskRequest { TaskId = "abc" }, Ctx()));
    }

    // ------------------------------------------------------------------ CreateTask

    [Test]
    public async Task CreateTask_AreaOfAnotherProperty_IsInvalidArgument_AndNothingIsStored()
    {
        var other = (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;
        var area = new AdhocArea { PropertyId = other, Name = "Lade" };
        await area.Create(BackendConfigurationPnDbContext!);

        await AssertStatus(StatusCode.InvalidArgument, () => As(_creator).CreateTask(
            new CreateTaskRequest { Title = "Skift filter", PropertyId = _property.ToString(), AreaId = area.Id.ToString() },
            Ctx()));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task CreateTask_NewClientOutsider_IsPermissionDenied_AndNothingIsStored()
    {
        await AssertStatus(StatusCode.PermissionDenied, () => As(_outsider).CreateTask(
            new CreateTaskRequest { Title = "Skift filter", PropertyId = _property.ToString() }, Ctx()));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Reopen_NewClientStranger_IsPermissionDenied_AndTheTaskStaysDone()
    {
        var task = await SeedAsync();
        await As(_creator).SetCompleted(new SetCompletedRequest { TaskId = task.Id, Completed = true }, Ctx());

        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).Reopen(new ReopenRequest { TaskId = task.Id }, Ctx()));

        Assert.That((await RowAsync(task.Id)).Completed, Is.True);
    }

    [Test]
    public async Task CreateTask_NonNumericPropertyId_IsInvalidArgument() =>
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_creator).CreateTask(new CreateTaskRequest { Title = "x", PropertyId = "abc" }, Ctx()));

    // ------------------------------------------------------------------ UpdateTask

    private static UpdateTaskRequest Update(AdhocTask task, string title)
    {
        var request = new UpdateTaskRequest
        {
            Id = task.Id, Title = title, Description = task.Description, PropertyId = task.PropertyId,
            AreaId = task.AreaId, ExecutionRule = task.ExecutionRule,
        };
        request.AssignedWorkerIds.AddRange(task.AssignedWorkerIds);
        return request;
    }

    [Test]
    public async Task UpdateTask_NewClientStranger_IsPermissionDenied_AndTheTitleStays()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).UpdateTask(Update(task, "Hijacked"), Ctx()));

        Assert.That((await RowAsync(task.Id)).Title, Is.EqualTo("Skift filter"));
    }

    [Test]
    public async Task UpdateTask_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument()
    {
        var task = await SeedAsync();
        var unknown = Update(task, "x");
        unknown.Id = "987654";
        var bad = Update(task, "x");
        bad.Id = "abc";

        await AssertStatus(StatusCode.NotFound, () => As(_creator).UpdateTask(unknown, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => As(_creator).UpdateTask(bad, Ctx()));
    }

    // ------------------------------------------------------------------ Reassign

    [Test]
    public async Task Reassign_Stranger_IsPermissionDenied_AndTheRecipientsStay()
    {
        var task = await SeedAsync();
        var request = new ReassignRequest { TaskId = task.Id };
        request.SiteIds.Add(_stranger.ToString());

        await AssertStatus(StatusCode.PermissionDenied, () => As(_stranger).Reassign(request, Ctx()));

        Assert.That((await As(_creator).GetTask(new GetTaskRequest { TaskId = task.Id }, Ctx())).Task.AssignedWorkerIds,
            Is.EqualTo(new[] { _recipient.ToString() }));
    }

    [Test]
    public async Task Reassign_NoRecipients_IsInvalidArgument_UnknownTaskIsNotFound()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_creator).Reassign(new ReassignRequest { TaskId = task.Id }, Ctx()));
        var unknown = new ReassignRequest { TaskId = "987654" };
        unknown.SiteIds.Add(_recipient.ToString());
        await AssertStatus(StatusCode.NotFound, () => As(_creator).Reassign(unknown, Ctx()));
    }

    // ------------------------------------------------------------------ SetCompleted

    [Test]
    public async Task SetCompleted_Stranger_IsPermissionDenied_AndTheTaskStaysOpen()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.PermissionDenied, () => As(_stranger).SetCompleted(
            new SetCompletedRequest { TaskId = task.Id, Completed = true }, Ctx()));

        Assert.That((await RowAsync(task.Id)).Completed, Is.False);
    }

    [Test]
    public async Task SetCompleted_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument()
    {
        await AssertStatus(StatusCode.NotFound,
            () => As(_creator).SetCompleted(new SetCompletedRequest { TaskId = "987654", Completed = true }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_creator).SetCompleted(new SetCompletedRequest { TaskId = "abc", Completed = true }, Ctx()));
    }

    // ------------------------------------------------------------------ Archive, Reopen, Delete (validation)

    [Test]
    public async Task ArchiveReopenDelete_UnknownId_IsNotFound_AndNonNumericIsInvalidArgument()
    {
        var svc = As(_creator);

        await AssertStatus(StatusCode.NotFound, () => svc.Archive(new ArchiveRequest { TaskId = "987654" }, Ctx()));
        await AssertStatus(StatusCode.NotFound, () => svc.Reopen(new ReopenRequest { TaskId = "987654" }, Ctx()));
        await AssertStatus(StatusCode.NotFound, () => svc.Delete(new DeleteRequest { TaskId = "987654" }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => svc.Archive(new ArchiveRequest { TaskId = "abc" }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => svc.Reopen(new ReopenRequest { TaskId = "abc" }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => svc.Delete(new DeleteRequest { TaskId = "abc" }, Ctx()));
    }

    [Test]
    public async Task Archive_Stranger_IsPermissionDenied_NewClientToo()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).Archive(new ArchiveRequest { TaskId = task.Id }, Ctx()));
        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).Delete(new DeleteRequest { TaskId = task.Id }, Ctx()));
        Assert.That((await RowAsync(task.Id)).ArchivedAt, Is.Null);
    }

    // ------------------------------------------------------------------ AddComment

    [Test]
    public async Task AddComment_Stranger_IsPermissionDenied_AndNothingIsStored()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.PermissionDenied, () => As(_stranger).AddComment(
            new AddCommentRequest { TaskId = task.Id, Text = "looked at it" }, Ctx()));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskComments.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task AddComment_UnknownId_IsNotFound_ClientRequestIdTooLongIsInvalidArgument()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.NotFound, () => As(_creator).AddComment(
            new AddCommentRequest { TaskId = "987654", Text = "x" }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => As(_creator).AddComment(
            new AddCommentRequest { TaskId = task.Id, Text = "x", ClientRequestId = new string('x', 500) }, Ctx()));
    }

    // ------------------------------------------------------------------ RemovePhoto

    private async Task<int> PhotoRowAsync(string taskId, int bySite)
    {
        var photo = new AdhocTaskPhoto
        {
            AdhocTaskId = int.Parse(taskId), UploadedDataId = 0, ContentType = "image/png", UploadedByWorkerId = bySite,
        };
        await photo.Create(BackendConfigurationPnDbContext!);
        return photo.Id;
    }

    [Test]
    public async Task RemovePhoto_Stranger_IsPermissionDenied_AndThePhotoStays()
    {
        var task = await SeedAsync();
        var photo = await PhotoRowAsync(task.Id, _creator);

        await AssertStatus(StatusCode.PermissionDenied, () => As(_stranger).RemovePhoto(
            new RemoveTaskPhotoRequest { TaskId = task.Id, PhotoId = photo.ToString() }, Ctx()));

        Assert.That((await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking().SingleAsync(p => p.Id == photo))
            .WorkflowState, Is.Not.EqualTo("removed"));
    }

    [Test]
    public async Task RemovePhoto_Creator_RemovesThePhotoRow()
    {
        var task = await SeedAsync();
        var photo = await PhotoRowAsync(task.Id, _creator);

        var response = await As(_creator).RemovePhoto(
            new RemoveTaskPhotoRequest { TaskId = task.Id, PhotoId = photo.ToString() }, Ctx());

        Assert.That(response.Task.Photos, Is.Empty);
        Assert.That((await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking().SingleAsync(p => p.Id == photo))
            .WorkflowState, Is.EqualTo("removed"));
    }

    [Test]
    public async Task RemovePhoto_UnknownPhoto_IsNotFound_NonNumericIsInvalidArgument()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.NotFound, () => As(_creator).RemovePhoto(
            new RemoveTaskPhotoRequest { TaskId = task.Id, PhotoId = "987654" }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => As(_creator).RemovePhoto(
            new RemoveTaskPhotoRequest { TaskId = task.Id, PhotoId = "abc" }, Ctx()));
    }

    // ------------------------------------------------------------------ MarkSeen (validation, permission)

    [Test]
    public async Task MarkSeen_Stranger_IsNotFound_NeverPermissionDenied_AndNonNumericIsInvalidArgument()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.NotFound,
            () => As(_stranger).MarkSeen(new MarkSeenRequest { TaskId = task.Id }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_recipient).MarkSeen(new MarkSeenRequest { TaskId = "abc" }, Ctx()));
    }

    // ------------------------------------------------------------------ GetCreatePolicy, ListGroups

    [Test]
    public async Task GetCreatePolicy_Outsider_IsPermissionDenied() =>
        await AssertStatus(StatusCode.PermissionDenied, () => As(_outsider).GetCreatePolicy(
            new GetCreatePolicyRequest { PropertyId = _property.ToString() }, Ctx()));

    [Test]
    public async Task GetCreatePolicy_LeaderAndEmployee_ReportTheirRole_NotLocked()
    {
        var leader = await As(_leader).GetCreatePolicy(
            new GetCreatePolicyRequest { PropertyId = _property.ToString() }, Ctx());
        var employee = await As(_stranger).GetCreatePolicy(
            new GetCreatePolicyRequest { PropertyId = _property.ToString() }, Ctx());

        Assert.That((leader.IsLeader, leader.Locked, employee.IsLeader, employee.Locked),
            Is.EqualTo((true, false, false, false)));
    }

    [Test]
    public async Task GetCreatePolicy_WithTheRuleOn_LocksAnEmployee()
    {
        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);

        var employee = await As(_stranger).GetCreatePolicy(
            new GetCreatePolicyRequest { PropertyId = _property.ToString() }, Ctx());

        Assert.That((employee.Locked, employee.Reason), Is.EqualTo((true, "submit_only")));
    }

    [Test]
    public async Task GetCreatePolicy_NonNumericPropertyId_IsInvalidArgument() =>
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_leader).GetCreatePolicy(new GetCreatePolicyRequest { PropertyId = "abc" }, Ctx()));

    [Test]
    public async Task ListGroups_Outsider_IsPermissionDenied() =>
        await AssertStatus(StatusCode.PermissionDenied, () => As(_outsider).ListGroups(
            new ListGroupsRequest { PropertyId = _property.ToString() }, Ctx()));

    [Test]
    public async Task ListGroups_Leader_AnswersTheGroupsOfTheProperty()
    {
        var response = await As(_leader).ListGroups(new ListGroupsRequest { PropertyId = _property.ToString() }, Ctx());

        Assert.That(response.Groups, Is.Empty);
    }

    [Test]
    public async Task ListGroups_NonNumericPropertyId_IsInvalidArgument() =>
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_leader).ListGroups(new ListGroupsRequest { PropertyId = "abc" }, Ctx()));

    // ------------------------------------------------------------------ reference data

    [Test]
    public async Task ListAreas_Outsider_IsPermissionDenied() =>
        await AssertStatus(StatusCode.PermissionDenied, () => As(_outsider).ListAreas(
            new ListAreasRequest { PropertyId = _property.ToString() }, Ctx()));

    [Test]
    public async Task ListAreas_NonNumericPropertyId_IsInvalidArgument() =>
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_leader).ListAreas(new ListAreasRequest { PropertyId = "abc" }, Ctx()));

    [Test]
    public async Task ListWorkers_Outsider_IsPermissionDenied() =>
        await AssertStatus(StatusCode.PermissionDenied, () => As(_outsider).ListWorkers(
            new ListWorkersRequest { PropertyId = _property.ToString() }, Ctx()));

    [Test]
    public async Task ListWorkers_NonNumericPropertyId_IsInvalidArgument() =>
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_leader).ListWorkers(new ListWorkersRequest { PropertyId = "abc" }, Ctx()));

    [Test]
    public async Task ListProperties_Outsider_SeesNone_Leader_SeesOwn()
    {
        var outsider = await As(_outsider).ListProperties(new ListAdhocPropertiesRequest(), Ctx());
        var leader = await As(_leader).ListProperties(new ListAdhocPropertiesRequest(), Ctx());

        Assert.That(outsider.Properties, Is.Empty);
        Assert.That(leader.Properties.Select(p => p.Id), Is.EqualTo(new[] { _property.ToString() }));
    }

    // ------------------------------------------------------------------ tags (new client: shared labels need a leader)

    [Test]
    public async Task CreateTag_NewClientEmployee_IsPermissionDenied_AndNothingIsStored()
    {
        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).CreateTag(new CreateTagRequest { Name = "Tag" }, Ctx()));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTags.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Tags_NewClientLeader_CreateRenameDelete_AndValidation()
    {
        var created = (await As(_leader).CreateTag(new CreateTagRequest { Name = "Tag" }, Ctx())).Tag;
        var renamed = (await As(_leader).RenameTag(new RenameTagRequest { Id = created.Id, Name = "Other" }, Ctx())).Tag;
        Assert.That(renamed.Name, Is.EqualTo("Other"));

        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).RenameTag(new RenameTagRequest { Id = created.Id, Name = "Hijacked" }, Ctx()));
        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).DeleteTag(new DeleteTagRequest { Id = created.Id }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_leader).CreateTag(new CreateTagRequest { Name = "  " }, Ctx()));
        await AssertStatus(StatusCode.NotFound,
            () => As(_leader).RenameTag(new RenameTagRequest { Id = "987654", Name = "x" }, Ctx()));
        await AssertStatus(StatusCode.NotFound, () => As(_leader).DeleteTag(new DeleteTagRequest { Id = "987654" }, Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => As(_leader).DeleteTag(new DeleteTagRequest { Id = "abc" }, Ctx()));

        await As(_leader).DeleteTag(new DeleteTagRequest { Id = created.Id }, Ctx());
        Assert.That((await As(_leader).ListTags(new ListTagsRequest(), Ctx())).Tags, Is.Empty);
    }

    // ------------------------------------------------------------------ photos (stream)

    private sealed class Chunks(IEnumerable<UploadPhotoChunk> items) : IAsyncStreamReader<UploadPhotoChunk>
    {
        private readonly Queue<UploadPhotoChunk> _items = new(items);

        public UploadPhotoChunk Current { get; private set; } = null!;

        public Task<bool> MoveNext(CancellationToken cancellationToken)
        {
            if (_items.Count == 0) return Task.FromResult(false);
            Current = _items.Dequeue();
            return Task.FromResult(true);
        }
    }

    private sealed class Sink : IServerStreamWriter<PhotoChunk>
    {
        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(PhotoChunk message) => Task.CompletedTask;
    }

    private static UploadPhotoChunk Meta(string taskId) =>
        new() { Meta = new UploadPhotoMeta { TaskId = taskId, ContentType = "image/png" } };

    private static UploadPhotoChunk Bytes() => new() { Chunk = ByteString.CopyFrom(new byte[8]) };

    [Test]
    public async Task UploadPhoto_Stranger_IsPermissionDenied_AndNothingIsStored()
    {
        var task = await SeedAsync();

        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).UploadPhoto(new Chunks([Meta(task.Id), Bytes()]), Ctx()));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskPhotos.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task UploadPhoto_EmptyStream_NoMeta_NoBytes_NonNumericTask_AreInvalidArgument()
    {
        var task = await SeedAsync();
        var svc = As(_creator);

        await AssertStatus(StatusCode.InvalidArgument, () => svc.UploadPhoto(new Chunks([]), Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => svc.UploadPhoto(new Chunks([Bytes()]), Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => svc.UploadPhoto(new Chunks([Meta(task.Id)]), Ctx()));
        await AssertStatus(StatusCode.InvalidArgument, () => svc.UploadPhoto(new Chunks([Meta("abc"), Bytes()]), Ctx()));
    }

    [Test]
    public async Task UploadPhoto_UnknownTask_IsNotFound() =>
        await AssertStatus(StatusCode.NotFound,
            () => As(_creator).UploadPhoto(new Chunks([Meta("987654"), Bytes()]), Ctx()));

    [Test]
    public async Task GetPhoto_Stranger_IsPermissionDenied_UnknownIsNotFound_NonNumericIsInvalidArgument()
    {
        var task = await SeedAsync();
        var photo = await PhotoRowAsync(task.Id, _creator);

        await AssertStatus(StatusCode.PermissionDenied,
            () => As(_stranger).GetPhoto(new GetPhotoRequest { PhotoId = photo.ToString() }, new Sink(), Ctx()));
        await AssertStatus(StatusCode.NotFound,
            () => As(_creator).GetPhoto(new GetPhotoRequest { PhotoId = "987654" }, new Sink(), Ctx()));
        await AssertStatus(StatusCode.InvalidArgument,
            () => As(_creator).GetPhoto(new GetPhotoRequest { PhotoId = "abc" }, new Sink(), Ctx()));
    }
}
