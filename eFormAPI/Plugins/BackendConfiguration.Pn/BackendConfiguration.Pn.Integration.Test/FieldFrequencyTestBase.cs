namespace BackendConfiguration.Pn.Integration.Test;

using System.Globalization;
using System.Text.Json.Nodes;
using System.Threading;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.CalendarChangeNotification;
using BackendConfiguration.Pn.Services.CalendarOccurrenceRetraction;
using BackendConfiguration.Pn.Services.CalendarPastSeriesBackfill;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.ExcelService;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.PastOccurrenceCatchUp;
using BackendConfiguration.Pn.Services.TailBite;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using BackendConfiguration.Pn.Services.WordService;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using NSubstitute;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using SdkCore = eFormCore.Core;
using SdkFolder = Microting.eForm.Infrastructure.Data.Entities.Folder;

/// <summary>
/// One tenant as production has it since 2026-09-17: compliance on, skipCloudDeploy on, one
/// property, one worker, and a task created, moved, paused, deployed and answered through the real
/// services. Every step gets a new scope and so new database contexts, as every request does.
/// <para>
/// The list of services in BuildServices is kept by hand: a service that the plugin registers later
/// (EformBackendConfigurationPlugin.ConfigureServices) is NOT used here until it is added, and an optional
/// constructor parameter for it stays null. To run every recorded test with such a service, inherit the test
/// class and override <see cref="AddServices"/>. The inherited class gets its own database and compares with
/// the same recordings.
/// </para>
/// <para>
/// Only the edges are replaced: the signed-in user (Danish, UTC), the app's login, live-change
/// messages, and Word/Excel. The SDK's test token gives it a fake HTTP client, so nothing here
/// reaches the Microting cloud; a case can be pulled back for real.
/// </para>
/// <para>
/// Dates. EventDeployService, the catch-up and the series planner read the real clock. The rounds
/// therefore lie in weeks 1-4, four whole weeks that ended last Sunday, and the series ends in
/// week 3: the result is the same on every weekday and around midnight. Recordings show
/// "Tue w2", never a date.
/// </para>
/// </summary>
[SetCulture("")] // invariant: the date formats of a named culture change with the machine's ICU version
[SetUICulture("")]
public abstract class FieldFrequencyTestBase : TestBaseSetup
{
    protected const string TaskTitle = "Aflæs vandmåler";
    // The catch-up's throttle and in-flight guard are static and keyed on the property id. Fixtures run in
    // parallel, each with its own database, so ids that start at 1 everywhere would block each other.
    private static int _nextUniqueId = 710000;

    private ServiceProvider _services = null!;
    private SdkCore _core = null!;
    private Language _danish = null!;
    private DateTime _mondayWeek1;

    internal StableNames Names = null!;
    internal Recorder Recorder = null!;

    protected int PropertyId;
    protected int BoardId;
    protected int SiteId;
    protected int FormId;
    protected int TaskId;
    protected int PlanningId;
    protected int HeadlineTagId;

    /// <summary>The form's field ids by label: Bemærkning, Måleraflæsning, Utæt, Initialer, and the group Underskrift when it has one.</summary>
    protected Dictionary<string, int> Fields = null!;

    protected DateTime Tue(int week) => Day(week, DayOfWeek.Tuesday);

    protected DateTime Day(int week, DayOfWeek day) =>
        _mondayWeek1.AddDays((week - 1) * 7 + ((int)day + 6) % 7);

    [SetUp]
    public async Task SetUpTenant()
    {
        var today = DateTime.UtcNow.Date;
        _mondayWeek1 = DateTime.SpecifyKind(
            today.AddDays(-((int)today.DayOfWeek + 6) % 7 - 28), DateTimeKind.Utc);
        Names = new StableNames();
        Recorder = new Recorder(Names);
        for (var i = 0; i < 28; i++)
        {
            var day = _mondayWeek1.AddDays(i);
            Names.Day(day, $"{day.DayOfWeek.ToString()[..3]} w{i / 7 + 1}");
        }

        _core = await GetCore();
        _danish = await MicrotingDbContext!.Languages.FirstAsync(x => x.LanguageCode == "da");
        foreach (var language in await MicrotingDbContext.Languages.ToListAsync())
        {
            Names.Id("language", language.Id, language.LanguageCode);
        }

        Names.Id("user", 1, "admin");
        await SeparateIdsAsync();
        await SeedTenantAsync();
        _services = BuildServices();
        await using var scope = _services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IBackendConfigurationCalendarService>().CreateBoard(
            new CalendarBoardCreateModel { Name = "Tavle", Color = "#c0ffee", PropertyId = PropertyId });
        BoardId = await BackendConfigurationPnDbContext!.CalendarBoards
            .Where(x => x.PropertyId == PropertyId).Select(x => x.Id).SingleAsync();
        Names.Id("board", BoardId, "Tavle");
    }

