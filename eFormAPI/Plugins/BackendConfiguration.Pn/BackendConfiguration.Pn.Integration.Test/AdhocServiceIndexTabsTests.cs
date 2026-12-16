#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>WS-H Task 4: the index tabs on Status, the four counts, the smart order, the period filter; History by Status (H9).</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceIndexTabsTests : TestBaseSetup
{
    // 2027-06-15 10:00 in Copenhagen (CEST).
    private static readonly DateTime Now = new(2027, 6, 15, 8, 0, 0, DateTimeKind.Utc);

    private Property _property = null!;

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow);
    }

    private BackendConfigurationAdhocService Sut()
    {
        var db = BackendConfigurationPnDbContext!;
        return AdhocTestKit.CreateSut(db, clock: new FixedClock(Now));
    }

    [SetUp]
    public async Task SetUpProperty()
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, false);
        _property = await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!);
    }

    /// <summary>A row written directly, so status, deadline and timestamps are exactly what the test needs.</summary>
    private async Task<AdhocTaskEntity> SeedAsync(string title, AdhocTaskStatus status, DateOnly? date = null,
        int? minutes = null, bool urgent = false, DateTime? completedAt = null, DateTime? archivedAt = null,
        DateTime? legacyDeadline = null)
    {
        var row = new AdhocTaskEntity
        {
            Title = title,
            Description = "",
            PropertyId = _property.Id,
            Urgent = urgent,
            DeadlineDate = date,
            DeadlineTimeMinutes = minutes,
            Deadline = legacyDeadline,
            CompletedAt = completedAt,
            ArchivedAt = archivedAt,
        };
        AdhocTransitions.ApplyStatus(row, status);
        await row.Create(BackendConfigurationPnDbContext!);
        return row;
    }

    private Task<AdhocTaskIndexResultModel> IndexAsync(AdhocTaskFiltersModel filters)
    {
        filters.PropertyId = _property.Id;
        return Sut().IndexTasks(AdhocTestKit.Owner(), filters);
    }

    private async Task SeedOnePerStatusAsync()
    {
        await SeedAsync("fordel", AdhocTaskStatus.ToDistribute);
        await SeedAsync("ny", AdhocTaskStatus.New);
        await SeedAsync("igang", AdhocTaskStatus.InProgress);
        await SeedAsync("udf", AdhocTaskStatus.Done, completedAt: Now.AddDays(-1));
        await SeedAsync("ark", AdhocTaskStatus.Archived, archivedAt: Now.AddDays(-1));
    }

    [TestCase(0, new[] { "igang", "ny" })]
    [TestCase(1, new[] { "udf" })]
    [TestCase(2, new[] { "ark" })]
    [TestCase(3, new[] { "fordel" })]
    public async Task Tabs_FilterByStatus_AndCountsAreIndependentOfTheTab(int tab, string[] expected)
    {
        await SeedOnePerStatusAsync();

        var result = await IndexAsync(new AdhocTaskFiltersModel { Tab = tab });

        Assert.That(result.Entities.Select(e => e.Title), Is.EquivalentTo(expected));
        Assert.That(result.Total, Is.EqualTo(expected.Length));
        Assert.That((result.OpenCount, result.CompletedCount, result.ArchivedCount, result.ToDistributeCount),
            Is.EqualTo((2, 1, 1, 1)));
    }

    [Test]
    public async Task DriftedRows_FromAnOldBuild_LandInDoneAndArchived_AndTheCountsMatch()
    {
        // Rows an old build wrote after the base bump: the legacy flags moved, Status stayed at New (or 0).
        await SeedRawAsync("drift done", AdhocTaskStatus.New, completed: true, archived: false);
        await SeedRawAsync("drift archived", AdhocTaskStatus.New, completed: true, archived: true);
        await SeedRawAsync("unspecified archived", AdhocTaskStatus.Unspecified, completed: false, archived: true);
        await SeedRawAsync("unspecified open", AdhocTaskStatus.Unspecified, completed: false, archived: false);
        await SeedAsync("ny", AdhocTaskStatus.New);

        var open = await IndexAsync(new AdhocTaskFiltersModel { Tab = 0 });
        var done = await IndexAsync(new AdhocTaskFiltersModel { Tab = 1 });
        var archived = await IndexAsync(new AdhocTaskFiltersModel { Tab = 2 });

        Assert.That(open.Entities.Select(e => e.Title), Is.EquivalentTo(new[] { "ny", "unspecified open" }));
        Assert.That(done.Entities.Select(e => e.Title), Is.EquivalentTo(new[] { "drift done" }));
        Assert.That(archived.Entities.Select(e => e.Title), Is.EquivalentTo(new[] { "drift archived", "unspecified archived" }));
        Assert.That((open.OpenCount, open.CompletedCount, open.ArchivedCount, open.ToDistributeCount), Is.EqualTo((2, 1, 2, 0)));
        Assert.That(done.Entities.Single().Status, Is.EqualTo(AdhocTaskStatus.Done), "the row reads its effective status");
    }

    /// <summary>A row with exactly these status columns, as an old build would have written it.</summary>
    private async Task SeedRawAsync(string title, AdhocTaskStatus status, bool completed, bool archived)
    {
        var row = new AdhocTaskEntity
        {
            Title = title, Description = "", PropertyId = _property.Id, Status = status, Completed = completed,
            Archived = archived, CompletedAt = completed ? Now.AddDays(-1) : null, ArchivedAt = archived ? Now.AddDays(-1) : null,
        };
        await row.Create(BackendConfigurationPnDbContext!);
    }

    [Test]
    public async Task ToDistributeCount_CountsFordelOnly()
    {
        await SeedAsync("fordel 1", AdhocTaskStatus.ToDistribute);
        await SeedAsync("fordel 2", AdhocTaskStatus.ToDistribute);
        await SeedAsync("ny", AdhocTaskStatus.New);

        var result = await IndexAsync(new AdhocTaskFiltersModel());

        Assert.That((result.ToDistributeCount, result.OpenCount), Is.EqualTo((2, 1)));
        Assert.That(result.Total, Is.EqualTo(3), "no tab and no status = every live task");
    }

    [Test]
    public async Task LegacyStatusFilter_KeepsTodaysMeaning()
    {
        await SeedOnePerStatusAsync();

        var open = await IndexAsync(new AdhocTaskFiltersModel { Status = AdhocTaskStatusFilter.Open });
        var completed = await IndexAsync(new AdhocTaskFiltersModel { Status = AdhocTaskStatusFilter.Completed });
        var archived = await IndexAsync(new AdhocTaskFiltersModel { Status = AdhocTaskStatusFilter.Archived });

        // Today's web page has no "Til fordeling" tab yet: its legacy "open" keeps showing fordel (§11.3).
        Assert.That(open.Entities.Select(e => e.Title), Is.EquivalentTo(new[] { "fordel", "ny", "igang" }));
        Assert.That(completed.Entities.Select(e => e.Title), Is.EquivalentTo(new[] { "udf" }));
        Assert.That(archived.Entities.Select(e => e.Title), Is.EquivalentTo(new[] { "ark" }));
    }

    [Test]
    public async Task SmartSort_OverdueThenUrgentThenDeadline()
    {
        var today = new DateOnly(2027, 6, 15);
        await SeedAsync("no deadline", AdhocTaskStatus.New);
        await SeedAsync("later", AdhocTaskStatus.New, today.AddDays(5));
        await SeedAsync("urgent later", AdhocTaskStatus.New, today.AddDays(9), urgent: true);
        await SeedAsync("today 12:00", AdhocTaskStatus.New, today, 720);
        await SeedAsync("today end of day", AdhocTaskStatus.New, today);
        await SeedAsync("today 09:00 (overdue)", AdhocTaskStatus.InProgress, today, 540);
        await SeedAsync("yesterday", AdhocTaskStatus.New, today.AddDays(-1));
        await SeedAsync("legacy last week", AdhocTaskStatus.New, legacyDeadline: new DateTime(2027, 6, 8, 0, 0, 0, DateTimeKind.Utc));

        var result = await IndexAsync(new AdhocTaskFiltersModel { Tab = 0, SortColumn = "smart" });

        Assert.That(result.Entities.Select(e => e.Title).ToList(), Is.EqualTo(new[]
        {
            // overdue (dated rows by date, the pre-backfill legacy row after them)
            "yesterday", "today 09:00 (overdue)", "legacy last week",
            // then urgent
            "urgent later",
            // then by deadline: date, time, end of day, no deadline last
            "today 12:00", "today end of day", "later", "no deadline",
        }));
        Assert.That(result.Entities.Single(e => e.Title == "today 09:00 (overdue)").DeadlineState, Is.EqualTo("overdue"));
        Assert.That(result.Entities.Single(e => e.Title == "yesterday").DeadlineState, Is.EqualTo("yesterday"));
        Assert.That(result.Entities.Single(e => e.Title == "today 12:00").DeadlineState, Is.EqualTo("today"));
    }

    [Test]
    public async Task DoneTab_NewestFirst()
    {
        await SeedAsync("old", AdhocTaskStatus.Done, completedAt: Now.AddDays(-3));
        await SeedAsync("new", AdhocTaskStatus.Done, completedAt: Now.AddHours(-1));
        await SeedAsync("middle", AdhocTaskStatus.Done, completedAt: Now.AddDays(-1));

        var result = await IndexAsync(new AdhocTaskFiltersModel { Tab = 1 });

        Assert.That(result.Entities.Select(e => e.Title), Is.EqualTo(new[] { "new", "middle", "old" }));
    }

    [Test]
    public async Task PeriodFilter_UsesTenantLocalDays()
    {
        // 2027-06-09 22:30Z is already 2027-06-10 00:30 in Copenhagen; 2027-06-10 21:59Z is 23:59 the same local day.
        await SeedAsync("just after local midnight", AdhocTaskStatus.Done, completedAt: new DateTime(2027, 6, 9, 22, 30, 0, DateTimeKind.Utc));
        await SeedAsync("late local evening", AdhocTaskStatus.Done, completedAt: new DateTime(2027, 6, 10, 21, 59, 0, DateTimeKind.Utc));
        await SeedAsync("previous local day", AdhocTaskStatus.Done, completedAt: new DateTime(2027, 6, 9, 21, 30, 0, DateTimeKind.Utc));
        await SeedAsync("next local day", AdhocTaskStatus.Done, completedAt: new DateTime(2027, 6, 10, 22, 30, 0, DateTimeKind.Utc));

        var result = await IndexAsync(new AdhocTaskFiltersModel
        {
            Tab = 1,
            CompletedFrom = new DateTime(2027, 6, 10),
            CompletedTo = new DateTime(2027, 6, 10),
        });

        Assert.That(result.Entities.Select(e => e.Title),
            Is.EquivalentTo(new[] { "just after local midnight", "late local evening" }));
    }

    [Test]
    public async Task Counts_DoneAndArchived_FollowThePeriod()
    {
        await SeedAsync("done in", AdhocTaskStatus.Done, completedAt: new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc));
        await SeedAsync("done out", AdhocTaskStatus.Done, completedAt: new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc));
        await SeedAsync("arch in", AdhocTaskStatus.Archived, archivedAt: new DateTime(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc));
        await SeedAsync("arch out", AdhocTaskStatus.Archived, archivedAt: new DateTime(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc));

        var result = await IndexAsync(new AdhocTaskFiltersModel
        {
            Tab = 1, CompletedFrom = new DateTime(2026, 11, 1), CompletedTo = new DateTime(2026, 11, 10),
        });

        Assert.That((result.CompletedCount, result.ArchivedCount, result.Total), Is.EqualTo((1, 1, 1)));
    }

    [Test]
    public async Task Counts_OpenAndToDistribute_IgnoreThePeriod()
    {
        await SeedAsync("ny", AdhocTaskStatus.New);
        await SeedAsync("igang", AdhocTaskStatus.InProgress);
        await SeedAsync("fordel", AdhocTaskStatus.ToDistribute);

        var result = await IndexAsync(new AdhocTaskFiltersModel
        {
            Tab = 0, CompletedFrom = new DateTime(2026, 11, 1), CompletedTo = new DateTime(2026, 11, 10),
        });

        Assert.That((result.OpenCount, result.ToDistributeCount), Is.EqualTo((2, 1)));
    }

    [Test]
    public async Task Counts_OpenEndedPeriod()
    {
        await SeedAsync("early", AdhocTaskStatus.Done, completedAt: new DateTime(2026, 11, 2, 10, 0, 0, DateTimeKind.Utc));
        await SeedAsync("late", AdhocTaskStatus.Done, completedAt: new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc));
        await SeedAsync("arch early", AdhocTaskStatus.Archived, archivedAt: new DateTime(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc));
        await SeedAsync("arch late", AdhocTaskStatus.Archived, archivedAt: new DateTime(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc));

        var fromOnly = await IndexAsync(new AdhocTaskFiltersModel { Tab = 1, CompletedFrom = new DateTime(2026, 11, 10) });
        var toOnly = await IndexAsync(new AdhocTaskFiltersModel { Tab = 1, CompletedTo = new DateTime(2026, 11, 10) });

        Assert.That(fromOnly.CompletedCount, Is.EqualTo(fromOnly.Entities.Count));
        Assert.That((fromOnly.CompletedCount, fromOnly.ArchivedCount), Is.EqualTo((1, 1)));
        Assert.That(toOnly.CompletedCount, Is.EqualTo(toOnly.Entities.Count));
        Assert.That((toOnly.CompletedCount, toOnly.ArchivedCount), Is.EqualTo((1, 1)));
    }

    [Test]
    public async Task Counts_ToDayIncludesLateEvening()
    {
        // 2026-11-10 22:30Z is 23:30 in Copenhagen (CET).
        await SeedAsync("late evening", AdhocTaskStatus.Done, completedAt: new DateTime(2026, 11, 10, 22, 30, 0, DateTimeKind.Utc));

        var result = await IndexAsync(new AdhocTaskFiltersModel { Tab = 1, CompletedTo = new DateTime(2026, 11, 10) });

        Assert.That(result.CompletedCount, Is.EqualTo(1));
    }

    [Test]
    public async Task History_ListsArchivedNeverCompletedAtArchivedAt()
    {
        var archivedAt = new DateTime(2027, 6, 1, 9, 0, 0, DateTimeKind.Utc);
        var row = await SeedAsync("archived open", AdhocTaskStatus.Archived, archivedAt: archivedAt);
        await SeedAsync("open", AdhocTaskStatus.New);

        var core = Substitute.For<IEFormCoreService>();
        var db = BackendConfigurationPnDbContext!;
        core.GetCore().Returns(GetCore());
        var sut = AdhocTestKit.CreateSut(db, core);

        var history = await sut.ListHistory(AdhocTestKit.Owner(), new AdhocHistoryFiltersModel { PropertyId = _property.Id });

        var only = history.Entities.Single();
        Assert.That((only.TaskId, only.CompletedAt, only.Status), Is.EqualTo((row.Id, archivedAt, AdhocTaskStatusFilter.Archived)));
    }
}
