namespace BackendConfiguration.Pn.Integration.Test;

using System.Globalization;
using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Records what rounds, the app's answers and calendar completion do TODAY, so that a frequency per
/// form field can prove it changes nothing for a tenant that does not use it. Every test asserts
/// what the code does, also where that looks wrong; those carry a SUSPECT comment. A failure means
/// behaviour moved: do not change an expected value unless the move is intended.
///
/// <para>Pinned elsewhere and not repeated: catch-up rules for rows, sites and the throttle
/// (PastOccurrenceCatchUpServiceTests), moves with scope "all" (CalendarComplianceMoveTests), one tile
/// per week for a single-weekday rule (CalendarWeeklyComplianceWeekRenderTests), the cascade of
/// CompleteEvent on a comment form (EventsGrpcCompleteEventTests) and that completing from the
/// calendar writes or does not write other rows (ComplianceCompletionCalendarAndReportTests).</para>
///
/// <para>See <see cref="FieldFrequencyTestBase"/> for the tenant, the dates (w1-w4 are past whole
/// weeks) and what the round lists mean; "(no row)" is a calendar tile without a compliance row.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyBaselineTests : FieldFrequencyTestBase
{
    private DateTime FriWeek2 => Day(2, DayOfWeek.Friday);
    private DateTime WedWeek2 => Day(2, DayOfWeek.Wednesday);
    private DateTime WedWeek3 => Day(3, DayOfWeek.Wednesday);

    private async Task AssertRoundsAsync(string when, params string[] expected) =>
        Assert.That(await RoundsAsync(), Is.EqualTo(expected), when);

    // ------------------------------------------------------------------ rounds: moved in the week

    /// <summary>
    /// Suspected fault (a), the plain case: the round had no row when it was moved. It does NOT
    /// come back as an extra round. The catch-up gives it one row, with the ORIGINAL Tuesday as
    /// deadline, and every list shows that row on Friday.
    /// </summary>
    [Test]
    public async Task MoveOneMissedRound_ThenCatchUp_RecordsWhichDatesExist()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        await AssertRoundsAsync("moved",
            "rows: none",
            "calendar week 1: Tue w1 (no row)", "calendar week 2: Fri w2 (no row)",
            "calendar week 3: Tue w3 (no row)", "calendar week 4: none",
            "report: none", "app overdue: none");

        Assert.That(await CatchUpAsync(), Is.EqualTo(3));

        await AssertRoundsAsync("caught up",
            "rows: Tue w1, Tue w2, Tue w3",
            "calendar week 1: Tue w1", "calendar week 2: Fri w2", "calendar week 3: Tue w3", "calendar week 4: none",
            "report: Tue w1, Fri w2, Tue w3", "app overdue: Tue w1, Fri w2, Tue w3");
        Assert.That(await CatchUpAsync(), Is.Zero, "a second catch-up adds nothing");
        await NameRoundsAsync();
        await Recorder.AssertMatchesAsync(new JsonObject
        {
            ["rows"] = await StoredRoundsAsync(), ["calendar week 2"] = Recorder.Json(await WeekAsync(Tue(2)))
        }, "Calendar_MovedRound");
    }

    /// <summary>Suspected fault (a) when the round had its row before the move: no extra round either.</summary>
    [Test]
    public async Task MoveOneMissedRound_ThatHadARow_ThenCatchUp_RecordsWhichDatesExist()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        string[] moved =
        [
            "rows: Tue w1, Tue w2, Tue w3",
            "calendar week 1: Tue w1", "calendar week 2: Fri w2", "calendar week 3: Tue w3", "calendar week 4: none",
            "report: Tue w1, Fri w2, Tue w3", "app overdue: Tue w1, Fri w2, Tue w3"
        ];
        await AssertRoundsAsync("moved", moved);

        Assert.That(await CatchUpAsync(), Is.Zero);
        await AssertRoundsAsync("caught up", moved);
    }

    /// <summary>
    /// Suspected fault (a) when the moved round was opened on Friday before the catch-up ran.
    /// </summary>
    [Test]
    public async Task MoveOneMissedRound_OpenedOnItsNewDay_ThenCatchUp_RecordsWhichDatesExist()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await MoveOneRoundAsync(Tue(2), FriWeek2, today: WedWeek2);
        await OpenRoundAsync(FriWeek2);
        await AssertRoundsAsync("opened",
            "rows: Fri w2",
            "calendar week 1: Tue w1 (no row)", "calendar week 2: Fri w2",
            "calendar week 3: Tue w3 (no row)", "calendar week 4: none",
            "report: Fri w2", "app overdue: Fri w2");

        Assert.That(await CatchUpAsync(), Is.EqualTo(3));

        // SUSPECT: the moved round now exists twice. Opening it made a row on the day it is SHOWN (Friday);
        // the catch-up looks for a row on the day it was PLANNED (Tuesday), finds none and makes one. Both are
        // overdue and both are shown on Friday, so the worker must answer the same round twice.
        await AssertRoundsAsync("caught up",
            "rows: Tue w1, Tue w2, Fri w2, Tue w3",
            "calendar week 1: Tue w1", "calendar week 2: Fri w2, Fri w2",
            "calendar week 3: Tue w3", "calendar week 4: none",
            "report: Tue w1, Fri w2, Fri w2, Tue w3", "app overdue: Tue w1, Fri w2, Fri w2, Tue w3");
    }

    /// <summary>
    /// The same, when nobody opens it but the app lists the new day (its today-and-two-days window),
    /// which deploys that day's rounds. Dates are relative to now, because that deploy only takes
    /// days from today on. The two days are 12 apart, so never in the same week: a move inside one week
    /// shows fewer tiles, and the result would then depend on the weekday of the run.
    /// </summary>
    [Test]
    public async Task MoveOneMissedRound_ListedByTheAppOnItsNewDay_ThenCatchUp_RecordsWhichDatesExist()
    {
        var today = DateTime.UtcNow.Date;
        var (planned, shown) = (today.AddDays(-10), today.AddDays(2));
        Names.Day(planned, "10 days ago");
        Names.Day(shown, "in 2 days");
        await CreateWeeklyTaskAsync(planned, planned);
        await MoveOneRoundAsync(planned, shown, today);

        var listed = await ListEventsAsync(shown, shown);
        var afterList = (await RoundsAsync())[0];
        Assert.That(await CatchUpAsync(), Is.EqualTo(1));
        var afterCatchUp = (await RoundsAsync())[0];

        Assert.That(afterList, Is.EqualTo("rows: in 2 days"));
        // SUSPECT: two rows for one round, as in the test above, and without anyone opening it.
        Assert.That(afterCatchUp, Is.EqualTo("rows: 10 days ago, in 2 days"));
        // SUSPECT: the app gets the round twice in one list: the tile of the move (no row) and the new row.
        Assert.That(listed.Events.Select(x => x.ComplianceId > 0).Order(), Is.EqualTo(new[] { false, true }));
    }

    // ------------------------------------------------------------------ rounds: moved to the next week

    /// <summary>
    /// Suspected fault (b): next week's own round does NOT disappear, neither before nor after the
    /// catch-up. Tuesday and the moved Wednesday round are both shown.
    /// </summary>
    [Test]
    public async Task MoveOneRoundIntoNextWeek_RecordsWhichRoundsTheWeekShows()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await MoveOneRoundAsync(Tue(2), WedWeek3, today: WedWeek2);
        // NOTE: week 2 also answers the tile, dated outside the week; the web calendar does not draw that.
        await AssertRoundsAsync("moved",
            "rows: none",
            "calendar week 1: Tue w1 (no row)", "calendar week 2: Wed w3 (no row)",
            "calendar week 3: Tue w3 (no row), Wed w3 (no row)", "calendar week 4: none",
            "report: none", "app overdue: none");

        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        string[] caughtUp =
        [
            "rows: Tue w1, Tue w2, Tue w3",
            "calendar week 1: Tue w1", "calendar week 2: none",
            "calendar week 3: Tue w3, Wed w3 (no row)", "calendar week 4: none",
            "report: Tue w1, Tue w3, Wed w3", "app overdue: Tue w1, Tue w3, Wed w3"
        ];
        await AssertRoundsAsync("caught up", caughtUp);
        await NameRoundsAsync();
        await Recorder.AssertMatchesAsync(Recorder.Json(await WeekAsync(Tue(3))), "Calendar_RoundMovedIntoWeek");

        // SUSPECT: the moved round has a row (deadline Tue w2), but its tile in week 3 does not know it. Opening
        // the tile therefore makes a second row for the same round.
        await OpenRoundAsync(WedWeek3);
        await AssertRoundsAsync("opened",
            "rows: Tue w1, Tue w2, Tue w3, Wed w3",
            "calendar week 1: Tue w1", "calendar week 2: none",
            "calendar week 3: Tue w3, Wed w3 (no row), Wed w3", "calendar week 4: none",
            "report: Tue w1, Tue w3, Wed w3, Wed w3", "app overdue: Tue w1, Tue w3, Wed w3, Wed w3");
    }

    /// <summary>
    /// Suspected fault (b) when the moved round gets its row before next week's own round has one:
    /// then next week's own round does disappear, until the catch-up gives it a row.
    /// </summary>
    [Test]
    public async Task MoveOneRoundIntoNextWeek_OpenedFirst_RecordsWhichRoundsTheWeekShows()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await MoveOneRoundAsync(Tue(2), WedWeek3, today: WedWeek2);
        await OpenRoundAsync(WedWeek3);

        // SUSPECT: Tue w3 is gone from week 3. A weekly task shows one round per week as soon as the week holds a
        // row (#1375), and the moved round's row on Wednesday counts as that row. The moved round itself is shown
        // twice, once without and once with its row.
        await AssertRoundsAsync("opened",
            "rows: Wed w3",
            "calendar week 1: Tue w1 (no row)", "calendar week 2: Wed w3 (no row)",
            "calendar week 3: Wed w3 (no row), Wed w3", "calendar week 4: none",
            "report: Wed w3", "app overdue: Wed w3");

        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await AssertRoundsAsync("caught up",
            "rows: Tue w1, Tue w2, Tue w3, Wed w3",
            "calendar week 1: Tue w1", "calendar week 2: none",
            "calendar week 3: Tue w3, Wed w3 (no row), Wed w3", "calendar week 4: none",
            "report: Tue w1, Tue w3, Wed w3, Wed w3", "app overdue: Tue w1, Tue w3, Wed w3, Wed w3");
    }

    /// <summary>
    /// Suspected fault (b) with coming dates. The catch-up only makes rounds for days before today, so it does
    /// not bring the week's own round back yet. w5 is the current week; both days lie in later weeks, so they
    /// are coming on every weekday.
    /// </summary>
    [Test]
    public async Task MoveOneComingRoundIntoNextWeek_OpenedFirst_RecordsWhichRoundsTheWeekShows()
    {
        var (moved, own, shown) = (Tue(6), Tue(7), Day(7, DayOfWeek.Wednesday));
        Names.Day(moved, "Tue w6");
        Names.Day(own, "Tue w7");
        Names.Day(shown, "Wed w7");
        await CreateWeeklyTaskAsync(moved, own);
        await MoveOneRoundAsync(moved, shown, today: DateTime.UtcNow.Date);
        Assert.That(await RowsAsync(), Is.EqualTo("none"));
        Assert.That(await TilesAsync(own), Is.EqualTo("Tue w7 (no row), Wed w7 (no row)"));

        await OpenRoundAsync(shown);

        // SUSPECT: as in the test above Tue w7 is gone from its week, but here the catch-up does not help:
        // it only makes rows for days before today. Whether the app's list read brings the round back earlier is
        // not tested here.
        Assert.That(await RowsAsync(), Is.EqualTo("Wed w7"));
        Assert.That(await TilesAsync(own), Is.EqualTo("Wed w7 (no row), Wed w7"));
        Assert.That(await CatchUpAsync(), Is.Zero);
        Assert.That(await RowsAsync(), Is.EqualTo("Wed w7"));
        Assert.That(await TilesAsync(own), Is.EqualTo("Wed w7 (no row), Wed w7"));
    }

    /// <summary>
    /// Moving a round onto the next round's day keeps both. Their rows differ only in the deadline:
    /// the moved one keeps its planned day.
    /// </summary>
    [Test]
    public async Task MoveOneRound_OntoADayWithARound_RecordsWhatHappens()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await MoveOneRoundAsync(Tue(2), Tue(3), today: WedWeek2);
        await AssertRoundsAsync("moved",
            "rows: none",
            "calendar week 1: Tue w1 (no row)", "calendar week 2: Tue w3 (no row)",
            "calendar week 3: Tue w3 (no row), Tue w3 (no row)", "calendar week 4: none",
            "report: none", "app overdue: none");

        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await AssertRoundsAsync("caught up",
            "rows: Tue w1, Tue w2, Tue w3",
            "calendar week 1: Tue w1", "calendar week 2: none",
            "calendar week 3: Tue w3 (no row), Tue w3", "calendar week 4: none",
            "report: Tue w1, Tue w3, Tue w3", "app overdue: Tue w1, Tue w3, Tue w3");

        // SUSPECT: the moved round's tile opens the OTHER round's case (it looks for a row on the day shown).
        var opened = await OpenRoundAsync(Tue(3));
        Assert.That(opened.ComplianceId, Is.EqualTo((await RoundAsync(Tue(3))).Id));
    }

    // ------------------------------------------------------------------ rounds: deleted, paused

    /// <summary>A deleted round stays away, whether or not it already had a row.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task DeleteOneRound_ThenCatchUp_RecordsWhichDatesExist(bool hadRows)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        if (hadRows) Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await DeleteOneRoundAsync(Tue(2));

        Assert.That(await CatchUpAsync(), Is.EqualTo(hadRows ? 0 : 2));

        // NOTE: deleting a round that has a row hides it everywhere, but the row itself stays.
        await AssertRoundsAsync("caught up",
            hadRows ? "rows: Tue w1, Tue w2, Tue w3" : "rows: Tue w1, Tue w3",
            "calendar week 1: Tue w1", "calendar week 2: none", "calendar week 3: Tue w3", "calendar week 4: none",
            "report: Tue w1, Tue w3", "app overdue: Tue w1, Tue w3");
    }

    /// <summary>
    /// One open round (w1), then the task is deactivated in the task list, two dates pass (w2, w3;
    /// the lists are read meanwhile), and it is activated again.
    /// </summary>
    [Test]
    public async Task PauseAndResume_RecordsWhichRoundsExist()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        await DeployRoundAsync(Tue(1));
        await AssertRoundsAsync("one open round",
            "rows: Tue w1",
            "calendar week 1: Tue w1", "calendar week 2: Tue w2 (no row)",
            "calendar week 3: Tue w3 (no row)", "calendar week 4: none",
            "report: Tue w1", "app overdue: Tue w1");

        await SetActiveAsync(false);
        Assert.That(await CatchUpAsync(), Is.Zero, "nothing is caught up while paused");
        string[] noRows =
        [
            "rows: Tue w1 (removed)",
            "calendar week 1: Tue w1 (no row)", "calendar week 2: Tue w2 (no row)",
            "calendar week 3: Tue w3 (no row)", "calendar week 4: none",
            "report: none", "app overdue: none"
        ];
        await AssertRoundsAsync("paused", noRows);
        Assert.That(await OpenCasesWithoutRoundAsync(), Is.Zero);

        await SetActiveAsync(true);
        await AssertRoundsAsync("resumed", noRows);
        // SUSPECT: activating makes an SDK case (PairItemWithSiteHelper) without a compliance row for it, so no
        // calendar, report or overdue list knows the case. Nothing is sent to a device: skipCloudDeploy is on.
        Assert.That(await OpenCasesWithoutRoundAsync(), Is.EqualTo(1));

        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        // SUSPECT: the dates that passed during the pause become overdue, while the round that was open when the
        // task was paused does not: its row is removed, and the catch-up skips a day with a removed row.
        // Opening its tile does bring it back (below).
        await AssertRoundsAsync("caught up",
            "rows: Tue w1 (removed), Tue w2, Tue w3",
            "calendar week 1: Tue w1 (no row)", "calendar week 2: Tue w2",
            "calendar week 3: Tue w3", "calendar week 4: none",
            "report: Tue w2, Tue w3", "app overdue: Tue w2, Tue w3");
        Assert.That(await OpenCasesWithoutRoundAsync(), Is.EqualTo(1));

        await OpenRoundAsync(Tue(1));
        Assert.That(await RowsAsync(), Is.EqualTo("Tue w1, Tue w2, Tue w3"), "opening the tile revives the row");
    }

    // ------------------------------------------------------------------ the form of a new round

    /// <summary>The case of a round made by the catch-up, read as the app and the web read it.</summary>
    [Test]
    public async Task CreateRound_Form_IsIdentical()
    {
        var round = await OpenRoundWithFormAsync();
        var form = Recorder.Json(await ReadFormAsync(round.MicrotingSdkCaseId));
        await Recorder.AssertMatchesAsync(form, "CreateRound_Form");
    }

    /// <summary>The forms of the first, second and third round of one task, each recorded whole.</summary>
    [Test]
    public async Task CreateRound_FormOfEveryRound_IsIdentical()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        var forms = new JsonObject();
        for (var week = 1; week <= 3; week++)
        {
            var round = await RoundAsync(Tue(week));
            // The first read makes the empty answer rows, so they can be named after it.
            await ReadFormAsync(round.MicrotingSdkCaseId);
            await NameRoundsAsync();
            forms[$"round of Tue w{week}"] = Recorder.Json(await ReadFormAsync(round.MicrotingSdkCaseId));
        }

        await Recorder.AssertMatchesAsync(forms, "CreateRound_FormOfEveryRound");
    }

    /// <summary>
    /// The case of a round the app's list read deploys for a coming day is the same form. The day is
    /// relative to now (the deploy only takes days from today on).
    /// </summary>
    [Test]
    public async Task CreateRound_ForAComingDay_HasTheSameForm()
    {
        var day = DateTime.UtcNow.Date.AddDays(2);
        Names.Day(day, "Tue w1"); // the recording's name for the round's day
        await CreateWeeklyTaskAsync(day, day);
        await ListEventsAsync(day, day);
        var round = await RoundAsync(day);
        await ReadFormAsync(round.MicrotingSdkCaseId);
        await NameRoundsAsync();
        var form = Recorder.Json(await ReadFormAsync(round.MicrotingSdkCaseId));
        await Recorder.AssertMatchesAsync(form, "CreateRound_Form");
    }

    // ------------------------------------------------------------------ the app

    [Test]
    public async Task GetEvent_Response_IsIdentical()
    {
        var round = await OpenRoundWithFormAsync();
        await SaveInAppAsync(round, "Bemærkning", "Kladde æøå");
        var response = await GetEventAsync(round);

        Assert.That(response.Found, Is.True);
        Assert.That(response.Event.Etag, Is.EqualTo(EventsGrpcService.ComputeEtag(response.Event)));
        // SUSPECT: a field without an answer is sent with the form's default value, here "0" for the number and
        // "False" for the checkbox, though nothing is stored. The app cannot tell that from an answer.
        await Recorder.AssertMatchesAsync(Recorder.Json(response), "GetEvent_Response");
    }

    /// <summary>Two open rounds of one task, the first with a saved draft answer.</summary>
    [Test]
    public async Task ListEvents_Response_IsIdentical()
    {
        var round = await OpenRoundWithFormAsync(lastWeek: 2);
        await SaveInAppAsync(round, "Bemærkning", "Kladde æøå");
        var response = await ListEventsAsync(Tue(1), Tue(2));
        await NameRoundsAsync();

        Assert.That(response.Events, Has.Count.EqualTo(2));
        Assert.That(response.Events.Select(x => x.Etag), Is.EqualTo(response.Events.Select(EventsGrpcService.ComputeEtag)));
        // SUSPECT: the list gives every round of a task the fields and answers of the task's FIRST round
        // (LoadFieldsByTaskIdAsync keeps one case per task). The recording has the draft on both rounds, though
        // it was saved on Tue w1 only: opening Tue w2 shows the field empty.
        Assert.That(response.Events.Select(Remark), Is.EqualTo(new[] { "Kladde æøå", "Kladde æøå" }));
        Assert.That(Remark((await GetEventAsync(await RoundAsync(Tue(2)))).Event), Is.Empty);
        await Recorder.AssertMatchesAsync(Recorder.Json(response), "ListEvents_Response");

        string Remark(Event evt) => evt.Fields.Single(x => x.Id == Fields["Bemærkning"]).Value;
    }

    [Test]
    public async Task CompleteEvent_StoresExactlyTheSentValues()
    {
        var round = await OpenRoundWithFormAsync();
        var before = await StoredAnswersAsync(round.MicrotingSdkCaseId);

        var response = await CompleteInAppAsync(round, ("Bemærkning", "Alt i orden æøå"),
            ("Måleraflæsning", "1234,5"), ("Utæt", "checked"), ("Initialer", "MM"));

        await NameRoundsAsync();
        await Recorder.AssertMatchesAsync(new JsonObject
        {
            ["answers before"] = before,
            ["answers after"] = await StoredAnswersAsync(round.MicrotingSdkCaseId),
            ["case after"] = await StoredCaseAsync(round.MicrotingSdkCaseId),
            ["response"] = Recorder.Json(response)
        }, "CompleteEvent_SentValues");
    }

    /// <summary>The number is left empty: not sent at all, or sent as an empty text.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task CompleteEvent_EmptyNumberField_RecordsWhatIsStored(bool sentAsEmptyText)
    {
        var round = await OpenRoundWithFormAsync();
        var before = await AnswersAsync(round.MicrotingSdkCaseId);

        await (sentAsEmptyText
            ? CompleteInAppAsync(round, ("Måleraflæsning", ""), ("Initialer", "MM"))
            : CompleteInAppAsync(round, ("Initialer", "MM")));

        var after = await AnswersAsync(round.MicrotingSdkCaseId);
        Assert.That(before, Is.EqualTo(new[]
            { "Bemærkning = null", "Måleraflæsning = null", "Utæt = null", "Initialer = null" }));
        // NOTE: of the fields left empty only the number is changed, from null to "". The others stay null.
        Assert.That(after, Is.EqualTo(new[]
            { "Bemærkning = null", "Måleraflæsning = \"\"", "Utæt = null", "Initialer = \"MM\"" }));
    }

    // ------------------------------------------------------------------ the web calendar

    [Test]
    public async Task ToggleComplete_FormWithRequiredField_OpensTheForm()
    {
        var round = await OpenRoundWithFormAsync();
        var before = await StoredCaseAsync(round.MicrotingSdkCaseId);

        var result = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, round.Id, null, null));

        Assert.That((await StoredCaseAsync(round.MicrotingSdkCaseId)).ToJsonString(),
            Is.EqualTo(before.ToJsonString()), "the case is not touched");
        await Recorder.AssertMatchesAsync(Recorder.Json(result), "ToggleComplete_RequiredField");
    }

    /// <summary>
    /// The form's only required field is inside a field group. The answer is the same as when the field is on
    /// the page itself, so it is compared with the same recording.
    /// </summary>
    [Test]
    public async Task ToggleComplete_FormWithRequiredFieldInAGroup_OpensTheForm()
    {
        var round = await OpenRoundWithFormAsync(requiredField: RequiredField.InAGroup);
        var ids = Fields.Values.ToList();
        var required = await MicrotingDbContext!.Fields.AsNoTracking()
            .Where(x => ids.Contains(x.Id) && x.Mandatory == 1).SingleAsync();
        Assert.That(required.Id, Is.EqualTo(Fields["Initialer"]));
        Assert.That(required.ParentFieldId, Is.EqualTo(Fields["Underskrift"]));
        var before = await StoredCaseAsync(round.MicrotingSdkCaseId);

        var result = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, round.Id, null, null));

        Assert.That((await StoredCaseAsync(round.MicrotingSdkCaseId)).ToJsonString(),
            Is.EqualTo(before.ToJsonString()), "the case is not touched");
        await Recorder.AssertMatchesAsync(Recorder.Json(result), "ToggleComplete_RequiredField");
    }

    [Test]
    public async Task ToggleComplete_FormWithoutRequiredField_CompletesInPlace()
    {
        var round = await OpenRoundWithFormAsync(requiredField: RequiredField.None);

        var result = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.ToggleComplete(TaskId, true, round.Id, null, null));

        await NameRoundsAsync();
        await Recorder.AssertMatchesAsync(new JsonObject
        {
            ["result"] = Recorder.Json(result),
            ["case after"] = await StoredCaseAsync(round.MicrotingSdkCaseId),
            ["answers after"] = await StoredAnswersAsync(round.MicrotingSdkCaseId)
        }, "ToggleComplete_InPlace");
    }
}