    [TearDown]
    public async Task TearDownTenant() => await _services.DisposeAsync();

    // ------------------------------------------------------------------ the tenant

    /// <summary>
    /// Gives each table its own range of ids. In a fresh database a case, its round and its planning all get
    /// id 1, and a recording could not see that one was returned for the other. Every range starts at 20000 or
    /// above: the recorder refuses such a number in a property it does not know as an id.
    /// </summary>
    private async Task SeparateIdsAsync()
    {
        await MicrotingDbContext!.Database.ExecuteSqlRawAsync(
            "ALTER TABLE Cases AUTO_INCREMENT = 20000; ALTER TABLE Sites AUTO_INCREMENT = 25000; " +
            "ALTER TABLE Workers AUTO_INCREMENT = 27000; ALTER TABLE CheckLists AUTO_INCREMENT = 50000; " +
            "ALTER TABLE Fields AUTO_INCREMENT = 55000; ALTER TABLE FieldValues AUTO_INCREMENT = 60000;");
        await BackendConfigurationPnDbContext!.Database.ExecuteSqlRawAsync(
            "ALTER TABLE Compliances AUTO_INCREMENT = 30000; ALTER TABLE AreaRulePlannings AUTO_INCREMENT = 35000; " +
            "ALTER TABLE CalendarBoards AUTO_INCREMENT = 37000; " +
            "ALTER TABLE CalendarOccurrenceExceptions AUTO_INCREMENT = 39000;");
        await ItemsPlanningPnDbContext!.Database.ExecuteSqlRawAsync(
            "ALTER TABLE PlanningCases AUTO_INCREMENT = 40000; ALTER TABLE Plannings AUTO_INCREMENT = 45000; " +
            "ALTER TABLE PlanningTags AUTO_INCREMENT = 47000; ALTER TABLE PlanningCaseSites AUTO_INCREMENT = 49000;");
    }

