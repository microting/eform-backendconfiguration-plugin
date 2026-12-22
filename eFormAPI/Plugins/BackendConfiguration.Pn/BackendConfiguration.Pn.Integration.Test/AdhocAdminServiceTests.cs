#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>WS-H Task 6: the owner-only one-off fixes - deadline backfill (spec §7.3) and the Status re-sync (WS-C D5).</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocAdminServiceTests : TestBaseSetup
{
    private Property _property = null!;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        // Each test starts from no tasks: the counts are global.
        await db.AdhocTaskVersions.ExecuteDeleteAsync();
        await db.AdhocTasks.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        _property = await AdhocTestKit.CreatePropertyAsync(db);
    }

    private AdhocAdminService Sut(IAdhocChangeSignal? signal = null) => new(BackendConfigurationPnDbContext!, signal);

    private async Task<AdhocTaskEntity> SeedAsync(DateTime? deadline = null, AdhocTaskStatus status = AdhocTaskStatus.New,
        bool completed = false, bool archived = false, DateOnly? deadlineDate = null)
    {
        var row = new AdhocTaskEntity
        {
            Title = "Old", Description = "", PropertyId = _property.Id, Deadline = deadline, DeadlineDate = deadlineDate,
            Status = status, Completed = completed, Archived = archived,
        };
        await row.Create(BackendConfigurationPnDbContext!);
        return row;
    }

    private async Task<AdhocTaskEntity> RowAsync(int id) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == id);

    [Test]
    public async Task Backfill_DryRun_CountsPerRule_AndWritesNothing()
    {
        var midnight = await SeedAsync(new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc));
        await SeedAsync(new DateTime(2027, 1, 14, 23, 30, 0, DateTimeKind.Utc));
        await SeedAsync(new DateTime(2027, 1, 16, 9, 0, 0, DateTimeKind.Utc));
        await SeedAsync(new DateTime(2027, 1, 16, 9, 0, 0, DateTimeKind.Utc), deadlineDate: new DateOnly(2027, 1, 16));
        await SeedAsync();

        var result = await Sut().BackfillDeadlinesAsync(true);

        Assert.That((result.DryRun, result.Candidates, result.MidnightTakenAsDate, result.InstantConverted, result.Written),
            Is.EqualTo((true, 3, 1, 2, 0)));
        Assert.That((await RowAsync(midnight.Id)).DeadlineDate, Is.Null);
    }

    [Test]
    public async Task Backfill_Writes_AndIsIdempotent()
    {
        var midnight = await SeedAsync(new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc));
        // 23:30Z on the 14th is the 15th in Copenhagen.
        var instant = await SeedAsync(new DateTime(2027, 1, 14, 23, 30, 0, DateTimeKind.Utc));
        var before = await RowAsync(instant.Id);

        var first = await Sut().BackfillDeadlinesAsync(false);
        var second = await Sut().BackfillDeadlinesAsync(false);

        Assert.That((first.Written, second.Candidates, second.Written), Is.EqualTo((2, 0, 0)));
        Assert.That((await RowAsync(midnight.Id)).DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
        var after = await RowAsync(instant.Id);
        Assert.That(after.DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
        Assert.That((after.Version, after.EditVersion, after.Deadline),
            Is.EqualTo((before.Version, before.EditVersion, before.Deadline)), "a direct column update");
    }

    [Test]
    public async Task LegacyDeadlineOnly_ReadsItsDate_BeforeAndAfterBackfill()
    {
        var legacy = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var row = await SeedAsync(legacy);
        var service = AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

        var before = await service.GetTask(AdhocTestKit.Owner(), row.Id);
        await Sut().BackfillDeadlinesAsync(false);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        var after = await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!).GetTask(AdhocTestKit.Owner(), row.Id);

        Assert.That((before.DeadlineDate, before.Deadline), Is.EqualTo(((DateOnly?)new DateOnly(2027, 1, 15), (DateTime?)legacy)));
        Assert.That((after.DeadlineDate, after.Deadline, after.DeadlineState),
            Is.EqualTo((before.DeadlineDate, before.Deadline, before.DeadlineState)));
    }

    [Test]
    public async Task ResyncStatus_FixesDrift_AndIsIdempotent()
    {
        // Rows as an old build wrote them after the base bump: the booleans moved, Status stayed at New.
        var completed = await SeedAsync(completed: true);
        var archived = await SeedAsync(completed: true, archived: true);
        var archivedOpen = await SeedAsync(archived: true);
        var open = await SeedAsync();
        var inProgress = await SeedAsync(status: AdhocTaskStatus.InProgress, completed: true);

        var dry = await Sut().ResyncStatusAsync(true);
        Assert.That((dry.TasksToDone, dry.TasksToArchived, dry.Written), Is.EqualTo((1, 2, 0)));
        Assert.That(dry.VersionRowsToFix, Is.GreaterThanOrEqualTo(0));
        Assert.That((await RowAsync(completed.Id)).Status, Is.EqualTo(AdhocTaskStatus.New), "a dry run writes nothing");

        var real = await Sut().ResyncStatusAsync(false);
        var again = await Sut().ResyncStatusAsync(false);

        Assert.That(real.Written, Is.GreaterThanOrEqualTo(3));
        Assert.That((again.TasksToDone, again.TasksToArchived, again.VersionRowsToFix, again.Written), Is.EqualTo((0, 0, 0, 0)));
        Assert.That((await RowAsync(completed.Id)).Status, Is.EqualTo(AdhocTaskStatus.Done));
        Assert.That((await RowAsync(archived.Id)).Status, Is.EqualTo(AdhocTaskStatus.Archived));
        Assert.That((await RowAsync(archivedOpen.Id)).Status, Is.EqualTo(AdhocTaskStatus.Archived));
        Assert.That((await RowAsync(open.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That((await RowAsync(inProgress.Id)).Status, Is.EqualTo(AdhocTaskStatus.InProgress), "rows off New are untouched");
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskVersions
            .CountAsync(v => v.Status == AdhocTaskStatus.New && (v.Completed || v.Archived)), Is.Zero);
    }

    private async Task AgeAsync(params int[] ids) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => ids.Contains(t.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)));

    [Test]
    public async Task Backfill_touches_updated_at()
    {
        var a = await SeedAsync(new DateTime(2027, 1, 16, 9, 0, 0, DateTimeKind.Utc));
        var skipped = await SeedAsync();
        await AgeAsync(a.Id, skipped.Id);
        var before = (await RowAsync(a.Id)).UpdatedAt;

        await Sut().BackfillDeadlinesAsync(true);
        Assert.That((await RowAsync(a.Id)).UpdatedAt, Is.EqualTo(before), "a dry run touches nothing");

        await Sut().BackfillDeadlinesAsync(false);
        Assert.That((await RowAsync(a.Id)).UpdatedAt, Is.GreaterThan(before));
        Assert.That((await RowAsync(skipped.Id)).UpdatedAt, Is.EqualTo(before), "an untouched task keeps its UpdatedAt");
    }

    [Test]
    public async Task Resync_touches_updated_at()
    {
        var drifted = await SeedAsync(completed: true);
        var open = await SeedAsync();
        await AgeAsync(drifted.Id, open.Id);
        var before = (await RowAsync(drifted.Id)).UpdatedAt;

        await Sut().ResyncStatusAsync(true);
        Assert.That((await RowAsync(drifted.Id)).UpdatedAt, Is.EqualTo(before), "a dry run touches nothing");

        await Sut().ResyncStatusAsync(false);
        Assert.That((await RowAsync(drifted.Id)).UpdatedAt, Is.GreaterThan(before));
        Assert.That((await RowAsync(open.Id)).UpdatedAt, Is.EqualTo(before));
    }

    [Test]
    public async Task Backfill_and_resync_signal_their_ids()
    {
        var withDeadline = await SeedAsync(new DateTime(2027, 1, 16, 9, 0, 0, DateTimeKind.Utc));
        var drifted = await SeedAsync(completed: true);
        await SeedAsync();
        var signal = Substitute.For<IAdhocChangeSignal>();

        await Sut(signal).BackfillDeadlinesAsync(true);
        await Sut(signal).ResyncStatusAsync(true);
        signal.DidNotReceiveWithAnyArgs().Changed(default!);
        await signal.DidNotReceive().FlushAsync();

        await Sut(signal).BackfillDeadlinesAsync(false);
        signal.Received(1).Changed(Arg.Is<IReadOnlyCollection<int>>(c => c.SequenceEqual(new[] { withDeadline.Id })),
            Arg.Any<string>());
        await signal.Received(1).FlushAsync();

        await Sut(signal).ResyncStatusAsync(false);
        signal.Received(1).Changed(Arg.Is<IReadOnlyCollection<int>>(c => c.SequenceEqual(new[] { drifted.Id })),
            Arg.Any<string>());
        await signal.Received(2).FlushAsync();
    }
}
