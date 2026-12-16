namespace BackendConfiguration.Pn.Integration.Test;

using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.FieldFrequency;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using BackendConfiguration.Pn.Infrastructure.Enums;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Infrastructure.Models.Compliances.Index;
using RepeatType = Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType;
using WizardRepeatType = BackendConfiguration.Pn.Infrastructure.Enums.RepeatType;

/// <summary>
/// Task 7: a round keeps its identity, its original date, and the field cycle when rounds are moved, deleted or
/// re-patterned. The task is weekly on Fridays from Fri 1 Jan 2027 (all rounds lie ahead, so no catch-up runs);
/// "Bemærkning" is due every month, "Utæt" every 3 months, the rest always. Monthly is due on the 1st Friday:
/// 1 Jan, 5 Feb, 5 Mar...
/// <para>
/// Until Task 6 is merged, a round's case is made with the whole form; <see cref="DeployFieldsAsTask6DoesAsync"/>
/// does what creating the round then does, so the tests can look at the fields of open rounds.
/// </para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyMoveTests : FieldFrequencyTestBase
{
    private static readonly DateTime LongAgo = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const string Monthly = "Bemærkning";
    private const string ThreeMonthly = "Utæt";

    private static DateTime D(int month, int day) => new(2027, month, day, 0, 0, 0, DateTimeKind.Utc);

    protected override void AddServices(IServiceCollection services)
    {
        services.AddTransient<IRoundFieldsService, RoundFieldsService>();
        // The compliance log; it needs the time planning context, which the base does not register.
        services.AddScoped(_ => CreateFreshTimePlanningDbContext());
        services.AddTransient<IBackendConfigurationCompliancesService, BackendConfigurationCompliancesService>();
    }

    // ------------------------------------------------------------------ the task

    private async Task CreateTaskAsync(bool withFrequencies = true)
    {
        await CreateWeeklyTaskAsync(D(1, 1), D(12, 31), RequiredField.None);
        if (!withFrequencies) return;
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        await SetFrequencyAsync(ThreeMonthly, FieldFrequencyUnit.Month, 3);
    }

    /// <summary>The task repeats every 3 months on the 15th, from Fri 15 Jan 2027; "Utæt" every 3 months.</summary>
    private async Task CreateQuarterlyTaskAsync(bool withFrequencies = true, int everyMonths = 3)
    {
        await CreateWeeklyTaskAsync(D(1, 15), D(12, 31), RequiredField.None);
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            await bc.AreaRulePlannings.Where(x => x.Id == TaskId).ExecuteUpdateAsync(x => x
                .SetProperty(a => a.RepeatType, 3).SetProperty(a => a.RepeatEvery, everyMonths)
                .SetProperty(a => a.DayOfMonth, 15).SetProperty(a => a.RepeatWeekdaysCsv, (string?)null));
        }

        await ItemsPlanningPnDbContext!.Plannings.Where(x => x.Id == PlanningId).ExecuteUpdateAsync(x => x
            .SetProperty(p => p.RepeatType, RepeatType.Month).SetProperty(p => p.RepeatEvery, everyMonths)
            .SetProperty(p => p.DayOfMonth, 15));
        if (withFrequencies) await SetFrequencyAsync(ThreeMonthly, FieldFrequencyUnit.Month, 3);
    }

    private async Task CompleteAsync(Compliance row, DateTime shownOn)
    {
        var done = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, row.Id, Key(shownOn)));
        Assert.That(done.Success, Is.True, done.Message);
    }

    private async Task DeleteFromTheLogAsync(Compliance row)
    {
        var deleted = await RequestAsync((IBackendConfigurationCompliancesService x) => x.Delete(row.Id));
        Assert.That(deleted.Success, Is.True, deleted.Message);
    }

    /// <summary>The field's frequency, in force for every round (its only version is from long ago).</summary>
    private async Task SetFrequencyAsync(string field, FieldFrequencyUnit unit, int every)
    {
        var sdk = MicrotingDbContext!;
        var id = Fields[field];
        await sdk.Fields.Where(x => x.Id == id).ExecuteUpdateAsync(x => x
            .SetProperty(f => f.FrequencyUnit, unit).SetProperty(f => f.FrequencyEvery, every));
        await sdk.FieldVersions.Where(x => x.FieldId == id).ExecuteDeleteAsync();
        sdk.FieldVersions.Add(new FieldVersion
        {
            FieldId = id, CheckListId = FormId, Version = 1, WorkflowState = "created",
            CreatedAt = LongAgo, UpdatedAt = LongAgo, FrequencyUnit = unit, FrequencyEvery = every
        });
        await sdk.SaveChangesAsync();
    }

    private async Task<AreaRulePlanning> TaskAsync()
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        return await bc.AreaRulePlannings.AsNoTracking().Include(x => x.AreaRule).SingleAsync(x => x.Id == TaskId);
    }

    // ------------------------------------------------------------------ what a user does

    private Task<OperationResult> MoveAsync(DateTime shownOn, DateTime to, string scope = "this", double hour = 9) =>
        RequestAsync((IBackendConfigurationCalendarService x) => x.MoveTask(new CalendarTaskMoveRequestModel
        {
            Id = TaskId, OriginalDate = $"{Key(shownOn)}T00:00:00Z", NewDate = $"{Key(to)}T00:00:00Z",
            NewStartHour = hour, Scope = scope
        }));

    private async Task MovedAsync(DateTime shownOn, DateTime to, string scope = "this", double hour = 9)
    {
        var moved = await MoveAsync(shownOn, to, scope, hour);
        Assert.That(moved.Success, Is.True, moved.Message);
    }

    private Task<OperationResult> DeleteAsync(DateTime shownOn, string scope = "this") =>
        RequestAsync((IBackendConfigurationCalendarService x) => x.DeleteTask(new CalendarTaskDeleteRequestModel
            { Id = TaskId, OriginalDate = $"{Key(shownOn)}T00:00:00Z", Scope = scope }));

    /// <summary>The calendar's edit dialog, "only this one", for the round shown on <paramref name="shownOn"/>.</summary>
    private async Task<OperationResult> EditOneAsync(DateTime shownOn, DateTime newDay, double hour)
    {
        var task = await TaskAsync();
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().Where(x => x.LanguageCode == "da")
            .Select(x => x.Id).SingleAsync();
        return await RequestAsync((IBackendConfigurationCalendarService x) => x.UpdateTask(
            new CalendarTaskUpdateRequestModel
            {
                Id = TaskId, Scope = "this", OriginalDate = $"{Key(shownOn)}T00:00:00Z", StartDate = newDay,
                PropertyId = PropertyId, ItemPlanningTagId = HeadlineTagId, EformId = FormId,
                Translates = [new CommonTranslationsModel { LanguageId = danish, Name = TaskTitle }],
                RepeatType = 2, RepeatEvery = 1, Status = 1, Sites = [SiteId], ComplianceEnabled = true,
                StartHour = hour, Duration = 1, BoardId = BoardId, RepeatEndMode = task.RepeatEndMode,
                RepeatUntilDate = task.RepeatUntilDate, RepeatWeekdaysCsv = task.RepeatWeekdaysCsv
            }));
    }

    /// <summary>Opens the round shown on the day, as the calendar tile does; returns its row.</summary>
    private async Task<Compliance> OpenAsync(DateTime shownOn)
    {
        var opened = await OpenRoundAsync(shownOn);
        await using var bc = CreateFreshBackendConfigurationDbContext();
        return await bc.Compliances.AsNoTracking().SingleAsync(x => x.Id == opened.ComplianceId);
    }

    /// <summary>
    /// What Task 6's deploy calls for a new case: <see cref="IRoundFieldsService.ApplyToCase"/> with the round's
    /// original date. Done here for each case that no field was left out of yet: those were made with the whole
    /// form and stand for new cases. A case already dealt with is left alone, as a deploy never touches it again.
    /// </summary>
    private async Task DeployFieldsAsTask6DoesAsync()
    {
        var task = await TaskAsync();
        var rows = (await LiveRowsAsync()).Where(r => r.MicrotingSdkCaseId > 0).ToList();
        var core = await GetCore();
        var dealtWith = await core.CaseExcludedFieldsRead(rows.Select(r => r.MicrotingSdkCaseId).ToList());
        await RequestAsync(async (IRoundFieldsService x) =>
        {
            foreach (var row in rows.Where(r => !dealtWith.TryGetValue(r.MicrotingSdkCaseId, out var set) || set.Count == 0))
            {
                var originalDate = row.OriginalDate ?? await x.ToOriginalDate(task, FormId, row.Deadline.Date);
                await x.ApplyToCase(task, FormId, row.MicrotingSdkCaseId, originalDate);
            }

            return true;
        });
    }

    /// <summary>The calendar's edit dialog for the round shown on <paramref name="shownOn"/>, in any scope.</summary>
    private async Task<OperationResult> EditAsync(string scope, DateTime shownOn, DateTime newDay, double hour = 9,
        Action<CalendarTaskUpdateRequestModel>? change = null)
    {
        var task = await TaskAsync();
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().Where(x => x.LanguageCode == "da")
            .Select(x => x.Id).SingleAsync();
        var model = new CalendarTaskUpdateRequestModel
        {
            Id = TaskId, Scope = scope, OriginalDate = $"{Key(shownOn)}T00:00:00Z", StartDate = newDay,
            PropertyId = PropertyId, ItemPlanningTagId = HeadlineTagId, EformId = FormId,
            Translates = [new CommonTranslationsModel { LanguageId = danish, Name = TaskTitle }],
            RepeatType = task.RepeatType ?? 2, RepeatEvery = task.RepeatEvery ?? 1, Status = 1, Sites = [SiteId],
            ComplianceEnabled = true, StartHour = hour, Duration = 1, BoardId = BoardId,
            RepeatEndMode = task.RepeatEndMode, RepeatUntilDate = task.RepeatUntilDate,
            RepeatWeekdaysCsv = task.RepeatWeekdaysCsv, RepeatOrdinalWeek = task.RepeatOrdinalWeek,
            DayOfMonth = task.DayOfMonth
        };
        change?.Invoke(model);
        return await RequestAsync((IBackendConfigurationCalendarService x) => x.UpdateTask(model));
    }

    /// <summary>The task wizard's save, as its dialog sends it: everything as stored, unless changed here.</summary>
    private async Task WizardSaveAsync(DateTime? newStart = null, bool active = true)
    {
        var task = await TaskAsync();
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().Where(x => x.LanguageCode == "da")
            .Select(x => x.Id).SingleAsync();
        var saved = await RequestAsync((IBackendConfigurationTaskWizardService x) => x.UpdateTask(
            new TaskWizardCreateModel
            {
                Id = TaskId, PropertyId = PropertyId, ItemPlanningTagId = HeadlineTagId, EformId = FormId,
                Translates = [new CommonTranslationsModel { LanguageId = danish, Name = TaskTitle }],
                StartDate = newStart ?? task.StartDate, RepeatType = (WizardRepeatType)(task.RepeatType ?? 2),
                RepeatEvery = task.RepeatEvery ?? 1,
                Status = active ? TaskWizardStatuses.Active : TaskWizardStatuses.NotActive,
                Sites = [SiteId], ComplianceEnabled = true
            }));
        Assert.That(saved.Success, Is.True, saved.Message);
    }

    /// <summary>A refusal because the day is another round's: success false, the message, as the localizer gives it.</summary>
    private static void AssertAnotherRoundIsThere(OperationResult result)
    {
        Assert.That(result.Success, Is.False);
        // The fixture's localizer answers with the key itself.
        Assert.That(result.Message, Is.EqualTo("AnotherRoundOfThisTaskIsAlreadyOnThatDay")
            .Or.EqualTo("En anden runde af denne opgave ligger allerede på den dag"));
    }

    // ------------------------------------------------------------------ what a user sees

    private async Task<List<Compliance>> LiveRowsAsync()
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        return await bc.Compliances.AsNoTracking()
            .Where(x => x.PlanningId == PlanningId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.Deadline).ToListAsync();
    }

    /// <summary>The rows in short: "Deadline (OriginalDate)".</summary>
    private async Task<string[]> RowsInShortAsync() =>
        (await LiveRowsAsync()).Select(x => $"{Short(x.Deadline)} ({(x.OriginalDate is { } o ? Short(o) : "-")})")
        .ToArray();

    private async Task<List<CalendarOccurrenceException>> ExceptionsAsync()
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        return await bc.CalendarOccurrenceExceptions.AsNoTracking()
            .Where(x => x.AreaRulePlanningId == TaskId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .OrderBy(x => x.OriginalDate).ToListAsync();
    }

    /// <summary>
    /// The week's tiles in short: "day hour" plus " row" when it is a compliance row. A tile dated in another week
    /// is not drawn by the web calendar, so it is left out.
    /// </summary>
    private async Task<string[]> TilesInShortAsync(DateTime dayInWeek)
    {
        var monday = dayInWeek.AddDays(-((int)dayInWeek.DayOfWeek + 6) % 7);
        return (await WeekAsync(dayInWeek))
            .Where(x => string.CompareOrdinal(x.TaskDate, Key(monday)) >= 0
                        && string.CompareOrdinal(x.TaskDate, Key(monday.AddDays(6))) <= 0)
            .OrderBy(x => x.TaskDate)
            .Select(x => $"{Short(DateTime.Parse(x.TaskDate, CultureInfo.InvariantCulture))} {x.StartHour:0}"
                         + (x.ComplianceId > 0 ? " row" : "") + (x.Completed ? " done" : ""))
            .ToArray();
    }

    private static string Short(DateTime day) => day.ToString("d MMM", CultureInfo.InvariantCulture);

    private async Task<string[]> LeftOutOnAsync(DateTime originalDate)
    {
        var task = await TaskAsync();
        var ids = await RequestAsync((IRoundFieldsService x) => x.GetExcludedFieldIds(task, FormId, originalDate));
        return Fields.Where(f => ids.Contains(f.Value)).Select(f => f.Key).Order().ToArray();
    }

    private async Task<string[]> LeftOutOfCaseAsync(int caseId)
    {
        var core = await GetCore();
        var read = await core.CaseExcludedFieldsRead([caseId]);
        var ids = read.TryGetValue(caseId, out var set) ? set : [];
        return Fields.Where(f => ids.Contains(f.Value)).Select(f => f.Key).Order().ToArray();
    }

    private async Task<DateTime> OriginalDateOfAsync(DateTime shownOn)
    {
        var task = await TaskAsync();
        return await RequestAsync((IRoundFieldsService x) => x.ToOriginalDate(task, FormId, shownOn));
    }

    // ------------------------------------------------------------------ moving one round

    [Test]
    public async Task MoveOne_KeepsFields_AndNextRoundIsUnchanged()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));

        await MovedAsync(D(2, 5), D(2, 10));

        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "10 Feb (5 Feb)" }));
        Assert.That(await OriginalDateOfAsync(D(2, 10)), Is.EqualTo(D(2, 5)));
        Assert.That(await LeftOutOnAsync(D(2, 5)), Is.EqualTo(new[] { ThreeMonthly }), "5 Feb has its monthly field");
        Assert.That(await LeftOutOnAsync(D(2, 12)), Is.EqualTo(new[] { Monthly, ThreeMonthly }), "12 Feb weekly only");
    }

    [TestCase("before")]
    [TestCase("after opening")]
    [TestCase("after completing")]
    public async Task MoveOne_IntoNextWeek_EachRoundIsShownOnce(string when)
    {
        await CreateTaskAsync();
        if (when != "before") await OpenAsync(D(2, 5));
        // Fri 5 Feb to Mon 8 Feb, the week of the 12 Feb round.
        await MovedAsync(D(2, 5), D(2, 8));
        if (when == "after completing")
        {
            var row = (await LiveRowsAsync()).Single();
            var done = await RequestAsync((IBackendConfigurationCalendarService x) =>
                x.ToggleComplete(TaskId, true, row.Id, Key(row.Deadline)));
            Assert.That(done.Success, Is.True, done.Message);
            Assert.That(done.Model.RequiresForm, Is.False);
        }

        Assert.That(await TilesInShortAsync(D(2, 5)), Is.Empty, "the week it was moved out of");
        var moved = when switch
        {
            "before" => "8 Feb 9",
            "after opening" => "8 Feb 9 row",
            _ => "8 Feb 9 row done"
        };
        Assert.That(await TilesInShortAsync(D(2, 12)), Is.EqualTo(new[] { moved, "12 Feb 9" }));
        var app = (await ListEventsAsync(D(2, 1), D(2, 14))).Events.Select(x => x.PlanDayKey).ToList();
        Assert.That(app.Count(x => x == Key(D(2, 8))), Is.LessThanOrEqualTo(1), "the app lists the round once");
        Assert.That(app, Does.Not.Contain(Key(D(2, 5))), "the app does not list it on the day it left");
    }

    [Test]
    public async Task MoveOne_IntoNextWeek_OpenedFromItsTile_AddsNoSecondRow()
    {
        await CreateTaskAsync();
        await MovedAsync(D(2, 5), D(2, 8));

        await OpenAsync(D(2, 8));
        await OpenAsync(D(2, 8));

        Assert.That((await LiveRowsAsync()).Count, Is.EqualTo(1));
        Assert.That(await TilesInShortAsync(D(2, 12)), Is.EqualTo(new[] { "8 Feb 9 row", "12 Feb 9" }));
    }

    [Test]
    public async Task MoveOne_Twice_AndBackToItsOwnDay_KeepsOneRow()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));

        await MovedAsync(D(2, 5), D(2, 10));
        await MovedAsync(D(2, 10), D(2, 11));
        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "11 Feb (5 Feb)" }));
        Assert.That(await TilesInShortAsync(D(2, 5)), Is.Empty);
        Assert.That(await TilesInShortAsync(D(2, 11)), Is.EqualTo(new[] { "11 Feb 9 row", "12 Feb 9" }));

        await MovedAsync(D(2, 11), D(2, 5));
        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "5 Feb (5 Feb)" }));
        Assert.That(await TilesInShortAsync(D(2, 5)), Is.EqualTo(new[] { "5 Feb 9 row" }));
        Assert.That((await ExceptionsAsync()).Select(x => (Short(x.OriginalDate), x.NewDate)),
            Is.EqualTo(new[] { ("5 Feb", (DateTime?)null) }), "one exception, back on its own day");
    }

    [Test]
    public async Task MoveOne_WithNewTime_IsDoneAtThatTime()
    {
        await CreateTaskAsync();
        var row = await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 10), hour: 14);

        var done = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, row.Id, "2027-02-10"));
        Assert.That(done.Success, Is.True, done.Message);

        var core = await GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.AsNoTracking().SingleAsync(x => x.Id == row.MicrotingSdkCaseId);
        Assert.That(sdkCase.DoneAt, Is.EqualTo(D(2, 10).AddHours(14)));
    }

    [TestCase("shown there")]
    [TestCase("moved away from there")]
    [TestCase("deleted or completed there")]
    [TestCase("completed there")]
    [TestCase("another round moved there")]
    public async Task MoveOne_OntoADayOfAnotherRound_IsRefused_NothingWritten(string why)
    {
        await CreateTaskAsync();
        var target = why == "another round moved there" ? D(2, 10) : D(2, 12);
        switch (why)
        {
            case "moved away from there": await MovedAsync(D(2, 12), D(2, 13)); break;
            case "deleted or completed there": Assert.That((await DeleteAsync(D(2, 12))).Success, Is.True); break;
            case "completed there":
                var there = await OpenAsync(D(2, 12));
                var done = await RequestAsync((IBackendConfigurationCalendarService x) =>
                    x.ToggleComplete(TaskId, true, there.Id, Key(D(2, 12))));
                Assert.That(done.Success, Is.True, done.Message);
                break;
            case "another round moved there": await MovedAsync(D(2, 19), D(2, 10)); break;
        }

        await OpenAsync(D(2, 5));
        var exceptionsBefore = (await ExceptionsAsync()).Select(x => (x.Id, x.NewDate, x.IsDeleted)).ToList();

        var moved = await MoveAsync(D(2, 5), target);

        AssertAnotherRoundIsThere(moved);
        Assert.That((await ExceptionsAsync()).Select(x => (x.Id, x.NewDate, x.IsDeleted)),
            Is.EqualTo(exceptionsBefore), "no exception written");
        Assert.That((await LiveRowsAsync()).Single(x => x.Deadline.Date <= D(2, 5)).Deadline.Date,
            Is.EqualTo(D(2, 5)), "the row did not move");
    }

    [Test]
    public async Task MoveOne_NoFrequencies_AsBaseline()
    {
        await CreateTaskAsync(withFrequencies: false);
        await OpenAsync(D(2, 5));

        // Today's behaviour: allowed, and the row stays on its original day.
        await MovedAsync(D(2, 5), D(2, 12));

        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "5 Feb (-)" }));
        Assert.That((await ExceptionsAsync()).Select(x => (Short(x.OriginalDate), x.NewDate)),
            Is.EqualTo(new[] { ("5 Feb", (DateTime?)D(2, 12)) }));
    }

    [TestCase("only the time")]
    [TestCase("resize")]
    [TestCase("delete")]
    public async Task EditMovedRound_ChangesThatRoundOnly(string edit)
    {
        await CreateTaskAsync();
        await MovedAsync(D(2, 5), D(2, 10));

        switch (edit)
        {
            case "only the time":
                var edited = await EditOneAsync(D(2, 10), D(2, 10), 14);
                Assert.That(edited.Success, Is.True, edited.Message);
                break;
            case "resize":
                var resized = await RequestAsync((IBackendConfigurationCalendarService x) => x.ResizeTask(
                    new CalendarTaskResizeRequestModel
                    {
                        Id = TaskId, OriginalDate = "2027-02-10T00:00:00Z", NewStartHour = 14, NewDuration = 2,
                        Scope = "this"
                    }));
                Assert.That(resized.Success, Is.True, resized.Message);
                break;
            default:
                Assert.That((await DeleteAsync(D(2, 10))).Success, Is.True);
                break;
        }

        var exceptions = await ExceptionsAsync();
        Assert.That(exceptions.Select(x => Short(x.OriginalDate)), Is.EqualTo(new[] { "5 Feb" }), "one exception");
        Assert.That(await TilesInShortAsync(D(2, 10)),
            Is.EqualTo(edit == "delete" ? ["12 Feb 9"] : new[] { "10 Feb 14", "12 Feb 9" }), "one tile");
    }

    [Test]
    public async Task EditMovedRound_ToAnotherDay_MovesItsRow_OrIsRefused()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 10));

        var refused = await EditOneAsync(D(2, 10), D(2, 12), 9);
        AssertAnotherRoundIsThere(refused);
        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "10 Feb (5 Feb)" }));
        Assert.That((await ExceptionsAsync()).Select(x => x.NewDate), Is.EqualTo(new DateTime?[] { D(2, 10) }));

        var edited = await EditOneAsync(D(2, 10), D(2, 11), 9);
        Assert.That(edited.Success, Is.True, edited.Message);
        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "11 Feb (5 Feb)" }));
        Assert.That(await TilesInShortAsync(D(2, 10)), Is.EqualTo(new[] { "11 Feb 9 row", "12 Feb 9" }));
    }

    // ------------------------------------------------------------------ "this and following"

    [TestCase(5, 3, 1)]
    [TestCase(3, 30, -1)]
    public async Task MoveFollowing_SavesStart_Shift_AndTheStartTheyWereSavedFor(int month, int day, int shift)
    {
        await CreateQuarterlyTaskAsync();
        // The 15 Apr round is open with its case, which has every field: 15 Apr is a 3-month round.
        var round = await OpenAsync(D(4, 15));
        await DeployFieldsAsTask6DoesAsync();

        await MovedAsync(D(4, 15), D(month, day), "thisAndFollowing");

        var task = await TaskAsync();
        Assert.That((task.FieldCycleStartDate, task.FieldCycleShift, task.FieldCycleForStartDate),
            Is.EqualTo(((DateTime?)D(1, 15), (int?)shift, (DateTime?)D(month, day))));
        Assert.That(await LeftOutOnAsync(D(month, day)), Is.Empty, "the moved round keeps its 3-month field");
        Assert.That(await LeftOutOfCaseAsync(round.MicrotingSdkCaseId), Is.Empty, "and so does its case");
    }

    [Test]
    public async Task MoveFollowing_NoFrequencies_LeavesCycleColumnsNull()
    {
        await CreateQuarterlyTaskAsync(withFrequencies: false);

        await MovedAsync(D(4, 15), D(5, 3), "thisAndFollowing");

        var task = await TaskAsync();
        Assert.That((task.FieldCycleStartDate, task.FieldCycleShift, task.FieldCycleForStartDate),
            Is.EqualTo(((DateTime?)null, (int?)null, (DateTime?)null)));
    }

    [Test]
    public async Task MoveFollowing_FromFirstRound_StartsCycleOver()
    {
        await CreateQuarterlyTaskAsync();

        await MovedAsync(D(1, 15), D(1, 20), "thisAndFollowing");

        var task = await TaskAsync();
        Assert.That(task.FieldCycleStartDate, Is.Null);
        Assert.That(task.FieldCycleForStartDate, Is.Null);
    }

    [Test]
    public async Task MoveFollowing_Twice_KeepsTheFirstStart_AndAddsTheShifts()
    {
        await CreateQuarterlyTaskAsync();

        await MovedAsync(D(4, 15), D(5, 3), "thisAndFollowing");
        await MovedAsync(D(8, 15), D(9, 20), "thisAndFollowing");

        var task = await TaskAsync();
        Assert.That((task.FieldCycleStartDate, task.FieldCycleShift, task.FieldCycleForStartDate),
            Is.EqualTo(((DateTime?)D(1, 15), (int?)2, (DateTime?)D(9, 20))));
    }

    [Test]
    public async Task MoveFollowing_FromAMovedRound_MovesItsRow_AndLeavesNoTileOnTheOldDay()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 10));

        await MovedAsync(D(2, 10), D(2, 11), "thisAndFollowing");

        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "11 Feb (11 Feb)" }));
        Assert.That((await ExceptionsAsync()).Where(x => x.OriginalDate >= D(2, 5)), Is.Empty,
            "its single-move exception is gone");
        Assert.That(await TilesInShortAsync(D(2, 10)), Is.EqualTo(new[] { "11 Feb 9 row" }));
    }

    [Test]
    public async Task MoveFollowing_OntoADayWithAnotherRow_IsRefused_NothingWritten()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 12));

        var moved = await MoveAsync(D(2, 5), D(2, 12), "thisAndFollowing");

        AssertAnotherRoundIsThere(moved);
        Assert.That((await TaskAsync()).StartDate!.Value.Date, Is.EqualTo(D(1, 1)));
        Assert.That(await ExceptionsAsync(), Is.Empty);
    }

    [Test]
    public async Task DeleteFollowing_LeavesAnEarlierRoundThatWasMovedLater()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 17));

        var deleted = await DeleteAsync(D(2, 12), "thisAndFollowing");
        Assert.That(deleted.Success, Is.True, deleted.Message);

        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "17 Feb (5 Feb)" }));
        Assert.That((await ExceptionsAsync()).Select(x => (Short(x.OriginalDate), x.NewDate)),
            Is.EqualTo(new[] { ("5 Feb", (DateTime?)D(2, 17)) }));
    }

    // ------------------------------------------------------------------ open rounds gain fields

    [Test]
    public async Task DeleteRound_NextOpenRoundGainsItsFields()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        var next = await OpenAsync(D(2, 12));
        await DeployFieldsAsTask6DoesAsync();
        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { Monthly, ThreeMonthly }));

        Assert.That((await DeleteAsync(D(2, 5))).Success, Is.True);

        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { ThreeMonthly }),
            "12 Feb gains the monthly field of the deleted 5 Feb");
    }

    [Test]
    public async Task DeleteMovedRound_NextOpenRoundGainsItsFields()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        var next = await OpenAsync(D(2, 12));
        await DeployFieldsAsTask6DoesAsync();
        await MovedAsync(D(2, 5), D(2, 10));

        Assert.That((await DeleteAsync(D(2, 10))).Success, Is.True);

        Assert.That(await TilesInShortAsync(D(2, 10)), Is.EqualTo(new[] { "12 Feb 9 row" }));
        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { ThreeMonthly }));
    }

    [TestCase("move all")]
    [TestCase("wizard")]
    public async Task MoveAll_AndWizardNewStartDate_StartCycleOver(string how)
    {
        await CreateTaskAsync();
        var round = await OpenAsync(D(2, 12));
        await DeployFieldsAsTask6DoesAsync();
        Assert.That(await LeftOutOfCaseAsync(round.MicrotingSdkCaseId), Is.EqualTo(new[] { Monthly, ThreeMonthly }));

        if (how == "move all") await MovedAsync(D(1, 1), D(2, 12), "all");
        else await WizardSaveAsync(newStart: D(2, 12));

        Assert.That(await LeftOutOfCaseAsync(round.MicrotingSdkCaseId), Is.Empty, "all fields are due on the new start");
    }

    [Test]
    public async Task WizardSave_WithoutChanges_AfterMoveFollowing_KeepsCycle()
    {
        await CreateQuarterlyTaskAsync();
        await MovedAsync(D(4, 15), D(5, 3), "thisAndFollowing");
        var before = await TaskAsync();
        var leftOutBefore = new[] { await LeftOutOnAsync(D(8, 3)), await LeftOutOnAsync(D(11, 3)) };

        await WizardSaveAsync();

        var after = await TaskAsync();
        Assert.That((after.FieldCycleStartDate, after.FieldCycleShift, after.FieldCycleForStartDate),
            Is.EqualTo((before.FieldCycleStartDate, before.FieldCycleShift, before.FieldCycleForStartDate)));
        Assert.That(after.StartDate!.Value.Date, Is.EqualTo(D(5, 3)));
        Assert.That(new[] { await LeftOutOnAsync(D(8, 3)), await LeftOutOnAsync(D(11, 3)) },
            Is.EqualTo(leftOutBefore));
    }

    // ------------------------------------------------------------------ fixes after review

    /// <summary>
    /// A row on its round's original day (a catch-up row, or one made before the move kept rows in step) with a
    /// move of that round into the next week: the round is shown once, in the next week.
    /// </summary>
    [TestCase("open")]
    [TestCase("completed")]
    public async Task MoveOne_RowOnItsOriginalDay_IntoNextWeek_IsShownOnce(string state)
    {
        await CreateTaskAsync();
        var row = await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 8));
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            await bc.Compliances.Where(x => x.Id == row.Id).ExecuteUpdateAsync(x => x
                .SetProperty(c => c.Deadline, row.Deadline).SetProperty(c => c.OriginalDate, (DateTime?)null));
        }

        if (state == "completed")
        {
            var done = await RequestAsync((IBackendConfigurationCalendarService x) =>
                x.ToggleComplete(TaskId, true, row.Id, Key(D(2, 8))));
            Assert.That(done.Success, Is.True, done.Message);
        }

        Assert.That(await TilesInShortAsync(D(2, 5)), Is.Empty, "not in the week it was moved out of");
        var nextWeek = await TilesInShortAsync(D(2, 8));
        Assert.That(nextWeek.Count(x => x.StartsWith("8 Feb", StringComparison.Ordinal)), Is.EqualTo(1),
            string.Join(", ", nextWeek));
        Assert.That(nextWeek.Count(x => x.StartsWith("12 Feb", StringComparison.Ordinal)), Is.EqualTo(1));
    }

    [Test]
    public async Task EditFollowing_NewDate_SavesTheCycle_AndMovesTheRoundsRow()
    {
        await CreateQuarterlyTaskAsync();
        var round = await OpenAsync(D(4, 15));
        await DeployFieldsAsTask6DoesAsync();

        var edited = await EditAsync("thisAndFollowing", D(4, 15), D(5, 3));
        Assert.That(edited.Success, Is.True, edited.Message);

        var task = await TaskAsync();
        Assert.That((task.FieldCycleStartDate, task.FieldCycleShift, task.FieldCycleForStartDate),
            Is.EqualTo(((DateTime?)D(1, 15), (int?)1, (DateTime?)D(5, 3))));
        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "3 May (3 May)" }));
        Assert.That(await LeftOutOfCaseAsync(round.MicrotingSdkCaseId), Is.Empty, "the round keeps its 3-month field");
    }

    [Test]
    public async Task EditFollowing_OntoADayWithAnotherRow_IsRefused_NothingWritten()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 12));

        var edited = await EditAsync("thisAndFollowing", D(2, 5), D(2, 12));

        AssertAnotherRoundIsThere(edited);
        var task = await TaskAsync();
        Assert.That(task.StartDate!.Value.Date, Is.EqualTo(D(1, 1)));
        Assert.That(task.FieldCycleStartDate, Is.Null);
        Assert.That(await ExceptionsAsync(), Is.Empty);
    }

    /// <summary>
    /// A monthly task on the 1st Friday; "this and following" from the March round, changing only the pattern to
    /// the 1st Thursday: the round's row (moved to 10 Mar first) is on 4 Mar, its move is gone, the cycle is saved.
    /// </summary>
    [Test]
    public async Task EditFollowing_OnlyANewPattern_SavesTheCycle_AndMovesTheRoundsRow()
    {
        await CreateWeeklyTaskAsync(D(1, 1), D(12, 31), RequiredField.None);
        await SetFrequencyAsync(ThreeMonthly, FieldFrequencyUnit.Month, 3);
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            await bc.AreaRulePlannings.Where(x => x.Id == TaskId).ExecuteUpdateAsync(x => x
                .SetProperty(a => a.RepeatType, 3).SetProperty(a => a.RepeatEvery, 1)
                .SetProperty(a => a.RepeatOrdinalWeek, 1).SetProperty(a => a.DayOfWeek, 5)
                .SetProperty(a => a.RepeatWeekdaysCsv, "5"));
        }

        await ItemsPlanningPnDbContext!.Plannings.Where(x => x.Id == PlanningId).ExecuteUpdateAsync(x => x
            .SetProperty(p => p.RepeatType, RepeatType.Month).SetProperty(p => p.RepeatEvery, 1)
            .SetProperty(p => p.RepeatOrdinalWeek, 1).SetProperty(p => p.DayOfWeek, DayOfWeek.Friday));
        await OpenAsync(D(3, 5));
        await MovedAsync(D(3, 5), D(3, 10));

        var edited = await EditAsync("thisAndFollowing", D(3, 10), D(3, 10),
            change: x => x.RepeatWeekdaysCsv = "4");
        Assert.That(edited.Success, Is.True, edited.Message);

        var task = await TaskAsync();
        Assert.That(task.StartDate!.Value.Date, Is.EqualTo(D(3, 4)));
        Assert.That((task.FieldCycleStartDate, task.FieldCycleShift, task.FieldCycleForStartDate),
            Is.EqualTo(((DateTime?)D(1, 1), (int?)0, (DateTime?)D(3, 4))));
        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "4 Mar (4 Mar)" }));
        Assert.That((await ExceptionsAsync()).Where(x => x.OriginalDate >= D(3, 4)), Is.Empty,
            "its single-move exception is gone");
    }

    [Test]
    public async Task MoveOne_BackToItsOwnDay_WithASecondRowOfTheRound_IsAllowed()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 10));
        // A withdrawn row of the same round, from before: on its day, at another time.
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            var live = await bc.Compliances.AsNoTracking().SingleAsync(x => x.PlanningId == PlanningId);
            var legacy = new Compliance
            {
                PlanningId = PlanningId, PropertyId = live.PropertyId, AreaId = live.AreaId,
                ItemName = live.ItemName, Deadline = D(2, 5).AddHours(6),
                StartDate = live.StartDate, MicrotingSdkCaseId = 0, MicrotingSdkeFormId = live.MicrotingSdkeFormId,
                CreatedByUserId = 1, UpdatedByUserId = 1
            };
            await legacy.Create(bc);
            await legacy.Delete(bc);
        }

        await MovedAsync(D(2, 10), D(2, 5));

        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "5 Feb (5 Feb)" }));
    }

    [TestCase("same start")]
    [TestCase("new start")]
    public async Task PauseAndResume_FieldsJoinNextRound(string resume)
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        await OpenAsync(D(2, 12));
        await DeployFieldsAsTask6DoesAsync();

        await SetActiveAsync(false);
        if (resume == "same start") await SetActiveAsync(true);
        else await WizardSaveAsync(newStart: D(2, 19));

        var round = resume == "same start" ? await OpenAsync(D(2, 12)) : await OpenAsync(D(2, 19));
        await DeployFieldsAsTask6DoesAsync();
        Assert.That(await LeftOutOfCaseAsync(round.MicrotingSdkCaseId),
            Is.EqualTo(resume == "same start" ? new[] { ThreeMonthly } : Array.Empty<string>()),
            resume == "same start"
                ? "the withdrawn 5 Feb round's monthly field joins 12 Feb"
                : "all fields are due on the new start");
    }

    [TestCase("delete")]
    [TestCase("move")]
    public async Task DeleteFollowing_And_MoveFollowing_LeaveAnEarlierRoundThatWasMovedLater(string how)
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 17));

        var result = how == "delete"
            ? await DeleteAsync(D(2, 12), "thisAndFollowing")
            : await MoveAsync(D(2, 12), D(2, 18), "thisAndFollowing");
        Assert.That(result.Success, Is.True, result.Message);

        Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "17 Feb (5 Feb)" }));
        Assert.That((await ExceptionsAsync()).Where(x => x.OriginalDate == D(2, 5))
                .Select(x => (Short(x.OriginalDate), x.NewDate)),
            Is.EqualTo(new[] { ("5 Feb", (DateTime?)D(2, 17)) }));
    }

    [Test]
    public async Task MoveOne_OpenedThenCompleted_IsDoneOnTheDayShown()
    {
        await CreateTaskAsync();
        var row = await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 10));

        var done = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, row.Id, Key(D(2, 10))));
        Assert.That(done.Success, Is.True, done.Message);

        Assert.That(await TilesInShortAsync(D(2, 5)), Is.Empty);
        Assert.That(await TilesInShortAsync(D(2, 10)), Is.EqualTo(new[] { "10 Feb 9 row done", "12 Feb 9" }));
        var core = await GetCore();
        await using var sdk = core.DbContextHelper.GetDbContext();
        var sdkCase = await sdk.Cases.AsNoTracking().SingleAsync(x => x.Id == row.MicrotingSdkCaseId);
        Assert.That(sdkCase.DoneAt!.Value.Date, Is.EqualTo(D(2, 10)));
    }

    /// <summary>The tracker and the report look back from today: a task from three weeks ago, its rounds caught up.</summary>
    [TestCase("tracker")]
    [TestCase("report")]
    public async Task DeleteMovedRound_IsGoneFromThePast(string where)
    {
        await CreateWeeklyTaskAsync(Tue(3), Tue(8), RequiredField.None);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        await CatchUpAsync();
        var wednesday = Day(3, DayOfWeek.Wednesday);
        await MovedAsync(Tue(3), wednesday);

        Assert.That((await DeleteAsync(wednesday)).Success, Is.True);

        if (where == "tracker")
        {
            var tracker = await RequestAsync((EventsGrpcService x) => x.ListTaskTracker(
                new ListTaskTrackerRequest { PropertyId = PropertyId }, new AdhocCallContext()));
            var days = tracker.Events.Select(x => x.PlanDayKey).ToList();
            Assert.That(days, Does.Contain(Key(Tue(4))));
            Assert.That(days, Does.Not.Contain(Key(Tue(3))).And.Not.Contain(Key(wednesday)));
        }
        else
        {
            var report = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
                x.Index(ReportRequest("open")));
            Assert.That(report.Success, Is.True, report.Message);
            var days = report.Model.Entities.Select(x => x.TaskDate[..10]).ToList();
            Assert.That(days, Does.Contain(Key(Tue(4))));
            Assert.That(days, Does.Not.Contain(Key(Tue(3))).And.Not.Contain(Key(wednesday)));
        }
    }

    /// <summary>
    /// Last week's round of a 4-weekly task, overdue, moved to next week: overdue nowhere. The property status is
    /// left out: it counts every open row, whatever its date, today as before.
    /// </summary>
    [Test]
    public async Task MoveOne_ToAComingDay_IsNotOverdueAnywhere()
    {
        await CreateWeeklyTaskAsync(Tue(4), Tue(12), RequiredField.None);
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            await bc.AreaRulePlannings.Where(x => x.Id == TaskId)
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.RepeatEvery, 4));
        }

        await ItemsPlanningPnDbContext!.Plannings.Where(x => x.Id == PlanningId)
            .ExecuteUpdateAsync(x => x.SetProperty(p => p.RepeatEvery, 4));
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Month, 1);
        await CatchUpAsync();

        await MovedAsync(Tue(4), Day(6, DayOfWeek.Wednesday));

        var tracker = await RequestAsync((EventsGrpcService x) => x.ListTaskTracker(
            new ListTaskTrackerRequest { PropertyId = PropertyId }, new AdhocCallContext()));
        Assert.That(tracker.Events.Where(x => x.TaskIsExpired).Select(x => x.PlanDayKey), Is.Empty, "tracker");
        var list = await RequestAsync((IBackendConfigurationCompliancesService x) =>
            x.Index(new CompliancesRequestModel { PropertyId = PropertyId }));
        Assert.That(list.Success, Is.True, list.Message);
        Assert.That(list.Model.Entities.Select(x => x.Deadline), Has.All.GreaterThan(DateTime.UtcNow.Date),
            "compliance list");
        var report = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.Index(ReportRequest("open")));
        Assert.That(report.Model.Entities.Select(x => x.TaskDate[..10]), Does.Not.Contain(Key(Tue(4))), "report");
    }

    [TestCase("calendar")]
    [TestCase("app")]
    public async Task DeleteMovedRound_IsGoneFrom(string where)
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 10));
        if (where == "app")
        {
            var before = await ListEventsAsync(D(2, 1), D(2, 14));
            Assert.That(before.Events.Select(x => x.PlanDayKey), Does.Contain(Key(D(2, 10))));
        }

        Assert.That((await DeleteAsync(D(2, 10))).Success, Is.True);

        if (where == "calendar")
        {
            Assert.That(await TilesInShortAsync(D(2, 10)), Is.EqualTo(new[] { "12 Feb 9" }));
            Assert.That(await TilesInShortAsync(D(2, 5)), Is.Empty);
        }
        else
        {
            var listed = await ListEventsAsync(D(2, 1), D(2, 14));
            Assert.That(listed.Events.Select(x => x.PlanDayKey), Does.Not.Contain(Key(D(2, 10)))
                .And.Not.Contain(Key(D(2, 5))));
        }
    }

    [Test]
    public async Task DeleteRound_LaterRoundsCompleted_NextNewRoundGetsItsFields()
    {
        await CreateTaskAsync();
        var first = await OpenAsync(D(2, 5));
        var later = await OpenAsync(D(2, 12));
        await DeployFieldsAsTask6DoesAsync();
        var done = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, later.Id, Key(D(2, 12))));
        Assert.That(done.Success, Is.True, done.Message);
        Assert.That(await LeftOutOfCaseAsync(later.MicrotingSdkCaseId), Is.EqualTo(new[] { Monthly, ThreeMonthly }),
            "12 Feb was completed with the weekly fields only");

        Assert.That((await DeleteAsync(D(2, 5))).Success, Is.True);

        var next = await OpenAsync(D(2, 19));
        await DeployFieldsAsTask6DoesAsync();
        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { ThreeMonthly }),
            "the completed 12 Feb kept its weekly form, so 19 Feb gets the deleted 5 Feb's monthly field; "
            + $"rows {string.Join(", ", await RowsInShortAsync())}; "
            + $"12 Feb by rule {string.Join("+", await LeftOutOnAsync(D(2, 12)))}; "
            + $"19 Feb by rule {string.Join("+", await LeftOutOnAsync(D(2, 19)))}; "
            + $"12 Feb case {string.Join("+", await LeftOutOfCaseAsync(later.MicrotingSdkCaseId))}");
        Assert.That(first.Id, Is.Not.EqualTo(next.Id));
    }

    /// <summary>A monthly task on the 15th: 15 Feb moved to 2 Mar and completed there; 15 Mar is still shown.</summary>
    [Test]
    public async Task MoveOne_IntoNextMonth_Completed_NextMonthsOwnRoundIsStillShown()
    {
        await CreateQuarterlyTaskAsync(everyMonths: 1);
        var row = await OpenAsync(D(2, 15));
        await MovedAsync(D(2, 15), D(3, 2));
        await CompleteAsync(row, D(3, 2));

        Assert.That(await TilesInShortAsync(D(3, 2)), Is.EqualTo(new[] { "2 Mar 9 row done" }));
        Assert.That(await TilesInShortAsync(D(3, 15)), Is.EqualTo(new[] { "15 Mar 9" }));
    }

    [Test]
    public async Task DeleteCompletedRoundFromTheLog_NextOpenRoundGainsItsFields()
    {
        await CreateTaskAsync();
        var first = await OpenAsync(D(2, 5));
        var next = await OpenAsync(D(2, 12));
        await DeployFieldsAsTask6DoesAsync();
        await CompleteAsync(first, D(2, 5));
        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { Monthly, ThreeMonthly }));

        await DeleteFromTheLogAsync(first);

        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { ThreeMonthly }));
    }

    /// <summary>
    /// A round that is not done is deleted from the log: only a past one can be, so the task is from three weeks
    /// ago, "Bemærkning" every second week.
    /// </summary>
    [Test]
    public async Task DeleteOpenRoundFromTheLog_NextOpenRoundGainsItsFields()
    {
        await CreateWeeklyTaskAsync(Tue(3), Tue(8), RequiredField.None);
        await SetFrequencyAsync(Monthly, FieldFrequencyUnit.Week, 2);
        var first = await OpenAsync(Tue(3));
        var next = await OpenAsync(Tue(4));
        await DeployFieldsAsTask6DoesAsync();
        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { Monthly }),
            "the second week has no Bemærkning");

        await DeleteFromTheLogAsync(first);

        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.Empty,
            "the deleted round's Bemærkning joins the next open round");
    }

    [Test]
    public async Task OpenRoundGainsField_AnswersSentBeforehandAreKept()
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 5));
        var next = await OpenAsync(D(2, 12));
        await DeployFieldsAsTask6DoesAsync();
        var always = Fields.Keys.OrderBy(k => Fields[k]).First(k => k != Monthly && k != ThreeMonthly);
        await ReadFormAsync(next.MicrotingSdkCaseId);
        var saved = await SaveInAppAsync(next, always, "42");
        Assert.That(saved, Is.Not.Null);
        var answersBefore = await AnswersAsync(next.MicrotingSdkCaseId);

        Assert.That((await DeleteAsync(D(2, 5))).Success, Is.True);

        Assert.That(await LeftOutOfCaseAsync(next.MicrotingSdkCaseId), Is.EqualTo(new[] { ThreeMonthly }));
        var answersAfter = await AnswersAsync(next.MicrotingSdkCaseId);
        Assert.That(answersAfter, Does.Contain($"{always} = \"42\""));
        Assert.That(answersAfter.Where(x => answersBefore.Contains(x)), Is.EqualTo(answersBefore),
            "every answer sent before is still there");
    }

    [Test]
    public async Task DeleteCompletedMovedRound_StaysDeletedAfterASeriesEdit()
    {
        await CreateTaskAsync();
        var row = await OpenAsync(D(2, 5));
        await MovedAsync(D(2, 5), D(2, 10));
        await CompleteAsync(row, D(2, 10));
        await DeleteFromTheLogAsync(row);

        var edited = await EditAsync("all", D(2, 12), D(1, 1), hour: 10);
        Assert.That(edited.Success, Is.True, edited.Message);

        Assert.That(await TilesInShortAsync(D(2, 5)), Is.Empty, "5 Feb stays deleted");
        Assert.That(await TilesInShortAsync(D(2, 10)), Is.EqualTo(new[] { "12 Feb 10" }), "and is not shown on 10 Feb");
    }

    [TestCase("all")]
    [TestCase("pattern only")]
    public async Task ChangeSeries_OpenRowsGetTheirNewOriginalDate_NoSecondTile(string how)
    {
        await CreateTaskAsync();
        await OpenAsync(D(2, 12));
        await OpenAsync(D(2, 19));
        // Rows as a deploy with frequencies writes them: OriginalDate is the pattern's date.
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            await bc.Compliances.Where(x => x.PlanningId == PlanningId)
                .ExecuteUpdateAsync(x => x.SetProperty(c => c.OriginalDate, c => c.Deadline.Date));
        }

        // Fridays become Thursdays: the 12 Feb round is edited to Thu 11 Feb, in its own week. Or only the
        // pattern changes: every second week from the 12 Feb round, which keeps its date.
        var edited = how == "all"
            ? await EditAsync("all", D(2, 12), D(2, 11), change: x => x.RepeatWeekdaysCsv = "4")
            : await EditAsync("all", D(2, 12), D(2, 12), change: x => x.RepeatEvery = 2);
        Assert.That(edited.Success, Is.True, edited.Message);

        var seen = $"rows {string.Join(", ", await RowsInShortAsync())}; tiles {string.Join(", ", await TilesInShortAsync(D(2, 11)))}"
                   + $"; next week {string.Join(", ", await TilesInShortAsync(D(2, 18)))}; task {(await TaskAsync()).StartDate:yyyy-MM-dd}";
        foreach (var row in await LiveRowsAsync())
        {
            Assert.That(row.OriginalDate, Is.EqualTo(row.Deadline.Date), seen);
        }

        if (how == "all")
        {
            Assert.That(await RowsInShortAsync(), Is.EqualTo(new[] { "11 Feb (11 Feb)", "18 Feb (18 Feb)" }), seen);
            Assert.That(await TilesInShortAsync(D(2, 11)), Is.EqualTo(new[] { "11 Feb 9 row" }), seen);
        }
        else
        {
            Assert.That(await TilesInShortAsync(D(2, 12)), Is.EqualTo(new[] { "12 Feb 9 row" }), seen);
            Assert.That(await TilesInShortAsync(D(2, 19)), Has.Length.LessThanOrEqualTo(1), seen);
        }
    }
}

