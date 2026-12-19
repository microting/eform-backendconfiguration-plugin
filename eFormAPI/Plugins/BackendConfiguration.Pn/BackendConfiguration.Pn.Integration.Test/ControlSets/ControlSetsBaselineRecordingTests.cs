namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.Compliances.Index;
using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Infrastructure.Models.TaskWizard;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationCompliancesService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.BackendConfigurationWorkerTagsService;
using BackendConfiguration.Pn.Services.PastOccurrenceCatchUp;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using NSubstitute;
using BackendConfiguration.Pn.Services.TailBite;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;

/// <summary>
/// Records what a tenant that never switched the compliance module on sees today, before any part 3 code exists:
/// the menu, the calendar, the task list, the compliance list, the worker groups, the report pickers and the rows a
/// property delete touches. Every later task must reproduce these files byte for byte with the switch off. The
/// switch is never set here. Three properties: p1 has a weekly task assigned to a site, p2 a monthly task assigned
/// to a worker group only, p3 an inactive yearly task and a slurry-tank area rule.
/// <para>A test compares with its file and fails when it is missing (see
/// <see cref="ControlSetsRecording"/>); FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes the files, then run again without it. A failure means behaviour moved: do not change
/// an expected file unless the move is intended. Dates are named by <see cref="StableNames"/> (weeks 1-4 of
/// <see cref="FieldFrequencyTestBase"/>), ids by the order they appear in.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselineRecordingTests : ControlSetsTestBase
{
    private const string Folder = "ControlSetsBaseline";

    private int _p2;
    private int _p3;
    private int _teamA;
    private int _teamB;

    private readonly Dictionary<string, int> _properties = new();

    [SetUp]
    public async Task ThreeProperties()
    {
        // The tests of this fixture share one database. A list over every worker group would show the groups of the
        // tests that ran before, so start from none.
        await MicrotingDbContext!.SiteTags.ExecuteDeleteAsync();
        await MicrotingDbContext.Tags.ExecuteDeleteAsync();

        // p1: a weekly task on Tuesdays, assigned to the tenant's worker, answered in w1 and open in w2 and w3.
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));

        // p2: a monthly task for a worker group only. The group has the tenant's worker as a live member.
        _p2 = await SeedPropertyAsync("Mellemgården");
        _teamA = await SeedWorkerTagAsync("Hold A", _p2, SiteId);
        _teamB = await SeedWorkerTagAsync("Hold B", PropertyId, SiteId);
        var board2 = await SeedBoardAsync(_p2);
        var monthly = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = _p2, FolderId = FolderOf(_p2), ItemPlanningTagId = HeadlineTagId,
                Translates = [new CommonTranslationsModel { LanguageId = DanishId, Name = "Månedlig kontrol", Description = "Hver måned" }],
                EformId = FormId, StartDate = Tue(1), RepeatType = 3, RepeatEvery = 1, Status = 1,
                WorkerTagIds = [_teamA], ComplianceEnabled = true, StartHour = 9, Duration = 1, BoardId = board2,
                RepeatEndMode = 2, RepeatUntilDate = Tue(3), DayOfMonth = Tue(1).Day
            }));
        Assert.That(monthly.Success, Is.True, monthly.Message);

        // p3: an inactive yearly task and a slurry-tank area rule.
        _p3 = await SeedPropertyAsync("Sydgården");
        var board3 = await SeedBoardAsync(_p3);
        var yearly = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = _p3, FolderId = FolderOf(_p3), ItemPlanningTagId = HeadlineTagId,
                Translates = [new CommonTranslationsModel { LanguageId = DanishId, Name = "Årlig syn", Description = "Hvert år" }],
                EformId = FormId, StartDate = Tue(1), RepeatType = 4, RepeatEvery = 1, Status = 0,
                Sites = [SiteId], ComplianceEnabled = true, StartHour = 9, Duration = 1, BoardId = board3,
                DayOfMonth = Tue(1).Day
            }));
        Assert.That(yearly.Success, Is.True, yearly.Message);
        await SeedSlurryTankRuleAsync(_p3);
        // The days of the slurry rule's own window. They lie before week 1, so they never clash with its names.
        for (var shift = -SlurryWindowReach; shift <= SlurryWindowReach; shift++)
        {
            Names.Day(SlurryStart.AddDays(shift), shift == 0 ? "slurry start" : $"slurry start {shift:+0;-0}d");
        }

        // The catch-up makes the rounds that lie in the past, as every list read does.
        var caught = await RequestAsync((PastOccurrenceCatchUpService x) =>
            x.CatchUpAsync([PropertyId, _p2, _p3], bypassThrottle: true, CancellationToken.None));
        Assert.That(caught.Failed, Is.Zero);
        await CompleteInAppAsync(await RoundAsync(Tue(1)), ("Bemærkning", "Alt i orden"), ("Måleraflæsning", "12,5"),
            ("Initialer", "MM"));

        _properties["p1"] = PropertyId;
        _properties["p2"] = _p2;
        _properties["p3"] = _p3;
    }

    private int DanishId => MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).Single();

    private async Task<int> SeedBoardAsync(int propertyId)
    {
        var made = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateBoard(
            new CalendarBoardCreateModel { Name = "Tavle", Color = "#c0ffee", PropertyId = propertyId }));
        Assert.That(made.Success, Is.True, made.Message);
        return await BackendConfigurationPnDbContext!.CalendarBoards.Where(x => x.PropertyId == propertyId)
            .Select(x => x.Id).SingleAsync();
    }

    /// <summary>The slurry-tank rule repeats every this many months.</summary>
    internal const int SlurryEveryMonths = 3;

    /// <summary>Days either side of the slurry rule's start in its own recorded window ("slurry week").</summary>
    internal const int SlurryWindowReach = 3;

    /// <summary>
    /// The 15th of the month before the one Monday of week 1 falls in. Weeks 1-4 come from the wall clock, so they
    /// touch that Monday's month and at most the next one: a rule that starts a month earlier and repeats every 3
    /// months has no date in either, whatever day the test runs, and a day of 15 never clamps. The rule's own date is
    /// recorded in a window around its start instead ("slurry week"), where it always sits in the same place.
    /// <see cref="SlurrySceneTests"/> checks this for every Monday of ten years.
    /// </summary>
    internal static DateTime SlurryStartFor(DateTime mondayWeek1)
    {
        var month = mondayWeek1.AddMonths(-1);
        return new DateTime(month.Year, month.Month, 15, 0, 0, 0, DateTimeKind.Utc);
    }

    private DateTime SlurryStart => SlurryStartFor(Day(1, DayOfWeek.Monday));

    /// <summary>An inactive slurry-tank control (area "03. Flydelag", one tank per rule) with its planning, as the area guide makes one.</summary>
    private async Task SeedSlurryTankRuleAsync(int propertyId)
    {
        var bc = BackendConfigurationPnDbContext!;
        var areaId = await bc.AreaTranslations.Where(x => x.Name == "03. Flydelag")
            .Select(x => x.AreaId).FirstAsync();
        var planning = new Planning
        {
            Enabled = false, IsLocked = true, RelatedEFormId = FormId, RelatedEFormName = "Vandform",
            StartDate = SlurryStart, RepeatType = Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Month,
            RepeatEvery = SlurryEveryMonths, SdkFolderId = FolderOf(_p3), DayOfWeek = SlurryStart.DayOfWeek, DayOfMonth = SlurryStart.Day,
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await planning.Create(ItemsPlanningPnDbContext!);
        var areaProperty = new AreaProperty
        {
            PropertyId = propertyId, AreaId = areaId, Checked = true, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await areaProperty.Create(bc);
        var rule = new AreaRule
        {
            AreaId = areaId, PropertyId = propertyId, EformId = FormId, EformName = "Vandform",
            FolderId = FolderOf(_p3), RepeatEvery = SlurryEveryMonths, RepeatType = 3,
            AreaRuleTranslations =
            [
                new AreaRuleTranslation
                    { LanguageId = DanishId, Name = "Gylletank 1", CreatedByUserId = 1, UpdatedByUserId = 1 }
            ],
            AreaRulesPlannings =
            [
                new AreaRulePlanning
                {
                    AreaId = areaId, PropertyId = propertyId, ItemPlanningId = planning.Id, FolderId = FolderOf(_p3),
                    Status = false, StartDate = SlurryStart, DayOfWeek = (int)SlurryStart.DayOfWeek, DayOfMonth = SlurryStart.Day,
                    RepeatEvery = SlurryEveryMonths, RepeatType = 3,
                    CreatedByUserId = 1, UpdatedByUserId = 1
                }
            ],
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await rule.Create(bc);
    }

    private async Task RecordAsync(object? value, string name) =>
        await ControlSetsRecording.AssertAsync(new ControlSetsRecorder(Names, Day(1, DayOfWeek.Monday)).Json(value), Folder, name);

    // ------------------------------------------------------------------ the menu

    [Test]
    public async Task Record_NavigationMenu() =>
        await RecordAsync(new EformBackendConfigurationPlugin().GetNavigationMenu(null!), "NavigationMenu");

    // ------------------------------------------------------------------ the calendar

    /// <summary>
    /// Weeks 1-4, then "slurry week": the seven days around the slurry rule's start, the one place its date is
    /// always found at the same spot (see <see cref="SlurryStartFor"/>). Every property records the same windows.
    /// </summary>
    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_CalendarGetTasksForWeek(string property) =>
        await RecordAsync(await WeeksAsync(property, shiftDays: 0), $"CalendarGetTasksForWeek_{property}");

    private async Task<Dictionary<string, object?>> WeeksAsync(string property, int shiftDays)
    {
        var windows = Enumerable.Range(1, 4)
            .Select(week => ($"week {week}", Day(week, DayOfWeek.Monday), Day(week, DayOfWeek.Monday).AddDays(6)))
            .Append(("slurry week", SlurryStart.AddDays(-SlurryWindowReach), SlurryStart.AddDays(SlurryWindowReach)));
        var weeks = new Dictionary<string, object?>();
        foreach (var (name, from, to) in windows)
        {
            weeks[name] = await RequestAsync((IBackendConfigurationCalendarService x) =>
            {
                ((BackendConfigurationCalendarService)x).UtcNow = () => DateTime.UtcNow.AddDays(shiftDays);
                return x.GetTasksForWeek(new CalendarTaskRequestModel
                {
                    PropertyId = _properties[property], WeekStart = Key(from), WeekEnd = Key(to),
                    BoardIds = [], TagNames = [], SiteIds = []
                });
            });
        }

        return weeks;
    }

    /// <summary>"Today" moved by these many days, across at least one month end, must not change a recorded byte.</summary>
    private static readonly int[] TodayShifts = [0, 10, 20, 35];

    /// <summary>
    /// The week view reads "today" through the service's clock (whether a tile is expired). Weeks 1-4 themselves come
    /// from the wall clock; <see cref="SlurrySceneTests"/> covers where they fall.
    /// </summary>
    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_CalendarGetTasksForWeek_IsTheSameWhenTodayMoves(string property)
    {
        var recorded = new List<string>();
        foreach (var shift in TodayShifts)
        {
            recorded.Add(new ControlSetsRecorder(Names, Day(1, DayOfWeek.Monday)).Json(await WeeksAsync(property, shift))!
                .ToJsonString());
        }

        Assert.That(recorded.Distinct().Count(), Is.EqualTo(1), string.Join("\n----\n", recorded));
    }

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_CalendarIndex(string property)
    {
        var answer = await RequestAsync((IBackendConfigurationCalendarService x) => x.Index(
            new CalendarTaskIndexRequestModel
            {
                Filters = new CalendarTaskListFiltrationModel { PropertyIds = [_properties[property]] },
                Pagination = new CalendarTaskListPaginationModel { PageSize = 100, Offset = 0, Sort = "Id", IsSortDsc = false }
            }));

        await RecordAsync(answer, $"CalendarIndex_{property}");
    }

    /// <summary>
    /// The list reads "today" through the service's clock (UpcomingOccurrenceDates start from yesterday). Moving it
    /// by each of <see cref="TodayShifts"/>, across at least one month end, must not change a recorded byte.
    /// </summary>
    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_CalendarIndex_IsTheSameWhenTodayMoves(string property)
    {
        async Task<string> RecordedAsync(int shiftDays)
        {
            var answer = await RequestAsync((IBackendConfigurationCalendarService x) =>
            {
                ((BackendConfigurationCalendarService)x).UtcNow = () => DateTime.UtcNow.AddDays(shiftDays);
                return x.Index(new CalendarTaskIndexRequestModel
                {
                    Filters = new CalendarTaskListFiltrationModel { PropertyIds = [_properties[property]] },
                    Pagination = new CalendarTaskListPaginationModel { PageSize = 100, Offset = 0, Sort = "Id", IsSortDsc = false }
                });
            });
            return new ControlSetsRecorder(Names, Day(1, DayOfWeek.Monday)).Json(answer)!.ToJsonString();
        }

        var recorded = new List<string>();
        foreach (var shift in TodayShifts)
        {
            recorded.Add(await RecordedAsync(shift));
        }

        Assert.That(recorded.Distinct().Count(), Is.EqualTo(1), string.Join("\n----\n", recorded));
    }

    // ------------------------------------------------------------------ the task list, the compliance list

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_TaskWizardIndex(string property)
    {
        var answer = await RequestAsync((IBackendConfigurationTaskWizardService x) => x.Index(
            new TaskWizardRequestModel
            {
                Filters = new TaskWizardFiltrationModel { PropertyIds = [_properties[property]] },
                Pagination = new TaskWizardPaginationModel { PageSize = 100, Offset = 0, Sort = "Id", IsSortDsc = false }
            }));

        await RecordAsync(answer, $"TaskWizardIndex_{property}");
    }

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_CompliancesIndex(string property)
    {
        var answer = await RequestAsync((IBackendConfigurationCompliancesService x) => x.Index(
            new CompliancesRequestModel { PropertyId = _properties[property], PageIndex = 0, PageSize = 100, Offset = 0 }));

        await RecordAsync(answer, $"CompliancesIndex_{property}");
    }

    // ------------------------------------------------------------------ the worker groups

    [TestCase("null")]
    [TestCase("p1")]
    public async Task Record_WorkerTags(string property)
    {
        var answer = await RequestAsync((IBackendConfigurationWorkerTagsService x) =>
            x.GetWorkerTags(property == "null" ? null : _properties[property]));

        await RecordAsync(answer, $"WorkerTags_{property}");
    }

    // ------------------------------------------------------------------ the report pickers

    /// <summary>The old report's form list (GenerateReport) and the compliance report's answer columns.</summary>
    [Test]
    public async Task Record_ReportPickers()
    {
        var oldReport = await RequestAsync((IBackendConfigurationReportService x) => x.GenerateReport(
            new GenerateReportModel
            {
                DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
            }, isDocx: false));
        var columns = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));

        await RecordAsync(new Dictionary<string, object?> { ["GenerateReport"] = oldReport, ["EformColumns"] = columns },
            "ReportPickers");
    }

    // ------------------------------------------------------------------ deleting a property

    /// <summary>
    /// Every row of every plugin and items planning table before and after the delete of p3, as the difference. Only
    /// the difference is written, with ids named by the order they appear in it: the database also holds the rows of
    /// the fixture's earlier tests, and the recording must not depend on them.
    /// </summary>
    [Test]
    public async Task Record_PropertyDeleteRowDiff()
    {
        var writer = new RowWriter(raw: true, new DateNamer(Names, Day(1, DayOfWeek.Monday)));
        var before = await ReadAllRowsAsync(writer);

        var service = await CreatePropertiesServiceAsync();
        var deleted = await service.Delete(_p3);
        Assert.That(deleted.Success, Is.True, deleted.Message);

        var after = await ReadAllRowsAsync(writer);
        var changed = new JsonObject();
        foreach (var table in before.Keys.Order(StringComparer.Ordinal))
        {
            var (was, now) = (before[table], after[table]);
            var added = now.Where(x => !was.ContainsKey(x.Key)).Select(x => x.Value).ToArray();
            var removed = was.Where(x => !now.ContainsKey(x.Key)).Select(x => x.Value).ToArray();
            var edited = now.Where(x => was.TryGetValue(x.Key, out var old) && old.ToJsonString() != x.Value.ToJsonString())
                .Select(x => (JsonNode)new JsonObject { ["before"] = was[x.Key].DeepClone(), ["after"] = x.Value.DeepClone() })
                .ToArray();
            if (added.Length + removed.Length + edited.Length == 0) continue;

            changed[table] = new JsonObject
            {
                ["added"] = new JsonArray(added.Select(x => x.DeepClone()).ToArray()),
                ["removed"] = new JsonArray(removed.Select(x => x.DeepClone()).ToArray()),
                ["edited"] = new JsonArray(edited)
            };
        }

        await ControlSetsRecording.AssertAsync(new RowWriter().Tokenise(changed), Folder, "PropertyDeleteRowDiff");
    }

    private async Task<Dictionary<string, SortedDictionary<long, JsonNode>>> ReadAllRowsAsync(RowWriter writer)
    {
        var tables = new Dictionary<string, SortedDictionary<long, JsonNode>>();
        await using var pn = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        foreach (var context in new Microsoft.EntityFrameworkCore.DbContext[] { pn, ip })
        {
            context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            var set = typeof(Microsoft.EntityFrameworkCore.DbContext).GetMethods()
                .Single(x => x.Name == "Set" && x.GetParameters().Length == 0 && x.IsGenericMethodDefinition);
            foreach (var type in context.Model.GetEntityTypes().Where(x => !x.IsOwned()).OrderBy(x => x.GetTableName(), StringComparer.Ordinal))
            {
                var key = type.FindPrimaryKey()!.Properties.Single().Name;
                var rows = new SortedDictionary<long, JsonNode>();
                foreach (var entity in (System.Collections.IEnumerable)set.MakeGenericMethod(type.ClrType).Invoke(context, null)!)
                {
                    var id = Convert.ToInt64(context.Entry(entity).Property(key).CurrentValue);
                    rows.Add(id, writer.Row(context, entity));
                }

                tables[$"{(context == pn ? "plugin" : "items planning")}: {type.GetTableName()}"] = rows;
            }
        }

        return tables;
    }

    private async Task<BackendConfigurationPropertiesService> CreatePropertiesServiceAsync()
    {
        var core = Substitute.For<IEFormCoreService>();
        core.GetCore().Returns(Task.FromResult(await SdkAsync()));
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        return new BackendConfigurationPropertiesService(core, user, BackendConfigurationPnDbContext!,
            new BackendConfigurationLocalizationService(), ItemsPlanningPnDbContext!,
            Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>(),
            TestContextLogger<BackendConfigurationPropertiesService>.Instance, Substitute.For<ITailBiteSetupService>());
    }
}
