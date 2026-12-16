#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>WS-H Task 5: the timeline on read - event rows in order, synthesis for old tasks, SeenBy (spec §14).</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceEventReadTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    private const int Creator = 83001;
    private const int Recipient = 83002;

    private BackendConfigurationAdhocService _sut = null!;
    private Property _property = null!;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        _sut = AdhocTestKit.CreateSut(db);
        _property = await AdhocTestKit.CreatePropertyAsync(db);
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property.Id, Creator);
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property.Id, Recipient);
    }

    [Test]
    public async Task GetTask_ReturnsEventsInOrder()
    {
        var creator = AdhocTestKit.Worker(Creator);
        var task = await _sut.CreateTask(creator, new AdhocTaskCreateModel
        {
            Title = "Leaking tap", PropertyId = _property.Id, AssignedWorkerIds = [Recipient],
        });
        await _sut.AddComment(AdhocTestKit.Worker(Recipient), task.Id, "On it");
        await _sut.SetCompleted(AdhocTestKit.Worker(Recipient), task.Id, true);

        var read = await _sut.GetTask(creator, task.Id);

        Assert.That(read.Events.Select(e => e.Type), Is.EqualTo(new[]
        {
            AdhocEventType.Created, AdhocEventType.Started, AdhocEventType.Completed,
        }));
        Assert.That(read.Events.All(e => !e.Synthesized && e.Id > 0), Is.True);
        Assert.That(read.Events[1].ActorSiteId, Is.EqualTo(Recipient));
        Assert.That(read.Events[2].ActorName, Is.EqualTo($"Worker {Recipient}"));
    }

    [Test]
    public async Task WebDispatch_CarriesTheAddedSites()
    {
        var task = await _sut.CreateTask(AdhocTestKit.Owner(), new AdhocTaskCreateModel
        {
            Title = "Leaking tap", PropertyId = _property.Id, AssignedWorkerIds = [Recipient],
        });

        var dispatched = (await _sut.GetTask(AdhocTestKit.Owner(), task.Id)).Events.Single(e => e.Type == AdhocEventType.Dispatched);

        Assert.That((dispatched.AddedSiteIds, dispatched.RemovedSiteIds), Is.EqualTo((new[] { Recipient }, Array.Empty<int>())));
    }

    [Test]
    public async Task OldTask_SynthesizesCreatedReassignedCompleted_WithoutWriting()
    {
        // A pre-S3 row: no events, an assignment-log row, a completion.
        var db = BackendConfigurationPnDbContext!;
        var row = new AdhocTaskEntity
        {
            Title = "Old", Description = "", PropertyId = _property.Id, CreatedByWorkerId = Creator,
            CreatedByName = "Jane Doe", Completed = true, Status = AdhocTaskStatus.Done,
            CompletedByWorkerId = Recipient, CompletedByName = "John Doe", CompletedAt = DateTime.UtcNow,
        };
        await row.Create(db);
        await new AdhocTaskAssignmentLog
        {
            AdhocTaskId = row.Id, ChangedByWorkerId = Creator,
            FromWorkerIdsJson = JsonSerializer.Serialize(new[] { Creator }),
            ToWorkerIdsJson = JsonSerializer.Serialize(new[] { Recipient }),
        }.Create(db);

        var read = await _sut.GetTask(AdhocTestKit.Owner(), row.Id);

        Assert.That(read.Events.Select(e => e.Type), Is.EqualTo(new[]
        {
            AdhocEventType.Created, AdhocEventType.Reassigned, AdhocEventType.Completed,
        }));
        Assert.That(read.Events.All(e => e.Synthesized && e.Id == 0), Is.True);
        Assert.That((read.Events[0].ActorName, read.Events[2].ActorName), Is.EqualTo(("Jane Doe", "John Doe")));
        Assert.That((read.Events[1].AddedSiteIds, read.Events[1].RemovedSiteIds),
            Is.EqualTo((new[] { Recipient }, new[] { Creator })));
        Assert.That(await db.AdhocTaskEvents.CountAsync(e => e.AdhocTaskId == row.Id), Is.Zero, "nothing is written back");
    }

    [Test]
    public async Task OldTaskCompletedAfterS3_KeepsTheRealCompletedEvent_AndSynthesizesOnlyCreated()
    {
        var row = new AdhocTaskEntity
        {
            Title = "Old", Description = "", PropertyId = _property.Id, CreatedByWorkerId = Creator, CreatedByName = "Jane Doe",
        };
        await row.Create(BackendConfigurationPnDbContext!);

        await _sut.SetCompleted(AdhocTestKit.Worker(Creator), row.Id, true);
        var read = await _sut.GetTask(AdhocTestKit.Owner(), row.Id);

        Assert.That(read.Events.Select(e => (e.Type, e.Synthesized)), Is.EqualTo(new[]
        {
            (AdhocEventType.Created, true), (AdhocEventType.Completed, false),
        }));
    }

    [Test]
    public async Task SeenBy_ComesFromSeenEvents()
    {
        var task = await _sut.CreateTask(AdhocTestKit.Worker(Creator), new AdhocTaskCreateModel
        {
            Title = "Leaking tap", PropertyId = _property.Id, AssignedWorkerIds = [Recipient],
        });
        var seenAt = new DateTime(2027, 1, 15, 9, 0, 0, DateTimeKind.Utc);
        await new AdhocTaskEvent
        {
            AdhocTaskId = task.Id, Type = AdhocEventType.Seen, ActorKind = AdhocActorKind.Worker,
            ActorSiteId = Recipient, ActorName = "John Doe", OccurredAt = seenAt, Channel = AdhocChannel.App,
        }.Create(BackendConfigurationPnDbContext!);

        var read = await _sut.GetTask(AdhocTestKit.Owner(), task.Id);

        var seen = read.SeenBy.Single();
        Assert.That((seen.Name, seen.At), Is.EqualTo(("John Doe", seenAt)));
    }
}