/// <summary>
/// Moving, deleting and resizing a round of a task without frequencies, and its tracker, as they are today. The
/// same tests run without (<see cref="FieldFrequencyMoveBaselineTests"/>) and with the real
/// <see cref="IRoundFieldsService"/> registered (<see cref="FieldFrequencyMoveBaselineWithServiceTests"/>), so
/// both must give exactly these answers.
/// </summary>
public abstract class FieldFrequencyMoveBaselineScenarios : FieldFrequencyTestBase
{
    private static DateTime D(int month, int day) => new(2027, month, day, 0, 0, 0, DateTimeKind.Utc);

    private Task CreateTaskAsync() => CreateWeeklyTaskAsync(D(1, 1), D(12, 31), RequiredField.None);

    private async Task<string> SeenAsync(params DateTime[] weeks)
    {
        var parts = new List<string>();
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            var rows = await bc.Compliances.AsNoTracking().Where(x => x.PlanningId == PlanningId)
                .OrderBy(x => x.Deadline).ToListAsync();
            parts.Add("rows: " + string.Join(", ", rows.Select(x =>
                $"{Key(x.Deadline)} {x.Deadline:HH:mm} {x.WorkflowState}")));
            var exceptions = await bc.CalendarOccurrenceExceptions.AsNoTracking()
                .Where(x => x.AreaRulePlanningId == TaskId && x.WorkflowState != Constants.WorkflowStates.Removed)
                .OrderBy(x => x.OriginalDate).ToListAsync();
            parts.Add("exceptions: " + string.Join(", ", exceptions.Select(x =>
                $"{Key(x.OriginalDate)}->{(x.NewDate is { } n ? Key(n) : "-")}{(x.IsDeleted ? " deleted" : "")} {x.StartHour}/{x.Duration}")));
        }

