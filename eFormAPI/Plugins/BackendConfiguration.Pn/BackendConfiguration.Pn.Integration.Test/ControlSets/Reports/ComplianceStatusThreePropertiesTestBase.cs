#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Models;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;

/// <summary>
/// The tenant of <see cref="StatusBaselineRecordingTests"/>, seeded the same way for the 4c fixtures. That fixture
/// cannot be inherited from without running its tests twice, and 4a's files are not edited.
/// <list type="bullet">
/// <item><description>p1: a weekly task assigned to a site.</description></item>
/// <item><description>p2: a monthly task for a worker group only.</description></item>
/// <item><description>p3: an inactive yearly task and a slurry-tank rule.</description></item>
/// </list>
/// Each task has three past rounds: Tue w1 done on time, Tue w2 done late (Fri w2) and Tue w3 missed. The switch is
/// never set.
/// </summary>
public abstract class ComplianceStatusThreePropertiesTestBase : ComplianceStatusReportTestBase
{
    /// <summary>The ids of p1, p2 and p3.</summary>
    protected readonly Dictionary<string, int> PropertyIds = new();

    /// <summary>The SDK case ids of the rounds, as the exports print them, by their stable name ("case p1 late").</summary>
    protected readonly Dictionary<string, string> CaseNames = new();

    /// <summary>Detaljer's year-less Word dates ("Tuesday 17. November") by their stable name ("Tue w1").</summary>
    protected readonly Dictionary<string, string> WeekdayDates = new();

    protected int DanishId;

    private bool _seeded;

    /// <summary>
    /// The properties and rounds are seeded once for the fixture, which shares one database. The base classes' SetUp
    /// still runs per test and makes a new tenant property each time; after the first test that property is
    /// soft-deleted, so every test sees the same three properties (as in
    /// <see cref="StatusBaselineRecordingTests.ThreePropertiesWithRounds"/>). The switch is taken back to
    /// "never set" before every test.
    /// </summary>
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

        DanishId = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id)
            .SingleAsync();

        await CreateWeeklyTaskAsync(Tue(1), Tue(3));

        var p2 = await SeedPropertyAsync("Mellemgården");
        var teamA = await SeedWorkerTagAsync("Hold A", p2, SiteId);
        var board2 = await SeedBoardAsync(p2);
        var monthly = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = p2, FolderId = FolderOf(p2), ItemPlanningTagId = HeadlineTagId,
                Translates = [new CommonTranslationsModel { LanguageId = DanishId, Name = "Månedlig kontrol", Description = "Hver måned" }],
                EformId = FormId, StartDate = Tue(1), RepeatType = 3, RepeatEvery = 1, Status = 1,
                WorkerTagIds = [teamA], ComplianceEnabled = true, StartHour = 9, Duration = 1,
                BoardId = board2, RepeatEndMode = 2, RepeatUntilDate = Tue(3),
                DayOfMonth = Tue(1).Day
            }));
        Assert.That(monthly.Success, Is.True, monthly.Message);

        var p3 = await SeedPropertyAsync("Sydgården");
        var board3 = await SeedBoardAsync(p3);
        var yearly = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = p3, FolderId = FolderOf(p3), ItemPlanningTagId = HeadlineTagId,
                Translates = [new CommonTranslationsModel { LanguageId = DanishId, Name = "Årlig syn", Description = "Hvert år" }],
                EformId = FormId, StartDate = Tue(1), RepeatType = 4, RepeatEvery = 1, Status = 0,
                Sites = [SiteId], ComplianceEnabled = true, StartHour = 9, Duration = 1,
                BoardId = board3, DayOfMonth = Tue(1).Day
            }));
        Assert.That(yearly.Success, Is.True, yearly.Message);
        await SeedSlurryTankRuleAsync(p3);

        PropertyIds["p1"] = PropertyId;
        PropertyIds["p2"] = p2;
        PropertyIds["p3"] = p3;
        foreach (var (name, taskName) in new[] { ("p1", TaskTitle), ("p2", "Månedlig kontrol"), ("p3", "Årlig syn") })
        {
            var property = PropertyIds[name];
            var planning = await PlanningOfAsync(property, taskName);
            foreach (var (round, deadline, done, doneAt) in new[]
                     {
                         ("on time", Tue(1), true, Tue(1).AddHours(10)),
                         ("late", Tue(2), true, Day(2, DayOfWeek.Friday).AddHours(10)),
                         ("missed", Tue(3), false, default(DateTime))
                     })
            {
                var seeded = await SeedRoundAsync(planning, property, deadline, done, done ? doneAt : null);
                CaseNames[seeded.CaseId.ToString(CultureInfo.InvariantCulture)] = $"case {name} {round}";
            }
        }

        for (var i = 0; i < 28; i++)
        {
            var day = Day(1, DayOfWeek.Monday).AddDays(i);
            WeekdayDates[ComplianceExportDocumentBuilder.FormatWeekdayDate(day)] =
                $"{day.DayOfWeek.ToString()[..3]} w{i / 7 + 1}";
        }

        _seeded = true;
    }

    protected async Task<int> PlanningOfAsync(int propertyId, string taskName)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlannings
            .Where(x => x.PropertyId == propertyId && x.AreaRule.AreaRuleTranslations.Any(t => t.Name == taskName))
            .Select(x => x.ItemPlanningId).SingleAsync();
    }

    protected async Task<int> SeedBoardAsync(int propertyId)
    {
        var made = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateBoard(
            new CalendarBoardCreateModel { Name = "Tavle", Color = "#c0ffee", PropertyId = propertyId }));
        Assert.That(made.Success, Is.True, made.Message);
        return await BackendConfigurationPnDbContext!.CalendarBoards.Where(x => x.PropertyId == propertyId)
            .Select(x => x.Id).SingleAsync();
    }

    protected async Task SeedSlurryTankRuleAsync(int propertyId)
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
                    { LanguageId = DanishId, Name = "Gylletank 1", CreatedByUserId = 1, UpdatedByUserId = 1 }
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

    /// <summary>Today, midnight UTC: the period's end.</summary>
    protected static DateTime Today => DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);

    /// <summary>1 January of the year Monday of week 1 lies in: every round is after it, whatever day it is.</summary>
    protected DateTime YearStart => new(Day(1, DayOfWeek.Monday).Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
}
