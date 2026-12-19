#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;

/// <summary>
/// Records what the compliance report, its three exports and the M6 follow-up endpoint answer today, before any
/// code of part 4 exists. Every later task reproduces these files byte for byte with the switch off, and Overview
/// with the switch on too. The switch is never set here (its row is deleted after the base class writes it), except
/// in <see cref="Overview_SwitchOn_EqualsRecording"/>.
/// <para>The three properties of <see cref="ControlSetsBaselineRecordingTests"/>: p1 a weekly task assigned to a
/// site, p2 a monthly task for a worker group only, p3 an inactive yearly task and a slurry-tank rule. Each task has
/// three past rounds: Tue w1 done on time, Tue w2 done late (Fri w2), Tue w3 missed.</para>
/// <para>Dates. Weeks 1-4 are the four whole weeks before this one (<see cref="FieldFrequencyTestBase"/>), so every
/// round lies before today, and the period is "this year to date": from 1 January of the year week 1 starts in to
/// today. Whatever day the test runs, every round is in the period and due. The <c>_IsTheSameWhenTodayMoves</c>
/// tests move the report's "today" (and the period's end with it) across a month end and require the same bytes.</para>
/// <para>A test compares with its file in <c>TestData/StatusBaseline/</c> and fails when it is missing;
/// FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes the files (see <see cref="ControlSetsRecording"/>), then run again
/// without it. A failure means behaviour moved: do not change an expected file unless the move is intended.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class StatusBaselineRecordingTests : ComplianceStatusTestBase
{
    private const string Folder = "StatusBaseline";

    /// <summary>"Today" moved by these many days, across at least one month end, must not change a recorded byte.</summary>
    private static readonly int[] TodayShifts = [0, 10, 20, 35];

    private readonly Dictionary<string, int> _properties = new();

    /// <summary>The SDK case ids of the rounds, as the export prints them ("CaseId" column), by their stable name.</summary>
    private readonly Dictionary<string, string> _caseNames = new();

    /// <summary>Detaljer's Word date has no year ("Tuesday 17. November"), so no date pattern finds it.</summary>
    private readonly Dictionary<string, string> _weekdayDates = new();

    private int _danishId;

    /// <summary>
    /// The properties and rounds are seeded once for the fixture, which shares one database: every test but
    /// <see cref="Record_CreateFollowUp_M6"/> only reads, and that one writes Adhoc rows only. The base classes'
    /// SetUp still runs per test: it empties the part 3 tables (no report reads them), writes the switch on (taken
    /// back to "never set" here every time) and makes a new tenant property, which Overview would list ("all"
    /// shows every live property). After the first test that property is soft-deleted, as a tenant would delete
    /// one, so every test sees the same three properties.
    /// </summary>
    private bool _seeded;

    [SetUp]
    public async Task ThreePropertiesWithRounds()
    {
        await NeverSwitchedOnAsync();
        if (_seeded)
        {
            await BackendConfigurationPnDbContext!.Properties.Where(x => x.Id == PropertyId)
                .ExecuteUpdateAsync(x => x.SetProperty(p => p.WorkflowState, Constants.WorkflowStates.Removed));
            return;
        }

        _danishId = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .SingleAsync();

        // p1: a weekly task on Tuesdays, assigned to the tenant's worker.
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));

        // p2: a monthly task for a worker group only. The group has the tenant's worker as a live member.
        var p2 = await SeedPropertyAsync("Mellemgården");
        var teamA = await SeedWorkerTagAsync("Hold A", p2, SiteId);
        var board2 = await SeedBoardAsync(p2);
        var monthly = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = p2, FolderId = FolderOf(p2), ItemPlanningTagId = HeadlineTagId,
                Translates = [new CommonTranslationsModel { LanguageId = _danishId, Name = "Månedlig kontrol", Description = "Hver måned" }],
                EformId = FormId, StartDate = Tue(1), RepeatType = 3, RepeatEvery = 1, Status = 1,
                WorkerTagIds = [teamA], ComplianceEnabled = true, StartHour = 9, Duration = 1,
                BoardId = board2, RepeatEndMode = 2, RepeatUntilDate = Tue(3),
                DayOfMonth = Tue(1).Day
            }));
        Assert.That(monthly.Success, Is.True, monthly.Message);

        // p3: an inactive yearly task and a slurry-tank area rule.
        var p3 = await SeedPropertyAsync("Sydgården");
        var board3 = await SeedBoardAsync(p3);
        var yearly = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = p3, FolderId = FolderOf(p3), ItemPlanningTagId = HeadlineTagId,
                Translates = [new CommonTranslationsModel { LanguageId = _danishId, Name = "Årlig syn", Description = "Hvert år" }],
                EformId = FormId, StartDate = Tue(1), RepeatType = 4, RepeatEvery = 1, Status = 0,
                Sites = [SiteId], ComplianceEnabled = true, StartHour = 9, Duration = 1,
                BoardId = board3, DayOfMonth = Tue(1).Day
            }));
        Assert.That(yearly.Success, Is.True, yearly.Message);
        await SeedSlurryTankRuleAsync(p3);

        _properties["p1"] = PropertyId;
        _properties["p2"] = p2;
        _properties["p3"] = p3;
        foreach (var (name, taskName) in new[] { ("p1", TaskTitle), ("p2", "Månedlig kontrol"), ("p3", "Årlig syn") })
        {
            var property = _properties[name];
            var planning = await PlanningOfAsync(property, taskName);
            foreach (var (round, deadline, done, doneAt) in new[]
                     {
                         ("on time", Tue(1), true, Tue(1).AddHours(10)),
                         ("late", Tue(2), true, Day(2, DayOfWeek.Friday).AddHours(10)),
                         ("missed", Tue(3), false, default(DateTime))
                     })
            {
                var seeded = await SeedRoundAsync(planning, property, deadline, done, done ? doneAt : null);
                _caseNames[seeded.CaseId.ToString(CultureInfo.InvariantCulture)] = $"case {name} {round}";
            }
        }

        for (var i = 0; i < 28; i++)
        {
            var day = Day(1, DayOfWeek.Monday).AddDays(i);
            _weekdayDates[ComplianceExportDocumentBuilder.FormatWeekdayDate(day)] =
                $"{day.DayOfWeek.ToString()[..3]} w{i / 7 + 1}";
        }

        _seeded = true;
    }

    /// <summary>An export cell or paragraph with the case ids and the year-less dates named.</summary>
    private string NameExportText(string text) =>
        _caseNames.GetValueOrDefault(text) ?? _weekdayDates.GetValueOrDefault(text) ?? text;

    private async Task<int> PlanningOfAsync(int propertyId, string taskName)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlannings
            .Where(x => x.PropertyId == propertyId && x.AreaRule.AreaRuleTranslations.Any(t => t.Name == taskName))
            .Select(x => x.ItemPlanningId).SingleAsync();
    }

    private async Task<int> SeedBoardAsync(int propertyId)
    {
        var made = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateBoard(
            new CalendarBoardCreateModel { Name = "Tavle", Color = "#c0ffee", PropertyId = propertyId }));
        Assert.That(made.Success, Is.True, made.Message);
        return await BackendConfigurationPnDbContext!.CalendarBoards.Where(x => x.PropertyId == propertyId)
            .Select(x => x.Id).SingleAsync();
    }

    /// <summary>An inactive slurry-tank control as <see cref="ControlSetsBaselineRecordingTests"/> seeds it.</summary>
    private async Task SeedSlurryTankRuleAsync(int propertyId)
    {
        var start = ControlSetsBaselineRecordingTests.SlurryStartFor(Day(1, DayOfWeek.Monday));
        const int every = ControlSetsBaselineRecordingTests.SlurryEveryMonths;
        var bc = BackendConfigurationPnDbContext!;
        var areaId = await bc.AreaTranslations.Where(x => x.Name == "03. Flydelag").Select(x => x.AreaId).FirstAsync();
        var planning = new Planning
        {
            Enabled = false, IsLocked = true, RelatedEFormId = FormId, RelatedEFormName = "Vandform",
            StartDate = start, RepeatType = Microting.ItemsPlanningBase.Infrastructure.Enums.RepeatType.Month,
            RepeatEvery = every, SdkFolderId = FolderOf(propertyId), DayOfWeek = start.DayOfWeek,
            DayOfMonth = start.Day, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await planning.Create(ItemsPlanningPnDbContext!);
        await new AreaProperty
        {
            PropertyId = propertyId, AreaId = areaId, Checked = true, CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(bc);
        await new AreaRule
        {
            AreaId = areaId, PropertyId = propertyId, EformId = FormId, EformName = "Vandform",
            FolderId = FolderOf(propertyId), RepeatEvery = every, RepeatType = 3,
            AreaRuleTranslations =
            [
                new AreaRuleTranslation
                    { LanguageId = _danishId, Name = "Gylletank 1", CreatedByUserId = 1, UpdatedByUserId = 1 }
            ],
            AreaRulesPlannings =
            [
                new AreaRulePlanning
                {
                    AreaId = areaId, PropertyId = propertyId, ItemPlanningId = planning.Id,
                    FolderId = FolderOf(propertyId), Status = false, StartDate = start,
                    DayOfWeek = (int)start.DayOfWeek, DayOfMonth = start.Day, RepeatEvery = every, RepeatType = 3,
                    CreatedByUserId = 1, UpdatedByUserId = 1
                }
            ],
            CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(bc);
    }

    // ------------------------------------------------------------------ the period and the recordings

    private static DateTime Today(int shiftDays) =>
        DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(shiftDays), DateTimeKind.Utc);

    /// <summary>1 January of the year Monday of week 1 lies in: every round is after it, whatever day it is.</summary>
    private DateTime YearStart => new(Day(1, DayOfWeek.Monday).Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private int? PropertyOf(string property) => property == "all" ? null : _properties[property];

    private ControlSetsRecorder NewRecorder() => new(Names, Day(1, DayOfWeek.Monday));

    private static string ThisFile([CallerFilePath] string file = "") => file;

    /// <summary>
    /// <see cref="ControlSetsRecording"/> finds TestData/ two folders above the calling file. This file lives one
    /// folder deeper (ControlSets/Status/), so it names a file in ControlSets/ and the recordings land in the test
    /// project's own TestData/StatusBaseline/.
    /// </summary>
    private static readonly string RecordingAnchor =
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(ThisFile()))!, nameof(StatusBaselineRecordingTests) + ".cs");

    private static Task AssertRecordedAsync(JsonNode? json, string name) =>
        ControlSetsRecording.AssertAsync(json, Folder, name, RecordingAnchor);

    private Task<T> ReportAsync<T>(int shiftDays, Func<IBackendConfigurationComplianceReportService, Task<T>> call) =>
        RequestAsync((IBackendConfigurationComplianceReportService x) =>
        {
            ((BackendConfigurationComplianceReportService)x).UtcNow = () => DateTime.UtcNow.AddDays(shiftDays);
            return call(x);
        });

    private async Task<ComplianceReportOverviewModel> OverviewAsync(string property, int shiftDays = 0)
    {
        var answer = await ReportAsync(shiftDays, x => x.Overview(new ComplianceReportOverviewRequestModel
        {
            PropertyId = PropertyOf(property), DateFrom = YearStart, DateTo = Today(shiftDays)
        }));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    private ComplianceReportRequestModel AllRounds(int? propertyId, int shiftDays = 0) => new()
    {
        PropertyId = propertyId, Status = "all", DateFrom = YearStart, DateTo = Today(shiftDays), PageSize = 0,
        Sort = "TaskDate", IsSortDsc = false
    };

    private async Task<ComplianceReportPagedModel> IndexAsync(string property, int shiftDays = 0)
    {
        var answer = await ReportAsync(shiftDays, x => x.Index(AllRounds(PropertyOf(property), shiftDays)));
        Assert.That(answer.Success, Is.True, answer.Message);
        return answer.Model;
    }

    // ------------------------------------------------------------------ Overview, Index, EformColumns

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    [TestCase("all")]
    public async Task Record_Overview(string property) => await AssertOverviewRecordedAsync(property);

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    [TestCase("all")]
    public async Task Record_Overview_IsTheSameWhenTodayMoves(string property) =>
        await AssertSameWhenTodayMovesAsync(async shift => await OverviewAsync(property, shift));

    /// <summary>The module switched on changes nothing Overview answers.</summary>
    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    [TestCase("all")]
    public async Task Overview_SwitchOn_EqualsRecording(string property)
    {
        await SwitchOnAsync();
        await AssertOverviewRecordedAsync(property);
    }

    private async Task AssertOverviewRecordedAsync(string property) =>
        await AssertRecordedAsync(NewRecorder().Json(await OverviewAsync(property)), $"Overview_{property}");

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_Index(string property) =>
        await AssertRecordedAsync(NewRecorder().Json(await IndexAsync(property)), $"Index_{property}");

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_Index_IsTheSameWhenTodayMoves(string property) =>
        await AssertSameWhenTodayMovesAsync(async shift => await IndexAsync(property, shift));

    /// <summary>The answer with "today" moved by each of <see cref="TodayShifts"/> is the same JSON every time.</summary>
    private async Task AssertSameWhenTodayMovesAsync(Func<int, Task<object>> answerFor)
    {
        var recorded = new List<string>();
        foreach (var shift in TodayShifts)
        {
            recorded.Add(NewRecorder().Json(await answerFor(shift))!.ToJsonString());
        }

        Assert.That(recorded.Distinct().Count(), Is.EqualTo(1), string.Join("\n----\n", recorded));
    }

    [TestCase("p1")]
    [TestCase("p2")]
    [TestCase("p3")]
    public async Task Record_EformColumns(string property)
    {
        var answer = await ReportAsync(0, x => x.EformColumns(AllRounds(_properties[property])));
        Assert.That(answer.Success, Is.True, answer.Message);
        await AssertRecordedAsync(NewRecorder().Json(answer.Model), $"EformColumns_{property}");
    }

    // ------------------------------------------------------------------ the exports

    /// <summary>
    /// The CSV the export answers, and the text of the Word document its PDF arm hands to soffice (built the same
    /// way: the report service's answer, the document builder, the Word writer; soffice is not on the CI image).
    /// The Word text is read as <see cref="ComplianceExportWriterTests"/> reads it: the body's paragraphs. All
    /// properties, status "all".
    /// </summary>
    [TestCase(BackendConfigurationComplianceExportService.ViewModeOverview)]
    [TestCase(BackendConfigurationComplianceExportService.ViewModeDetails)]
    [TestCase(BackendConfigurationComplianceExportService.ViewModeReport)]
    public async Task Record_Export(string viewMode)
    {
        var request = new ComplianceReportExportRequestModel
        {
            Status = "all", DateFrom = YearStart, DateTo = Today(0), ViewMode = viewMode,
            Format = BackendConfigurationComplianceExportService.FormatCsv
        };
        var csv = await RequestAsync((IBackendConfigurationComplianceExportService x) => x.Export(request));
        Assert.That(csv.Success, Is.True, csv.Message);
        string csvText;
        await using (var content = csv.Model.Content)
        using (var reader = new StreamReader(content, Encoding.UTF8))
        {
            csvText = await reader.ReadToEndAsync();
        }

        var recorder = NewRecorder();
        var json = new JsonObject
        {
            ["Csv"] = new JsonArray(csvText.ReplaceLineEndings("\n").Split('\n')
                .Select(line => recorder.Json(string.Join(';', line.Split(';').Select(NameExportText)))).ToArray()),
            ["Word"] = new JsonArray((await WordParagraphsAsync(request))
                .Select(paragraph => recorder.Json(NameExportText(paragraph))).ToArray())
        };
        await AssertRecordedAsync(json, $"Export_{viewMode}");
    }

    private async Task<List<string>> WordParagraphsAsync(ComplianceReportExportRequestModel request)
    {
        var localizer = await RequestAsync((IBackendConfigurationLocalizationService x) => Task.FromResult(x));
        var period = $"{request.DateFrom:dd.MM.yyyy} – {request.DateTo:dd.MM.yyyy}";
        var filter = AllRounds(null);
        var document = request.ViewMode switch
        {
            BackendConfigurationComplianceExportService.ViewModeOverview => ComplianceExportDocumentBuilder
                .BuildOverview(await OverviewAsync("all"), period, localizer),
            BackendConfigurationComplianceExportService.ViewModeDetails => ComplianceExportDocumentBuilder
                .BuildDetails((await ReportAsync(0, x => x.Index(WithProjected(filter)))).Model.Entities, period,
                    localizer),
            _ => ComplianceExportDocumentBuilder.BuildReport(
                (await ReportAsync(0, x => x.EformColumns(filter))).Model, period, false, localizer, null,
                namePropertyInPdfLocations: true)
        };
        document.PropertyLabel = localizer.GetString("All");
        document.BoardLabel = localizer.GetString("All");

        var writer = new ComplianceExportWordWriter(localizer, NullLogger.Instance);
        await using var stream = await writer.WriteAsync(document, await SdkAsync());
        using var word = WordprocessingDocument.Open(stream, false);
        return word.MainDocumentPart!.Document!.Body!.Descendants<Paragraph>().Select(p => p.InnerText).ToList();

        static ComplianceReportRequestModel WithProjected(ComplianceReportRequestModel model)
        {
            model.IncludeProjected = true;
            return model;
        }
    }

    // ------------------------------------------------------------------ the M6 follow-up

    /// <summary>A moment of no other test: the follow-up's own times are written as it.</summary>
    private static readonly DateTime FollowUpNow = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// The rows one M6 follow-up body writes (AdhocTasks, AdhocTaskPhotos, AdhocTaskEvents), with the tenant's Adhoc
    /// settings as <see cref="AdhocFollowUpTests"/> has them. Ids are written by the order they appear in.
    /// </summary>
    [Test]
    public async Task Record_CreateFollowUp_M6()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetSettingAsync(db, AdhocTimeZone.SettingName, "Europe/Copenhagen");
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LegacyMigratedName, "true");

        var sut = AdhocTestKit.CreateSut(db, AdhocTestKit.CoreHelperFor(await SdkAsync()), new FakeAdhocPhotoStorage(),
            clock: new FakeTimeProvider(FollowUpNow));
        var task = await sut.CreateFollowUp(new AdhocFollowUpCreateModel
        {
            SourceRef = "inspection-17", PropertyId = _properties["p1"], Title = "Gelænder løst",
            Description = "Fundet ved kontrol",
            Photos = [new AdhocFollowUpPhotoModel { ContentType = "image/jpeg", Content = [0xFF, 0xD8, 0xFF, 1] }]
        });

        await using var fresh = CreateFreshBackendConfigurationDbContext();
        var writer = new RowWriter();
        var tables = new JsonObject
        {
            ["AdhocTasks"] = Rows(await fresh.AdhocTasks.AsNoTracking().Where(x => x.Id == task.Id).ToListAsync()),
            ["AdhocTaskPhotos"] = Rows(await fresh.AdhocTaskPhotos.AsNoTracking().Where(x => x.AdhocTaskId == task.Id)
                .OrderBy(x => x.Id).ToListAsync()),
            ["AdhocTaskEvents"] = Rows(await fresh.AdhocTaskEvents.AsNoTracking().Where(x => x.AdhocTaskId == task.Id)
                .OrderBy(x => x.Id).ToListAsync())
        };
        await AssertRecordedAsync(tables, "CreateFollowUp_M6");

        JsonArray Rows<T>(List<T> rows) where T : class =>
            new(rows.Select(x => (JsonNode)writer.Row(fresh, x)).ToArray());
    }
}
