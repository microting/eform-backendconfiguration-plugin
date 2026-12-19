#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using ItemsRepeatType = Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType;

/// <summary>
/// The shared calendar's reader (p5s1, spec section 3) against the unchanged week calendar: the same dates as the
/// calendar shows for the control plannings, its own state rule (retracted out, missed before today, upcoming from
/// today, done on the done date), paused and closed controls, own points, place and top-level group, the given
/// language, and a failing week. The range is weeks 1-6 of <see cref="FieldFrequencyTestBase"/>; today is "Wed w4".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SharedCalendarReaderTests : SharedCalendarTestBase
{
    private const int Weeks = 6;

    /// <summary>While set, the week calendar answers a failure for the week starting on this Monday.</summary>
    private DateTime? _failingWeek;

    private int _group;
    private int _place;

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        ComplianceOwnPointsRegistrations.Add(services);
        // The base's calendar, behind a switch that makes one week fail (Review Focus 5).
        services.AddTransient<IBackendConfigurationCalendarService>(sp =>
        {
            var calendar = ActivatorUtilities.CreateInstance<BackendConfigurationCalendarService>(sp);
            calendar.UtcNow = () => Clock.GetUtcNow().UtcDateTime;
            if (_failingWeek is not { } failing)
            {
                return calendar;
            }

            var failingOne = Substitute.For<IBackendConfigurationCalendarService>();
            failingOne.GetTasksForWeek(Arg.Any<CalendarTaskRequestModel>()).Returns(call =>
            {
                var request = call.Arg<CalendarTaskRequestModel>();
                return request.WeekStart == Key(failing)
                    ? Task.FromResult(new OperationDataResult<List<CalendarTaskResponseModel>>(false, "boom"))
                    : calendar.GetTasksForWeek(request);
            });
            return failingOne;
        });
        SharedCalendarRegistrations.Add(services);
    }

    /// <summary>
    /// The next test's tenant set-up resolves the week calendar before this fixture's [SetUp] runs, so the failing
    /// week is cleared when a test ends, not when one starts.
    /// </summary>
    [TearDown]
    public void NoFailingWeek() => _failingWeek = null;

    [SetUp]
    public async Task AGroupAndAStable()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlOwnPointForms.ExecuteDeleteAsync();
        _group = await SeedWorkerTagAsync($"Hold {Guid.NewGuid():N}", PropertyId, SiteId);
        _place = await PlaceAsync(PropertyId, PropertyLocationKind.Stable, $"Stald {Guid.NewGuid().ToString("N")[..6]}");
    }

    // ------------------------------------------------------------------ helpers

    private DateOnly From => DateOnly.FromDateTime(Day(1, DayOfWeek.Monday));

    private DateOnly To => DateOnly.FromDateTime(Day(Weeks, DayOfWeek.Sunday));

    private Task<SharedCalendarModel> ReadAsync(int? propertyId = null, int? languageId = null) =>
        RequestAsync((SharedCalendarReader x) => x.ReadAsync(propertyId ?? PropertyId, From, To,
            languageId ?? DanishLanguageId, CancellationToken.None));

    /// <summary>"Wed w3" for a date of weeks 1-6.</summary>
    private string Label(string date)
    {
        for (var i = 0; i < Weeks * 7; i++)
        {
            var day = Day(1, DayOfWeek.Monday).AddDays(i);
            if (Key(day) == date) return $"{day.DayOfWeek.ToString()[..3]} w{i / 7 + 1}";
        }

        return date;
    }

    /// <summary>"Wed w3 missed", "Fri w2 done Fri w2".</summary>
    private string[] Shown(SharedCalendarModel model, int? set = null) => model.Entries
        .Where(x => set == null || x.Set == set)
        .Select(x => $"{Label(x.Date)} {x.State}{(x.DoneOn == null ? "" : " " + Label(x.DoneOn))}").ToArray();

    /// <summary>The week calendar's events of the plannings for weeks 1-6, as the web month view asks for them.</summary>
    private async Task<List<CalendarTaskResponseModel>> CalendarEventsAsync(params int[] itemPlanningIds)
    {
        var events = new List<CalendarTaskResponseModel>();
        for (var week = 1; week <= Weeks; week++)
        {
            var monday = Day(week, DayOfWeek.Monday);
            var result = await RequestAsync((IBackendConfigurationCalendarService x) => x.GetTasksForWeek(
                new CalendarTaskRequestModel
                {
                    PropertyId = PropertyId, WeekStart = Key(monday), WeekEnd = Key(monday.AddDays(6)),
                    BoardIds = [], TagNames = [], SiteIds = [], LanguageId = DanishLanguageId
                }));
            Assert.That(result.Success, Is.True, result.Message);
            events.AddRange(result.Model.Where(x => x.PlanningId is { } p && itemPlanningIds.Contains(p)));
        }

        return events;
    }

    private async Task<RunningControl> ControlAsync(string name, int? placeId = null)
    {
        var template = await TemplateAsync(name, new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        return await SeedRunningControlAsync(PropertyId, template, _group, placeId);
    }

    private async Task ApplyAsync(ControlPlanningAction action, int linkId)
    {
        var applied = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = action, LinkIds = [linkId]
        }));
        Assert.That(applied.Success, Is.True, applied.Message);
        Assert.That(applied.Model.Single().Success, Is.True, applied.Model.Single().Message);
    }

    private async Task SetRuleAsync(RunningControl control, ItemsRepeatType type, int dayOfMonth, int? ordinal,
        int dayOfWeek)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.AreaRulePlannings.Where(x => x.Id == control.AreaRulePlanningId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.RepeatType, (int)type).SetProperty(x => x.RepeatEvery, 1)
            .SetProperty(x => x.DayOfMonth, dayOfMonth).SetProperty(x => x.RepeatOrdinalWeek, ordinal)
            .SetProperty(x => x.DayOfWeek, dayOfWeek).SetProperty(x => x.RepeatWeekdaysCsv, (string?)null));
        await using var ip = CreateFreshItemsPlanningDbContext();
        await ip.Plannings.Where(x => x.Id == control.ItemPlanningId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.RepeatType, type).SetProperty(x => x.RepeatEvery, 1)
            .SetProperty(x => x.DayOfMonth, dayOfMonth));
    }

    /// <summary>
    /// The open round was retracted by the deactivation (#1123: its compliance row is removed; in production its
    /// case is deleted in the cloud too). The week calendar then shows that day as a dimmed, expired planned round
    /// of the inactive task, which the reader leaves out.
    /// </summary>
    private async Task AssertRetractedAsync(RunningControl control, SeededRound round, DateTime day)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.Compliances.AsNoTracking().Where(x => x.Id == round.ComplianceId)
            .Select(x => x.WorkflowState).SingleAsync(), Is.EqualTo(Constants.WorkflowStates.Removed));
        var shown = (await CalendarEventsAsync(control.ItemPlanningId)).Single(x => x.TaskDate == Key(day));
        Assert.That((shown.IsFromCompliance, shown.Status, shown.TaskIsExpired, shown.Completed),
            Is.EqualTo((false, false, true, false)));
    }

    private static string Json(SharedCalendarModel model) => JsonConvert.SerializeObject(model,
        new JsonSerializerSettings { ContractResolver = new CamelCasePropertyNamesContractResolver() });

    // ------------------------------------------------------------------ same dates (K1)

    [TestCase("weekly")]
    [TestCase("monthly")]
    [TestCase("nthWeekday")]
    [TestCase("movedRound")]
    [TestCase("doneLate")]
    [TestCase("doneByOtherWorker")]
    [TestCase("weekBoundary")]
    public async Task Read_SameDatesAsTheWeekCalendar(string scene)
    {
        await CreateWeeklyTaskAsync(Tue(1), Day(Weeks, DayOfWeek.Tuesday));
        var control = await ControlAsync($"kontrol {scene}");
        string[]? expected = null;
        var otherWorker = "";
        switch (scene)
        {
            case "weekly":
                expected = ["Wed w1 missed", "Wed w2 missed", "Wed w3 missed", "Wed w4 upcoming", "Wed w5 upcoming",
                    "Wed w6 upcoming"];
                break;
            case "monthly":
                await SetRuleAsync(control, ItemsRepeatType.Month, SeriesStart.Day, null, (int)DayOfWeek.Wednesday);
                break;
            case "nthWeekday":
                await SetRuleAsync(control, ItemsRepeatType.Month, SeriesStart.Day, (SeriesStart.Day - 1) / 7 + 1,
                    (int)DayOfWeek.Wednesday);
                break;
            case "movedRound":
                await MoveRoundAsync(control.AreaRulePlanningId, Day(5, DayOfWeek.Wednesday), Day(5, DayOfWeek.Friday));
                expected = ["Wed w1 missed", "Wed w2 missed", "Wed w3 missed", "Wed w4 upcoming", "Fri w5 upcoming",
                    "Wed w6 upcoming"];
                break;
            case "doneLate":
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(2, DayOfWeek.Wednesday), RoundKind.Done,
                    doneAt: Day(2, DayOfWeek.Friday).AddHours(11));
                expected = ["Wed w1 missed", "Fri w2 done Fri w2", "Wed w3 missed", "Wed w4 upcoming",
                    "Wed w5 upcoming", "Wed w6 upcoming"];
                break;
            case "doneByOtherWorker":
                otherWorker = $"Anne Anden {Guid.NewGuid().ToString("N")[..6]}";
                var other = await SeedSiteAsync(otherWorker, PropertyId);
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(3, DayOfWeek.Wednesday), RoundKind.Done,
                    siteId: other);
                expected = ["Wed w1 missed", "Wed w2 missed", "Wed w3 done Wed w3", "Wed w4 upcoming",
                    "Wed w5 upcoming", "Wed w6 upcoming"];
                break;
            case "weekBoundary":
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(3, DayOfWeek.Wednesday), RoundKind.Done,
                    doneAt: Day(4, DayOfWeek.Monday).AddHours(7));
                await MoveRoundAsync(control.AreaRulePlanningId, Day(5, DayOfWeek.Wednesday), Day(5, DayOfWeek.Sunday));
                expected = ["Wed w1 missed", "Wed w2 missed", "Mon w4 done Mon w4", "Wed w4 upcoming",
                    "Sun w5 upcoming", "Wed w6 upcoming"];
                break;
        }

        var model = await ReadAsync();
        var calendar = await CalendarEventsAsync(control.ItemPlanningId);

        Assert.That(calendar, Is.Not.Empty, "the scene has rounds in the week calendar");
        Assert.That(model.Entries.Select(x => x.Date),
            Is.EqualTo(calendar.Select(x => x.TaskDate).OrderBy(x => x, StringComparer.Ordinal)),
            "the reader's dates are the week calendar's");
        Assert.That(model.Entries.Where(x => x.State == SharedCalendarEntryModel.Done).Select(x => x.Date),
            Is.EqualTo(calendar.Where(x => x.Completed).Select(x => x.TaskDate).OrderBy(x => x, StringComparer.Ordinal)));
        Assert.That(model.Entries.Select(x => x.Date), Does.Not.Contain(Key(Tue(2))), "the task is no control");
        if (expected != null)
        {
            Assert.That(Shown(model), Is.EqualTo(expected));
        }
        else
        {
            Assert.That(model.Entries.Select(x => x.Date), Does.Contain(Key(SeriesStart)), "the series' first round");
        }

        var json = Json(model);
        Assert.That(json, Does.Not.Contain("Mads Medarbejder").And.Not.Contain("Medarbejder"), "no worker names");
        if (otherWorker != "")
        {
            Assert.That(calendar.Any(x => x.DoneByName == otherWorker), Is.True, "the calendar knows who did it");
            Assert.That(json, Does.Not.Contain(otherWorker));
        }
    }

    // ------------------------------------------------------------------ states

    [TestCase("retracted")]
    [TestCase("overdue")]
    [TestCase("dueTodayNotDone")]
    [TestCase("done")]
    [TestCase("pausedPlanned")]
    [TestCase("pausedPast")]
    [TestCase("closedOlderGeneration")]
    [TestCase("nonControlTask")]
    public async Task Read_State(string kind)
    {
        var control = await ControlAsync($"tilstand {kind}");
        string[] expected;
        switch (kind)
        {
            case "retracted":
            {
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(3, DayOfWeek.Wednesday),
                    RoundKind.Retracted);
                var shown = (await CalendarEventsAsync(control.ItemPlanningId))
                    .Single(x => x.TaskDate == Key(Day(3, DayOfWeek.Wednesday)));
                Assert.That((shown.IsFromCompliance, shown.TaskIsExpired, shown.Completed), Is.EqualTo((true, true, false)),
                    "the week calendar shows the retracted round as expired");
                expected = ["Wed w1 missed", "Wed w2 missed", "Wed w4 upcoming", "Wed w5 upcoming", "Wed w6 upcoming"];
                break;
            }
            case "overdue":
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(3, DayOfWeek.Wednesday), RoundKind.Open);
                expected = ["Wed w1 missed", "Wed w2 missed", "Wed w3 missed", "Wed w4 upcoming", "Wed w5 upcoming",
                    "Wed w6 upcoming"];
                break;
            case "dueTodayNotDone":
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(4, DayOfWeek.Wednesday), RoundKind.Open);
                expected = ["Wed w1 missed", "Wed w2 missed", "Wed w3 missed", "Wed w4 upcoming", "Wed w5 upcoming",
                    "Wed w6 upcoming"];
                break;
            case "done":
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(2, DayOfWeek.Wednesday), RoundKind.Done);
                expected = ["Wed w1 missed", "Wed w2 done Wed w2", "Wed w3 missed", "Wed w4 upcoming",
                    "Wed w5 upcoming", "Wed w6 upcoming"];
                break;
            case "pausedPlanned":
                await ApplyAsync(ControlPlanningAction.Pause, control.LinkId);
                expected = [];
                break;
            case "pausedPast":
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(1, DayOfWeek.Wednesday), RoundKind.Done);
                var openW3 = await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(3, DayOfWeek.Wednesday),
                    RoundKind.Open);
                await ApplyAsync(ControlPlanningAction.Pause, control.LinkId);
                // Pausing deactivates the task, which retracts its open rounds (#1123): the done round stays.
                await AssertRetractedAsync(control, openW3, Day(3, DayOfWeek.Wednesday));
                expected = ["Wed w1 done Wed w1"];
                break;
            case "closedOlderGeneration":
            {
                await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(1, DayOfWeek.Wednesday), RoundKind.Done);
                var openW2 = await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(2, DayOfWeek.Wednesday),
                    RoundKind.Open);
                await ApplyAsync(ControlPlanningAction.Close, control.LinkId);
                await AssertRetractedAsync(control, openW2, Day(2, DayOfWeek.Wednesday));
                await ApplyAsync(ControlPlanningAction.Recreate, control.LinkId);
                await using var db = CreateFreshBackendConfigurationDbContext();
                var generations = await db.ControlTaskLinks.AsNoTracking()
                    .Where(x => x.PropertyId == PropertyId && x.ControlTemplateId == control.TemplateId)
                    .OrderBy(x => x.Generation).Select(x => new { x.Generation, x.State }).ToListAsync();
                Assert.That(generations.Select(x => (x.Generation, x.State)),
                    Is.EqualTo(new[] { (1, ControlState.Closed), (2, ControlState.NotStarted) }));
                expected = ["Wed w1 done Wed w1"];
                break;
            }
            case "nonControlTask":
                await CreateWeeklyTaskAsync(Tue(1), Day(Weeks, DayOfWeek.Tuesday));
                await SeedRoundAsync(PlanningId, PropertyId, Tue(1), RoundKind.Done);
                Assert.That(await CalendarEventsAsync(PlanningId), Has.Count.EqualTo(Weeks), "the task is in the calendar");
                expected = ["Wed w1 missed", "Wed w2 missed", "Wed w3 missed", "Wed w4 upcoming", "Wed w5 upcoming",
                    "Wed w6 upcoming"];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }

        var model = await ReadAsync();

        Assert.That(Shown(model), Is.EqualTo(expected));
    }

    // ------------------------------------------------------------------ own points, place, group, sets

    [Test]
    public async Task Read_OwnPoints_OwnEntries()
    {
        var control = await ControlAsync("med egne punkter");
        var own = await RequestAsync((IComplianceOwnPointsService x) => x.CreateAsync(control.LinkId));
        Assert.That(own.Success, Is.True, own.Message);
        var ownModel = (await TemplatesAsync(x => x.GetAsync(own.Model))).Model;
        ownModel.Fields = [NewField(new SeedField("Egen måler"))];
        var saved = await TemplatesAsync(x => x.UpdateAsync(own.Model, ownModel));
        Assert.That(saved.Success, Is.True, saved.Message);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var ownLink = await db.ControlTaskLinks.AsNoTracking()
            .SingleAsync(x => x.PropertyId == PropertyId && x.Part == ControlTaskPart.OwnPoints);
        Assert.That(ownLink.ItemPlanningId, Is.Not.EqualTo(control.ItemPlanningId));
        var ownEvents = await CalendarEventsAsync(ownLink.ItemPlanningId);
        Assert.That(ownEvents, Is.Not.Empty, "the own points have rounds in the week calendar");
        const string mainTitle = "med egne punkter";
        const string ownTitle = "med egne punkter – egne punkter";

        var model = await ReadAsync();

        Assert.That(model.Entries.Where(x => x.Control == mainTitle).Select(x => x.Date),
            Is.EqualTo((await CalendarEventsAsync(control.ItemPlanningId)).Select(x => x.TaskDate).Order()));
        Assert.That(model.Entries.Where(x => x.Control == ownTitle).Select(x => x.Date),
            Is.EqualTo(ownEvents.Select(x => x.TaskDate).Order()), "own points are their own entries");
        Assert.That(model.Entries.Select(x => x.Set).Distinct(), Is.EqualTo(new[] { 1 }), "both in the control's set");
    }

    [Test]
    public async Task Read_PlaceAndTopLevelGroup()
    {
        var atPlace = await ControlAsync("b ved stalden", _place);
        var whole = await ControlAsync("a hele ejendommen");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var top = new ControlFolder { Name = "Kontrolplan", CreatedByUserId = 1, UpdatedByUserId = 1 };
            await top.Create(db);
            var middle = new ControlFolder { Name = "Vand", ParentId = top.Id, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await middle.Create(db);
            var leaf = new ControlFolder { Name = "Drikkevand", ParentId = middle.Id, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await leaf.Create(db);
            await db.ControlTemplates.Where(x => x.Id == atPlace.TemplateId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ControlFolderId, leaf.Id));
            await db.ControlTemplates.Where(x => x.Id == whole.TemplateId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.ControlFolderId, (int?)null));
            // The set of the control at the stable is locked: it gets key 1 although its name sorts last.
            var setOfPlace = await db.ControlTaskLinks.Where(x => x.Id == atPlace.LinkId)
                .Join(db.ControlRollouts, l => l.ControlRolloutId, r => r.Id, (_, r) => r.ControlSetId).SingleAsync();
            await db.ControlSets.Where(x => x.Id == setOfPlace).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsLocked, true).SetProperty(x => x.Name, "Ø låst sæt"));
        }

        var placeName = await BackendConfigurationPnDbContext!.PropertyLocations.AsNoTracking()
            .Where(x => x.Id == _place).Select(x => x.Name).SingleAsync();
        const string placeTitle = "b ved stalden";
        const string wholeTitle = "a hele ejendommen";

        var model = await ReadAsync();

        Assert.That(model.Property, Is.EqualTo("Testgården"));
        Assert.That((model.From, model.To), Is.EqualTo((Key(Day(1, DayOfWeek.Monday)), Key(Day(Weeks, DayOfWeek.Sunday)))));
        Assert.That(model.GeneratedAt, Is.EqualTo(Now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")));
        Assert.That(model.Sets.Select(x => (x.Key, x.Name)),
            Is.EqualTo(new[] { (1, "Ø låst sæt"), (2, $"Sæt {whole.TemplateId}") }), "locked first, then by name");
        var first = model.Entries.Where(x => x.Date == Key(Day(1, DayOfWeek.Wednesday))).ToList();
        Assert.That(first.Select(x => (x.Set, x.Group, x.Control, x.Place)), Is.EqualTo(new[]
        {
            (1, (string?)"Kontrolplan", placeTitle, (string?)placeName),
            (2, (string?)null, wholeTitle, (string?)null)
        }), "ordered by date, set, group, control, place");
    }

    /// <summary>Ruling 1: the control is the template's name; the place is its own field and never shows twice.</summary>
    [Test]
    public async Task Read_ControlAtAPlace_TemplateNameAndPlaceApart()
    {
        var control = await ControlAsync("vandsystem", _place);
        var placeName = await BackendConfigurationPnDbContext!.PropertyLocations.AsNoTracking()
            .Where(x => x.Id == _place).Select(x => x.Name).SingleAsync();
        var title = (await CalendarEventsAsync(control.ItemPlanningId)).First().Title;
        Assert.That(title, Is.EqualTo($"vandsystem – {placeName}"), "the task's title carries the place");

        var model = await ReadAsync();

        Assert.That(model.Entries, Has.Count.EqualTo(Weeks));
        Assert.That(model.Entries.Select(x => (x.Control, x.Place)).Distinct(),
            Is.EqualTo(new[] { ("vandsystem", (string?)placeName) }));
        Assert.That(Json(model), Does.Not.Contain(title));
    }

    /// <summary>Ruling 5: the fallback covers only live sets; a removed set and its rounds drop out.</summary>
    [Test]
    public async Task Read_RemovedSet_DropsOut()
    {
        var kept = await ControlAsync("bliver");
        var gone = await ControlAsync("forsvinder");
        int goneSet;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            goneSet = await db.ControlTaskLinks.Where(x => x.Id == gone.LinkId)
                .Join(db.ControlRollouts, l => l.ControlRolloutId, r => r.Id, (_, r) => r.ControlSetId).SingleAsync();
            await db.ControlSets.Where(x => x.Id == goneSet).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        var sets = await RequestAsync((SharedCalendarReader x) => x.EffectiveSetsAsync(PropertyId, CancellationToken.None));
        var model = await ReadAsync();

        Assert.That(sets.Select(x => x.Id), Does.Not.Contain(goneSet));
        Assert.That(sets.Select(x => x.Name), Is.EqualTo(new[] { $"Sæt {kept.TemplateId}" }));
        Assert.That(model.Sets.Select(x => (x.Key, x.Name)), Is.EqualTo(new[] { (1, $"Sæt {kept.TemplateId}") }));
        Assert.That(model.Entries.Select(x => x.Control).Distinct(), Is.EqualTo(new[] { "bliver" }));
        Assert.That(model.Entries, Has.Count.EqualTo(Weeks));
    }

    // ------------------------------------------------------------------ language, failure, not found

    [Test]
    public async Task Read_UsesGivenLanguage_NeverReadsTheUser()
    {
        await ControlAsync("sproget");
        var english = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "en-US").Select(x => x.Id)
            .FirstOrDefaultAsync();
        var user = await RequestAsync((IUserService x) => Task.FromResult(x));
        user.ClearReceivedCalls();

        var danish = await ReadAsync(languageId: DanishLanguageId);
        var other = await ReadAsync(languageId: english > 0 ? english : DanishLanguageId + 1);

        await user.DidNotReceive().GetCurrentUserLanguage();
        Assert.That(user.ReceivedCalls(), Is.Empty, "the reader reads no user");
        Assert.That(danish.Entries, Has.Count.EqualTo(Weeks));
        Assert.That(other.Entries.Select(x => x.Date), Is.EqualTo(danish.Entries.Select(x => x.Date)));
    }

    [Test]
    public async Task Read_WeekCallFails_Throws()
    {
        await ControlAsync("fejl");
        _failingWeek = Day(3, DayOfWeek.Monday);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync());

        Assert.That(thrown!.Message, Does.Contain(Key(Day(3, DayOfWeek.Monday))));
    }

    [Test]
    public async Task Read_UnknownOrRemovedProperty_404()
    {
        var removed = await SeedPropertyAsync($"Fjernet {Guid.NewGuid().ToString("N")[..6]}");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.Properties.Where(x => x.Id == removed)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Constants.WorkflowStates.Removed));
        }

        foreach (var propertyId in new[] { 0, -1, int.MaxValue, removed })
        {
            var thrown = await Assert.ThrowsAsync<ComplianceRequestException>(() => ReadAsync(propertyId));
            Assert.That(thrown!.StatusCode, Is.EqualTo(404), $"property {propertyId}");
            Assert.That(thrown.ErrorKeys, Is.EqualTo(new[] { "SharedCalendarNotFound" }), $"property {propertyId}");
        }
    }
}
