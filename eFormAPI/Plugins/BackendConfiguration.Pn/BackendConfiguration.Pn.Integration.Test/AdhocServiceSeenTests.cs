#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>MarkSeen and SeenTaskIds (spec §13.4, WS-K K1/K3): one row and one Seen event per task and site.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceSeenTests : TestBaseSetup
{
    private int _property;
    private int _creator;
    private int _recipient;
    private int _outsider;

    private readonly List<BackendConfigurationPnDbContext> _freshContexts = [];

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_creator, _recipient, _outsider) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _creator, _recipient, _outsider);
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

    /// <summary>The service on its own context, as a separate request has.</summary>
    private BackendConfigurationAdhocService FreshSut()
    {
        var db = CreateFreshBackendConfigurationDbContext();
        _freshContexts.Add(db);
        return AdhocTestKit.CreateSut(db);
    }

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

    private static AdhocActor App(int site) => AdhocTestKit.Worker(site, newClient: true);

    private Task<AdhocTaskModel> CreateAsync(int propertyId, params int[] assigned) =>
        Sut().CreateTask(App(_creator), new AdhocTaskCreateModel
        {
            Title = "Skift filter",
            Description = "Ventilation",
            PropertyId = propertyId,
            AssignedWorkerIds = [..assigned],
            PhotoIds = [],
        });

    private Task<int> SeenRowsAsync(int taskId) =>
        BackendConfigurationPnDbContext!.AdhocTaskSeen.AsNoTracking().CountAsync(s => s.AdhocTaskId == taskId);

    private Task<int> SeenEventsAsync(int taskId) =>
        BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .CountAsync(e => e.AdhocTaskId == taskId && e.Type == AdhocEventType.Seen);

    private Task<Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.AdhocTaskEntity> RowAsync(int taskId) =>
        BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);

    [Test]
    public async Task MarkSeen_FirstCall_WritesRowAndOneSeenEvent_AndTouchesTheTask()
    {
        var task = await CreateAsync(_property, _recipient);
        var before = await RowAsync(task.Id);
        var versionsBefore = await BackendConfigurationPnDbContext!.AdhocTaskVersions.AsNoTracking()
            .CountAsync(v => v.AdhocTaskEntityId == task.Id);
        await AdhocTestKit.SetUpdatedAtAsync(BackendConfigurationPnDbContext!, task.Id, DateTime.UtcNow.AddHours(-1));

        await FreshSut().MarkSeen(App(_recipient), task.Id);

        var rows = await BackendConfigurationPnDbContext!.AdhocTaskSeen.AsNoTracking()
            .Where(s => s.AdhocTaskId == task.Id).ToListAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].SiteId, Is.EqualTo(_recipient));
        Assert.That(rows[0].FirstSeenAt.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(rows[0].FirstSeenAt, Is.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromMinutes(1)));

        var events = await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == task.Id && e.Type == AdhocEventType.Seen).ToListAsync();
        Assert.That(events, Has.Count.EqualTo(1));
        Assert.That(events[0].ActorSiteId, Is.EqualTo(_recipient));

        var after = await RowAsync(task.Id);
        Assert.That(after.UpdatedAt, Is.GreaterThan(DateTime.UtcNow.AddMinutes(-1)));
        Assert.That(after.EditVersion, Is.EqualTo(before.EditVersion));
        Assert.That(after.Status, Is.EqualTo(before.Status));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskVersions.AsNoTracking()
            .CountAsync(v => v.AdhocTaskEntityId == task.Id), Is.EqualTo(versionsBefore));
    }

    [Test]
    public async Task MarkSeen_Repeated_IsANoOp()
    {
        var task = await CreateAsync(_property, _recipient);
        await FreshSut().MarkSeen(App(_recipient), task.Id);
        var rewound = DateTime.UtcNow.AddHours(-1);
        await AdhocTestKit.SetUpdatedAtAsync(BackendConfigurationPnDbContext!, task.Id, rewound);

        await FreshSut().MarkSeen(App(_recipient), task.Id);

        Assert.That(await SeenRowsAsync(task.Id), Is.EqualTo(1));
        Assert.That(await SeenEventsAsync(task.Id), Is.EqualTo(1));
        Assert.That((await RowAsync(task.Id)).UpdatedAt, Is.EqualTo(rewound).Within(TimeSpan.FromSeconds(1)));
    }

    [Test]
    public async Task MarkSeen_Concurrent_FirstCalls_WriteOneRowAndOneEvent()
    {
        var task = await CreateAsync(_property, _recipient);
        // Both calls pass the "already seen?" check and open their transactions before either inserts: the loser
        // waits on the unique (task, site) index and then takes the duplicate-key branch (K3).
        var barrier = new SeenInsertBarrier(2);
        var (a, b) = (BarrierSut(barrier), BarrierSut(barrier));

        await Assert.DoesNotThrowAsync(() => Task.WhenAll(
            a.MarkSeen(App(_recipient), task.Id),
            b.MarkSeen(App(_recipient), task.Id)));

        // More than two when InnoDB picks a deadlock victim (both hold the task row's FK lock) and the execution
        // strategy re-runs that call's transaction; it then ends in the duplicate-key branch as well.
        Assert.That(barrier.Arrived, Is.GreaterThanOrEqualTo(2), "both calls reached the insert");
        Assert.That(await SeenRowsAsync(task.Id), Is.EqualTo(1));
        Assert.That(await SeenEventsAsync(task.Id), Is.EqualTo(1));
    }

    /// <summary>The service on its own context, held at <paramref name="barrier"/> before it saves its seen row.</summary>
    private BackendConfigurationAdhocService BarrierSut(SeenInsertBarrier barrier)
    {
        var connection = BackendConfigurationPnDbContext!.Database.GetConnectionString()!;
        var db = new BackendConfigurationPnDbContext(new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
            .UseMySql(connection, ServerVersion.AutoDetect(connection), o => o.EnableRetryOnFailure())
            .AddInterceptors(barrier)
            .Options);
        _freshContexts.Add(db);
        return AdhocTestKit.CreateSut(db);
    }

    /// <summary>
    /// Holds each context's first save of an AdhocTaskSeen row until <c>participants</c> contexts have reached it
    /// (inside their transactions), so the inserts race on the unique index.
    /// </summary>
    private sealed class SeenInsertBarrier(int participants) : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public int Arrived => Volatile.Read(ref _arrived);

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var addsSeen = eventData.Context!.ChangeTracker.Entries<Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.AdhocTaskSeen>()
                .Any(e => e.State == EntityState.Added);
            if (addsSeen && eventData.Context.Database.CurrentTransaction != null)
            {
                if (Interlocked.Increment(ref _arrived) == participants)
                {
                    _all.TrySetResult();
                }

                await _all.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return result;
        }
    }

    [TestCase(AdhocTaskStatus.ToDistribute)]
    [TestCase(AdhocTaskStatus.Done)]
    [TestCase(AdhocTaskStatus.Archived)]
    public async Task MarkSeen_AnyStatus_IsAllowed_AndKeepsTheStatus(AdhocTaskStatus status)
    {
        int viewer;
        AdhocTaskModel task;
        if (status == AdhocTaskStatus.ToDistribute)
        {
            await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);
            task = await CreateAsync(_property);
            viewer = _creator;
        }
        else
        {
            task = await CreateAsync(_property, _recipient);
            task = await Sut().SetCompleted(App(_recipient), task.Id, true);
            if (status == AdhocTaskStatus.Archived)
            {
                task = await Sut().Archive(App(_creator), task.Id);
            }

            viewer = _recipient;
        }

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(status));

        await FreshSut().MarkSeen(App(viewer), task.Id);

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(status));
        Assert.That(await SeenEventsAsync(task.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task MarkSeen_NotAViewer_IsUnauthorized_AndWritesNothing()
    {
        var task = await CreateAsync(_property, _recipient);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => FreshSut().MarkSeen(App(_outsider), task.Id));

        Assert.That(await SeenRowsAsync(task.Id), Is.EqualTo(0));
        Assert.That(await SeenEventsAsync(task.Id), Is.EqualTo(0));
    }

    [Test]
    public async Task MarkSeen_WebUser_IsUnauthorized()
    {
        var task = await CreateAsync(_property, _recipient);

        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() => FreshSut().MarkSeen(AdhocTestKit.Owner(), task.Id));

        Assert.That(await SeenRowsAsync(task.Id), Is.EqualTo(0));
    }

    [Test]
    public async Task MarkSeen_MultiSiteWorker_SeenOnceAcrossSites()
    {
        var (s1, s2) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, _property, s1);
        await AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, s2);
        var task = await CreateAsync(_property, s1);
        // The primary site is the one on property B: the seen row is still stamped with the site on the task's property.
        var actor = AdhocActor.AppWorker(s2, "Jane Doe", AdhocTestKit.NewClientVersion, [s1, s2]);

        await FreshSut().MarkSeen(actor, task.Id);

        var row = await BackendConfigurationPnDbContext!.AdhocTaskSeen.AsNoTracking().SingleAsync(s => s.AdhocTaskId == task.Id);
        Assert.That(row.SiteId, Is.EqualTo(s1));
        Assert.That(await FreshSut().SeenTaskIds(actor, [task.Id]), Is.EquivalentTo(new[] { task.Id }));

        await FreshSut().MarkSeen(AdhocActor.AppWorker(s1, "Jane Doe", AdhocTestKit.NewClientVersion, [s1, s2]), task.Id);

        Assert.That(await SeenEventsAsync(task.Id), Is.EqualTo(1));
    }

    [Test]
    public async Task SeenTaskIds_ReturnsOnlyTheCallersSeenTasks()
    {
        var t1 = await CreateAsync(_property, _recipient, _outsider);
        var t2 = await CreateAsync(_property, _recipient, _outsider);
        var t3 = await CreateAsync(_property, _recipient, _outsider);
        await FreshSut().MarkSeen(App(_recipient), t1.Id);
        await FreshSut().MarkSeen(App(_outsider), t2.Id);

        var seen = await FreshSut().SeenTaskIds(App(_recipient), [t1.Id, t2.Id, t3.Id]);

        Assert.That(seen, Is.EquivalentTo(new[] { t1.Id }));
        Assert.That(await FreshSut().SeenTaskIds(App(_recipient), []), Is.Empty);
    }
}
