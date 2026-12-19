#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.eForm.Infrastructure.Constants;

/// <summary>
/// Records the week calendar and the app's ListEvents of one property before any part 5 (shared calendar) code
/// exists. Every later part 5 task must reproduce these files byte for byte, with the module switched off and on.
/// The property has a running weekly control ("vandsystem" at the stable "Stald 2", Wednesdays from week 1) and a
/// weekly task assigned to the tenant's worker (Tuesdays, weeks 1-6). The control's round of week 1 was done on time,
/// that of week 2 done late (on Friday), that of week 3 missed, week 4 is today (<see cref="SharedCalendarTestBase.Today"/>,
/// "Wed w4"), and the round of week 5 was moved to Friday. The task's round of week 1 was done.
/// <para>A test compares with its file and fails when it is missing (see <see cref="ControlSetsRecording"/>):
/// FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes the files, then run again without it. The file names nothing that
/// depends on the day the test runs: days are "Wed w3", ids are named by the order they appear in, and every
/// calendar service reads the fixed clock. ListEvents covers weeks 1-4 only: it deploys the rounds from the real
/// today on, and those would depend on the weekday of the run.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartFiveBaselineRecordingTests : SharedCalendarTestBase
{
    private const string Folder = "PartFiveBaseline";
    private const int Weeks = 6;

    [SetUp]
    public async Task OnePropertyWithAControlAndATask()
    {
        await CreateWeeklyTaskAsync(Tue(1), Day(Weeks, DayOfWeek.Tuesday));
        await SeedRoundAsync(PlanningId, PropertyId, Tue(1), RoundKind.Done);

        var group = await SeedWorkerTagAsync("Hold Vand", PropertyId, SiteId);
        var place = await PlaceAsync(PropertyId, PropertyLocationKind.Stable, "Stald 2");
        var template = await TemplateAsync("vandsystem", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        var control = await SeedRunningControlAsync(PropertyId, template, group, place);

        await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(1, DayOfWeek.Wednesday), RoundKind.Done);
        await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(2, DayOfWeek.Wednesday), RoundKind.Done,
            doneAt: Day(2, DayOfWeek.Friday).AddHours(11));
        await SeedRoundAsync(control.ItemPlanningId, PropertyId, Day(3, DayOfWeek.Wednesday), RoundKind.Open);
        await MoveRoundAsync(control.AreaRulePlanningId, Day(5, DayOfWeek.Wednesday), Day(5, DayOfWeek.Friday));
    }

    private async Task SwitchAsync(string state) => await (state == "off" ? SwitchOffAsync() : SwitchOnAsync());

    private Task RecordAsync(object? value, string name) =>
        ControlSetsRecording.AssertAsync(new ControlSetsRecorder(Names, Day(1, DayOfWeek.Monday)).Json(value),
            Folder, name);

    /// <summary>Weeks 1-6, Monday to Sunday, as the web calendar asks for them.</summary>
    private async Task<Dictionary<string, object?>> WeeksAsync(int? languageId)
    {
        var weeks = new Dictionary<string, object?>();
        for (var week = 1; week <= Weeks; week++)
        {
            var monday = Day(week, DayOfWeek.Monday);
            weeks[$"week {week}"] = await RequestAsync((IBackendConfigurationCalendarService x) => x.GetTasksForWeek(
                new CalendarTaskRequestModel
                {
                    PropertyId = PropertyId, WeekStart = Key(monday), WeekEnd = Key(monday.AddDays(6)),
                    BoardIds = [], TagNames = [], SiteIds = [], LanguageId = languageId
                }));
        }

        return weeks;
    }

    [TestCase("off")]
    [TestCase("on")]
    public async Task Record_GetTasksForWeek(string state)
    {
        await SwitchAsync(state);
        await RecordAsync(await WeeksAsync(null), $"GetTasksForWeek_{state}");
    }

    /// <summary>The same weeks with the language set, as the shared calendar's reader asks for them (switch on).</summary>
    [Test]
    public async Task Record_GetTasksForWeek_WithLanguage()
    {
        await SwitchOnAsync();
        var danishId = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .SingleAsync();
        await RecordAsync(await WeeksAsync(danishId), "GetTasksForWeek_WithLanguage");
    }

    /// <summary>
    /// Weeks 1-4 of the app's list. An event's Version is the newest write time of its rows in microseconds, so it
    /// changes on every run: the recording keeps whether an event has one (written as 1), not its value. Its Etag is
    /// a hash over the event's content, database ids included: it is written as "content hash" when it is the hash
    /// of the event as returned, and otherwise left as it is (and fails the comparison).
    /// </summary>
    [TestCase("off")]
    [TestCase("on")]
    public async Task Record_ListEvents(string state)
    {
        await SwitchAsync(state);
        var listed = (await ListEventsAsync(Day(1, DayOfWeek.Monday), Day(4, DayOfWeek.Sunday))).Clone();
        foreach (var evt in listed.Events)
        {
            if (evt.Etag == Services.GrpcServices.EventsGrpcService.ComputeEtag(evt))
            {
                evt.Etag = "content hash";
            }

            if (evt.HasVersion)
            {
                evt.Version = 1;
            }
        }

        await RecordAsync(listed, $"ListEvents_{state}");
    }

    /// <summary>The scene is what the class says: a guard against a seeding change that would empty a recording.</summary>
    [Test]
    public async Task Scene_HasTheControlRoundsAndTheTask()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var link = await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.PropertyId == PropertyId);
        Assert.That(link.State, Is.EqualTo(ControlState.Running));
        Assert.That(await db.Compliances.CountAsync(x => x.PlanningId == link.ItemPlanningId), Is.EqualTo(3));
        Assert.That(await db.CalendarOccurrenceExceptions.CountAsync(x => x.AreaRulePlanningId == link.AreaRulePlanningId),
            Is.EqualTo(1), "the moved round");
        Assert.That(await db.Compliances.CountAsync(x => x.PlanningId == PlanningId), Is.EqualTo(1));
        Assert.That(Key(Today), Is.EqualTo(Key(Day(4, DayOfWeek.Wednesday))));
    }
}
