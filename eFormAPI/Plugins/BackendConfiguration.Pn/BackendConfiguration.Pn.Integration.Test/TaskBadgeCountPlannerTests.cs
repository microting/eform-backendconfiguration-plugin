#nullable enable

namespace BackendConfiguration.Pn.Integration.Test;

using System.Globalization;
using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationPropertiesService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.CalendarAssignmentReconciliation;
using BackendConfiguration.Pn.Services.CalendarChangeNotification;
using BackendConfiguration.Pn.Services.EventDeployService;
using BackendConfiguration.Pn.Services.GrpcServices;
using BackendConfiguration.Pn.Services.TaskReminders;
using BackendConfiguration.Pn.Services.UserPropertyAccess;
using BackendConfiguration.Pn.Services.WorkerTagMembership;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using Microting.ItemsPlanningBase.Infrastructure.Data;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Enums;
using NSubstitute;
using BcPlanningSite = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.PlanningSite;
using BcProperty = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Property;
using IpPlanningSite = Microting.ItemsPlanningBase.Infrastructure.Data.Entities.PlanningSite;

/// <summary>
/// The app-icon badge count (<see cref="WorkerTaskBadgeCount"/>), computed inside the task reminder
/// planner's pass for workers with an <c>AppBadge</c> install: overdue (the task tracker) plus
/// today (the worker's list), open only, summed over the worker's properties. The same reads the
/// app's lists use, so the count equals what the app counts from ListEvents(today) and
/// ListTaskTracker.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class TaskBadgeCountPlannerTests : TestBaseSetup
{
    private sealed record Place(int PropertyId, int AreaId);

    private sealed record Series(int ArpId, int PlanningId);

    private FakeTimeProvider _clock = null!;
    private TaskReminderSignals _signals = null!;
    private TaskReminderOptions _options = null!;
    private Core _core = null!;
    private Language _language = null!;

    /// <summary>Noon in Copenhagen today: the property's local day and the UTC day are the same.</summary>
    private static readonly DateTime Now = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddHours(11), DateTimeKind.Utc);

    private static DateTime Today => Now.Date;
    private static string Key(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [SetUp]
    public async Task SetUpBadge()
    {
        _clock = new FakeTimeProvider(new DateTimeOffset(Now, TimeSpan.Zero));
        _signals = new TaskReminderSignals();
        _options = new TaskReminderOptions();
        _core = await GetCore();
        _language = await MicrotingDbContext!.Languages.FirstOrDefaultAsync(l => l.LanguageCode == "da")
                    ?? await AddLanguageAsync("da");
        // Each test starts with no install opted in to anything (other tests' rows stay in the database).
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.DeviceTokens.ExecuteUpdateAsync(u => u.SetProperty(t => t.TaskReminders, false).SetProperty(t => t.AppBadge, false));
    }

    private async Task<Language> AddLanguageAsync(string code)
    {
        var language = new Language { Name = code, LanguageCode = code, IsActive = true };
        await MicrotingDbContext!.Languages.AddAsync(language);
        await MicrotingDbContext.SaveChangesAsync();
        return language;
    }

    // ------------------------------------------------------------------ seeding

    private async Task<int> SiteAsync()
    {
        var site = new Site
        {
            Name = $"badge-{Guid.NewGuid():N}", MicrotingUid = Random.Shared.Next(500000, 999999),
            LanguageId = _language.Id, WorkflowState = Constants.WorkflowStates.Created
        };
        await MicrotingDbContext!.Sites.AddAsync(site);
        await MicrotingDbContext.SaveChangesAsync();
        return site.Id;
    }

    private async Task<Place> PropertyAsync(params int[] workers)
    {
        var bc = BackendConfigurationPnDbContext!;
        var area = new Area
        {
            Type = AreaTypesEnum.Type1, ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await bc.Areas.AddAsync(area);
        var property = new BcProperty
        {
            Name = $"Badge farm {Guid.NewGuid():N}"[..20], ItemPlanningTagId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await bc.Properties.AddAsync(property);
        await bc.SaveChangesAsync();
        foreach (var worker in workers) await LinkAsync(property.Id, worker);
        return new Place(property.Id, area.Id);
    }

    private async Task LinkAsync(int propertyId, int site)
    {
        await BackendConfigurationPnDbContext!.PropertyWorkers.AddAsync(new PropertyWorker
        {
            PropertyId = propertyId, WorkerId = site,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    private async Task TokenAsync(int site, bool badge, bool reminders = false)
    {
        await new DeviceToken
        {
            AppId = "eform", InstallationId = Guid.NewGuid().ToString(), FcmToken = Guid.NewGuid().ToString("N"),
            SdkSiteId = site, Platform = "ios", TaskReminders = reminders, AppBadge = badge
        }.Create(BackendConfigurationPnDbContext!);
    }

    /// <summary>
    /// A series assigned to <paramref name="sites"/> (both PlanningSites tables), starting on
    /// <paramref name="start"/>: daily, or weekly on the start's weekday. No eForm, so ListEvents
    /// lists it without a deployed case.
    /// </summary>
    private async Task<Series> SeriesAsync(Place place, DateTime start, IEnumerable<int> sites, bool daily = true,
        double startHour = 9.0, bool complianceEnabled = true)
    {
        var bc = BackendConfigurationPnDbContext!;
        start = DateTime.SpecifyKind(start.Date, DateTimeKind.Utc);
        var areaRule = new AreaRule
        {
            AreaId = place.AreaId, PropertyId = place.PropertyId,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await bc.AreaRules.AddAsync(areaRule);
        await bc.SaveChangesAsync();
        await bc.AreaRuleTranslations.AddAsync(new AreaRuleTranslation
        {
            AreaRuleId = areaRule.Id, LanguageId = _language.Id, Name = "Badge task",
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        var planning = new Planning
        {
            Enabled = true, RepeatEvery = 1, RepeatType = daily ? RepeatType.Day : RepeatType.Week, StartDate = start,
            DayOfWeek = start.DayOfWeek, RelatedEFormId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ItemsPlanningPnDbContext!.Plannings.AddAsync(planning);
        await ItemsPlanningPnDbContext.SaveChangesAsync();
        var arp = new AreaRulePlanning
        {
            AreaRuleId = areaRule.Id, PropertyId = place.PropertyId, AreaId = place.AreaId, ItemPlanningId = planning.Id,
            StartDate = start, Status = true, RepeatType = daily ? 1 : 2, RepeatEvery = 1, DayOfWeek = (int)start.DayOfWeek,
            ComplianceEnabled = complianceEnabled,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await bc.AreaRulePlannings.AddAsync(arp);
        await bc.SaveChangesAsync();
        foreach (var site in sites)
        {
            await ItemsPlanningPnDbContext.PlanningSites.AddAsync(new IpPlanningSite
            {
                PlanningId = planning.Id, SiteId = site, WorkflowState = Constants.WorkflowStates.Created
            });
            await bc.PlanningSites.AddAsync(new BcPlanningSite
            {
                AreaRulePlanningsId = arp.Id, SiteId = site,
                WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
            });
        }

        await ItemsPlanningPnDbContext.SaveChangesAsync();
        await bc.CalendarConfigurations.AddAsync(new CalendarConfiguration
        {
            AreaRulePlanningId = arp.Id, StartHour = startHour, Duration = 1.0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await bc.SaveChangesAsync();
        return new Series(arp.Id, planning.Id);
    }

    /// <summary>A weekly series whose only occurrence so far was <paramref name="deadline"/>, missed (a compliance without a case).</summary>
    private async Task<Series> OverdueAsync(Place place, DateTime deadline, IEnumerable<int> sites)
    {
        var series = await SeriesAsync(place, deadline, sites, daily: false);
        await BackendConfigurationPnDbContext!.Compliances.AddAsync(new Compliance
        {
            Deadline = DateTime.SpecifyKind(deadline.Date.AddHours(9), DateTimeKind.Utc), PlanningId = series.PlanningId,
            PropertyId = place.PropertyId, StartDate = deadline.Date, MicrotingSdkCaseId = 0,
            WorkflowState = Constants.WorkflowStates.Created
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        return series;
    }

    /// <summary>A team (SDK tag) with <paramref name="members"/>, assigned to the series.</summary>
    private async Task AssignTeamAsync(Series series, params int[] members)
    {
        var tag = new Tag { Name = $"team-{Guid.NewGuid():N}", WorkflowState = Constants.WorkflowStates.Created };
        await MicrotingDbContext!.Tags.AddAsync(tag);
        await MicrotingDbContext.SaveChangesAsync();
        foreach (var member in members)
        {
            await MicrotingDbContext.SiteTags.AddAsync(new SiteTag
            {
                TagId = tag.Id, SiteId = member, WorkflowState = Constants.WorkflowStates.Created
            });
        }

        await MicrotingDbContext.SaveChangesAsync();
        await BackendConfigurationPnDbContext!.AreaRulePlanningWorkerTags.AddAsync(new AreaRulePlanningWorkerTag
        {
            AreaRulePlanningId = series.ArpId, TagId = tag.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ the planner under test

    private BackendConfigurationCalendarService NewCalendar(BackendConfigurationPnDbContext bc, ItemsPlanningPnDbContext ip)
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(_core));
        var userService = Substitute.For<IUserService>();
        userService.UserId.Returns(1);
        // As in production outside an HTTP request: there is no current user.
        userService.GetCurrentUserLanguage().Returns<Task<Language>>(_ => throw new UnauthorizedAccessException("User not authorized!"));
        return new BackendConfigurationCalendarService(
            new BackendConfigurationLocalizationService(), userService, bc, coreHelper, Substitute.For<IEventDeployService>(),
            ip, Substitute.For<IBackendConfigurationTaskWizardService>(),
            Substitute.For<ICalendarAssignmentReconciliationService>(), Substitute.For<ICalendarChangeNotifier>(),
            TestContextLogger<BackendConfigurationCalendarService>.Instance,
            Substitute.For<ICalendarOccurrenceRetractionService>(), Substitute.For<ICalendarPastSeriesBackfillService>(),
            new WorkerTagMembershipService(coreHelper, bc))
        {
            UtcNow = () => _clock.GetUtcNow().UtcDateTime
        };
    }

    /// <summary>How many calendar reads of each kind the planner made.</summary>
    private sealed class Reads
    {
        public int Today;
        public int Tracker;
        public int TrackerPerSite;
    }

    /// <summary>Optional failure of a read: (kind "today"/"tracker", property, site or null) → throw.</summary>
    private LiveChangeTestHost NewHost(Reads? reads = null, Func<string, int, int?, bool>? fail = null, bool connected = true,
        Func<int, Task>? trackerGate = null, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor[]? interceptors = null)
    {
        return new LiveChangeTestHost(ConnectionStringFor("420_eform-backend-configuration-plugin"),
            ConnectionStringFor("420_eform-angular-items-planning-plugin"), _core,
            s =>
            {
                s.AddScoped<IBackendConfigurationCalendarService>(sp =>
                {
                    var real = NewCalendar(sp.GetRequiredService<BackendConfigurationPnDbContext>(),
                        sp.GetRequiredService<ItemsPlanningPnDbContext>());
                    var calendar = Substitute.For<IBackendConfigurationCalendarService>();
                    calendar.GetTasksForWeek(Arg.Any<CalendarTaskRequestModel>()).Returns(ci =>
                    {
                        var model = ci.Arg<CalendarTaskRequestModel>();
                        if (reads != null) Interlocked.Increment(ref reads.Today);
                        if (fail?.Invoke("today", model.PropertyId, model.SiteIds.Single()) == true)
                            throw new InvalidOperationException("calendar broken");
                        return real.GetTasksForWeek(model);
                    });
                    calendar.GetTaskTrackerListsBySite(Arg.Any<int>(), Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<int?>())
                        .Returns(ci =>
                        {
                            var propertyId = ci.ArgAt<int>(0);
                            if (reads != null) Interlocked.Increment(ref reads.Tracker);
                            if (fail?.Invoke("tracker", propertyId, null) == true)
                                return Task.FromResult(new OperationDataResult<Dictionary<int, List<CalendarTaskResponseModel>>>(false, "broken"));
                            var sites = ci.ArgAt<IReadOnlyCollection<int>>(1);
                            var languageId = ci.ArgAt<int?>(2);
                            return trackerGate is null
                                ? real.GetTaskTrackerListsBySite(propertyId, sites, languageId)
                                : GatedAsync();

                            async Task<OperationDataResult<Dictionary<int, List<CalendarTaskResponseModel>>>> GatedAsync()
                            {
                                await trackerGate(propertyId);
                                return await real.GetTaskTrackerListsBySite(propertyId, sites, languageId);
                            }
                        });
                    calendar.GetTaskTrackerList(Arg.Any<int>(), Arg.Any<int?>(), Arg.Any<int?>()).Returns(ci =>
                    {
                        if (reads != null) Interlocked.Increment(ref reads.TrackerPerSite);
                        return real.GetTaskTrackerList(ci.ArgAt<int>(0), ci.ArgAt<int?>(1), ci.ArgAt<int?>(2));
                    });
                    return calendar;
                });
                s.AddSingleton(_signals);
            }, connected, interceptors);
    }

    private TaskReminderPlanner NewPlanner(LiveChangeTestHost host) =>
        new(host.Provider.GetRequiredService<IServiceScopeFactory>(), _signals, _options, _clock,
            host.Provider.GetRequiredService<ILogger<TaskReminderPlanner>>());

    private async Task<WorkerTaskBadgeCount?> BadgeAsync(int site)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.WorkerTaskBadgeCounts.AsNoTracking().SingleOrDefaultAsync(b => b.SdkSiteId == site);
    }

    private async Task<int?> CountAsync(int site) => (await BadgeAsync(site))?.OpenTaskCount;

    // ------------------------------------------------------------------ the count rules

    [Test]
    public async Task ABadgeWorker_CountsOverdueAndToday_NotUpcoming_NotOtherWorkersTasks()
    {
        var worker = await SiteAsync();
        var other = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var place = await PropertyAsync(worker, other);
        await SeriesAsync(place, Today, [worker]);                     // today: 1
        await SeriesAsync(place, Today, [worker], startHour: 14.0);    // today: 1 (a later one)
        await SeriesAsync(place, Today.AddDays(1), [worker]);          // upcoming: not counted
        await OverdueAsync(place, Today.AddDays(-1), [worker]);        // overdue: 1
        await OverdueAsync(place, Today.AddDays(-2), [worker]);        // overdue: 1
        await SeriesAsync(place, Today, [other]);                      // another worker's: not counted
        await OverdueAsync(place, Today.AddDays(-1), [other]);         // another worker's: not counted
        using var host = NewHost();
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);

        var badge = await BadgeAsync(worker);
        Assert.That(badge, Is.Not.Null);
        Assert.That(badge!.OpenTaskCount, Is.EqualTo(4));
        Assert.That(badge.ComputedAtUtc, Is.EqualTo(Now));
        Assert.That(await BadgeAsync(other), Is.Null, "a worker without a badge install is not counted");
    }

    [Test]
    public async Task AMissedOccurrenceOfATaskThatHidesMissedOnes_IsNotCounted()
    {
        // #1325: the tracker list leaves it out, so the app does not count it either.
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var place = await PropertyAsync(worker);
        var hidden = await SeriesAsync(place, Today.AddDays(-1), [worker], daily: false, complianceEnabled: false);
        await BackendConfigurationPnDbContext!.Compliances.AddAsync(new Compliance
        {
            Deadline = Today.AddDays(-1).AddHours(9), PlanningId = hidden.PlanningId, PropertyId = place.PropertyId,
            StartDate = Today.AddDays(-1), WorkflowState = Constants.WorkflowStates.Created
        });
        await BackendConfigurationPnDbContext.SaveChangesAsync();
        using var host = NewHost();
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);

        Assert.That(await CountAsync(worker), Is.Zero);
    }

    [Test]
    public async Task ABadgeOnlyWorker_IsCounted_ButGetsNoReminder()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true, reminders: false);
        var place = await PropertyAsync(worker);
        await SeriesAsync(place, Today, [worker], startHour: 15.0);
        using var host = NewHost();
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);

        Assert.That(await CountAsync(worker), Is.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.TaskNotifications.CountAsync(n => n.PropertyId == place.PropertyId), Is.Zero);
    }

    [Test]
    public async Task AReminderWorkerWithTheBadge_IsReadOnceForToday_AndGetsBothTheReminderAndTheCount()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true, reminders: true);
        var place = await PropertyAsync(worker);
        await SeriesAsync(place, Today, [worker], startHour: 15.0);
        var reads = new Reads();
        using var host = NewHost(reads);
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);

        Assert.That(await CountAsync(worker), Is.EqualTo(1));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.TaskNotifications.CountAsync(n => n.PropertyId == place.PropertyId), Is.EqualTo(1));
        Assert.That((reads.Today, reads.Tracker, reads.TrackerPerSite), Is.EqualTo((1, 1, 0)),
            "the reminder's own read of today is reused");
    }

    [Test]
    public async Task TheTracker_IsReadOncePerProperty_NotPerWorker()
    {
        var workers = new List<int>();
        for (var i = 0; i < 3; i++)
        {
            var site = await SiteAsync();
            await TokenAsync(site, badge: true);
            workers.Add(site);
        }

        var place = await PropertyAsync([.. workers]);
        await OverdueAsync(place, Today.AddDays(-1), [workers[0]]);
        await OverdueAsync(place, Today.AddDays(-1), [workers[0], workers[1]]);
        var reads = new Reads();
        using var host = NewHost(reads);
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);

        Assert.That(reads.Tracker, Is.EqualTo(1));
        Assert.That(reads.TrackerPerSite, Is.Zero);
        Assert.That(await CountAsync(workers[0]), Is.EqualTo(2));
        Assert.That(await CountAsync(workers[1]), Is.EqualTo(1));
        Assert.That(await CountAsync(workers[2]), Is.Zero);
    }

    [Test]
    public async Task TheCount_IsSummedOverTheWorkersProperties_AndAPropertyTheyLeaveDropsOut()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var first = await PropertyAsync(worker);
        var second = await PropertyAsync(worker);
        await SeriesAsync(first, Today, [worker]);
        await OverdueAsync(first, Today.AddDays(-1), [worker]);
        await SeriesAsync(second, Today, [worker]);
        using var host = NewHost();
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(first.PropertyId, CancellationToken.None);
        Assert.That(await BadgeAsync(worker), Is.Null, "the other property is not read yet: nothing written");
        await planner.PlanPropertyAsync(second.PropertyId, CancellationToken.None);
        Assert.That(await CountAsync(worker), Is.EqualTo(3));

        var link = await BackendConfigurationPnDbContext!.PropertyWorkers
            .SingleAsync(x => x.PropertyId == second.PropertyId && x.WorkerId == worker);
        await link.Delete(BackendConfigurationPnDbContext);
        _clock.Advance(TimeSpan.FromMinutes(1));
        _signals.MarkSite(worker);
        await planner.RunPassAsync(CancellationToken.None);

        var badge = await BadgeAsync(worker);
        Assert.That(badge!.OpenTaskCount, Is.EqualTo(2), "only the property the worker is still on");
        Assert.That(badge.ComputedAtUtc, Is.EqualTo(Now.AddMinutes(1)));
    }

    [Test]
    public async Task AWorkerTakenOffTheirLastProperty_GetsZero()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var place = await PropertyAsync(worker);
        await SeriesAsync(place, Today, [worker]);
        using var host = NewHost();
        using var planner = NewPlanner(host);
        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);
        Assert.That(await CountAsync(worker), Is.EqualTo(1));

        var link = await BackendConfigurationPnDbContext!.PropertyWorkers
            .SingleAsync(x => x.PropertyId == place.PropertyId && x.WorkerId == worker);
        await link.Delete(BackendConfigurationPnDbContext);
        _signals.MarkSite(worker);
        await planner.RunPassAsync(CancellationToken.None);

        Assert.That(await CountAsync(worker), Is.Zero);
    }

    [Test]
    public async Task TheRow_IsUpdatedInPlace_NeverDuplicated()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var place = await PropertyAsync(worker);
        await SeriesAsync(place, Today, [worker]);
        using var host = NewHost();
        using var planner = NewPlanner(host);
        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);
        var first = await BadgeAsync(worker);

        await SeriesAsync(place, Today, [worker], startHour: 16.0);
        _clock.Advance(TimeSpan.FromMinutes(3));
        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var rows = await db.WorkerTaskBadgeCounts.AsNoTracking().Where(b => b.SdkSiteId == worker).ToListAsync();
        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0].Id, Is.EqualTo(first!.Id));
        Assert.That(rows[0].OpenTaskCount, Is.EqualTo(2));
        Assert.That(rows[0].ComputedAtUtc, Is.EqualTo(Now.AddMinutes(3)));
    }

    // ------------------------------------------------------------------ failures

    [Test]
    public async Task AFailedTrackerRead_WritesNothing_AndKeepsTheLastCount()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var place = await PropertyAsync(worker);
        await SeriesAsync(place, Today, [worker]);
        var broken = false;
        using var host = NewHost(fail: (kind, _, _) => broken && kind == "tracker");
        using var planner = NewPlanner(host);
        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);
        Assert.That(await CountAsync(worker), Is.EqualTo(1));

        await SeriesAsync(place, Today, [worker], startHour: 16.0);
        broken = true;
        _clock.Advance(TimeSpan.FromMinutes(5));
        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);

        var badge = await BadgeAsync(worker);
        Assert.That((badge!.OpenTaskCount, badge.ComputedAtUtc), Is.EqualTo((1, Now)), "untouched");
    }

    [Test]
    public async Task AFailedReadOfTodayOnOneProperty_WritesNothingForThatWorker_ButCountsTheOthers()
    {
        var worker = await SiteAsync();
        var colleague = await SiteAsync();
        await TokenAsync(worker, badge: true);
        await TokenAsync(colleague, badge: true);
        var first = await PropertyAsync(worker, colleague);
        var second = await PropertyAsync(worker);
        await SeriesAsync(first, Today, [worker, colleague]);
        await SeriesAsync(second, Today, [worker]);
        using var host = NewHost(fail: (kind, property, site) =>
            kind == "today" && property == second.PropertyId && site == worker);
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(first.PropertyId, CancellationToken.None);
        await planner.PlanPropertyAsync(second.PropertyId, CancellationToken.None);

        Assert.That(await BadgeAsync(worker), Is.Null, "one of the worker's reads failed");
        Assert.That(await CountAsync(colleague), Is.EqualTo(1));
    }

    [Test]
    public async Task ASlowTrackerRead_DoesNotHoldUpRemindersElsewhere_IsNotRetriedInALoop_AndWritesNoCount()
    {
        var badgeWorker = await SiteAsync();
        await TokenAsync(badgeWorker, badge: true);
        var slow = await PropertyAsync(badgeWorker);
        await SeriesAsync(slow, Today, [badgeWorker]);
        var reminderWorker = await SiteAsync();
        await TokenAsync(reminderWorker, badge: false, reminders: true);
        var other = await PropertyAsync(reminderWorker);
        await SeriesAsync(other, Today, [reminderWorker], startHour: 15.0);
        Assert.That(slow.PropertyId, Is.LessThan(other.PropertyId), "the slow property drains first");
        _options.BadgeReadTimeout = TimeSpan.FromMilliseconds(200);
        _options.WorkerReadTimeout = TimeSpan.FromMilliseconds(200);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new Reads();
        using var host = NewHost(reads, trackerGate: p => p == slow.PropertyId ? release.Task : Task.CompletedTask);
        using var planner = NewPlanner(host);
        try
        {
            _signals.MarkProperty(slow.PropertyId);
            _signals.MarkProperty(other.PropertyId);
            await planner.RunPassAsync(CancellationToken.None);

            await using (var db = CreateFreshBackendConfigurationDbContext())
            {
                Assert.That(await db.TaskNotifications.CountAsync(n => n.PropertyId == other.PropertyId), Is.EqualTo(1),
                    "the reminder on the other property is planned in the same pass");
            }

            Assert.That(planner.AbandonedReads, Is.Zero, "a badge read never closes the gate for reminder reads");
            Assert.That(_signals.IsDirty(slow.PropertyId), Is.False, "not re-queued for the badge read");
            Assert.That(await BadgeAsync(badgeWorker), Is.Null, "no count this pass");

            for (var i = 0; i < 3; i++) await planner.RunPassAsync(CancellationToken.None);
            Assert.That(reads.Tracker, Is.EqualTo(1), "not retried in a loop: the minute sweep / 15-minute re-read does it");
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Test]
    public async Task ABadgeFailure_DoesNotSilenceALaterPlanningFailureWarning()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true, reminders: true);
        var place = await PropertyAsync(worker);
        await SeriesAsync(place, Today, [worker], startHour: 15.0);
        var failing = "tracker";
        using var host = NewHost(fail: (kind, _, _) => kind == failing);
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None); // the badge read fails
        Assert.That(host.Warnings.WarningsOf<TaskReminderPlanner>(), Is.EqualTo(1), "one badge warning");

        failing = "today"; // now the reminder read fails: a planning failure, in the same hour
        _clock.Advance(TimeSpan.FromMinutes(1));
        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);
        Assert.That(host.Warnings.WarningsOf<TaskReminderPlanner>(), Is.EqualTo(2),
            "the planning failure is warned too: the badge has its own hourly limit");
    }

    /// <summary>Makes every write of a badge count fail, as a database fault would.</summary>
    private sealed class FailingBadgeWrites : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            command.CommandText.Contains("INSERT INTO WorkerTaskBadgeCounts")
                ? throw new InvalidOperationException("badge write broken")
                : base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    [Test]
    public async Task AFailingBadgeWrite_NeverCostsAReminder()
    {
        var reminderWorker = await SiteAsync();
        await TokenAsync(reminderWorker, badge: true, reminders: true);
        var place = await PropertyAsync(reminderWorker);
        await SeriesAsync(place, Today, [reminderWorker], startHour: 15.0);
        var unlinked = await SiteAsync(); // on no property: its total (0) is written when it is marked
        await TokenAsync(unlinked, badge: true);
        using var host = NewHost(interceptors: [new FailingBadgeWrites()]);
        using var planner = NewPlanner(host);

        _signals.MarkSite(unlinked);
        _signals.MarkSite(reminderWorker);
        await planner.RunPassAsync(CancellationToken.None);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.TaskNotifications.CountAsync(n => n.PropertyId == place.PropertyId), Is.EqualTo(1),
                "the pass plans the reminder although the badge write fails");
        }

        Assert.That(await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None), Is.True,
            "the plan settles: a badge failure is not a planning failure");
        Assert.That(await BadgeAsync(reminderWorker), Is.Null);
        Assert.That(await BadgeAsync(unlinked), Is.Null);
    }

    // ------------------------------------------------------------------ parity with the app

    [Test]
    public async Task TheCount_EqualsWhatTheAppCountsFromListEventsOfTodayAndListTaskTracker()
    {
        var worker = await SiteAsync();
        var teammate = await SiteAsync();
        await TokenAsync(worker, badge: true);
        await TokenAsync(teammate, badge: true);
        var first = await PropertyAsync(worker, teammate);
        var second = await PropertyAsync(worker);
        await SeriesAsync(first, Today, [worker]);
        await SeriesAsync(first, Today, [worker, teammate], startHour: 13.0);
        await SeriesAsync(first, Today.AddDays(1), [worker]);
        await OverdueAsync(first, Today.AddDays(-1), [worker]);
        var teamOnly = await OverdueAsync(first, Today.AddDays(-3), []);
        await AssignTeamAsync(teamOnly, teammate, worker);
        var teamToday = await SeriesAsync(first, Today, [], startHour: 10.0);
        await AssignTeamAsync(teamToday, teammate);
        await SeriesAsync(second, Today, [worker], startHour: 7.0);
        await OverdueAsync(second, Today.AddDays(-2), [worker]);
        await OverdueAsync(second, Today.AddDays(-1), [teammate]); // the teammate is not on this property

        // What the app counts (TaskListModel): open expired tracker rows + open rows of today, each key once.
        async Task<int> AppCountAsync(int site, params int[] properties)
        {
            var keys = new HashSet<(string Id, string Day)>();
            foreach (var propertyId in properties)
            {
                var service = EventsService(site);
                var tracker = await service.ListTaskTracker(new ListTaskTrackerRequest { PropertyId = propertyId },
                    Substitute.For<global::Grpc.Core.ServerCallContext>());
                foreach (var e in tracker.Events.Where(e => e.TaskIsExpired && !e.Completed)) keys.Add((e.Id, e.PlanDayKey));
                var today = await service.ListEvents(new ListEventsRequest
                {
                    PropertyId = propertyId.ToString(CultureInfo.InvariantCulture), FromDateKey = Key(Today),
                    ToDateKey = Key(Today)
                }, Substitute.For<global::Grpc.Core.ServerCallContext>());
                foreach (var e in today.Events.Where(e => e.PlanDayKey == Key(Today) && !e.Completed)) keys.Add((e.Id, e.PlanDayKey));
            }

            return keys.Count;
        }

        var appWorker = await AppCountAsync(worker, first.PropertyId, second.PropertyId);
        var appTeammate = await AppCountAsync(teammate, first.PropertyId);
        using var host = NewHost();
        using var planner = NewPlanner(host);
        await planner.PlanPropertyAsync(first.PropertyId, CancellationToken.None);
        await planner.PlanPropertyAsync(second.PropertyId, CancellationToken.None);

        Assert.Multiple(async () =>
        {
            Assert.That(appWorker, Is.EqualTo(6), "the scenario: 2 + 2 today, 1 + 1 overdue (one through the team)");
            Assert.That(appTeammate, Is.EqualTo(3), "the scenario: 2 today (one through the team), 1 overdue through the team");
            Assert.That(await CountAsync(worker), Is.EqualTo(appWorker));
            Assert.That(await CountAsync(teammate), Is.EqualTo(appTeammate));
        });
    }

    private EventsGrpcService EventsService(int site)
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(Task.FromResult(site));
        resolver.GetSiteLanguageIdAsync(Arg.Any<int?>()).Returns(Task.FromResult<int?>(_language.Id));
        var access = Substitute.For<IBackendConfigurationUserPropertyAccess>();
        access.HasAccessAsync(Arg.Any<int>(), Arg.Any<int>()).Returns(Task.FromResult(true));
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(_core));
        var bc = CreateFreshBackendConfigurationDbContext();
        var ip = new ItemsPlanningPnDbContext(new DbContextOptionsBuilder<ItemsPlanningPnDbContext>()
            .UseMySql(ConnectionStringFor("420_eform-angular-items-planning-plugin"),
                ServerVersion.AutoDetect(ConnectionStringFor("420_eform-angular-items-planning-plugin"))).Options);
        return new EventsGrpcService(NewCalendar(bc, ip), Substitute.For<IBackendConfigurationPropertiesService>(), access,
            resolver, coreHelper, bc, ip, Substitute.For<IEventDeployService>(),
            TestContextLogger<EventsGrpcService>.Instance);
    }

    // ------------------------------------------------------------------ the pass, the sweep and the gate

    [Test]
    public async Task WithOnlyBadgeInstalls_TheSweepOpensTheGate_AndThePassCountsTheWorker()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true, reminders: false);
        var place = await PropertyAsync(worker);
        await SeriesAsync(place, Today, [worker]);
        using var host = NewHost();
        using var planner = NewPlanner(host);

        await planner.SweepAsync(CancellationToken.None);
        Assert.That(_signals.AnyOptedIn, Is.True, "a badge install needs the change capture too");
        Assert.That(_signals.IsDirty(place.PropertyId), Is.True);

        await planner.RunPassAsync(CancellationToken.None);
        Assert.That(await CountAsync(worker), Is.EqualTo(1));
    }

    [Test]
    public async Task AChangeToATask_IsCaptured_AndTheNextPassCountsItAgain()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var place = await PropertyAsync(worker);
        var series = await SeriesAsync(place, Today, [worker]);
        await SeriesAsync(place, Today, [worker], startHour: 15.0);
        using var host = NewHost(connected: false);
        using var planner = NewPlanner(host);
        await planner.SweepAsync(CancellationToken.None);
        await planner.RunPassAsync(CancellationToken.None);
        Assert.That(await CountAsync(worker), Is.EqualTo(2));

        await host.InBackgroundAsync(async sp =>
        {
            var db = sp.GetRequiredService<BackendConfigurationPnDbContext>();
            var arp = await db.AreaRulePlannings.SingleAsync(a => a.Id == series.ArpId);
            arp.Status = false; // deactivated: off the worker's list
            await arp.Update(db);
        });

        Assert.That(_signals.IsDirty(place.PropertyId), Is.True, "no hub client, but a badge install: captured");
        await planner.RunPassAsync(CancellationToken.None);
        Assert.That(await CountAsync(worker), Is.EqualTo(1));
    }

    [Test]
    public async Task Counting_CreatesNoComplianceAndNoCase()
    {
        var worker = await SiteAsync();
        await TokenAsync(worker, badge: true);
        var place = await PropertyAsync(worker);
        // A daily series that started a week ago: a catch-up or eager deploy would create rows.
        var series = await SeriesAsync(place, Today.AddDays(-7), [worker]);
        await OverdueAsync(place, Today.AddDays(-1), [worker]);
        int Compliances() => BackendConfigurationPnDbContext!.Compliances.AsNoTracking().Count(c => c.PropertyId == place.PropertyId);
        int Cases() => ItemsPlanningPnDbContext!.PlanningCases.AsNoTracking().Count(c => c.PlanningId == series.PlanningId);
        var before = (Compliances(), Cases());
        using var host = NewHost();
        using var planner = NewPlanner(host);

        await planner.PlanPropertyAsync(place.PropertyId, CancellationToken.None);
        await host.Publisher.WhenIdleAsync();

        Assert.That(await CountAsync(worker), Is.GreaterThan(0));
        Assert.That((Compliances(), Cases()), Is.EqualTo(before));
        Assert.That(host.Notifier.Calls, Is.Empty, "the count is a read: no hint");
    }
}