    private async Task SeedTenantAsync()
    {
        var sdk = MicrotingDbContext!;
        var site = new Site { Name = "Mads Medarbejder", MicrotingUid = Interlocked.Increment(ref _nextUniqueId),
            LanguageId = _danish.Id };
        await site.Create(sdk);
        var worker = new Worker { FirstName = "Mads", LastName = "Medarbejder", Email = "mads@example.test",
            EmployeeNo = "17", MicrotingUid = site.MicrotingUid!.Value };
        await worker.Create(sdk);
        await new SiteWorker { SiteId = site.Id, WorkerId = worker.Id, MicrotingUid = site.MicrotingUid }.Create(sdk);
        var folder = new SdkFolder { MicrotingUid = site.MicrotingUid };
        await folder.Create(sdk);
        await new FolderTranslation { FolderId = folder.Id, LanguageId = _danish.Id, Name = "00. Logbøger" }
            .Create(sdk);
        SiteId = site.Id;
        _folderId = folder.Id;
        Names.Id("site", site.Id, site.Name);
        Names.Id("cloudSite", site.MicrotingUid!.Value, site.Name);
        Names.Id("worker", worker.Id, "Mads");

        var headline = new PlanningTag { Name = "Vand", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await headline.Create(ItemsPlanningPnDbContext!);
        var propertyTag = new PlanningTag { Name = "Testgården", CreatedByUserId = 1, UpdatedByUserId = 1 };
        await propertyTag.Create(ItemsPlanningPnDbContext!);
        HeadlineTagId = headline.Id;
        Names.Id("tag", headline.Id, headline.Name);
        Names.Id("tag", propertyTag.Id, propertyTag.Name);

        var bc = BackendConfigurationPnDbContext!;
        if (!await bc.AreaTranslations.AnyAsync(x => x.Name == "01. Log books"))
        {
            var area = new Area { Type = AreaTypesEnum.Type1, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await area.Create(bc);
            await new AreaTranslation { AreaId = area.Id, LanguageId = 2, Name = "01. Log books",
                CreatedByUserId = 1, UpdatedByUserId = 1 }.Create(bc);
        }

        Names.Id("area", await bc.AreaTranslations.Where(x => x.Name == "01. Log books")
            .Select(x => x.AreaId).FirstAsync(), "log books");

        var property = new BcProperty { Id = Interlocked.Increment(ref _nextUniqueId), Name = "Testgården",
            ItemPlanningTagId = propertyTag.Id, CreatedByUserId = 1, UpdatedByUserId = 1 };
        await property.Create(bc);
        await new PropertyWorker { PropertyId = property.Id, WorkerId = site.Id,
            CreatedByUserId = 1, UpdatedByUserId = 1 }.Create(bc);
        PropertyId = property.Id;
        Names.Id("property", property.Id, property.Name);
    }

    private int _folderId;

    private ServiceProvider BuildServices()
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        user.GetCurrentUserLanguage().Returns(Task.FromResult(_danish));
        user.GetCurrentUserLocale().Returns(Task.FromResult(_danish.LanguageCode));
        user.GetCurrentUserTimeZoneInfo().Returns(Task.FromResult(TimeZoneInfo.Utc));
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(_core));
        var appLogin = Substitute.For<IGrpcSiteResolver>();
        appLogin.GetSdkSiteIdAsync().Returns(Task.FromResult(SiteId));
        appLogin.GetSiteLanguageIdAsync(Arg.Any<int?>()).Returns(Task.FromResult<int?>(_danish.Id));
        var access = Substitute.For<IBackendConfigurationUserPropertyAccess>();
        access.HasAccessAsync(SiteId, PropertyId).Returns(Task.FromResult(true));

        var services = new ServiceCollection();
        services.AddLogging(x => x.AddProvider(new TestOutputLoggerProvider()));
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddScoped(_ => new ItemsPlanningPnDbContext(new DbContextOptionsBuilder<ItemsPlanningPnDbContext>()
            .UseMySql(ConnectionStringFor("420_eform-angular-items-planning-plugin"),
                new MariaDbServerVersion(new Version(11, 2)), x => x.EnableRetryOnFailure()).Options));
        services.AddSingleton(user);
        services.AddSingleton(coreHelper);
        services.AddSingleton(appLogin);
        services.AddSingleton(access);
        services.AddSingleton(Substitute.For<ICalendarChangeNotifier>());
        services.AddSingleton(Substitute.For<IBackendConfigurationPropertiesService>());
        services.AddSingleton(Substitute.For<IWordService>());
        services.AddSingleton(Substitute.For<IExcelService>());
        services.AddSingleton(Substitute.For<ICasePostBaseService>());
        services.AddSingleton(Substitute.For<ITailBiteComplianceReportService>());
        services.AddSingleton(Substitute.For<ITailBitePhotoStorage>());
        services.AddSingleton<IBackendConfigurationLocalizationService, BackendConfigurationLocalizationService>();
        services.AddTransient<IEventDeployService, EventDeployService>();
        services.AddTransient<IWorkerTagMembershipService, WorkerTagMembershipService>();
        services.AddTransient<ICalendarAssignmentResolver, CalendarAssignmentResolver>();
        services.AddTransient<ICalendarAssignmentReconciliationService, CalendarAssignmentReconciliationService>();
        services.AddTransient<ICalendarOccurrenceRetractionService, CalendarOccurrenceRetractionService>();
        services.AddTransient<ICalendarPastSeriesBackfillService, CalendarPastSeriesBackfillService>();
        services.AddTransient<IBackendConfigurationTaskWizardService, BackendConfigurationTaskWizardService>();
        services.AddTransient<IBackendConfigurationTaskListService, BackendConfigurationTaskListService>();
        services.AddTransient<IBackendConfigurationCalendarService, BackendConfigurationCalendarService>();
        services.AddTransient<IBackendConfigurationComplianceReportService,
            BackendConfigurationComplianceReportService>();
        services.AddTransient<IBackendConfigurationComplianceExportService,
            BackendConfigurationComplianceExportService>();
        services.AddTransient<IBackendConfigurationReportService, BackendConfigurationReportService>();
        // Not registered behind its interface: the list reads would then run it themselves, and a
        // test could not look at the rounds before the catch-up.
        services.AddTransient<PastOccurrenceCatchUpService>();
        services.AddTransient<EventsGrpcService>();
        AddServices(services);
        return services.BuildServiceProvider();
    }

    /// <summary>Called last, so a class that inherits the tests can add a service or replace one.</summary>
    protected virtual void AddServices(IServiceCollection services) { }

    /// <summary>Runs one request: a new scope, so new contexts and an empty change tracker.</summary>
    protected async Task<TResult> RequestAsync<TService, TResult>(Func<TService, Task<TResult>> call)
        where TService : notnull
    {
        await using var scope = _services.CreateAsyncScope();
        return await call(scope.ServiceProvider.GetRequiredService<TService>());
    }

