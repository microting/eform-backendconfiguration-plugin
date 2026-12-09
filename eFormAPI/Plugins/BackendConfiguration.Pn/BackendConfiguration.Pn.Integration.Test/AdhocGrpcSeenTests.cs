#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Services.GrpcServices;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>MarkSeen over gRPC and <c>seen_by_me</c> on every task the app receives (WS-K K2/K5).</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocGrpcSeenTests : TestBaseSetup
{
    private int _property;
    private int _creator;
    private int _recipient;
    private int _other;

    private readonly List<BackendConfigurationPnDbContext> _freshContexts = [];

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_creator, _recipient, _other) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _creator, _recipient, _other);
    }

    [TearDown]
    public async Task DisposeFreshContexts()
    {
        foreach (var db in _freshContexts)
        {
            await db.DisposeAsync();
        }

        _freshContexts.Clear();
    }

    private static AdhocCallContext NewClient() => new(AdhocTestKit.NewClientVersion);

    /// <summary>The app signed in as <paramref name="site"/>, on its own context as a separate request has.</summary>
    private AdhocGrpcService As(int site)
    {
        var db = CreateFreshBackendConfigurationDbContext();
        _freshContexts.Add(db);
        return AdhocTestKit.GrpcAs(db, BaseDbContext, site);
    }

    private async Task<AdhocTask> CreateAsync(params int[] assigned)
    {
        var request = new CreateTaskRequest { Title = "Skift filter", PropertyId = _property.ToString() };
        request.AssignedWorkerIds.AddRange(assigned.Select(s => s.ToString()));
        return (await As(_creator).CreateTask(request, NewClient())).Task;
    }

    private Task MarkSeenAsync(int site, string taskId) =>
        As(site).MarkSeen(new MarkSeenRequest { TaskId = taskId }, NewClient());

    private Task<int> SeenRowsAsync(string taskId) =>
        BackendConfigurationPnDbContext!.AdhocTaskSeen.AsNoTracking().CountAsync(s => s.AdhocTaskId == int.Parse(taskId));

    [Test]
    public async Task MarkSeen_ThenListAndGet_SeenByMeIsTrue_ForTheViewerOnly()
    {
        var task = await CreateAsync(_recipient);
        Assert.That(task.SeenByMe, Is.False);

        await MarkSeenAsync(_recipient, task.Id);

        var recipientList = await As(_recipient).ListTasks(new ListTasksRequest(), NewClient());
        Assert.That(recipientList.Tasks.Single(t => t.Id == task.Id).SeenByMe, Is.True);
        var creatorList = await As(_creator).ListTasks(new ListTasksRequest(), NewClient());
        Assert.That(creatorList.Tasks.Single(t => t.Id == task.Id).SeenByMe, Is.False);

        var got = (await As(_recipient).GetTask(new GetTaskRequest { TaskId = task.Id }, NewClient())).Task;
        Assert.That(got.SeenByMe, Is.True);
        Assert.That(got.Events.Count(e => e.Type == AdhocEventType.Seen), Is.EqualTo(1));
    }

    [Test]
    public async Task MarkSeen_BringsTheTaskBackInTheDelta_WithSeenByMe()
    {
        var task = await CreateAsync(_recipient);
        await AdhocTestKit.SetUpdatedAtAsync(BackendConfigurationPnDbContext!, int.Parse(task.Id), DateTime.UtcNow.AddHours(-1));
        var cursor = (await As(_recipient).ListTasks(new ListTasksRequest { Cursor = "0" }, NewClient())).NextCursor;

        await MarkSeenAsync(_recipient, task.Id);
        var delta = await As(_recipient).ListTasks(new ListTasksRequest { Cursor = cursor }, NewClient());

        var changed = delta.Tasks.Single(t => t.Id == task.Id);
        Assert.That(changed.SeenByMe, Is.True);
        Assert.That(changed.EditVersion, Is.EqualTo(task.EditVersion));
    }

    [Test]
    public async Task WriteResponse_AfterMarkSeen_CarriesSeenByMe()
    {
        var task = await CreateAsync(_recipient);
        await MarkSeenAsync(_recipient, task.Id);

        var commented = await As(_recipient).AddComment(
            new AddCommentRequest { TaskId = task.Id, Text = "På vej", ClientRequestId = Guid.NewGuid().ToString() },
            NewClient());
        Assert.That(commented.Task.SeenByMe, Is.True);

        var completed = await As(_recipient).SetCompleted(
            new SetCompletedRequest { TaskId = task.Id, Completed = true }, NewClient());
        Assert.That(completed.Task.SeenByMe, Is.True);
    }

    [Test]
    public async Task MarkSeen_NoLongerVisible_IsNotFound_AndWritesNothing()
    {
        var task = await CreateAsync(_recipient);
        var reassign = new ReassignRequest { TaskId = task.Id, ClientRequestId = Guid.NewGuid().ToString() };
        reassign.SiteIds.Add(_other.ToString());
        await As(_creator).Reassign(reassign, NewClient());

        var ex = await Assert.ThrowsAsync<RpcException>(() => MarkSeenAsync(_recipient, task.Id));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.NotFound));
        Assert.That(await SeenRowsAsync(task.Id), Is.EqualTo(0));
    }

    [Test]
    public async Task MarkSeen_DeletedTask_IsNotFound()
    {
        var task = await CreateAsync(_recipient);
        await As(_creator).Delete(new DeleteRequest { TaskId = task.Id }, NewClient());

        var ex = await Assert.ThrowsAsync<RpcException>(() => MarkSeenAsync(_recipient, task.Id));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.NotFound));
        Assert.That(await SeenRowsAsync(task.Id), Is.EqualTo(0));
    }

    [Test]
    public async Task OldClient_ListTasks_IsUnchanged_ApartFromSeenByMe()
    {
        var first = await CreateAsync(_recipient);
        var second = await CreateAsync(_recipient);
        await MarkSeenAsync(_recipient, first.Id);

        var list = await As(_recipient).ListTasks(new ListTasksRequest(), new AdhocCallContext());

        Assert.That(list.Tasks.Select(t => t.Id), Is.EquivalentTo(new[] { first.Id, second.Id }));
        Assert.That(list.RemovedTaskIds, Is.Empty);
        Assert.That(list.VisibleTaskIds, Is.Empty);
        Assert.That(list.NextCursor, Is.Empty);
        Assert.That(list.FullResync, Is.False);
        Assert.That(list.Tasks.Single(t => t.Id == first.Id).SeenByMe, Is.True);
        Assert.That(list.Tasks.Single(t => t.Id == second.Id).SeenByMe, Is.False);
    }
}
