/*
The MIT License (MIT)

Copyright (c) 2007 - 2026 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.
*/

using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.NotificationLog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using TaskNotificationKinds = Microting.EformBackendConfigurationBase.Infrastructure.Const.TaskNotificationKinds;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Notification dashboard phase 2 (<see cref="NotificationLogService"/> send-log reads): NotificationDispatches with
/// their device failures, and SilentPushDailyCounts. The clock is fixed at 2026-12-09 12:00 UTC; the fixture empties
/// the send-log tables and TaskNotifications before each test.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class NotificationSendLogServiceTests : TestBaseSetup
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = Now.Date;

    private NotificationLogService _sut = null!;
    private IEFormCoreService _coreHelper = null!;
    private int _siteA;
    private int _siteB;
    private string _siteAName = "";
    private int _propertyX;

    [SetUp]
    public async Task SetUpSendLog()
    {
        var db = BackendConfigurationPnDbContext!;
        // Test data only: each test counts exactly what it seeded.
        await db.NotificationDispatchDeviceFailures.ExecuteDeleteAsync();
        await db.NotificationDispatches.ExecuteDeleteAsync();
        await db.SilentPushDailyCounts.ExecuteDeleteAsync();
        await db.TaskNotifications.ExecuteDeleteAsync();

        var core = await GetCore();
        _coreHelper = Substitute.For<IEFormCoreService>();
        _coreHelper.GetCore().Returns(Task.FromResult(core));
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(c => c.Arg<string>());
        _sut = new NotificationLogService(db, _coreHelper, localization, new FakeTimeProvider(Now),
            TestContextLogger<NotificationLogService>.Instance);

        (_siteA, _siteAName) = await SeedSdkSite("Mette Kjær Jensen");
        (_siteB, _) = await SeedSdkSite("Søren Brandt");
        _propertyX = await SeedProperty("Grønhøj");
    }

    // ---------------------------------------------------------------- index

    [Test]
    public async Task SendLog_FiltersByKindSiteAndOutcome()
    {
        var allOk = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(6), 2, 2, 0);
        var partial = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(7), 3, 2, 1);
        var allFailed = await AddDispatch(_siteB, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(8), 1, 0, 1,
            errorCode: "unregistered");
        var noDevices = await AddDispatch(_siteB, NotificationDispatchKind.TaskReminderWithdraw, Today.AddHours(9), 0, 0, 0);

        var all = await SendLog(new NotificationSendLogRequestModel());
        Assert.That(all.Total, Is.EqualTo(4));
        Assert.That(all.Rows.ToDictionary(r => r.Id, r => r.Outcome), Is.EquivalentTo(
            new Dictionary<long, NotificationDispatchOutcome>
            {
                [allOk] = NotificationDispatchOutcome.AllAccepted,
                [partial] = NotificationDispatchOutcome.Partial,
                [allFailed] = NotificationDispatchOutcome.AllFailed,
                [noDevices] = NotificationDispatchOutcome.NoDevices
            }));

        foreach (var (outcome, id) in new[]
                 {
                     (NotificationDispatchOutcome.AllAccepted, allOk), (NotificationDispatchOutcome.Partial, partial),
                     (NotificationDispatchOutcome.AllFailed, allFailed),
                     (NotificationDispatchOutcome.NoDevices, noDevices)
                 })
        {
            Assert.That((await SendLog(new NotificationSendLogRequestModel { Outcomes = [outcome] })).Rows
                .Select(r => r.Id), Is.EqualTo(new[] { id }), $"outcome {outcome} in SQL");
        }

        Assert.That((await SendLog(new NotificationSendLogRequestModel
            {
                Outcomes = [NotificationDispatchOutcome.Partial, NotificationDispatchOutcome.AllFailed]
            })).Rows.Select(r => r.Id), Is.EquivalentTo(new[] { partial, allFailed }));
        Assert.That((await SendLog(new NotificationSendLogRequestModel
            {
                Kinds = [NotificationDispatchKind.TaskReminder]
            })).Rows.Select(r => r.Id), Is.EquivalentTo(new[] { allOk, partial }));
        Assert.That((await SendLog(new NotificationSendLogRequestModel { SdkSiteIds = [_siteB] })).Rows
            .Select(r => r.Id), Is.EquivalentTo(new[] { allFailed, noDevices }));

        var failed = all.Rows.Single(r => r.Id == allFailed);
        Assert.That((failed.Kind, failed.AppId, failed.ErrorCode, failed.DeviceCount, failed.FailureCount),
            Is.EqualTo((NotificationDispatchKind.TailBiteOutbreak, "eform", "unregistered", 1, 1)));
    }

    [Test]
    public async Task SendLog_TakesTheTitleFromTheReminder_AndNullOnceItIsPurged()
    {
        var reminder = await AddReminder(_siteA, "Vask foderkrybber, stald 3");
        var withTitle = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(6), 1, 1, 0,
            taskNotificationId: reminder);
        var purgedLongAgo = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(5), 1, 1, 0,
            taskNotificationId: reminder + 10_000);
        var noReminder = await AddDispatch(_siteA, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(4), 1, 1, 0);

        var rows = (await SendLog(new NotificationSendLogRequestModel())).Rows.ToDictionary(r => r.Id);
        Assert.That(rows[withTitle].Title, Is.EqualTo("Vask foderkrybber, stald 3"));
        Assert.That(rows[withTitle].TaskNotificationId, Is.EqualTo(reminder));
        Assert.That(rows[purgedLongAgo].Title, Is.Null, "left join: the dispatch stays when its reminder is gone");
        Assert.That(rows[noReminder].Title, Is.Null);
        Assert.That(rows, Has.Count.EqualTo(3));

        // The 30-day purge deletes the reminder; the dispatch row (kept a year) is still listed, without a title.
        await BackendConfigurationPnDbContext!.TaskNotifications.Where(n => n.Id == reminder).ExecuteDeleteAsync();
        var after = (await SendLog(new NotificationSendLogRequestModel())).Rows.Single(r => r.Id == withTitle);
        Assert.That((after.Title, after.TaskNotificationId), Is.EqualTo(((string?)null, (long?)reminder)));
    }

    [Test]
    public async Task SendLog_DefaultsToTheLast14CopenhagenDays_AndNeverReachesPast366Days()
    {
        // Copenhagen is UTC+1 in December: its 26 November starts at 25 November 23:00 UTC.
        var firstLocalMidnight = Today.AddDays(-13).AddHours(-1);
        var inside = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, firstLocalMidnight, 1, 1, 0);
        var before = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, firstLocalMidnight.AddMinutes(-1),
            1, 1, 0);
        var lastYear = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Now.AddDays(-364), 1, 1, 0);
        var tooOld = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Now.AddDays(-367), 1, 1, 0);

        Assert.That((await SendLog(new NotificationSendLogRequestModel())).Rows.Select(r => r.Id),
            Is.EqualTo(new[] { inside }));
        Assert.That((await SendLog(new NotificationSendLogRequestModel { TimeZone = "UTC" })).Rows, Is.Empty,
            "a UTC viewer's period starts at UTC midnight");
        Assert.That((await SendLog(new NotificationSendLogRequestModel { FromUtc = Now.AddDays(-365) })).Rows
            .Select(r => r.Id), Is.EqualTo(new[] { inside, before, lastYear }));
        Assert.That((await SendLog(new NotificationSendLogRequestModel { FromUtc = Now.AddYears(-5) })).Rows
            .Select(r => r.Id), Does.Not.Contain(tooOld), "capped at 366 days, the retention");
        Assert.That((await SendLog(new NotificationSendLogRequestModel
            {
                FromUtc = Now.AddDays(-365), ToUtc = firstLocalMidnight
            })).Rows.Select(r => r.Id), Is.EqualTo(new[] { before, lastYear }), "ToUtc is exclusive");
    }

    [Test]
    public async Task SendLog_PagesNewestFirst_ResolvesNames_AndMarksTimesAsUtc()
    {
        var ids = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(i), 1, 1, 0,
                propertyId: _propertyX, plannedStart: Today.AddHours(i).AddMinutes(15)));
        }

        var page = await SendLog(new NotificationSendLogRequestModel { Offset = 1, PageSize = 2 });
        Assert.That(page.Total, Is.EqualTo(5));
        Assert.That(page.Rows.Select(r => r.Id), Is.EqualTo(new[] { ids[3], ids[2] }), "newest first by default");
        Assert.That((await SendLog(new NotificationSendLogRequestModel { IsSortDsc = false, PageSize = 1 })).Rows
            .Single().Id, Is.EqualTo(ids[0]));
        Assert.That((await SendLog(new NotificationSendLogRequestModel { PageSize = 0, Offset = -3 })).Rows,
            Has.Count.EqualTo(1), "page size clamped to at least 1, offset to 0");

        var row = page.Rows[0];
        Assert.That((row.WorkerName, row.PropertyName), Is.EqualTo((_siteAName, "Grønhøj")));
        Assert.That(new[] { row.DispatchedAtUtc, row.PlannedStartUtc!.Value }.Select(t => t.Kind),
            Is.All.EqualTo(DateTimeKind.Utc));

        await AddDispatch(987_654, NotificationDispatchKind.TaskReminder, Today.AddHours(10), 1, 1, 0);
        var gone = (await SendLog(new NotificationSendLogRequestModel { SdkSiteIds = [987_654] })).Rows.Single();
        Assert.That((gone.WorkerName, gone.PropertyName), Is.EqualTo(((string?)null, (string?)null)));
    }

    // --------------------------------------------------------------- detail

    [Test]
    public async Task SendLogDetail_ListsFailedAndPrunedDevices_AndCountsTheUnanswered()
    {
        var id = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(6), 5, 1, 4,
            prunedCount: 1, errorCode: "unregistered", failures:
            [
                Failure(11, "unregistered", pruned: true, model: "SM-A536B"),
                Failure(12, "quota-exceeded", model: "iPhone 13 mini", platform: "ios")
            ]);
        await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(7), 1, 0, 1,
            failures: [Failure(99, "other")]);

        var result = await _sut.SendLogDetail(id);

        Assert.That(result.Success, Is.True, result.Message);
        var detail = result.Model;
        Assert.That(detail.Failures.Select(f => (f.DeviceTokenId, f.ErrorCode, f.Pruned, f.DeviceModel)),
            Is.EqualTo(new[] { (11, "unregistered", true, "SM-A536B"), (12, "quota-exceeded", false, "iPhone 13 mini") }));
        var ios = detail.Failures[1];
        Assert.That((ios.Platform, ios.OsVersion, ios.AppVersion), Is.EqualTo(("ios", "OS 1", "3.18.2")));
        Assert.That(detail.UnansweredCount, Is.EqualTo(2), "4 failed, 2 with a device row");
        Assert.That(JsonSerializer.Serialize(result), Does.Not.Contain("FcmToken"));
    }

    [Test]
    public async Task SendLogDetail_APruneOnlyRowIsNotAFailure_AndAnUnknownIdIsRefused()
    {
        var id = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(6), 2, 2, 0,
            prunedCount: 1, failures: [Failure(5, "pruned", pruned: true)]);

        Assert.That((await _sut.SendLogDetail(id)).Model.UnansweredCount, Is.Zero);

        var missing = await _sut.SendLogDetail(id + 1000);
        Assert.That(missing.Success, Is.False);
        Assert.That(missing.Message, Is.EqualTo("NotificationDispatchNotFound"));
    }

    // ------------------------------------------------ reminder rows (overview table)

    [Test]
    public async Task Index_GivesEachReminderItsSends_WithDeviceLines_OldestFirst()
    {
        var reminder = await AddReminder(_siteA, "Aflæs vandmåler");
        var other = await AddReminder(_siteA, "Another reminder", areaRulePlanningId: 2);
        var withdraw = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminderWithdraw, Today.AddHours(7), 1, 1,
            0, taskNotificationId: reminder);
        var send = await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(6), 3, 1, 2,
            prunedCount: 1, errorCode: "unregistered", taskNotificationId: reminder, failures:
            [
                Failure(11, "unregistered", pruned: true, model: "SM-A536B"),
            ]);
        await AddDispatch(_siteA, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(6), 1, 1, 0);

        var rows = await Index();

        // The outbreak alert is a row of its own now; its id may equal a reminder's.
        var reminderRows = rows.Where(r => r.Kind == NotificationDispatchKind.TaskReminder).ToList();
        var row = reminderRows.Single(r => r.Id == reminder);
        Assert.That(row.Kind, Is.EqualTo(NotificationDispatchKind.TaskReminder));
        Assert.That(row.Dispatches.Select(d => (d.Id, d.Kind)), Is.EqualTo(new[]
        {
            (send, NotificationDispatchKind.TaskReminder), (withdraw, NotificationDispatchKind.TaskReminderWithdraw)
        }));
        var first = row.Dispatches[0];
        Assert.That((first.DeviceCount, first.SuccessCount, first.FailureCount, first.PrunedCount, first.ErrorCode),
            Is.EqualTo((3, 1, 2, 1, "unregistered")));
        Assert.That(first.Outcome, Is.EqualTo(NotificationDispatchOutcome.Partial));
        Assert.That(first.Failures.Select(f => (f.DeviceTokenId, f.DeviceModel, f.Pruned)),
            Is.EqualTo(new[] { (11, "SM-A536B", true) }));
        Assert.That(first.UnansweredCount, Is.EqualTo(1), "2 failed, 1 with a device row");
        Assert.That(first.DispatchedAtUtc.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(row.TargetDeviceCount, Is.Null, "a sent reminder has no target count");
        Assert.That(reminderRows.Single(r => r.Id == other).Dispatches, Is.Empty,
            "no send logged: an empty list, no error");
    }

    [Test]
    public async Task Index_CountsTheDevicesAWaitingReminderWouldGoTo()
    {
        var waiting = await AddReminder(_siteA, "Waiting", TaskNotificationState.Pending);
        var lonely = await AddReminder(_siteB, "No device", TaskNotificationState.Pending);
        var sent = await AddReminder(_siteA, "Sent", areaRulePlanningId: 2);
        await AddDevice(_siteA, "a1", "token-1");
        await AddDevice(_siteA, "a2", "token-2");
        await AddDevice(_siteA, "a3", null);
        await AddDevice(_siteA, "a4", "token-4", taskReminders: false);
        await AddDevice(_siteA, "a5", "token-5", appId: "halebid");
        await AddDevice(_siteA, "a6", "token-6", removed: true);

        var rows = (await Index()).ToDictionary(r => r.Id);

        Assert.That(rows[waiting].TargetDeviceCount, Is.EqualTo(2));
        Assert.That(rows[lonely].TargetDeviceCount, Is.Zero);
        Assert.That(rows[sent].TargetDeviceCount, Is.Null);
        Assert.That(JsonSerializer.Serialize(rows.Values), Does.Not.Contain("token-"));
    }

    // ---------------------------------------------------------------- silent

    [Test]
    public async Task SilentSummary_SumsPerDay_FiltersByWorker_AndFillsGaps()
    {
        var today = DateOnly.FromDateTime(Today);
        await AddSilent(today, _siteA, dispatches: 5, devices: 6, accepted: 5, failed: 1, pruned: 1);
        await AddSilent(today, _siteB, dispatches: 2, devices: 2, accepted: 2, failed: 0, pruned: 0);
        await AddSilent(today, _siteB, dispatches: 1, devices: 1, accepted: 1, failed: 0, pruned: 0, appId: "halebid");
        await AddSilent(today.AddDays(-2), _siteA, dispatches: 3, devices: 3, accepted: 0, failed: 3, pruned: 0);
        await AddSilent(today.AddDays(-20), _siteA, dispatches: 9, devices: 9, accepted: 9, failed: 0, pruned: 0);

        var summary = await Silent(new NotificationSendLogRequestModel());

        Assert.That((summary.Dispatches, summary.Devices, summary.Accepted, summary.Failed, summary.Pruned),
            Is.EqualTo((11, 12, 8, 4, 1)), "the 20-day-old row is outside the 14-day default");
        Assert.That(summary.Days, Has.Count.EqualTo(14));
        Assert.That((summary.Days.First().Day, summary.Days.Last().Day), Is.EqualTo(("2026-11-26", "2026-12-09")));
        var byDay = summary.Days.ToDictionary(d => d.Day);
        Assert.That((byDay["2026-12-09"].Dispatches, byDay["2026-12-09"].Accepted, byDay["2026-12-09"].Failed),
            Is.EqualTo((8, 8, 1)));
        Assert.That((byDay["2026-12-07"].Dispatches, byDay["2026-12-07"].Failed), Is.EqualTo((3, 3)));
        Assert.That(byDay["2026-12-08"].Dispatches, Is.Zero, "gaps are zeros");

        var siteB = await Silent(new NotificationSendLogRequestModel { SdkSiteIds = [_siteB] });
        Assert.That((siteB.Dispatches, siteB.Failed), Is.EqualTo((3, 0)));

        var year = await Silent(new NotificationSendLogRequestModel { FromUtc = Now.AddYears(-3) });
        Assert.That(year.Days, Has.Count.EqualTo(NotificationLogService.MaxSendLogDays), "capped at the retention");
        Assert.That(year.Dispatches, Is.EqualTo(20));
    }

    // --------------------------------------------------------- filter options

    [Test]
    public async Task SendLogFilterOptions_ListsTheWorkersInTheSendLog()
    {
        await AddDispatch(_siteB, NotificationDispatchKind.TailBiteOutbreak, Today, 1, 1, 0);
        await AddSilent(DateOnly.FromDateTime(Today), _siteA, 1, 1, 1, 0, 0);
        await AddReminder(987_654, "Not in the send log");
        await AddSilent(DateOnly.FromDateTime(Today).AddDays(-400), 876_543, 1, 1, 1, 0, 0);

        var options = (await _sut.SendLogFilterOptions()).Model;

        Assert.That(options.Workers.Select(w => w.Id), Is.EquivalentTo(new int?[] { _siteA, _siteB }),
            "silent counts older than 366 days are not listed");
        Assert.That(options.Workers.Single(w => w.Id == _siteA).Name, Is.EqualTo(_siteAName));
    }

    // --------------------------------------------------------------- errors

    [Test]
    public async Task AFailure_IsReturnedAsAnUnsuccessfulResult_WithTheLocalizedMessage()
    {
        await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today, 1, 1, 0);
        _coreHelper.GetCore().Returns<Task<eFormCore.Core>>(_ => throw new InvalidOperationException("sdk down"));

        var result = await _sut.SendLog(new NotificationSendLogRequestModel());

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.StartWith("ErrorWhileReadingNotificationLog").And.Contain("sdk down"));
    }

    // -------------------------------------------------------------- helpers

    private async Task<NotificationSendLogListModel> SendLog(NotificationSendLogRequestModel request)
    {
        var result = await _sut.SendLog(request);
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<NotificationSilentSummaryModel> Silent(NotificationSendLogRequestModel request)
    {
        var result = await _sut.SilentSummary(request);
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private static NotificationDispatchDeviceFailure Failure(int tokenId, string code, bool pruned = false,
        string model = "Pixel 8", string platform = "android") => new()
    {
        DeviceTokenId = tokenId, ErrorCode = code, Pruned = pruned, DeviceModel = model, Platform = platform,
        OsVersion = "OS 1", AppVersion = "3.18.2"
    };

    private async Task<long> AddDispatch(int site, NotificationDispatchKind kind, DateTime at, int devices,
        int accepted, int failed, int prunedCount = 0, string? errorCode = null, long? taskNotificationId = null,
        int? propertyId = null, DateTime? plannedStart = null, List<NotificationDispatchDeviceFailure>? failures = null)
    {
        var db = BackendConfigurationPnDbContext!;
        var dispatch = new NotificationDispatch
        {
            DispatchedAtUtc = at,
            Kind = kind,
            Sender = NotificationSender.PluginHost,
            AppId = "eform",
            SdkSiteId = site,
            TaskNotificationId = taskNotificationId,
            PropertyId = propertyId,
            PlannedStartUtc = plannedStart,
            DeviceCount = devices,
            SuccessCount = accepted,
            FailureCount = failed,
            PrunedCount = prunedCount,
            ErrorCode = errorCode,
            DeviceFailures = failures ?? []
        };
        db.NotificationDispatches.Add(dispatch);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return dispatch.Id;
    }

    private async Task AddSilent(DateOnly day, int site, int dispatches, int devices, int accepted, int failed,
        int pruned, string appId = "eform")
    {
        var db = BackendConfigurationPnDbContext!;
        db.SilentPushDailyCounts.Add(new SilentPushDailyCount
        {
            DayUtc = day, SdkSiteId = site, Kind = NotificationDispatchKind.CalendarChangeSilent, AppId = appId,
            DispatchCount = dispatches, DeviceCount = devices, SuccessCount = accepted, FailureCount = failed,
            PrunedCount = pruned, UpdatedAtUtc = Now
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private async Task<List<NotificationLogRowModel>> Index()
    {
        var result = await _sut.Index(new NotificationLogRequestModel { FromUtc = Today.AddDays(-1) });
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model.Rows;
    }

    private async Task AddDevice(int site, string installationId, string? fcmToken, bool taskReminders = true,
        string appId = "eform", bool removed = false)
    {
        var db = BackendConfigurationPnDbContext!;
        var device = new DeviceToken
        {
            AppId = appId, InstallationId = $"{installationId}-{Guid.NewGuid():N}", SdkSiteId = site, FcmToken = fcmToken,
            Platform = "android", DeviceModel = "Pixel 8", OsVersion = "Android 14", AppVersion = "3.18.2",
            TaskReminders = taskReminders
        };
        await device.Create(db);
        if (removed)
        {
            await device.Delete(db);
        }

        db.ChangeTracker.Clear();
    }

    private async Task<long> AddReminder(int site, string title, TaskNotificationState state = TaskNotificationState.Sent,
        int areaRulePlanningId = 1)
    {
        var db = BackendConfigurationPnDbContext!;
        var reminder = new TaskNotification
        {
            SdkSiteId = site, PropertyId = _propertyX, AreaRulePlanningId = areaRulePlanningId, PlanDayKey = "2026-12-09",
            Kind = TaskNotificationKinds.TaskDue, PlannedStartUtc = Today.AddHours(7), SendAtUtc = Today.AddHours(6),
            NextAttemptAtUtc = Today.AddHours(6), Title = title, Body = "Starter kl. 07:00",
            State = state, SentAtUtc = state == TaskNotificationState.Sent ? Today.AddHours(6) : null, CreatedAtUtc = Today.AddDays(-1),
            UpdatedAtUtc = Today.AddHours(6)
        };
        db.TaskNotifications.Add(reminder);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return reminder.Id;
    }

    private async Task<(int Id, string Name)> SeedSdkSite(string name)
    {
        var language = await MicrotingDbContext!.Languages.FirstAsync();
        var site = new Site
        {
            Name = $"{name} {Guid.NewGuid():N}", MicrotingUid = null, LanguageId = language.Id,
            WorkflowState = Constants.WorkflowStates.Created, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        await MicrotingDbContext.Sites.AddAsync(site);
        await MicrotingDbContext.SaveChangesAsync();
        return (site.Id, site.Name);
    }

    private async Task<int> SeedProperty(string name)
    {
        var property = new Property
        {
            Name = name, ItemPlanningTagId = 0, WorkflowState = Constants.WorkflowStates.Created,
            CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await property.Create(BackendConfigurationPnDbContext!);
        return property.Id;
    }
}