    // ------------------------------------------------------------------ what a user does

    /// <summary>
    /// A weekly task on Tuesdays at 09:00-10:00, created with the calendar's own CreateTask and ending on
    /// <paramref name="until"/>. Creating it makes no rounds.
    /// </summary>
    protected async Task CreateWeeklyTaskAsync(
        DateTime start, DateTime until, RequiredField requiredField = RequiredField.OnThePage)
    {
        FormId = await _core.TemplateCreate(await _core.TemplateFromXml(FormXml(requiredField)));
        var sdk = MicrotingDbContext!;
        var forms = await sdk.CheckLists.Where(x => x.Id == FormId || x.ParentId == FormId).ToListAsync();
        foreach (var form in forms)
        {
            Names.Id("form", form.Id, form.Id == FormId ? "Vandform" : "Vandform, page 1");
        }

        var formIds = forms.Select(x => (int?)x.Id).ToList();
        var fields = await sdk.Fields.Where(x => formIds.Contains(x.CheckListId)).ToListAsync();
        Fields = [];
        foreach (var field in fields)
        {
            var label = await sdk.FieldTranslations
                .Where(x => x.FieldId == field.Id && x.LanguageId == _danish.Id).Select(x => x.Text).SingleAsync();
            Fields.Add(label, field.Id);
            Names.Id("field", field.Id, label);
        }

        await CreateTaskOnTheFormAsync(start, until, HeadlineTagId);
    }

    /// <summary>
    /// Another weekly task on the same form under <paramref name="headlineTagId"/>, made like
    /// <see cref="CreateWeeklyTaskAsync"/>. TaskId and PlanningId are the new task's from here on.
    /// </summary>
    protected async Task CreateTaskOnTheFormAsync(DateTime start, DateTime until, int headlineTagId)
    {
        var created = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.CreateTask(new CalendarTaskCreateRequestModel
            {
                PropertyId = PropertyId, FolderId = _folderId, ItemPlanningTagId = headlineTagId,
                Translates = [new CommonTranslationsModel
                    { LanguageId = _danish.Id, Name = TaskTitle, Description = "Læs af og skriv tallet" }],
                EformId = FormId, StartDate = start, RepeatType = 2, RepeatEvery = 1, Status = 1,
                Sites = [SiteId], ComplianceEnabled = true, StartHour = 9, Duration = 1, BoardId = BoardId,
                RepeatEndMode = 2, RepeatUntilDate = until, DescriptionHtml = "<p>Ved stald 2</p>",
                RepeatWeekdaysCsv = ((int)start.DayOfWeek).ToString(CultureInfo.InvariantCulture)
            }));
        Assert.That(created.Success, Is.True, created.Message);
        TaskId = created.Model;
        PlanningId = await BackendConfigurationPnDbContext!.AreaRulePlannings
            .Where(x => x.Id == TaskId).Select(x => x.ItemPlanningId).SingleAsync();
        Names.Id("task", TaskId, TaskTitle);
        foreach (var translation in await BackendConfigurationPnDbContext.AreaRuleTranslations.AsNoTracking()
                     .Where(x => x.Name == TaskTitle).Select(x => new { x.Id, x.AreaRuleId }).ToListAsync())
        {
            var mine = await BackendConfigurationPnDbContext.AreaRulePlannings
                .AnyAsync(x => x.Id == TaskId && x.AreaRuleId == translation.AreaRuleId);
            if (mine) Names.Id("translation", translation.Id, $"{TaskTitle} (da)");
        }