        foreach (var week in weeks)
        {
            parts.Add($"week {Key(week)}: " + string.Join(", ", (await WeekAsync(week)).OrderBy(x => x.TaskDate)
                .Select(x => $"{x.TaskDate} {x.StartHour}/{x.Duration} c{(x.ComplianceId > 0 ? 1 : 0)}")));
        }

        return string.Join(" | ", parts);
    }

    [Test]
    public async Task MoveOneIntoNextWeek_IsAsToday()
    {
        await CreateTaskAsync();
        var opened = await OpenRoundAsync(D(2, 5));
        Assert.That(opened.ComplianceId, Is.GreaterThan(0));
        var moved = await RequestAsync((IBackendConfigurationCalendarService x) => x.MoveTask(
            new CalendarTaskMoveRequestModel
            {
                Id = TaskId, OriginalDate = $"{Key(D(2, 5))}T00:00:00Z", NewDate = $"{Key(D(2, 8))}T00:00:00Z",
                NewStartHour = 9, Scope = "this"
            }));
        Assert.That(moved.Success, Is.True, moved.Message);

        var seen = await SeenAsync(D(2, 5), D(2, 8));
        Assert.That(seen, Is.EqualTo(MoveOneIntoNextWeek), seen);
    }

    [Test]
    public async Task DeleteOne_IsAsToday()
    {
        await CreateTaskAsync();
        await OpenRoundAsync(D(2, 5));
        await OpenRoundAsync(D(2, 12));
        await DeleteOneRoundAsync(D(2, 5));

        var seen = await SeenAsync(D(2, 5), D(2, 12));
        Assert.That(seen, Is.EqualTo(DeleteOne), seen);
    }

    [Test]
    public async Task ResizeOne_IsAsToday()
    {
        await CreateTaskAsync();
        await OpenRoundAsync(D(2, 5));
        var resized = await RequestAsync((IBackendConfigurationCalendarService x) => x.ResizeTask(
            new CalendarTaskResizeRequestModel
            {
                Id = TaskId, OriginalDate = $"{Key(D(2, 5))}T00:00:00Z", NewStartHour = 14, NewDuration = 2,
                Scope = "this"
            }));
        Assert.That(resized.Success, Is.True, resized.Message);

        var seen = await SeenAsync(D(2, 5));
        Assert.That(seen, Is.EqualTo(ResizeOne), seen);
    }

    /// <summary>A task from four weeks ago, its missed rounds made by the catch-up: the app's tracker.</summary>
    [Test]
    public async Task Tracker_IsAsToday()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(4), RequiredField.None);
        await CatchUpAsync();
        var tracker = await RequestAsync((EventsGrpcService x) => x.ListTaskTracker(
            new ListTaskTrackerRequest { PropertyId = PropertyId }, new AdhocCallContext()));

        var days = tracker.Events.OrderBy(x => x.PlanDayKey)
            .Select(x => $"{Names.Text(x.PlanDayKey, "PlanDayKey")}{(x.TaskIsExpired ? " overdue" : "")}");
        Assert.That(string.Join(", ", days), Is.EqualTo(Tracker));
    }

    private const string MoveOneIntoNextWeek = "rows: 2027-02-05 00:00 created | exceptions: 2027-02-05->2027-02-08 9/ | week 2027-02-05:  | week 2027-02-08: 2027-02-08 9/1 c0, 2027-02-12 9/1 c0";
    private const string DeleteOne = "rows: 2027-02-05 00:00 created, 2027-02-12 00:00 created | exceptions: 2027-02-05->- deleted / | week 2027-02-05:  | week 2027-02-12: 2027-02-12 9/1 c1";
    private const string ResizeOne = "rows: 2027-02-05 00:00 created | exceptions: 2027-02-05->- 14/2 | week 2027-02-05: 2027-02-05 14/2 c1";
    private const string Tracker = "Tue w1 overdue, Tue w2 overdue, Tue w3 overdue, Tue w4 overdue";
}

