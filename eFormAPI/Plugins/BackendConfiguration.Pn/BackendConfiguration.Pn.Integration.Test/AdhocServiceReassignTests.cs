#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Reassign / Overdrag (spec §13.2, decisions J7/J8) through the service.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceReassignTests : TestBaseSetup
{
    private const int Team = 7301;

    private int _property;
    private int _creator;
    private int _recipient;
    private int _other;
    private int _stranger;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, true);
        await AdhocTestKit.SetDispatchPushAsync(db, true);
        (_creator, _recipient, _other, _stranger) =
            (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _creator, _recipient, _other, _stranger);
    }

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!,
        tags: AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [Team] = [_other] }));

    private Task<AdhocTaskModel> CreateAsync() => Sut().CreateTask(AdhocTestKit.Worker(_creator),
        new AdhocTaskCreateModel { Title = "Skift filter", PropertyId = _property, AssignedWorkerIds = [_recipient] });

    private static AdhocReassignModel To(List<int>? sites = null, List<int>? groups = null, string? key = null) =>
        new() { SiteIds = sites ?? [], GroupIds = groups ?? [], ClientRequestId = key };

    private async Task<List<AdhocTaskEvent>> EventsAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == taskId).OrderBy(e => e.Id).ToListAsync();

    private async Task<List<AdhocNotification>> PushesAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocNotifications.AsNoTracking()
            .Where(n => n.AdhocTaskId == taskId).OrderBy(n => n.Id).ToListAsync();

    private async Task<AdhocTaskEntity> RowAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);

    [Test]
    public async Task Reassign_ByRecipient_ReplacesTheSet_OneEvent_NoEditVersionBump()
    {
        var task = await CreateAsync();
        var before = (await EventsAsync(task.Id)).Count;

        var result = await Sut().Reassign(AdhocTestKit.Worker(_recipient), task.Id, To([_other], [Team]));

        var row = await RowAsync(task.Id);
        Assert.That((row.EditVersion, row.Status, row.ExecutionRule),
            Is.EqualTo((task.EditVersion, AdhocTaskStatus.New, 0)));
        Assert.That(result.AssignedWorkerIds, Is.EqualTo(new[] { _other }));
        Assert.That(result.GroupIds, Is.EqualTo(new[] { Team }));
        var events = (await EventsAsync(task.Id)).Skip(before).ToList();
        Assert.That(events.Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Reassigned }));
        using var payload = JsonDocument.Parse(events[0].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("removedSites")[0].GetInt32(), Is.EqualTo(_recipient));
        Assert.That(payload.RootElement.TryGetProperty("deadlineDate", out _), Is.False);
    }

    [Test]
    public async Task Reassign_ByLockedRecipient_IsAllowed()
    {
        var task = await CreateAsync();
        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);

        var result = await Sut().Reassign(AdhocTestKit.Worker(_recipient), task.Id, To([_other]));

        Assert.That(result.AssignedWorkerIds, Is.EqualTo(new[] { _other }));
    }

    [Test]
    public async Task Reassign_OnToDistributeDoneArchived_IsInvalidTransition()
    {
        var owner = AdhocTestKit.Owner();
        var toDistribute = await Sut().CreateTask(owner, new AdhocTaskCreateModel { Title = "A", PropertyId = _property });
        var done = await CreateAsync();
        await Sut().SetCompleted(AdhocTestKit.Worker(_recipient), done.Id, true);
        var archived = await CreateAsync();
        await Sut().Archive(owner, archived.Id);

        foreach (var id in new[] { toDistribute.Id, done.Id, archived.Id })
        {
            var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() =>
                Sut().Reassign(owner, id, To([_other])));
            Assert.That(ex!.Reason, Is.EqualTo(AdhocPreconditionException.InvalidTransition), $"task {id}");
        }
    }

    [Test]
    public async Task Reassign_ByStranger_IsRefused()
    {
        var task = await CreateAsync();

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Reassign(AdhocTestKit.Worker(_stranger), task.Id, To([_stranger])));
    }

    [Test]
    public async Task Reassign_Replay_ReturnsTask_NoSecondEventOrPush()
    {
        var task = await CreateAsync();
        var model = To([_recipient, _other], key: "reassign-1");
        await Sut().Reassign(AdhocTestKit.Worker(_recipient), task.Id, model);
        var events = (await EventsAsync(task.Id)).Count;
        var pushes = (await PushesAsync(task.Id)).Count;

        var replay = await Sut().Reassign(AdhocTestKit.Worker(_recipient), task.Id, model);

        Assert.That(replay.AssignedWorkerIds, Is.EquivalentTo(new[] { _recipient, _other }));
        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(events));
        Assert.That(await PushesAsync(task.Id), Has.Count.EqualTo(pushes));
    }

    [Test]
    public async Task Reassign_ReplayAfterTheCallerLostAccess_IsRefused()
    {
        var task = await CreateAsync();
        await Sut().Reassign(AdhocTestKit.Worker(_recipient), task.Id, To([_other], key: "reassign-2"));

        // The recipient handed the task away and is not its creator: it no longer sees the task, so its replay
        // gets no task body.
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Reassign(AdhocTestKit.Worker(_recipient), task.Id, To([_other], key: "reassign-2")));
    }

    [Test]
    public async Task Reassign_KeyOfADispatch_IsNotAReplay()
    {
        var task = await CreateAsync();
        var owner = AdhocTestKit.Owner();
        await Sut().Dispatch(owner, task.Id, new AdhocDispatchModel { SiteIds = [_recipient], ClientRequestId = "key-3" });
        var events = (await EventsAsync(task.Id)).Count;

        await Assert.ThrowsAsync<ArgumentException>(() => Sut().Reassign(owner, task.Id, To([_other], key: "key-3")));
        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(events), "no Reassigned event");
    }

    [Test]
    public async Task Dispatch_KeyOfAReassign_IsNotAReplay()
    {
        var task = await CreateAsync();
        var owner = AdhocTestKit.Owner();
        await Sut().Reassign(owner, task.Id, To([_other], key: "key-4"));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Sut().Dispatch(owner, task.Id, new AdhocDispatchModel { SiteIds = [_recipient], ClientRequestId = "key-4" }));
    }

    [Test]
    public async Task Dispatch_ReplayAfterTheCallerLostAccess_IsRefused()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetAccessEnforcedAsync(db, true);
        var task = await CreateAsync();
        var model = new AdhocDispatchModel { SiteIds = [_other], ClientRequestId = "key-5" };
        await Sut().Dispatch(AdhocTestKit.WebUser(41, adhocEnable: true), task.Id, model);

        // The adhoc_enable claim was taken away since: same login, no role, no replay.
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().Dispatch(AdhocTestKit.WebUser(41), task.Id, model));
    }

    [Test]
    public async Task Reassign_QueuesAssignedForTheAddedOnly()
    {
        var task = await CreateAsync();
        var before = (await PushesAsync(task.Id)).Count;

        await Sut().Reassign(AdhocTestKit.Worker(_creator), task.Id, To([_recipient, _other]));

        var added = (await PushesAsync(task.Id)).Skip(before).ToList();
        Assert.That(added.Select(p => (p.Type, p.RecipientSiteId)),
            Is.EqualTo(new[] { (AdhocNotificationType.Assigned, (int?)_other) }));
    }
}