        Names.Id("planning", PlanningId, TaskTitle);
    }

    /// <summary>Drags one round to another day ("only this one") on <paramref name="today"/>.</summary>
    protected async Task MoveOneRoundAsync(DateTime from, DateTime to, DateTime today)
    {
        var moved = await RequestAsync((IBackendConfigurationCalendarService x) =>
        {
            ((BackendConfigurationCalendarService)x).UtcNow = () => today.AddHours(12);
            return x.MoveTask(new CalendarTaskMoveRequestModel
            {
                Id = TaskId, OriginalDate = $"{Key(from)}T00:00:00Z", NewDate = $"{Key(to)}T00:00:00Z",
                NewStartHour = 9, Scope = "this"
            });
        });
        Assert.That(moved.Success, Is.True, moved.Message);
    }

    protected async Task DeleteOneRoundAsync(DateTime date)
    {
        var deleted = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.DeleteTask(new CalendarTaskDeleteRequestModel
                { Id = TaskId, OriginalDate = $"{Key(date)}T00:00:00Z", Scope = "this" }));
        Assert.That(deleted.Success, Is.True, deleted.Message);
    }

    /// <summary>The task list's "deactivate" / "activate".</summary>
    protected async Task SetActiveAsync(bool active)
    {
        var result = await RequestAsync((IBackendConfigurationTaskListService x) =>
            x.SetStatus(new TaskListBatchStatusModel { TaskIds = [TaskId], Active = active }));
        Assert.That(result.Success, Is.True, result.Message);
    }

    /// <summary>
    /// The catch-up every list read runs first. Returns how many rounds it made. It never writes the task
    /// itself; recordings show a write time only as &lt;now&gt;, so that is checked here on the versions.
    /// </summary>
    protected async Task<int> CatchUpAsync()
    {
        var before = await TaskVersionsAsync();
        var result = await RequestAsync((PastOccurrenceCatchUpService x) =>
            x.CatchUpAsync([PropertyId], bypassThrottle: true, CancellationToken.None));
        Assert.That(result.Failed, Is.Zero);
        Assert.That(await TaskVersionsAsync(), Is.EqualTo(before), "the catch-up wrote the task or its planning");
        return result.Created;
    }

    private async Task<(int Task, int Planning)> TaskVersionsAsync() => (
        await BackendConfigurationPnDbContext!.AreaRulePlannings.AsNoTracking()
            .Where(x => x.Id == TaskId).Select(x => x.Version).SingleAsync(),
        await ItemsPlanningPnDbContext!.Plannings.AsNoTracking()
            .Where(x => x.Id == PlanningId).Select(x => x.Version).SingleAsync());

    /// <summary>The user opens the tile on the day the calendar shows it; a round without a row gets one.</summary>
    protected async Task<CalendarPrepareCompleteResult> OpenRoundAsync(DateTime shownOn)
    {
        // Two rounds can share a day; the first without a row is the one the test means.
        var tile = (await WeekAsync(shownOn)).Where(x => x.TaskDate == Key(shownOn))
            .OrderBy(x => x.ComplianceId ?? 0).First();
        var opened = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.PrepareComplete(TaskId, tile.ComplianceId, tile.TaskDate));
        Assert.That(opened.Success, Is.True, opened.Message);
        return opened.Model;
    }

    // ------------------------------------------------------------------ what a user sees

    /// <summary>The calendar week (Monday to Sunday) that holds <paramref name="dayInWeek"/>.</summary>
    protected async Task<List<CalendarTaskResponseModel>> WeekAsync(DateTime dayInWeek)
    {
        var monday = dayInWeek.AddDays(-((int)dayInWeek.DayOfWeek + 6) % 7);
        var week = await RequestAsync((IBackendConfigurationCalendarService x) =>
            x.GetTasksForWeek(new CalendarTaskRequestModel
            {
                PropertyId = PropertyId, WeekStart = Key(monday), WeekEnd = Key(monday.AddDays(6)),
                BoardIds = [], TagNames = [], SiteIds = []
            }));
        Assert.That(week.Success, Is.True, week.Message);
        return week.Model;
    }

    protected ComplianceReportRequestModel ReportRequest(string status) => new()
    {
        PropertyId = PropertyId, Status = status, DateFrom = Day(1, DayOfWeek.Monday),
        DateTo = Day(4, DayOfWeek.Sunday), PageSize = 0, Sort = "TaskDate", IsSortDsc = false
    };

    /// <summary>
    /// The rounds in short lists, for assertions a person can read: the stored compliance rows, what
    /// the calendar answers for each of weeks 1-4, the open rows of the compliance report and the
    /// app's overdue list. A day inside another week's answer is not drawn by the web calendar.
    /// </summary>
    protected async Task<string[]> RoundsAsync()
    {
        var weeks = new List<string>();
        for (var week = 1; week <= 4; week++)
        {
            weeks.Add($"calendar week {week}: {await TilesAsync(Tue(week))}");
        }

        var report = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.Index(ReportRequest("open")));
        Assert.That(report.Success, Is.True, report.Message);
        var overdue = await RequestAsync((EventsGrpcService x) => x.ListTaskTracker(
            new ListTaskTrackerRequest { PropertyId = PropertyId }, new AdhocCallContext()));
        return
        [
            $"rows: {await RowsAsync()}",
            .. weeks,
            $"report: {List(report.Model.Entities.Select(x => Names.Text(x.TaskDate, "TaskDate")))}",
            $"app overdue: {List(overdue.Events.Where(x => x.TaskIsExpired).OrderBy(x => x.PlanDayKey).Select(x => Names.Text(x.PlanDayKey, "PlanDayKey")))}"
        ];
    }

    private static string List(IEnumerable<string> items) => string.Join(", ", items.DefaultIfEmpty("none"));

    /// <summary>The days of the task's stored compliance rows.</summary>
    protected async Task<string> RowsAsync()
    {
        await using var context = CreateFreshBackendConfigurationDbContext();
        var rows = await context.Compliances.AsNoTracking().Where(x => x.PlanningId == PlanningId)
            .OrderBy(x => x.Deadline).ThenBy(x => x.Id).ToListAsync();
        return List(rows.Select(x => Names.Time(x.Deadline, "Deadline")
            + (x.WorkflowState == Constants.WorkflowStates.Removed ? " (removed)" : "")));
    }

    /// <summary>The days of the tiles the calendar answers for the week that holds <paramref name="dayInWeek"/>.</summary>
    protected async Task<string> TilesAsync(DateTime dayInWeek) =>
        List((await WeekAsync(dayInWeek)).OrderBy(x => x.TaskDate).ThenBy(x => x.ComplianceId ?? 0)
            .Select(x => Names.Text(x.TaskDate, "TaskDate") + (x.ComplianceId > 0 ? "" : " (no row)")));

    /// <summary>Names the rows the services made, after their round.</summary>
    protected async Task NameRoundsAsync()
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        var rounds = await bc.Compliances.AsNoTracking().Where(x => x.PlanningId == PlanningId)
            .OrderBy(x => x.Id).ToListAsync();
        foreach (var group in rounds.GroupBy(x => x.Deadline.Date))
        {
            var nr = 0;
            foreach (var round in group)
            {
                var name = Names.Time(round.Deadline, "Deadline") + (++nr == 1 ? "" : $" #{nr}");
                Names.Id("round", round.Id, name);
                Names.Id("case", round.MicrotingSdkCaseId, name);
                var uid = await MicrotingDbContext!.Cases.Where(x => x.Id == round.MicrotingSdkCaseId)
                    .Select(x => x.MicrotingUid).SingleAsync();
                if (uid != null) Names.Id("cloudCase", uid.Value, name);
                foreach (var id in await ItemsPlanningPnDbContext!.PlanningCaseSites
                             .Where(x => x.MicrotingSdkCaseId == round.MicrotingSdkCaseId)
                             .Select(x => x.PlanningCaseId).ToListAsync())
                {
                    Names.Id("planningCase", id, name);
                }

                foreach (var answer in await MicrotingDbContext.FieldValues.AsNoTracking()
                             .Where(x => x.CaseId == round.MicrotingSdkCaseId).OrderBy(x => x.Id).ToListAsync())
                {
                    var field = Fields.Single(x => x.Value == answer.FieldId).Key;
                    Names.Id("answer", answer.Id, $"{field} in {name}");
                }
            }
        }

        foreach (var moved in await bc.CalendarOccurrenceExceptions.AsNoTracking()
                     .Where(x => x.AreaRulePlanningId == TaskId).ToListAsync())
        {
            Names.Id("exception", moved.Id, Names.Time(moved.OriginalDate, "OriginalDate"));
        }
    }

    /// <summary>
    /// How many SDK cases the task's form has without a compliance row: no calendar, report or list knows
    /// such a case. With skipCloudDeploy on, as here, it is not sent to a device either.
    /// </summary>
    protected async Task<int> OpenCasesWithoutRoundAsync()
    {
        await using var bc = CreateFreshBackendConfigurationDbContext();
        var withRound = await bc.Compliances.Where(x => x.PlanningId == PlanningId)
            .Select(x => x.MicrotingSdkCaseId).ToListAsync();
        return await MicrotingDbContext!.Cases.CountAsync(x => x.CheckListId == FormId
            && x.WorkflowState != Constants.WorkflowStates.Removed && !withRound.Contains(x.Id));
    }

    /// <summary>The task's whole stored compliance rows, removed ones too.</summary>
    internal async Task<JsonNode> StoredRoundsAsync()
    {
        await using var context = CreateFreshBackendConfigurationDbContext();
        var rows = await context.Compliances.AsNoTracking().Where(x => x.PlanningId == PlanningId)
            .OrderBy(x => x.Deadline).ThenBy(x => x.Id).ToListAsync();
        return new JsonArray(rows.Select(x => Recorder.Row(context, x)).ToArray());
    }

    /// <summary>The open round's compliance row.</summary>
    protected async Task<Compliance> RoundAsync(DateTime deadline)
    {
        await using var context = CreateFreshBackendConfigurationDbContext();
        return await context.Compliances.AsNoTracking().SingleAsync(x =>
            x.PlanningId == PlanningId && x.Deadline == deadline
            && x.WorkflowState != Constants.WorkflowStates.Removed);
    }

    /// <summary>A task with its round of w1 (and later ones) made by the catch-up and its form opened once.</summary>
    protected async Task<Compliance> OpenRoundWithFormAsync(
        int lastWeek = 1, RequiredField requiredField = RequiredField.OnThePage)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(lastWeek), requiredField);
        Assert.That(await CatchUpAsync(), Is.EqualTo(lastWeek));
        var round = await RoundAsync(Tue(1));
        // Opening a form makes its empty answer rows, so they can be named from here on.
        await ReadFormAsync(round.MicrotingSdkCaseId);
        await NameRoundsAsync();
        return round;
    }

    /// <summary>The app opens one round.</summary>
    protected Task<GetEventResponse> GetEventAsync(Compliance round) =>
        RequestAsync((EventsGrpcService x) => x.GetEvent(new GetEventRequest
        {
            Key = new EventKey
            {
                EventId = TaskId.ToString(CultureInfo.InvariantCulture), PlanDayKey = Key(round.Deadline),
                ComplianceId = round.Id
            }
        }, new AdhocCallContext()));

    protected Task<ListEventsResponse> ListEventsAsync(DateTime from, DateTime to) =>
        RequestAsync((EventsGrpcService x) => x.ListEvents(new ListEventsRequest
        {
            PropertyId = PropertyId.ToString(CultureInfo.InvariantCulture), FromDateKey = Key(from), ToDateKey = Key(to)
        }, new AdhocCallContext()));

    /// <summary>The worker fills in one field in the app without completing the round.</summary>
    protected Task<SetFieldValueResponse> SaveInAppAsync(Compliance round, string field, string value) =>
        RequestAsync((EventsGrpcService x) => x.SetFieldValue(new SetFieldValueRequest
        {
            EventId = TaskId.ToString(CultureInfo.InvariantCulture), FieldId = Fields[field], Value = value,
            ClientTsUnix = new DateTimeOffset(round.Deadline.Date.AddHours(8), TimeSpan.Zero).ToUnixTimeSeconds(),
            ComplianceId = round.Id, MicrotingSdkCaseId = round.MicrotingSdkCaseId
        }, new AdhocCallContext()));

    protected Task<ReplyElement> ReadFormAsync(int caseId) => _core.CaseRead(caseId, _danish);

    /// <summary>Deploys one round on demand, as the calendar does for a day without a row.</summary>
    protected async Task DeployRoundAsync(DateTime deadline)
    {
        await using var context = CreateFreshBackendConfigurationDbContext();
        var task = await context.AreaRulePlannings.Include(x => x.AreaRule).SingleAsync(x => x.Id == TaskId);
        var deployed = await RequestAsync((IEventDeployService x) =>
            x.EnsureComplianceForOccurrenceAsync(task, deadline, SiteId));
        Assert.That(deployed?.Created, Is.True);
    }

    /// <summary>The whole stored case row.</summary>
    internal async Task<JsonNode> StoredCaseAsync(int caseId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return Recorder.Row(sdk, await sdk.Cases.AsNoTracking().SingleAsync(x => x.Id == caseId));
    }

    /// <summary>Every stored answer of a case: the whole rows, in field order.</summary>
    internal async Task<JsonNode> StoredAnswersAsync(int caseId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var rows = await sdk.FieldValues.AsNoTracking().Where(x => x.CaseId == caseId)
            .OrderBy(x => x.FieldId).ThenBy(x => x.Id).ToListAsync();
        return new JsonArray(rows.Select(x => Recorder.Row(sdk, x)).ToArray());
    }

    /// <summary>The stored answers in short: "label = value" in field order; null and "" are told apart.</summary>
    protected async Task<string[]> AnswersAsync(int caseId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var rows = await sdk.FieldValues.AsNoTracking().Where(x => x.CaseId == caseId)
            .OrderBy(x => x.FieldId).ThenBy(x => x.Id).ToListAsync();
        return rows.Select(x =>
            $"{Fields.Single(f => f.Value == x.FieldId).Key} = {(x.Value == null ? "null" : $"\"{x.Value}\"")}").ToArray();
    }

    /// <summary>The app saves and completes a round with the answers the worker typed.</summary>
    protected async Task<CompleteEventResponse> CompleteInAppAsync(
        Compliance round, params (string Field, string Value)[] answers)
    {
        var request = new CompleteEventRequest
        {
            EventId = TaskId.ToString(CultureInfo.InvariantCulture), Completed = true,
            CompletedBy = "Mads Medarbejder", ComplianceId = round.Id,
            MicrotingSdkCaseId = round.MicrotingSdkCaseId,
            ClientTsUnix = new DateTimeOffset(round.Deadline.Date.AddHours(10), TimeSpan.Zero).ToUnixTimeSeconds(),
            DoneAtUserModifiable = Key(round.Deadline)
        };
        request.FieldValues.AddRange(answers.Select(x =>
            new FieldValueWrite { FieldId = Fields[x.Field], Value = x.Value }));
        return await RequestAsync((EventsGrpcService x) => x.CompleteEvent(request, new AdhocCallContext()));
    }

    protected static string Key(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ the form

    /// <summary>Where the form has its text that must be answered, "Initialer".</summary>
    protected enum RequiredField { None, OnThePage, InAGroup }

    /// <summary>Text, number and checkbox, and (optionally) a text that must be answered.</summary>
    private static string FormXml(RequiredField requiredField)
    {
        var required = Item(4, "Text", "Initialer", true, TextParts);
        var group = $"""
            <DataItemGroupList><DataItemGroup type='FieldGroup'>
              <Id>5</Id><Label>Underskrift</Label><Description><![CDATA[Hjælp til Underskrift]]></Description>
              <DisplayOrder>5</DisplayOrder><Value>Closed</Value><Color>e8eaf6</Color>
              <DataItemList>{required}</DataItemList>
            </DataItemGroup></DataItemGroupList>
            """;
        return $"""
            <?xml version='1.0' encoding='UTF-8'?>
            <Main>
              <Id>1</Id><Repeated>0</Repeated><Label>Vandform</Label>
              <StartDate>2017-07-07</StartDate><EndDate>2117-07-07</EndDate><Language>da</Language>
              <MultiApproval>false</MultiApproval><FastNavigation>false</FastNavigation>
              <Review>false</Review><Summary>false</Summary><DisplayOrder>0</DisplayOrder>
              <ElementList><Element type='DataElement'>
                <Id>1</Id><Label>Vandform</Label><Description><![CDATA[Udfyldes ved måleren]]></Description>
                <DisplayOrder>0</DisplayOrder><ReviewEnabled>false</ReviewEnabled><ManualSync>false</ManualSync>
                <ExtraFieldsEnabled>false</ExtraFieldsEnabled><DoneButtonDisabled>false</DoneButtonDisabled>
                <ApprovalEnabled>false</ApprovalEnabled>
                {(requiredField == RequiredField.InAGroup ? group : "")}
                <DataItemList>
                  {Item(1, "Text", "Bemærkning", false, TextParts)}
                  {Item(2, "Number", "Måleraflæsning", false, "<MinValue>0</MinValue><MaxValue>99999</MaxValue><Value/><DecimalCount>2</DecimalCount><UnitName>m3</UnitName>")}
                  {Item(3, "CheckBox", "Utæt", false, "<DefaultValue>false</DefaultValue><Selected>false</Selected>")}
                  {(requiredField == RequiredField.OnThePage ? required : "")}
                </DataItemList>
              </Element></ElementList>
            </Main>
            """;

        static string Item(int id, string type, string label, bool required, string parts) => $"""
            <DataItem type='{type}'>
              <Id>{id}</Id><Label>{label}</Label><Description><![CDATA[Hjælp til {label}]]></Description>
              <DisplayOrder>{id}</DisplayOrder>{parts}<ReadOnly>false</ReadOnly>
              <Mandatory>{(required ? "true" : "false")}</Mandatory><Color>e8eaf6</Color>
            </DataItem>
            """;
    }

    private const string TextParts =
        "<Multi>0</Multi><GeolocationEnabled>false</GeolocationEnabled><Split>false</Split><Value/>";

    private sealed class TestOutputLoggerProvider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName);
        public void Dispose() { }

        private sealed class Logger(string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;

            public void Log<TState>(LogLevel level, EventId id, TState state, Exception? error,
                Func<TState, Exception?, string> format)
            {
                if (IsEnabled(level)) TestContext.Out.WriteLine($"{level} {category}: {format(state, error)} {error}");
            }
        }
    }
}