[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyMoveBaselineTests : FieldFrequencyMoveBaselineScenarios;

[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyMoveBaselineWithServiceTests : FieldFrequencyMoveBaselineScenarios
{
    protected override void AddServices(IServiceCollection services) =>
        services.AddTransient<IRoundFieldsService, RoundFieldsService>();
}

/// <summary>
/// The task has a field with a frequency, but every lookup of the rounds' fields fails: moving a round works as
/// it does for a task without frequencies, and nothing is left half done.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyMoveFailingLookupTests : FieldFrequencyTestBase
{
    private static DateTime D(int month, int day) => new(2027, month, day, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Tells the task has frequencies; every other call fails.</summary>
    private sealed class FailingRoundFields(RoundFieldsService inner) : IRoundFieldsService
    {
        private static InvalidOperationException Failure() => new("the rounds' fields cannot be read");

        public Task<bool> UsesFrequencies(AreaRulePlanning arp, int eformId, CancellationToken ct = default) =>
            inner.UsesFrequencies(arp, eformId, ct);

        public Task<IReadOnlyCollection<int>> GetExcludedFieldIds(AreaRulePlanning arp, int eformId,
            DateTime originalDate, CancellationToken ct = default) => throw Failure();

        public Task ApplyToCase(AreaRulePlanning arp, int eformId, int sdkCaseId, DateTime originalDate,
            CancellationToken ct = default) => throw Failure();

        public Task RecalculateOpenRounds(AreaRulePlanning arp, int eformId, CancellationToken ct = default) =>
            throw Failure();

        public Task<DateTime> ToOriginalDate(AreaRulePlanning arp, int eformId, DateTime shownDate,
            CancellationToken ct = default) => throw Failure();

        public Task<Compliance?> FindRow(AreaRulePlanning arp, int eformId, DateTime originalDate,
            CancellationToken ct = default) => throw Failure();
    }

    protected override void AddServices(IServiceCollection services)
    {
        services.AddTransient<RoundFieldsService>();
        services.AddTransient<IRoundFieldsService, FailingRoundFields>();
    }

    [TestCase("this")]
    [TestCase("thisAndFollowing")]
    public async Task Move_FrequencyLookupFails_StillSucceeds_AsWithoutFrequencies(string scope)
    {
        await CreateWeeklyTaskAsync(D(1, 1), D(12, 31), RequiredField.None);
        var id = Fields["Bemærkning"];
        var sdk = MicrotingDbContext!;
        await sdk.Fields.Where(x => x.Id == id).ExecuteUpdateAsync(x => x
            .SetProperty(f => f.FrequencyUnit, FieldFrequencyUnit.Month).SetProperty(f => f.FrequencyEvery, 1));
        await OpenRoundAsync(D(2, 5));

        var moved = await RequestAsync((IBackendConfigurationCalendarService x) => x.MoveTask(
            new CalendarTaskMoveRequestModel
            {
                Id = TaskId, OriginalDate = $"{Key(D(2, 5))}T00:00:00Z", NewDate = $"{Key(D(2, 4))}T00:00:00Z",
                NewStartHour = 9, Scope = scope
            }));

        Assert.That(moved.Success, Is.True, moved.Message);
        var week = (await WeekAsync(D(2, 4))).Select(x => x.TaskDate).ToList();
        Assert.That(week, Does.Contain(Key(D(2, 4))), "the round is shown on the day it was moved to");
        Assert.That(week, Does.Not.Contain(Key(D(2, 5))), "and not on its old day");
        // As for a task without frequencies: "only this one" leaves the row on its day, the series moves it.
        await using var bc = CreateFreshBackendConfigurationDbContext();
        var row = await bc.Compliances.AsNoTracking()
            .SingleAsync(x => x.PlanningId == PlanningId && x.WorkflowState != Constants.WorkflowStates.Removed);
        Assert.That(row.Deadline.Date, Is.EqualTo(scope == "this" ? D(2, 5) : D(2, 4)));
    }
}

/// <summary>Saving the moved round's row fails: the move still succeeds and the row is as it was.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyMoveFailingRowUpdateTests : FieldFrequencyTestBase
{
    private static DateTime D(int month, int day) => new(2027, month, day, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Fails every UPDATE of a compliance row's Deadline while armed.</summary>
    private sealed class FailingRowUpdates : DbCommandInterceptor
    {
        public bool Armed { get; set; }
        public int Failures { get; private set; }

        private bool Fails(DbCommand command)
        {
            var fails = Armed && command.CommandText.Contains("UPDATE `Compliances`", StringComparison.Ordinal)
                              && command.CommandText.Contains("`Deadline`", StringComparison.Ordinal);
            if (fails) Failures++;
            return fails;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            Fails(command)
                ? throw new InvalidOperationException("the row cannot be saved")
                : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) =>
            Fails(command)
                ? throw new InvalidOperationException("the row cannot be saved")
                : base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    private readonly FailingRowUpdates _failing = new();

    protected override void AddServices(IServiceCollection services)
    {
        services.AddTransient<IRoundFieldsService, RoundFieldsService>();
        services.AddScoped(_ => new BackendConfigurationPnDbContext(
            new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                    new MariaDbServerVersion(new Version(11, 2)))
                .AddInterceptors(_failing).Options));
    }

    [Test]
    public async Task MoveOne_RowCannotBeSaved_MoveSucceeds_RowIsUnchanged()
    {
        await CreateWeeklyTaskAsync(D(1, 1), D(12, 31), RequiredField.None);
        var id = Fields["Bemærkning"];
        await MicrotingDbContext!.Fields.Where(x => x.Id == id).ExecuteUpdateAsync(x => x
            .SetProperty(f => f.FrequencyUnit, FieldFrequencyUnit.Month).SetProperty(f => f.FrequencyEvery, 1));
        var opened = await OpenRoundAsync(D(2, 5));
        DateTime before;
        await using (var bc = CreateFreshBackendConfigurationDbContext())
        {
            before = (await bc.Compliances.AsNoTracking().SingleAsync(x => x.Id == opened.ComplianceId)).Deadline;
        }

        _failing.Armed = true;
        var moved = await RequestAsync((IBackendConfigurationCalendarService x) => x.MoveTask(
            new CalendarTaskMoveRequestModel
            {
                Id = TaskId, OriginalDate = $"{Key(D(2, 5))}T00:00:00Z", NewDate = $"{Key(D(2, 4))}T00:00:00Z",
                NewStartHour = 9, Scope = "this"
            }));
        _failing.Armed = false;

        Assert.That(_failing.Failures, Is.GreaterThan(0), "the row's save was tried and failed");
        Assert.That(moved.Success, Is.True, moved.Message);
        await using var check = CreateFreshBackendConfigurationDbContext();
        var row = await check.Compliances.AsNoTracking().SingleAsync(x => x.Id == opened.ComplianceId);
        Assert.That(row.Deadline, Is.EqualTo(before), "the row is where it was");
        Assert.That((await WeekAsync(D(2, 4))).Select(x => x.TaskDate), Does.Contain(Key(D(2, 4))),
            "the move itself is saved");
    }
}
