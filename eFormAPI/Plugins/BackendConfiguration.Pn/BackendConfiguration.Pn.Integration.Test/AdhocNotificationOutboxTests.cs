#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The push outbox (spec §15, decisions J10/J18): rows are written with the trigger, only while
/// AdhocDispatchPushEnabled is on, never to the actor, once per (type, task, site, event).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocNotificationOutboxTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    private const int Team = 7101;

    private int _property;
    private int _creator;
    private int _recipient;
    private int _other;
    private int _leader;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetDispatchPushAsync(db, true);
        (_creator, _recipient, _other, _leader) =
            (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _creator, _recipient, _other, _leader);
    }

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!,
        tags: AdhocTestKit.Groups(_property, new Dictionary<int, int[]> { [Team] = [_recipient, _other] }));

    private AdhocTaskCreateModel Model(List<int>? assigned = null, List<int>? groups = null) => new()
    {
        Title = "Skift filter",
        PropertyId = _property,
        AssignedWorkerIds = assigned ?? [],
        GroupIds = groups ?? [],
    };

    private async Task<List<AdhocNotification>> RowsAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocNotifications.AsNoTracking()
            .Where(n => n.AdhocTaskId == taskId).OrderBy(n => n.RecipientSiteId).ToListAsync();

    private async Task<AdhocTaskEvent> EventAsync(int taskId, AdhocEventType type) =>
        await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .SingleAsync(e => e.AdhocTaskId == taskId && e.Type == type);

    [Test]
    public async Task PushDisabled_EnqueuesNothing()
    {
        await AdhocTestKit.SetDispatchPushAsync(BackendConfigurationPnDbContext!, false);

        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator), Model([_recipient]));
        await Sut().SetCompleted(AdhocTestKit.Worker(_recipient), task.Id, true);

        Assert.That(await RowsAsync(task.Id), Is.Empty);
    }

    [Test]
    public async Task AppCreate_WithRecipients_QueuesAssigned_MinusTheCreator()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator), Model([_creator, _recipient]));

        var rows = await RowsAsync(task.Id);
        Assert.That(rows.Select(r => r.RecipientSiteId), Is.EqualTo(new int?[] { _recipient }));
        var row = rows[0];
        var created = await EventAsync(task.Id, AdhocEventType.Created);
        Assert.That((row.Type, row.Status, row.Channel, row.Attempts),
            Is.EqualTo((AdhocNotificationType.Assigned, AdhocNotificationStatus.Pending,
                AdhocNotificationChannel.Push, 0)));
        Assert.That(row.DedupeKey, Is.EqualTo($"1:{task.Id}:s{_recipient}:{created.Id}"));
        using var payload = JsonDocument.Parse(row.PayloadJson);
        Assert.That(payload.RootElement.GetProperty("title").GetString(),
            Is.EqualTo($"Worker {_creator} har givet dig en opgave"));
        Assert.That(payload.RootElement.GetProperty("body").GetString(), Is.EqualTo("Skift filter · Adhoc"));
    }

    [Test]
    public async Task AppCreate_Everyone_QueuesThePropertyWorkers()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator, newClient: true), Model());

        Assert.That((await RowsAsync(task.Id)).Select(r => r.RecipientSiteId),
            Is.EquivalentTo(new int?[] { _recipient, _other, _leader }));
    }

    [Test]
    public async Task WebCreate_WithGroup_QueuesLiveMembers()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Owner(), Model(groups: [Team]));

        var rows = await RowsAsync(task.Id);
        var dispatched = await EventAsync(task.Id, AdhocEventType.Dispatched);
        Assert.That(rows.Select(r => r.RecipientSiteId), Is.EquivalentTo(new int?[] { _recipient, _other }));
        Assert.That(rows.All(r => r.DedupeKey.EndsWith($":{dispatched.Id}")), Is.True, "keyed on the Dispatched event");
    }

    [Test]
    public async Task Complete_QueuesCreatorAndDispatchingLeader_NotTheCompleter()
    {
        var db = BackendConfigurationPnDbContext!;
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator), Model([_recipient]));
        // A leader re-sent it (J18 reads the latest Dispatched/Redispatched event's site).
        await new AdhocTaskEvent
        {
            AdhocTaskId = task.Id,
            Type = AdhocEventType.Redispatched,
            ActorKind = AdhocActorKind.Worker,
            ActorSiteId = _leader,
            ActorName = "Jane Doe",
            OccurredAt = DateTime.UtcNow,
            Channel = AdhocChannel.Web,
        }.Create(db);
        await db.AdhocNotifications.ExecuteDeleteAsync();

        await Sut().SetCompleted(AdhocTestKit.Worker(_recipient), task.Id, true);

        var rows = await RowsAsync(task.Id);
        var completed = await EventAsync(task.Id, AdhocEventType.Completed);
        Assert.That(rows.Select(r => r.RecipientSiteId), Is.EquivalentTo(new int?[] { _creator, _leader }));
        Assert.That(rows.All(r => r.Type == AdhocNotificationType.CompletedToCreator), Is.True);
        Assert.That(rows.All(r => r.DedupeKey.EndsWith($":{completed.Id}")), Is.True);
        using var payload = JsonDocument.Parse(rows[0].PayloadJson);
        Assert.That(payload.RootElement.GetProperty("title").GetString(),
            Is.EqualTo($"Worker {_recipient} har udført Skift filter"));
    }

    [Test]
    public async Task CompleteByCreator_QueuesNothingForTheCreator()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator), Model([_recipient]));
        await BackendConfigurationPnDbContext!.AdhocNotifications.ExecuteDeleteAsync();

        await Sut().SetCompleted(AdhocTestKit.Worker(_creator), task.Id, true);

        Assert.That(await RowsAsync(task.Id), Is.Empty);
    }

    [Test]
    public async Task WebUserCreator_GetsNoPush()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Owner(), Model([_recipient]));
        await BackendConfigurationPnDbContext!.AdhocNotifications.ExecuteDeleteAsync();

        await Sut().SetCompleted(AdhocTestKit.Worker(_recipient), task.Id, true);

        Assert.That(await RowsAsync(task.Id), Is.Empty, "a web user without a site has no app token");
    }

    [Test]
    public async Task UpdateAddingAWorker_QueuesNothing()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator), Model([_recipient]));
        await BackendConfigurationPnDbContext!.AdhocNotifications.ExecuteDeleteAsync();
        var edit = Model([_recipient, _other]);

        await Sut().UpdateTask(AdhocTestKit.Worker(_creator), task.Id, edit);

        Assert.That(await RowsAsync(task.Id), Is.Empty, "UpdateTask is not a push trigger (D-14)");
    }

    [Test]
    public async Task DedupeKey_IsTypeTaskSiteEvent_AndNotDuplicated()
    {
        var db = BackendConfigurationPnDbContext!;
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_creator), Model());
        var entity = await db.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);
        var access = await new AdhocAccessResolver(db).ResolveAsync(AdhocTestKit.Worker(_creator));

        for (var i = 0; i < 2; i++)
        {
            await AdhocNotificationOutbox.EnqueueAsync(db, access, AdhocNotificationType.Resent, entity, 4242,
                [_recipient, _creator], DateTime.UtcNow);
        }

        var rows = await RowsAsync(task.Id);
        Assert.That(rows.Select(r => r.DedupeKey), Is.EqualTo(new[] { $"2:{task.Id}:s{_recipient}:4242" }));
    }

    [Test]
    public void Render_TextsAreTheSpecTexts()
    {
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.Assigned, "Jane Doe", "Skift filter"),
            Is.EqualTo(("Jane Doe har givet dig en opgave", "Skift filter · Adhoc")));
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.Resent, "Jane Doe", "Skift filter"),
            Is.EqualTo(("Opgaven er sendt igen", "Skift filter · Adhoc")));
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.CompletedToCreator, "Jane Doe", "Skift filter"),
            Is.EqualTo(("Jane Doe har udført Skift filter", "Adhoc")));
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.Assigned, "Jane Doe", "Skift filter", "en-US"),
            Is.EqualTo(("Jane Doe gave you a task", "Skift filter · Adhoc")));
        Assert.That(AdhocNotificationOutbox.Render(AdhocNotificationType.CompletedToCreator, "", "Skift filter", "da"),
            Is.EqualTo(("En kollega har udført Skift filter", "Adhoc")));
    }
}
