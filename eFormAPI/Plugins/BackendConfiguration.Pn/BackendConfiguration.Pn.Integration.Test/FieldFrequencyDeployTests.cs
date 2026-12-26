namespace BackendConfiguration.Pn.Integration.Test;

using System.Collections.Concurrent;
using System.Threading;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.CalendarPastSeriesBackfill;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.FieldFrequency;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using IpPlanningSite = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite;

/// <summary>
/// Every path that creates a round's case leaves out the fields that are not due: the app's window, the
/// calendar on demand, the catch-up and the past-series backfill, and the eForm swap. The weekly task of
/// <see cref="FieldFrequencyTestBase"/> runs on Tuesdays of weeks 1-3; "Måleraflæsning" is asked every 2 weeks,
/// so the round of week 2 leaves it out.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyDeployTests : FieldFrequencyTestBase
{
    private const string Meter = "Måleraflæsning";
    private static readonly DateTime LongAgo = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static int _nextSiteUid = 790000;

    private readonly LogCapture _logs = new();

    /// <summary>When set, every service gets a round fields service that throws on every call.</summary>
    private bool _failingRoundFields;

    private DateTime FriWeek2 => Day(2, DayOfWeek.Friday);
    private DateTime WedWeek2 => Day(2, DayOfWeek.Wednesday);
    private static DateTime Today => DateTime.UtcNow.Date;

    protected override void AddServices(IServiceCollection services)
    {
        services.AddTransient<RoundFieldsService>();
        services.AddTransient<IRoundFieldsService>(x =>
            _failingRoundFields ? new FailingRoundFieldsService() : x.GetRequiredService<RoundFieldsService>());
        services.AddLogging(x => x.AddProvider(_logs));
    }

    [SetUp]
    public void ClearLogs()
    {
        _logs.Clear();
        _failingRoundFields = false;
    }

    // ------------------------------------------------------------------ every path leaves out what is not due

    [TestCase("app window", TestName = "Deploy_From(app window)_LeavesOutFieldsNotDue")]
    [TestCase("on demand", TestName = "Deploy_From(on demand)_LeavesOutFieldsNotDue")]
    [TestCase("catch-up", TestName = "Deploy_From(catch-up)_LeavesOutFieldsNotDue")]
    [TestCase("backfill", TestName = "Deploy_From(backfill)_LeavesOutFieldsNotDue")]
    public async Task Deploy_From_LeavesOutFieldsNotDue(string path)
    {
        // The app deploys only from today on, so its task runs a week ago, today and in a week.
        var (first, round) = path == "app window" ? (Today.AddDays(-7), Today) : (Tue(1), Tue(2));
        await CreateWeeklyTaskAsync(first, first.AddDays(14));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);

        var created = await RunPathAsync(path, round);

        if (path is "catch-up" or "backfill") Assert.That(created, Is.EqualTo(3));
        var row = await RoundAsync(round);
        Assert.That(await LeftOutAsync(row.MicrotingSdkCaseId), Is.EqualTo(new[] { Meter }));
        Assert.That(row.OriginalDate, Is.EqualTo(round));
        if (path is "catch-up" or "backfill")
        {
            Assert.That(await LeftOutAsync((await RoundAsync(Tue(1))).MicrotingSdkCaseId), Is.Empty);
            Assert.That(await LeftOutAsync((await RoundAsync(Tue(3))).MicrotingSdkCaseId), Is.Empty);
        }
    }

    /// <summary>"Hver 14. dag" on the weekly task: due in week 1, left out in week 2, due again in week 3.</summary>
    [Test]
    public async Task Deploy_EveryNDays_LeavesOutFieldUntilNDaysHavePassed()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Day, 14);

        Assert.That(await CatchUpAsync(), Is.EqualTo(3));

        Assert.That(await LeftOutAsync((await RoundAsync(Tue(1))).MicrotingSdkCaseId), Is.Empty);
        Assert.That(await LeftOutAsync((await RoundAsync(Tue(2))).MicrotingSdkCaseId), Is.EqualTo(new[] { Meter }));
        Assert.That(await LeftOutAsync((await RoundAsync(Tue(3))).MicrotingSdkCaseId), Is.Empty);
    }

    [Test]
    public async Task Deploy_NoFrequencies_WritesNoCaseExcludedFieldRows()
    {
        await CreateWeeklyTaskAsync(Today.AddDays(-14), Today);
        await DeployAsync(Today.AddDays(-7), SiteId);
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        await ListEventsAsync(Today, Today);

        var caseIds = await MicrotingDbContext!.Cases.AsNoTracking().Where(x => x.CheckListId == FormId)
            .Select(x => x.Id).ToListAsync();
        Assert.That(caseIds, Has.Count.EqualTo(3));
        Assert.That(await MicrotingDbContext.CaseExcludedFields.CountAsync(x => caseIds.Contains(x.CaseId)), Is.Zero);
        await using var bc = CreateFreshBackendConfigurationDbContext();
        Assert.That(await bc.Compliances.AnyAsync(x => x.PlanningId == PlanningId && x.OriginalDate != null), Is.False);
    }

    // ------------------------------------------------------------------ a round's workers get the same form

    [Test]
    public async Task Deploy_SecondWorker_GetsSameFieldsAfterFrequencyChange()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        var second = await AddWorkerAsync();
        await DeployAsync(Tue(2), SiteId);
        // Every week: worked out again, week 2 would have the field.
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 1);

        var deployed = await DeployAsync(Tue(2), second);

        Assert.That(deployed!.Created, Is.True);
        Assert.That(await LeftOutAsync(await CaseOfAsync(second)), Is.EqualTo(new[] { Meter }));
        Assert.That(await LeftOutAsync(await CaseOfAsync(SiteId)), Is.EqualTo(new[] { Meter }));
    }

    [Test]
    public async Task Deploy_TwoWorkersAtOnce_BothCasesHaveSameFields()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        var second = await AddWorkerAsync();

        await Task.WhenAll(DeployAsync(Tue(2), SiteId), DeployAsync(Tue(2), second));

        Assert.That(await LeftOutAsync(await CaseOfAsync(SiteId)), Is.EqualTo(new[] { Meter }));
        Assert.That(await LeftOutAsync(await CaseOfAsync(second)), Is.EqualTo(new[] { Meter }));
        Assert.That(await RowsAsync(), Is.EqualTo("Tue w2"));
    }

    /// <summary>
    /// A worker assigned after the round was made gets its case from the on-demand deploy (the assignment
    /// reconciliation and the calendar call it); the app's window deploys only rounds without a case.
    /// </summary>
    [Test]
    public async Task Deploy_WorkerAddedLater_GetsSameFieldsAsTheRound()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 1);

        var second = await AddWorkerAsync();
        var deployed = await DeployAsync(Tue(2), second);

        Assert.That(deployed!.Created, Is.True);
        Assert.That(deployed.ComplianceId, Is.EqualTo((await RoundAsync(Tue(2))).Id));
        Assert.That(await LeftOutAsync(deployed.SdkCaseId), Is.EqualTo(new[] { Meter }));
        Assert.That(await RowsAsync(), Is.EqualTo("Tue w1, Tue w2, Tue w3"));
    }

    // ------------------------------------------------------------------ the eForm is changed

    [Test]
    public async Task SwapEform_AppliesFrequenciesOfNewForm()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await DeployAsync(Tue(2), SiteId);
        var (newForm, fields) = await CreateOtherFormAsync();
        await SetFrequencyAsync(fields["Ugentlig"], FieldFrequencyUnit.Week, 2);

        await RepairAsync(newForm);

        var round = await RoundAsync(Tue(2));
        Assert.That(round.MicrotingSdkeFormId, Is.EqualTo(newForm));
        Assert.That(await LeftOutIdsAsync(round.MicrotingSdkCaseId), Is.EqualTo(new[] { fields["Ugentlig"] }));
    }

    [Test]
    public async Task SwapEform_CaseOfUnknownRound_GetsWholeForm()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        var second = await AddWorkerAsync();
        await DeployAsync(Tue(2), SiteId);
        await DeployAsync(Tue(2), second);
        var (newForm, fields) = await CreateOtherFormAsync();
        await SetFrequencyAsync(fields["Ugentlig"], FieldFrequencyUnit.Week, 2);

        await RepairAsync(newForm);

        // The second worker's case has no compliance row, so nothing says which round it belongs to.
        Assert.That(await LeftOutIdsAsync((await RoundAsync(Tue(2))).MicrotingSdkCaseId),
            Is.EqualTo(new[] { fields["Ugentlig"] }));
        Assert.That(await LeftOutIdsAsync(await CaseOfAsync(second, newForm)), Is.Empty);
        Assert.That(_logs.Messages(LogLevel.Information), Has.Some.Contains("round is unknown"));
    }

    // ------------------------------------------------------------------ a moved round keeps one row

    [TestCase("app window", TestName = "Deploy_MovedRound_FromEveryPath_WritesOneRow(app window)")]
    [TestCase("on demand", TestName = "Deploy_MovedRound_FromEveryPath_WritesOneRow(on demand)")]
    [TestCase("catch-up", TestName = "Deploy_MovedRound_FromEveryPath_WritesOneRow(catch-up)")]
    [TestCase("backfill", TestName = "Deploy_MovedRound_FromEveryPath_WritesOneRow(backfill)")]
    public async Task Deploy_MovedRound_FromEveryPath_WritesOneRow(string path)
    {
        var (planned, shown, movedOn) = MovedRoundDates(fromTheApp: path == "app window");
        await CreateWeeklyTaskAsync(planned, planned);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await MoveOneRoundAsync(planned, shown, movedOn);

        var created = await RunPathAsync(path, shown);

        if (path is "catch-up" or "backfill") Assert.That(created, Is.EqualTo(1));
        Assert.That(await CatchUpAsync(), Is.Zero);
        var rows = await AllRowsAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].Deadline, Is.EqualTo(shown));
        Assert.That(rows[0].OriginalDate, Is.EqualTo(planned));
    }

    [TestCase("opened", TestName = "CatchUp_MovedRound_AfterItWas(opened)_AddsNothing")]
    [TestCase("completed", TestName = "CatchUp_MovedRound_AfterItWas(completed)_AddsNothing")]
    [TestCase("listed by the app", TestName = "CatchUp_MovedRound_AfterItWas(listed by the app)_AddsNothing")]
    public async Task CatchUp_MovedRound_AfterItWas_AddsNothing(string what)
    {
        var (planned, shown, movedOn) = MovedRoundDates(fromTheApp: what == "listed by the app");
        await CreateWeeklyTaskAsync(planned, planned);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await MoveOneRoundAsync(planned, shown, movedOn);
        if (what == "listed by the app")
        {
            await ListEventsAsync(shown, shown);
        }
        else
        {
            await DeployAsync(shown, SiteId);
            if (what == "completed")
            {
                var completed = await CompleteInAppAsync(await RoundAsync(shown), ("Initialer", "MM"));
                Assert.That(completed.Event.Completed, Is.True);
            }
        }

        Assert.That(await CatchUpAsync(), Is.Zero);
        Assert.That(await CatchUpAsync(), Is.Zero);

        Assert.That(await AllRowsAsync(), Has.Count.EqualTo(1));
        Assert.That(await MicrotingDbContext!.Cases.CountAsync(x => x.CheckListId == FormId), Is.EqualTo(1));
    }

    [TestCase(0)]
    [TestCase(3)]
    public async Task CatchUp_RoundMovedToTodayOrLater_IsNotCreatedYet(int daysFromToday)
    {
        var planned = Today.AddDays(-10);
        await CreateWeeklyTaskAsync(planned, planned);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await MoveOneRoundAsync(planned, Today.AddDays(daysFromToday), Today);

        Assert.That(await CatchUpAsync(), Is.Zero);
        Assert.That(await AllRowsAsync(), Is.Empty);
    }

    /// <summary>
    /// A round that has a row from before the task had a frequency. "Open" is the calendar's on-demand deploy
    /// for the day the round is shown on, which the calendar calls for a tile it shows without a row.
    /// </summary>
    [TestCase("Open", TestName = "Open_RowFromBeforeTheFrequency_IsUsed_AndGetsItsOriginalDate")]
    [TestCase("CatchUp", TestName = "CatchUp_RowFromBeforeTheFrequency_IsUsed_AndGetsItsOriginalDate")]
    public async Task RowFromBeforeTheFrequency_IsUsed_AndGetsItsOriginalDate(string path)
    {
        await CreateWeeklyTaskAsync(Tue(2), Tue(2));
        Compliance before;
        if (path == "Open")
        {
            // Made by the catch-up on the planned day, then moved.
            Assert.That(await CatchUpAsync(), Is.EqualTo(1));
            await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
            before = await RoundAsync(Tue(2));
        }
        else
        {
            // Moved first, then opened on its new day: the row is on the day shown.
            await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
            await DeployAsync(FriWeek2, SiteId);
            before = await RoundAsync(FriWeek2);
        }

        Assert.That(before.OriginalDate, Is.Null);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);

        if (path == "Open")
        {
            var opened = await DeployAsync(FriWeek2, SiteId);
            Assert.That(opened!.Created, Is.False);
            Assert.That(opened.ComplianceId, Is.EqualTo(before.Id));
        }
        else
        {
            Assert.That(await CatchUpAsync(), Is.Zero);
        }

        var rows = await AllRowsAsync();
        Assert.That(rows.Select(x => x.Id), Is.EqualTo(new[] { before.Id }));
        Assert.That(rows[0].Deadline, Is.EqualTo(FriWeek2));
        Assert.That(rows[0].OriginalDate, Is.EqualTo(Tue(2)));
        Assert.That(await MicrotingDbContext!.Cases.CountAsync(x => x.CheckListId == FormId), Is.EqualTo(1));
    }

    [Test]
    public async Task Deploy_DayTakenByAnotherRound_LogsErrorAndCreatesNothing()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        // After a change of the whole series, another round's row can be on Friday.
        await AddRowAsync(deadline: FriWeek2, originalDate: Tue(1));
        var cases = await MicrotingDbContext!.Cases.CountAsync(x => x.CheckListId == FormId);

        var deployed = await DeployAsync(FriWeek2, SiteId);

        Assert.That(deployed, Is.Null);
        Assert.That(await MicrotingDbContext.Cases.CountAsync(x => x.CheckListId == FormId), Is.EqualTo(cases));
        Assert.That(await AllRowsAsync(), Has.Count.EqualTo(1));
        Assert.That(_logs.Messages(LogLevel.Error), Has.Some.Contains("already has the row of another round"));
    }

    [Test]
    public async Task CatchUp_FrequencyRemovedAfterAMove_AddsNothing()
    {
        await CreateWeeklyTaskAsync(Tue(2), Tue(2));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));

        await SetFrequencyAsync(Meter, null, null);

        Assert.That(await CatchUpAsync(), Is.Zero);
        Assert.That(await RowsAsync(), Is.EqualTo("Fri w2"));
    }

    /// <summary>
    /// Activating a task gives the worker a case (PairItemWithSiteHelper) without a round date or a compliance
    /// row. Nothing lists such a case, so it needs no fields worked out.
    /// </summary>
    [Test]
    public async Task PairedCaseWithoutCompliance_IsNotListedInAppOrCalendar()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await DeployAsync(Tue(1), SiteId);
        await SetActiveAsync(false);
        await SetActiveAsync(true);
        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        Assert.That(await OpenCasesWithoutRoundAsync(), Is.EqualTo(1));
        await using var bc = CreateFreshBackendConfigurationDbContext();
        var withRow = await bc.Compliances.Where(x => x.PlanningId == PlanningId)
            .Select(x => x.MicrotingSdkCaseId).ToListAsync();
        var paired = await MicrotingDbContext!.Cases.Where(x => x.CheckListId == FormId
                && x.WorkflowState != Constants.WorkflowStates.Removed && !withRow.Contains(x.Id))
            .Select(x => x.Id).SingleAsync();

        for (var week = 1; week <= 4; week++)
        {
            Assert.That((await WeekAsync(Tue(week))).Select(x => x.SdkCaseId), Does.Not.Contain(paired));
        }

        var listed = await ListEventsAsync(Today.AddDays(-7), Today);
        var overdue = await RequestAsync((EventsGrpcService x) => x.ListTaskTracker(
            new ListTaskTrackerRequest { PropertyId = PropertyId }, new AdhocCallContext()));
        Assert.That(listed.Events.Select(x => x.MicrotingSdkCaseId), Does.Not.Contain((long)paired));
        Assert.That(overdue.Events.Select(x => x.MicrotingSdkCaseId), Does.Not.Contain((long)paired));
        Assert.That(overdue.Events, Is.Not.Empty);
    }

    [Test]
    public async Task Deploy_RoundWithNoFieldsDue_IsCreatedEmpty_AndLogsWarning()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        foreach (var field in Fields.Keys)
        {
            await SetFrequencyAsync(field, FieldFrequencyUnit.Week, 2);
        }

        var deployed = await DeployAsync(Tue(2), SiteId);

        Assert.That(deployed!.Created, Is.True);
        var round = await RoundAsync(Tue(2));
        Assert.That(await LeftOutAsync(round.MicrotingSdkCaseId), Is.EquivalentTo(Fields.Keys));
        Assert.That(_logs.Messages(LogLevel.Warning), Has.Some.Contains("has no field due"));
    }

    // ------------------------------------------------------------------ fix round 1

    /// <summary>
    /// A completed round is never written again: not by the catch-up and not by the calendar's on-demand deploy
    /// on the day it was moved to, also after the task got a frequency and the round a move.
    /// </summary>
    [Test]
    public async Task CompletedRound_OnItsPlannedDay_IsUntouched_ByCatchUpAndOnDemand()
    {
        await CreateWeeklyTaskAsync(Tue(2), Tue(2));
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        var completed = await CompleteInAppAsync(await RoundAsync(Tue(2)), ("Initialer", "MM"));
        Assert.That(completed.Event.Completed, Is.True);
        // Moved before the field gets a frequency: a completed round of a task with frequencies
        // cannot be moved (CannotMoveCompletedTask), so the move happens while the task has none.
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        var before = (await AllRowsAsync()).Single();
        Assert.That(before.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        var versions = await VersionsAsync(before.Id);
        var cases = await MicrotingDbContext!.Cases.CountAsync(x => x.CheckListId == FormId);

        Assert.That(await CatchUpAsync(), Is.Zero);
        Assert.That(await DeployAsync(FriWeek2, SiteId), Is.Null);

        var after = (await AllRowsAsync()).Single();
        Assert.That(after.Deadline, Is.EqualTo(before.Deadline));
        Assert.That(after.OriginalDate, Is.EqualTo(before.OriginalDate));
        Assert.That(after.UpdatedAt, Is.EqualTo(before.UpdatedAt));
        Assert.That(after.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That(await VersionsAsync(before.Id), Is.EqualTo(versions));
        Assert.That(await MicrotingDbContext.Cases.CountAsync(x => x.CheckListId == FormId), Is.EqualTo(cases));
    }

    /// <summary>The round's row moves to the day shown only when the round's case is really created.</summary>
    [Test]
    public async Task Deploy_Refused_MovesNoRow()
    {
        await CreateWeeklyTaskAsync(Tue(2), Tue(2));
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        var before = (await AllRowsAsync()).Single();
        var stranger = await AddWorkerAsync(assigned: false);

        // The deploy refuses a site that is not tied to the task.
        Assert.That(async () => await DeployAsync(FriWeek2, stranger), Throws.InvalidOperationException);

        var after = (await AllRowsAsync()).Single();
        Assert.That(after.Deadline, Is.EqualTo(Tue(2)));
        Assert.That(after.OriginalDate, Is.Null);
        Assert.That(after.Version, Is.EqualTo(before.Version));
    }

    /// <summary>
    /// A row's dates written while another row took that Deadline: the error is logged, the row is left as it
    /// was, and the next write of the same context works.
    /// </summary>
    [Test]
    public async Task SetRoundDates_DayTakenMeanwhile_LogsError_AndTheContextKeepsWorking()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        var rows = await AllRowsAsync();
        var logger = _logs.CreateLogger("test");
        await using var context = CreateFreshBackendConfigurationDbContext();

        Assert.That(await FrequencyRounds.SetRoundDatesAsync(context, rows[0].Id, Tue(1), Tue(2), logger,
            CancellationToken.None), Is.False);
        Assert.That(await FrequencyRounds.SetRoundDatesAsync(context, rows[2].Id, Tue(3), null, logger,
            CancellationToken.None), Is.True);

        var after = await AllRowsAsync();
        Assert.That(after[0].Deadline, Is.EqualTo(Tue(1)));
        Assert.That(after[0].OriginalDate, Is.Null);
        Assert.That(after[0].Version, Is.EqualTo(rows[0].Version));
        Assert.That(after[2].OriginalDate, Is.EqualTo(Tue(3)));
        Assert.That(after[2].Deadline, Is.EqualTo(Tue(3)));
        Assert.That(_logs.Messages(LogLevel.Error), Has.Some.Contains("is left as it was"));
    }

    /// <summary>The batched lookup the catch-up and the backfill use finds, for every date, what FindRow finds.</summary>
    [TestCase(false, TestName = "FindRows_FindsWhatFindRowFinds(no frequencies)")]
    [TestCase(true, TestName = "FindRows_FindsWhatFindRowFinds(frequencies)")]
    public async Task FindRows_FindsWhatFindRowFinds(bool frequencies)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(4));
        var thuWeek4 = Day(4, DayOfWeek.Thursday);
        // Week 4's round is moved and opened on its new day before the task has a frequency: a row without
        // OriginalDate on the day it was moved to.
        await MoveOneRoundAsync(Tue(4), thuWeek4, today: Day(4, DayOfWeek.Monday));
        await DeployAsync(thuWeek4, SiteId);
        int? completedTue3 = null;
        if (frequencies)
        {
            // Several rows of one round, the live one made last: week 1 has a completed and a withdrawn row
            // besides its live one; week 3 has only a withdrawn and then a completed row.
            await AddRowAsync(Day(1, DayOfWeek.Monday), Tue(1), RowKind.Completed);
            await AddRowAsync(Day(1, DayOfWeek.Wednesday), Tue(1), RowKind.Withdrawn);
            await AddRowAsync(Day(3, DayOfWeek.Monday), Tue(3), RowKind.Withdrawn);
            completedTue3 = await AddRowAsync(Day(3, DayOfWeek.Wednesday), Tue(3), RowKind.Completed);
        }

        await DeployAsync(Tue(1), SiteId);
        var liveTue1 = (await RoundAsync(Tue(1))).Id;
        await DeployAsync(Tue(2), SiteId);
        if (!frequencies) await DeployAsync(Tue(3), SiteId);
        // Week 2's round is moved after it got its row.
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        if (frequencies) await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        var task = await TaskAsync();
        DateTime[] dates =
        [
            Tue(1), Tue(2), Tue(3), Tue(4), FriWeek2, thuWeek4, Day(1, DayOfWeek.Monday),
            Day(1, DayOfWeek.Wednesday)
        ];

        var batched = await RequestAsync((IRoundFieldsService x) => x.FindRows(task, FormId, dates));

        foreach (var date in dates)
        {
            var single = await RequestAsync((IRoundFieldsService x) => x.FindRow(task, FormId, date));
            Assert.That(batched.GetValueOrDefault(date)?.Id, Is.EqualTo(single?.Id), Key(date));
        }

        if (frequencies)
        {
            // By original date, ranked live, completed, withdrawn; the moved row is found on week 4's date.
            Assert.That(batched.Keys.Order(), Is.EqualTo(new[] { Tue(1), Tue(2), Tue(3), Tue(4) }));
            Assert.That(batched[Tue(1)].Id, Is.EqualTo(liveTue1));
            Assert.That(batched[Tue(3)].Id, Is.EqualTo(completedTue3));
        }
        else
        {
            // As today: by Deadline.
            Assert.That(batched.Keys.Order(), Is.EqualTo(new[] { Tue(1), Tue(2), Tue(3), thuWeek4 }));
        }
    }

    [TestCase(0)]
    [TestCase(3)]
    public async Task Backfill_RoundMovedToTodayOrLater_IsNotCreatedYet(int daysFromToday)
    {
        var planned = Today.AddDays(-10);
        await CreateWeeklyTaskAsync(planned, planned);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await MoveOneRoundAsync(planned, Today.AddDays(daysFromToday), Today);

        Assert.That(await BackfillAsync(), Is.Zero);
        Assert.That(await AllRowsAsync(), Is.Empty);
    }

    /// <summary>
    /// A round fields service that fails on every call never fails a create: every path creates its round with
    /// the whole form and logs the error.
    /// </summary>
    [TestCase("app window", TestName = "FailingRoundFields_EveryPath_CreatesTheRoundWithTheWholeForm(app window)")]
    [TestCase("on demand", TestName = "FailingRoundFields_EveryPath_CreatesTheRoundWithTheWholeForm(on demand)")]
    [TestCase("catch-up", TestName = "FailingRoundFields_EveryPath_CreatesTheRoundWithTheWholeForm(catch-up)")]
    [TestCase("backfill", TestName = "FailingRoundFields_EveryPath_CreatesTheRoundWithTheWholeForm(backfill)")]
    [TestCase("swap", TestName = "FailingRoundFields_EveryPath_CreatesTheRoundWithTheWholeForm(swap)")]
    public async Task FailingRoundFields_EveryPath_CreatesTheRoundWithTheWholeForm(string path)
    {
        var (first, round) = path == "app window" ? (Today.AddDays(-7), Today) : (Tue(1), Tue(2));
        await CreateWeeklyTaskAsync(first, first.AddDays(14));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        var form = FormId;
        if (path == "swap")
        {
            await DeployAsync(round, SiteId);
            var (newForm, fields) = await CreateOtherFormAsync();
            await SetFrequencyAsync(fields["Ugentlig"], FieldFrequencyUnit.Week, 2);
            form = newForm;
            _logs.Clear();
            _failingRoundFields = true;
            await RepairAsync(newForm);
        }
        else
        {
            _failingRoundFields = true;
            await RunPathAsync(path, round);
        }

        var row = await RoundAsync(round);
        Assert.That(row.MicrotingSdkeFormId, Is.EqualTo(form));
        Assert.That(await MicrotingDbContext!.Cases.AsNoTracking().Where(x => x.Id == row.MicrotingSdkCaseId
            && x.WorkflowState != Constants.WorkflowStates.Removed).Select(x => x.CheckListId).SingleAsync(),
            Is.EqualTo(form));
        Assert.That(await LeftOutIdsAsync(row.MicrotingSdkCaseId), Is.Empty);
        Assert.That(_logs.Messages(LogLevel.Error), Is.Not.Empty);
    }

    /// <summary>
    /// The eForm swap reaches a round's other workers through the PlanningCase its row names (the shape
    /// PairItemWithSiteHelper gives every site): they get the new form's left-out fields too.
    /// </summary>
    [Test]
    public async Task SwapEform_SiblingCasesOfTheRound_GetTheNewFormsLeftOutFields()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        var second = await AddWorkerAsync();
        await DeployAsync(Tue(2), SiteId);
        await DeployAsync(Tue(2), second);
        var round = await RoundAsync(Tue(2));
        var secondCase = await CaseOfAsync(second);
        await ItemsPlanningPnDbContext!.PlanningCaseSites.Where(x => x.MicrotingSdkCaseId == secondCase)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.PlanningCaseId, round.PlanningCaseSiteId));
        var (newForm, fields) = await CreateOtherFormAsync();
        await SetFrequencyAsync(fields["Ugentlig"], FieldFrequencyUnit.Week, 2);

        await RepairAsync(newForm);

        Assert.That(await LeftOutIdsAsync(await CaseOfAsync(SiteId, newForm)), Is.EqualTo(new[] { fields["Ugentlig"] }));
        Assert.That(await LeftOutIdsAsync(await CaseOfAsync(second, newForm)), Is.EqualTo(new[] { fields["Ugentlig"] }));
        Assert.That(_logs.Messages(LogLevel.Information), Has.None.Contains("round is unknown"));
    }

    // ------------------------------------------------------------------ fix round 2

    /// <summary>
    /// A withdrawn round is not a completed one: reassigning the task from worker A to worker B withdraws A's
    /// round (the reconciliation removes the row of an event nobody is assigned to), and the calendar's on-demand
    /// deploy for B then revives it as it does for any task, with the round's left-out fields and dates. One row.
    /// </summary>
    [Test]
    public async Task WithdrawnRound_ReassignedToAnotherWorker_IsRedeployedWithTheRoundsFields()
    {
        var round = Today.AddDays(8);
        await CreateWeeklyTaskAsync(Today.AddDays(1), Today.AddDays(15));
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        await DeployAsync(round, SiteId);
        var rowId = (await RoundAsync(round)).Id;
        var leftOut = await LeftOutIdsAsync(await CaseOfAsync(SiteId));
        Assert.That(leftOut, Is.Not.Empty);

        // Worker A is taken off the task, so the reconciliation retracts A's case and withdraws the row; then B
        // is put on it.
        await BackendConfigurationPnDbContext!.PlanningSites.Where(x => x.AreaRulePlanningsId == TaskId && x.SiteId == SiteId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));
        await ItemsPlanningPnDbContext!.PlanningSites.Where(x => x.PlanningId == PlanningId && x.SiteId == SiteId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));
        await RequestAsync((ICalendarAssignmentReconciliationService x) => x.ReconcileEventAsync(TaskId));
        var withdrawn = (await AllRowsAsync()).Single();
        Assert.That(withdrawn.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        var second = await AddWorkerAsync();

        var deployed = await DeployAsync(round, second);

        Assert.That(deployed!.Created, Is.True);
        Assert.That(deployed.ComplianceId, Is.EqualTo(rowId));
        Assert.That(await LeftOutIdsAsync(deployed.SdkCaseId), Is.EqualTo(leftOut));
        var row = (await AllRowsAsync()).Single();
        Assert.That(row.WorkflowState, Is.Not.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That(row.MicrotingSdkCaseId, Is.EqualTo(await CaseOfAsync(second)));
        Assert.That(row.Deadline, Is.EqualTo(round));
        Assert.That(row.OriginalDate, Is.EqualTo(round));
    }

    /// <summary>
    /// The round's row cannot be moved after its case was created (a trigger fails the row's save, or the save of
    /// its version after it): no exception reaches the caller, the new case is taken back with its
    /// PlanningCaseSite, the row is as before, and a later save on the same context works.
    /// </summary>
    [TestCase("row", TestName = "Deploy_RowMoveFails_TakesBackTheCase_AndTheContextKeepsWorking(row)")]
    [TestCase("version", TestName = "Deploy_RowMoveFails_TakesBackTheCase_AndTheContextKeepsWorking(version)")]
    public async Task Deploy_RowMoveFails_TakesBackTheCase_AndTheContextKeepsWorking(string failingSave)
    {
        await CreateWeeklyTaskAsync(Tue(2), Tue(2));
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        await SetFrequencyAsync(Meter, FieldFrequencyUnit.Week, 2);
        var second = await AddWorkerAsync();
        var before = (await AllRowsAsync()).Single();
        var versions = await VersionsAsync(before.Id);
        var trigger = $"ff_deploy_test_{before.Id}";
        await BackendConfigurationPnDbContext!.Database.ExecuteSqlRawAsync(failingSave == "row"
            ? $"CREATE TRIGGER {trigger} BEFORE UPDATE ON Compliances FOR EACH ROW BEGIN " +
              $"IF OLD.Id = {before.Id} AND NEW.Deadline <> OLD.Deadline " +
              "THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'test: the row move fails'; END IF; END"
            : $"CREATE TRIGGER {trigger} BEFORE INSERT ON ComplianceVersions FOR EACH ROW BEGIN " +
              $"IF NEW.ComplianceId = {before.Id} " +
              "THEN SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = 'test: the version of the move fails'; END IF; END");
        EnsureComplianceResult? deployed;
        try
        {
            var task = await TaskAsync();
            deployed = await RequestAsync(async (IServiceProvider scope) =>
            {
                var result = await scope.GetRequiredService<IEventDeployService>()
                    .EnsureComplianceForOccurrenceAsync(task, FriWeek2, second);
                // A later save on the same context: an entry the failed move left behind would be saved again
                // and hit the trigger.
                var context = scope.GetRequiredService<BackendConfigurationPnDbContext>();
                var row = await context.Compliances.SingleAsync(x => x.Id == before.Id);
                row.UpdatedByUserId = 2;
                await context.SaveChangesAsync();
                return result;
            });
        }
        finally
        {
            await BackendConfigurationPnDbContext.Database.ExecuteSqlRawAsync($"DROP TRIGGER IF EXISTS {trigger}");
        }

        // As for a create the SDK refuses.
        Assert.That(deployed!.ComplianceId, Is.Zero);
        Assert.That(deployed.SdkCaseId, Is.Zero);
        Assert.That(await MicrotingDbContext!.Cases.CountAsync(x => x.SiteId == second
            && x.WorkflowState != Constants.WorkflowStates.Removed), Is.Zero);
        Assert.That(await ItemsPlanningPnDbContext!.PlanningCaseSites.AsNoTracking().CountAsync(x =>
            x.MicrotingSdkSiteId == second && x.WorkflowState != Constants.WorkflowStates.Removed), Is.Zero);
        var after = (await AllRowsAsync()).Single();
        Assert.That(after.Deadline, Is.EqualTo(Tue(2)));
        Assert.That(after.OriginalDate, Is.Null);
        Assert.That(after.Version, Is.EqualTo(before.Version));
        Assert.That(after.UpdatedAt, Is.EqualTo(before.UpdatedAt));
        Assert.That(await VersionsAsync(before.Id), Is.EqualTo(versions));
        Assert.That(after.UpdatedByUserId, Is.EqualTo(2), "the later save on the same context");
        Assert.That(_logs.Messages(LogLevel.Error), Has.Some.Contains("is left as it was"));
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Creates the round shown on <paramref name="shown"/> the way <paramref name="path"/> does. Returns how many
    /// rounds the catch-up or the backfill made; null for the other paths.
    /// </summary>
    private async Task<int?> RunPathAsync(string path, DateTime shown)
    {
        switch (path)
        {
            case "app window":
                await ListEventsAsync(shown, shown);
                return null;
            case "on demand":
                await DeployAsync(shown, SiteId);
                return null;
            case "catch-up":
                return await CatchUpAsync();
            case "backfill":
                return await BackfillAsync();
            default:
                throw new ArgumentOutOfRangeException(nameof(path), path, null);
        }
    }

    private async Task<int> BackfillAsync() =>
        (await RequestAsync(async (ICalendarPastSeriesBackfillService x) =>
            await x.BackfillPastSeriesAsync(await TaskAsync()))).Created;

    /// <summary>
    /// A round that is moved: planned, the day it is shown on and the day it is moved on. The app deploys only from
    /// today on, so for it the round of 10 days ago is moved to the day after tomorrow.
    /// </summary>
    private (DateTime Planned, DateTime Shown, DateTime MovedOn) MovedRoundDates(bool fromTheApp) =>
        fromTheApp ? (Today.AddDays(-10), Today.AddDays(2), Today) : (Tue(2), FriWeek2, WedWeek2);

    private async Task<AreaRulePlanning> TaskAsync()
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        return await bc.AreaRulePlannings.AsNoTracking().Include(x => x.AreaRule).SingleAsync(x => x.Id == TaskId);
    }

    private async Task<EnsureComplianceResult?> DeployAsync(DateTime shown, int siteId)
    {
        var task = await TaskAsync();
        return await RequestAsync((IEventDeployService x) => x.EnsureComplianceForOccurrenceAsync(task, shown, siteId));
    }

    private async Task RepairAsync(int newForm)
    {
        var task = await TaskAsync();
        await RequestAsync(async (IEventDeployService x) =>
        {
            await x.RepairEformForOpenOccurrencesAsync(task, FormId, newForm);
            return 0;
        });
    }

    private async Task<List<Compliance>> AllRowsAsync()
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        return await bc.Compliances.AsNoTracking().Where(x => x.PlanningId == PlanningId).OrderBy(x => x.Id)
            .ToListAsync();
    }

    private enum RowKind { Live, Completed, Withdrawn }

    /// <summary>
    /// A row written straight to the database, with a case of its own: live, completed (row removed, case
    /// Status 100) or withdrawn (row and case removed, case not completed). Returns its id.
    /// </summary>
    private async Task<int> AddRowAsync(DateTime deadline, DateTime? originalDate, RowKind kind = RowKind.Live)
    {
        var sdkCase = new Case { CheckListId = FormId, Status = kind == RowKind.Completed ? 100 : 66, SiteId = SiteId };
        await sdkCase.Create(MicrotingDbContext!);
        if (kind == RowKind.Withdrawn) await sdkCase.Delete(MicrotingDbContext!);
        await using var bc = CreateFreshBackendConfigurationDbContext();
        var task = await bc.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == TaskId);
        var row = new Compliance
        {
            PlanningId = PlanningId, PropertyId = PropertyId, AreaId = task.AreaId, Deadline = deadline,
            StartDate = deadline, OriginalDate = originalDate, MicrotingSdkCaseId = sdkCase.Id,
            MicrotingSdkeFormId = FormId, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await row.Create(bc);
        if (kind != RowKind.Live) await row.Delete(bc);
        return row.Id;
    }

    /// <summary>The site's one live case of the form (the task's form when none is given).</summary>
    private async Task<int> CaseOfAsync(int siteId, int? formId = null)
    {
        var form = formId ?? FormId;
        return await MicrotingDbContext!.Cases.AsNoTracking()
            .Where(x => x.SiteId == siteId && x.CheckListId == form && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Id).SingleAsync();
    }

    private async Task<int[]> LeftOutIdsAsync(int caseId)
    {
        var core = await GetCore();
        return (await core.CaseExcludedFieldsRead([caseId])).TryGetValue(caseId, out var ids)
            ? ids.Order().ToArray()
            : [];
    }

    private async Task<string[]> LeftOutAsync(int caseId) =>
        (await LeftOutIdsAsync(caseId)).Select(id => Fields.Single(x => x.Value == id).Key).Order().ToArray();

    /// <summary>Sets the field's frequency and gives it one version in force since long ago.</summary>
    private Task SetFrequencyAsync(string field, FieldFrequencyUnit? unit, int? every) =>
        SetFrequencyAsync(Fields[field], unit, every);

    private async Task SetFrequencyAsync(int fieldId, FieldFrequencyUnit? unit, int? every)
    {
        await using var sdk = (await GetCore()).DbContextHelper.GetDbContext();
        var checkListId = await sdk.Fields.Where(x => x.Id == fieldId).Select(x => x.CheckListId).SingleAsync();
        await sdk.Fields.Where(x => x.Id == fieldId).ExecuteUpdateAsync(x => x
            .SetProperty(f => f.FrequencyUnit, unit).SetProperty(f => f.FrequencyEvery, every));
        await sdk.FieldVersions.Where(x => x.FieldId == fieldId).ExecuteDeleteAsync();
        sdk.FieldVersions.Add(new FieldVersion
        {
            FieldId = fieldId, CheckListId = checkListId, Version = 1, WorkflowState = "created",
            CreatedAt = LongAgo, UpdatedAt = LongAgo, FrequencyUnit = unit, FrequencyEvery = every
        });
        await sdk.SaveChangesAsync();
    }

    private async Task<int> VersionsAsync(int complianceId)
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        return await bc.ComplianceVersions.CountAsync(x => x.ComplianceId == complianceId);
    }

    /// <summary>
    /// A second worker: of the property and assigned to the task, or (<paramref name="assigned"/> false) a site
    /// that is tied to nothing.
    /// </summary>
    private async Task<int> AddWorkerAsync(bool assigned = true)
    {
        var sdk = MicrotingDbContext!;
        var danish = await sdk.Languages.FirstAsync(x => x.LanguageCode == "da");
        var uid = Interlocked.Increment(ref _nextSiteUid);
        var site = new Site { Name = "Ole Opsynsmand", MicrotingUid = uid, LanguageId = danish.Id };
        await site.Create(sdk);
        var worker = new Worker { FirstName = "Ole", LastName = "Opsynsmand", Email = $"ole{uid}@example.test",
            EmployeeNo = "18", MicrotingUid = uid };
        await worker.Create(sdk);
        await new SiteWorker { SiteId = site.Id, WorkerId = worker.Id, MicrotingUid = uid }.Create(sdk);
        if (!assigned) return site.Id;
        await new PropertyWorker { PropertyId = PropertyId, WorkerId = site.Id, CreatedByUserId = 1,
            UpdatedByUserId = 1 }.Create(BackendConfigurationPnDbContext!);
        await ItemsPlanningPnDbContext!.PlanningSites.AddAsync(new IpPlanningSite
        {
            PlanningId = PlanningId, SiteId = site.Id, WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await ItemsPlanningPnDbContext.SaveChangesAsync();
        return site.Id;
    }

    /// <summary>Another form: "Ugentlig", "Månedlig" and "Altid", all text.</summary>
    private async Task<(int FormId, Dictionary<string, int> Fields)> CreateOtherFormAsync()
    {
        var core = await GetCore();
        var formId = await core.TemplateCreate(await core.TemplateFromXml(OtherFormXml));
        var sdk = MicrotingDbContext!;
        var formIds = await sdk.CheckLists.Where(x => x.Id == formId || x.ParentId == formId)
            .Select(x => (int?)x.Id).ToListAsync();
        var fieldIds = await sdk.Fields.Where(x => formIds.Contains(x.CheckListId)).Select(x => x.Id).ToListAsync();
        var fields = (await sdk.FieldTranslations.Where(x => fieldIds.Contains(x.FieldId))
                .Select(x => new { x.FieldId, x.Text }).ToListAsync())
            .DistinctBy(x => x.FieldId).ToDictionary(x => x.Text, x => x.FieldId);
        return (formId, fields);
    }

    private const string OtherFormXml = """
        <?xml version='1.0' encoding='UTF-8'?>
        <Main>
          <Id>1</Id><Repeated>0</Repeated><Label>Kontrol</Label>
          <StartDate>2017-07-07</StartDate><EndDate>2117-07-07</EndDate><Language>da</Language>
          <MultiApproval>false</MultiApproval><FastNavigation>false</FastNavigation>
          <Review>false</Review><Summary>false</Summary><DisplayOrder>0</DisplayOrder>
          <ElementList><Element type='DataElement'>
            <Id>1</Id><Label>Kontrol</Label><Description><![CDATA[]]></Description>
            <DisplayOrder>0</DisplayOrder><ReviewEnabled>false</ReviewEnabled><ManualSync>false</ManualSync>
            <ExtraFieldsEnabled>false</ExtraFieldsEnabled><DoneButtonDisabled>false</DoneButtonDisabled>
            <ApprovalEnabled>false</ApprovalEnabled>
            <DataItemList>
              <DataItem type='Text'><Id>1</Id><Label>Ugentlig</Label><Description><![CDATA[]]></Description>
                <DisplayOrder>1</DisplayOrder><Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled>
                <Split>false</Split><Value/><ReadOnly>false</ReadOnly><Mandatory>false</Mandatory><Color>e8eaf6</Color></DataItem>
              <DataItem type='Text'><Id>2</Id><Label>Månedlig</Label><Description><![CDATA[]]></Description>
                <DisplayOrder>2</DisplayOrder><Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled>
                <Split>false</Split><Value/><ReadOnly>false</ReadOnly><Mandatory>false</Mandatory><Color>e8eaf6</Color></DataItem>
              <DataItem type='Text'><Id>3</Id><Label>Altid</Label><Description><![CDATA[]]></Description>
                <DisplayOrder>3</DisplayOrder><Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled>
                <Split>false</Split><Value/><ReadOnly>false</ReadOnly><Mandatory>false</Mandatory><Color>e8eaf6</Color></DataItem>
            </DataItemList>
          </Element></ElementList>
        </Main>
        """;

    /// <summary>A round fields service that is down: every call throws.</summary>
    private sealed class FailingRoundFieldsService : IRoundFieldsService
    {
        private static InvalidOperationException Down() => new("The round fields service is down");

        public Task<bool> UsesFrequencies(AreaRulePlanning arp, int eformId, CancellationToken ct = default) =>
            throw Down();

        public Task<IReadOnlyCollection<int>> GetExcludedFieldIds(AreaRulePlanning arp, int eformId,
            DateTime originalDate, CancellationToken ct = default) => throw Down();

        public Task ApplyToCase(AreaRulePlanning arp, int eformId, int sdkCaseId, DateTime originalDate,
            CancellationToken ct = default) => throw Down();

        public Task RecalculateOpenRounds(AreaRulePlanning arp, int eformId, CancellationToken ct = default) =>
            throw Down();

        public Task<DateTime> ToOriginalDate(AreaRulePlanning arp, int eformId, DateTime shownDate,
            CancellationToken ct = default) => throw Down();

        public Task<Compliance?> FindRow(AreaRulePlanning arp, int eformId, DateTime originalDate,
            CancellationToken ct = default) => throw Down();
    }

    /// <summary>Keeps what the services log, by level.</summary>
    private sealed class LogCapture : ILoggerProvider
    {
        private readonly ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

        public void Clear() => _entries.Clear();

        public string[] Messages(LogLevel level) =>
            _entries.Where(x => x.Level == level).Select(x => x.Message).ToArray();

        public ILogger CreateLogger(string categoryName) => new Logger(this);
        public void Dispose() { }

        private sealed class Logger(LogCapture capture) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => level >= LogLevel.Information;

            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
                Func<TState, Exception?, string> format)
            {
                if (IsEnabled(level)) capture._entries.Enqueue((level, format(state, error)));
            }
        }
    }
}
