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
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>WS-H Task 3: deadline date + time in the tenant zone (spec §8, H1), the deadline chip and the zone in GET me.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceDeadlineTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    private const int Creator = 82001;

    private Property _property = null!;

    /// <summary>A clock stopped at one instant.</summary>
    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
    }

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await SetZoneAsync(null);
        _property = await AdhocTestKit.CreatePropertyAsync(db);
        await AdhocTestKit.GrantPropertyAccessAsync(db, _property.Id, Creator);
    }

    private BackendConfigurationAdhocService Sut(DateTime? utcNow = null)
    {
        var db = BackendConfigurationPnDbContext!;
        return AdhocTestKit.CreateSut(db, clock: utcNow.HasValue ? new FixedClock(utcNow.Value) : null);
    }

    /// <summary>Sets (or removes, for null) BackendConfigurationSettings:AdhocTimeZone.</summary>
    private async Task SetZoneAsync(string? zoneId)
    {
        var db = BackendConfigurationPnDbContext!;
        await db.PluginConfigurationValues.Where(x => x.Name == AdhocTimeZone.SettingName).ExecuteDeleteAsync();
        if (zoneId != null)
        {
            await db.Database.ExecuteSqlRawAsync(
                @"INSERT INTO `PluginConfigurationValues`
                      (`Name`, `Value`, `CreatedAt`, `UpdatedAt`, `Version`, `WorkflowState`, `CreatedByUserId`, `UpdatedByUserId`)
                  VALUES ({0}, {1}, {2}, {2}, 1, {3}, 1, 1)",
                AdhocTimeZone.SettingName, zoneId, DateTime.UtcNow, Constants.WorkflowStates.Created);
        }
    }

    private AdhocTaskCreateModel Model(DateTime? deadline = null, DateOnly? date = null, int? minutes = null) => new()
    {
        Title = "Leaking tap",
        PropertyId = _property.Id,
        Deadline = deadline,
        DeadlineDate = date,
        DeadlineTimeMinutes = minutes,
    };

    private async Task<AdhocTaskEntity> RowAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);

    [Test]
    public async Task NewClientDeadline_StoresDateAndTime_AndDerivesLegacyMidnight()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(Creator, true), Model(date: new DateOnly(2027, 1, 15), minutes: 870));

        var row = await RowAsync(task.Id);
        Assert.That((row.DeadlineDate, row.DeadlineTimeMinutes), Is.EqualTo(((DateOnly?)new DateOnly(2027, 1, 15), (int?)870)));
        Assert.That(row.Deadline, Is.EqualTo(new DateTime(2027, 1, 14, 23, 0, 0)));
        Assert.That(task.Deadline, Is.EqualTo(new DateTime(2027, 1, 14, 23, 0, 0)));
    }

    [Test]
    public async Task OldClientDeadline_IsEchoedExactly_AndGetsItsDate()
    {
        var sent = new DateTime(2027, 1, 15, 14, 30, 0, DateTimeKind.Utc);
        var task = await Sut().CreateTask(AdhocTestKit.Worker(Creator), Model(deadline: sent));

        Assert.That(task.Deadline, Is.EqualTo(sent));
        Assert.That(task.DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
        Assert.That((await RowAsync(task.Id)).DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
    }

    [Test]
    public async Task OldClientEcho_KeepsTheTimeANewClientSet()
    {
        var sut = Sut();
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator, true), Model(date: new DateOnly(2027, 1, 15), minutes: 870));

        // An old build saves the task again, sending back the legacy Timestamp it was given.
        var updated = await sut.UpdateTask(AdhocTestKit.Worker(Creator), task.Id, Model(deadline: task.Deadline));

        Assert.That((updated.DeadlineDate, updated.DeadlineTimeMinutes), Is.EqualTo(((DateOnly?)new DateOnly(2027, 1, 15), (int?)870)));
    }

    [Test]
    public async Task WebWallClockMidnight_TakesTheDatePart()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Owner(), Model(deadline: new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc)));

        Assert.That((await RowAsync(task.Id)).DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
    }

    [TestCase(1440)]
    [TestCase(-1)]
    public async Task TimeMinutesOutOfRange_IsInvalidArgument(int minutes)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Sut().CreateTask(AdhocTestKit.Worker(Creator, true), Model(date: new DateOnly(2027, 1, 15), minutes: minutes)));
    }

    [Test]
    public async Task LegacyDeadlineOnly_ReadsItsDate_BeforeBackfill()
    {
        // A web row from before M6: wall clock with a literal Z, no DeadlineDate. The after-backfill half is in
        // AdhocAdminServiceTests.
        var legacy = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);
        var row = new AdhocTaskEntity { Title = "Old", Description = "", PropertyId = _property.Id, CreatedByWorkerId = Creator, Deadline = legacy };
        await row.Create(BackendConfigurationPnDbContext!);

        var read = await Sut().GetTask(AdhocTestKit.Owner(), row.Id);

        Assert.That((read.DeadlineDate, read.Deadline), Is.EqualTo(((DateOnly?)new DateOnly(2027, 1, 15), (DateTime?)legacy)));
        Assert.That((await RowAsync(row.Id)).DeadlineDate, Is.Null, "a read writes nothing back");
    }

    [TestCase("2027-03-28T01:29:00Z", 150, "today", Description = "02:30 does not exist in Copenhagen; it is read as 03:30 CEST = 01:30Z")]
    [TestCase("2027-03-28T01:31:00Z", 150, "overdue")]
    [TestCase("2027-10-31T01:29:00Z", 150, "today", Description = "02:30 exists twice; read as standard time = 01:30Z")]
    [TestCase("2027-10-31T01:31:00Z", 150, "overdue")]
    [TestCase("2027-10-31T22:58:00Z", null, "today", Description = "end of day 23:59:59 CET = 22:59:59Z")]
    [TestCase("2027-10-31T23:00:00Z", null, "yesterday")]
    public async Task DeadlineState_AcrossDst(string utcNow, int? minutes, string expected)
    {
        var now = DateTime.Parse(utcNow, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var date = DateOnly.FromDateTime(DateTime.Parse(utcNow[..10]));
        var task = await Sut(now).CreateTask(AdhocTestKit.Worker(Creator, true), Model(date: date, minutes: minutes));

        Assert.That(task.DeadlineState, Is.EqualTo(expected));
    }

    [Test]
    public async Task DeadlineState_DoneTask_IsDone()
    {
        var sut = Sut(new DateTime(2027, 2, 1, 12, 0, 0, DateTimeKind.Utc));
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator, true), Model(date: new DateOnly(2027, 1, 15)));

        var done = await sut.SetCompleted(AdhocTestKit.Worker(Creator), task.Id, true);

        Assert.That((task.DeadlineState, done.DeadlineState), Is.EqualTo(("overdue", "done")));
    }

    [Test]
    public async Task TenantZoneLondon_ShiftsTheDate()
    {
        await SetZoneAsync("Europe/London");
        // 23:30Z on the 14th is already the 15th in Copenhagen but still the 14th in London.
        var task = await Sut().CreateTask(AdhocTestKit.Worker(Creator), Model(deadline: new DateTime(2027, 1, 14, 23, 30, 0, DateTimeKind.Utc)));
        var dated = await Sut().CreateTask(AdhocTestKit.Worker(Creator, true), Model(date: new DateOnly(2027, 7, 1)));

        Assert.That(task.DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 14)));
        Assert.That(dated.Deadline, Is.EqualTo(new DateTime(2027, 6, 30, 23, 0, 0)), "BST midnight");
        Assert.That((await Sut().GetMe(AdhocTestKit.Owner())).TimeZone, Is.EqualTo("Europe/London"));
    }

    [Test]
    public async Task GetMe_DefaultZone_IsCopenhagen()
    {
        Assert.That((await Sut().GetMe(AdhocTestKit.Owner())).TimeZone, Is.EqualTo("Europe/Copenhagen"));
    }

    [TestCase("2027-01-15T00:00:00Z", Description = "web wall clock with a literal Z")]
    [TestCase("2027-01-15T14:30:00Z", Description = "an old app's UTC instant")]
    public async Task LegacyDeadlineOnly_TitleOnlyEdit_ListsNoDeadline_AndKeepsTheMarker(string legacyIso)
    {
        // A row from before M6 (only the legacy Deadline) that already had its deadline reminder.
        var legacy = DateTime.Parse(legacyIso, null, System.Globalization.DateTimeStyles.AdjustToUniversal);
        var marker = new DateTime(2027, 1, 15, 8, 0, 0);
        var row = new AdhocTaskEntity
        {
            Title = "Old", Description = "", PropertyId = _property.Id, CreatedByWorkerId = Creator, Deadline = legacy,
            LastDeadlineReminderSentAt = marker, Status = AdhocTaskStatus.New,
        };
        await row.Create(BackendConfigurationPnDbContext!);
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();

        // The client echoes the deadline it was given and changes only the title.
        var edit = Model(deadline: legacy);
        edit.Title = "Old, renamed";
        edit.Description = "";
        await Sut().UpdateTask(AdhocTestKit.Worker(Creator), row.Id, edit);

        var after = await RowAsync(row.Id);
        Assert.That(after.LastDeadlineReminderSentAt, Is.EqualTo(marker), "an unmoved deadline keeps its reminder marker");
        Assert.That((after.Deadline, after.DeadlineDate), Is.EqualTo(((DateTime?)legacy, (DateOnly?)new DateOnly(2027, 1, 15))),
            "the echo is kept and the date is now written");
        var edited = await BackendConfigurationPnDbContext.AdhocTaskEvents.AsNoTracking()
            .SingleAsync(e => e.AdhocTaskId == row.Id && e.Type == AdhocEventType.Edited);
        Assert.That(edited.PayloadJson, Is.EqualTo("{\"fields\":[\"title\"]}"));
    }

    [Test]
    public async Task NewClientSendingTheSameDate_OnAnOldClientRow_ListsNoDeadline()
    {
        // An old app wrote 14:30Z; a new client reads 2027-01-15 and sends that date back with a new title.
        var sut = Sut();
        var task = await sut.CreateTask(AdhocTestKit.Worker(Creator),
            Model(deadline: new DateTime(2027, 1, 15, 14, 30, 0, DateTimeKind.Utc)));

        var edit = Model(date: new DateOnly(2027, 1, 15));
        edit.Title = "Leaking tap, hot water";
        await sut.UpdateTask(AdhocTestKit.Worker(Creator, true), task.Id, edit);

        var edited = await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .SingleAsync(e => e.AdhocTaskId == task.Id && e.Type == AdhocEventType.Edited);
        Assert.That(edited.PayloadJson, Is.EqualTo("{\"fields\":[\"title\"]}"));
    }

    [Test]
    public async Task MovedDeadline_ResetsTheDeadlineReminderMarker()
    {
        var sut = Sut();
        var creator = AdhocTestKit.Worker(Creator, true);
        var task = await sut.CreateTask(creator, Model(date: new DateOnly(2027, 1, 15), minutes: 600));
        await BackendConfigurationPnDbContext!.AdhocTasks.Where(t => t.Id == task.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LastDeadlineReminderSentAt, new DateTime(2027, 1, 15, 8, 0, 0)));
        // The reminder job writes the marker from another process; the next request loads the row fresh.
        BackendConfigurationPnDbContext.ChangeTracker.Clear();

        var saved = await sut.UpdateTask(creator, task.Id, Model(date: new DateOnly(2027, 1, 15), minutes: 600));
        Assert.That((await RowAsync(task.Id)).LastDeadlineReminderSentAt, Is.Not.Null, "unchanged deadline keeps the marker");
        BackendConfigurationPnDbContext.ChangeTracker.Clear();

        var moved = Model(date: new DateOnly(2027, 1, 15), minutes: 660);
        moved.ExpectedEditVersion = saved.EditVersion; // the version the new client read (#1599)
        await Sut().UpdateTask(creator, task.Id, moved);
        Assert.That((await RowAsync(task.Id)).LastDeadlineReminderSentAt, Is.Null, "a new time gets a fresh reminder");
    }
}
