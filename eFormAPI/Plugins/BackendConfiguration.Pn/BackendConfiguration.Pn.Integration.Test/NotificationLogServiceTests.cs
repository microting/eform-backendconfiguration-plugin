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

using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.NotificationLog;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using TaskNotificationKinds = Microting.EformBackendConfigurationBase.Infrastructure.Const.TaskNotificationKinds;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Notification dashboard phase 1 (<see cref="NotificationLogService"/>): the read-only view over the TaskNotifications
/// outbox and the eForm app's DeviceTokens. The clock is fixed at 2026-12-09 12:00 UTC. The fixture empties both
/// tables before each test, so every count is exactly what the test seeded.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class NotificationLogServiceTests : TestBaseSetup
{
    private const string ServiceAccountKey = "BackendConfigurationSettings:EformFirebaseServiceAccountJson";
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = Now.Date;

    private NotificationLogService _sut = null!;
    private IEFormCoreService _coreHelper = null!;
    private int _siteA;
    private int _siteB;
    private string _siteAName = "";
    private string _siteBName = "";
    private int _propertyX;
    private int _propertyY;
    private int _nextPlanningId = 1;

    [SetUp]
    public async Task SetUpNotificationLog()
    {
        var db = BackendConfigurationPnDbContext!;
        // Test data only: both tables are emptied so each test counts exactly what it seeded.
        await db.TaskNotifications.ExecuteDeleteAsync();
        await db.DeviceTokens.ExecuteDeleteAsync();
        await SetServiceAccount("");

        var core = await GetCore();
        _coreHelper = Substitute.For<IEFormCoreService>();
        _coreHelper.GetCore().Returns(Task.FromResult(core));
        var localization = Substitute.For<IBackendConfigurationLocalizationService>();
        localization.GetString(Arg.Any<string>()).Returns(c => c.Arg<string>());
        _sut = new NotificationLogService(db, _coreHelper, localization, new FakeTimeProvider(Now),
            TestContextLogger<NotificationLogService>.Instance);

        (_siteA, _siteAName) = await SeedSdkSite("Mette Kjær Jensen");
        (_siteB, _siteBName) = await SeedSdkSite("Søren Brandt");
        _propertyX = await SeedProperty("Grønhøj");
        _propertyY = await SeedProperty("Lindegården");
    }

    // ---------------------------------------------------------------- index

    [Test]
    public async Task Index_FiltersBySiteStatePropertyAndTitle()
    {
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddHours(6), sentAt: Today.AddHours(6),
            title: "Vask foderkrybber, stald 3");
        await AddRow(_siteA, _propertyY, TaskNotificationState.Failed, Today.AddHours(7), title: "Aflæs vandmåler",
            lastError: "CREDENTIAL_MISSING", attempts: 5);
        await AddRow(_siteB, _propertyX, TaskNotificationState.Pending, Today.AddHours(8), title: "Klargør farestald");

        Assert.That((await Index(new NotificationLogRequestModel())).Total, Is.EqualTo(3));
        Assert.That((await Index(new NotificationLogRequestModel { SdkSiteIds = [_siteA] })).Rows
            .Select(r => r.SdkSiteId), Is.EqualTo(new[] { _siteA, _siteA }));
        Assert.That((await Index(new NotificationLogRequestModel { PropertyIds = [_propertyY] })).Rows
            .Select(r => r.Title), Is.EqualTo(new[] { "Aflæs vandmåler" }));
        Assert.That((await Index(new NotificationLogRequestModel
            {
                States = [TaskNotificationState.Failed, TaskNotificationState.Pending]
            })).Rows.Select(r => r.State),
            Is.EquivalentTo(new[] { TaskNotificationState.Failed, TaskNotificationState.Pending }));
        Assert.That((await Index(new NotificationLogRequestModel { SearchText = "  FODERKRYBBER " })).Rows
            .Select(r => r.Title), Is.EqualTo(new[] { "Vask foderkrybber, stald 3" }), "title contains, any case");

        var failed = (await Index(new NotificationLogRequestModel { States = [TaskNotificationState.Failed] }))
            .Rows.Single();
        Assert.That((failed.LastError, failed.Attempts), Is.EqualTo(("CREDENTIAL_MISSING", 5)));
    }

    [Test]
    public async Task Index_DefaultsToTheLast14CopenhagenDays_AndAnExplicitRangeIsHalfOpen()
    {
        // Copenhagen is UTC+1 in December: its 26 November starts at 25 November 23:00 UTC.
        var firstLocalMidnight = Today.AddDays(-13).AddHours(-1);
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, firstLocalMidnight, sentAt: firstLocalMidnight);
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, firstLocalMidnight.AddHours(-1),
            sentAt: firstLocalMidnight.AddHours(-1));
        await AddRow(_siteA, _propertyX, TaskNotificationState.Pending, Today.AddDays(1));

        var byDefault = await Index(new NotificationLogRequestModel());
        Assert.That(byDefault.Rows.Select(r => r.SendAtUtc),
            Is.EquivalentTo(new[] { firstLocalMidnight, Today.AddDays(1) }),
            "from local midnight 13 days ago, and open-ended: tomorrow's pending reminder is listed");

        var utc = await Index(new NotificationLogRequestModel { TimeZone = "UTC" });
        Assert.That(utc.Rows.Select(r => r.SendAtUtc), Is.EquivalentTo(new[] { Today.AddDays(1) }),
            "a UTC viewer's period starts at UTC midnight");

        var ranged = await Index(new NotificationLogRequestModel
        {
            FromUtc = Today.AddDays(-14), ToUtc = firstLocalMidnight
        });
        Assert.That(ranged.Rows.Select(r => r.SendAtUtc), Is.EqualTo(new[] { firstLocalMidnight.AddHours(-1) }),
            "ToUtc is exclusive");
    }

    [Test]
    public async Task Index_PagesAndSorts_AndCountsTheWholeFilter()
    {
        for (var i = 0; i < 7; i++)
        {
            await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddHours(i), sentAt: Today.AddHours(i),
                attempts: 7 - i);
        }

        var page = await Index(new NotificationLogRequestModel { Offset = 2, PageSize = 3 });
        Assert.That(page.Total, Is.EqualTo(7));
        Assert.That(page.Rows.Select(r => r.SendAtUtc),
            Is.EqualTo(new[] { Today.AddHours(4), Today.AddHours(3), Today.AddHours(2) }), "newest first by default");

        var byAttempts = await Index(new NotificationLogRequestModel
        {
            Sort = NotificationLogSortColumns.Attempts, IsSortDsc = false, PageSize = 2
        });
        Assert.That(byAttempts.Rows.Select(r => r.Attempts), Is.EqualTo(new[] { 1, 2 }));

        var unknownSort = await Index(new NotificationLogRequestModel { Sort = "fcmToken; drop table", PageSize = 1 });
        Assert.That(unknownSort.Rows.Single().SendAtUtc, Is.EqualTo(Today.AddHours(6)),
            "an unknown column falls back to sendAtUtc");

        var clamped = await Index(new NotificationLogRequestModel { PageSize = 0, Offset = -5 });
        Assert.That(clamped.Rows, Has.Count.EqualTo(1), "page size is clamped to at least 1, offset to 0");
    }

    [Test]
    public async Task Index_ResolvesWorkerAndPropertyNames_AndMarksEveryTimeAsUtc()
    {
        await AddRow(_siteA, _propertyX, TaskNotificationState.Withdrawn, Today.AddHours(6),
            sentAt: Today.AddHours(6).AddSeconds(3), withdrawnAt: Today.AddHours(7));
        await AddRow(987_654, _propertyX, TaskNotificationState.Pending, Today.AddHours(9));

        var rows = (await Index(new NotificationLogRequestModel())).Rows;
        var known = rows.Single(r => r.SdkSiteId == _siteA);
        Assert.That(known.WorkerName, Is.EqualTo(_siteAName));
        Assert.That(known.PropertyName, Is.EqualTo("Grønhøj"));
        Assert.That(new[] { known.SendAtUtc, known.PlannedStartUtc, known.CreatedAtUtc, known.UpdatedAtUtc,
                known.SentAtUtc!.Value, known.WithdrawnAtUtc!.Value }.Select(t => t.Kind),
            Is.All.EqualTo(DateTimeKind.Utc), "so the JSON carries a Z and the browser converts to local time");
        Assert.That(rows.Single(r => r.SdkSiteId == 987_654).WorkerName, Is.Null, "a site that no longer exists");
    }

    // -------------------------------------------------------------- summary

    [Test]
    public async Task Summary_CountsAndTheAcceptedRate()
    {
        // Accepted: sent today, sent and later withdrawn, and a sent reminder whose withdraw failed.
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddHours(6), sentAt: Today.AddHours(6));
        await AddRow(_siteA, _propertyX, TaskNotificationState.Withdrawn, Today.AddDays(-1).AddHours(6),
            sentAt: Today.AddDays(-1).AddHours(6), withdrawnAt: Today.AddDays(-1).AddHours(7));
        await AddRow(_siteB, _propertyX, TaskNotificationState.Failed, Today.AddDays(-2).AddHours(6),
            sentAt: Today.AddDays(-2).AddHours(6), updatedAt: Today.AddDays(-2).AddHours(8));
        // Not accepted: failed today, failed two days ago, expired yesterday.
        await AddRow(_siteA, _propertyX, TaskNotificationState.Failed, Today.AddHours(5), updatedAt: Today.AddHours(5),
            lastError: "CREDENTIAL_MISSING");
        await AddRow(_siteB, _propertyY, TaskNotificationState.Failed, Today.AddDays(-2).AddHours(5),
            updatedAt: Today.AddDays(-2).AddHours(5));
        await AddRow(_siteB, _propertyY, TaskNotificationState.Expired, Today.AddDays(-1).AddHours(5),
            updatedAt: Today.AddDays(-1).AddHours(6));
        // Undecided: the queue, and a cancelled reminder.
        await AddRow(_siteA, _propertyX, TaskNotificationState.Pending, Today.AddHours(13));
        await AddRow(_siteB, _propertyX, TaskNotificationState.Sending, Today.AddHours(11));
        await AddRow(_siteB, _propertyX, TaskNotificationState.Cancelled, Today.AddHours(10));
        // Outside the default range, but sent within the last 7×24 hours of "now"? No: 20 days ago.
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddDays(-20), sentAt: Today.AddDays(-20));

        var summary = await Summary(new NotificationLogRequestModel());

        Assert.That(summary.SentToday, Is.EqualTo(1));
        Assert.That(summary.SentLast7Days, Is.EqualTo(3));
        Assert.That(summary.AcceptedInRange, Is.EqualTo(3));
        Assert.That(summary.FailedInRange, Is.EqualTo(2), "the failed withdraw was accepted, not failed");
        Assert.That(summary.ExpiredInRange, Is.EqualTo(1));
        Assert.That(summary.AcceptedRate, Is.EqualTo(3.0 / 6).Within(1e-9));
        Assert.That(summary.FailedToday, Is.EqualTo(1));
        Assert.That(summary.PendingNow, Is.EqualTo(2));

        Assert.That(summary.DecidedInRange, Is.EqualTo(6));

        Assert.That(summary.Days, Has.Count.EqualTo(14));
        Assert.That(summary.Days.First().Day, Is.EqualTo("2026-11-26"));
        Assert.That(summary.Days.Last().Day, Is.EqualTo("2026-12-09"));
        var day = summary.Days.ToDictionary(d => d.Day);
        Assert.That((day["2026-12-09"].Sent, day["2026-12-09"].Failed, day["2026-12-09"].Expired), Is.EqualTo((1, 1, 0)));
        Assert.That((day["2026-12-08"].Sent, day["2026-12-08"].Failed, day["2026-12-08"].Expired), Is.EqualTo((1, 0, 1)));
        Assert.That((day["2026-12-07"].Sent, day["2026-12-07"].Failed), Is.EqualTo((1, 1)));
        Assert.That(summary.Days.Take(11).Sum(d => d.Sent + d.Failed + d.Expired), Is.Zero, "gaps are filled with zeros");
    }

    [Test]
    public async Task Summary_TodayIsTheViewersDay_AndHasNoRateWhenNothingWasDecided()
    {
        // 23:30 UTC on 8 December is 00:30 on 9 December in Copenhagen.
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddHours(-0.5),
            sentAt: Today.AddHours(-0.5));
        await AddRow(_siteB, _propertyX, TaskNotificationState.Pending, Today.AddHours(13));

        Assert.That((await Summary(new NotificationLogRequestModel())).SentToday, Is.EqualTo(1),
            "no zone given: Europe/Copenhagen");
        Assert.That((await Summary(new NotificationLogRequestModel { TimeZone = "Europe/Copenhagen" })).SentToday,
            Is.EqualTo(1));
        Assert.That((await Summary(new NotificationLogRequestModel { TimeZone = "Mars/Olympus_Mons" })).SentToday,
            Is.EqualTo(1), "an unknown zone falls back to Europe/Copenhagen");
        Assert.That((await Summary(new NotificationLogRequestModel { TimeZone = "UTC" })).SentToday, Is.Zero,
            "for a UTC viewer it was yesterday");

        var siteB = await Summary(new NotificationLogRequestModel { SdkSiteIds = [_siteB] });
        Assert.That((siteB.SentLast7Days, siteB.PendingNow, siteB.AcceptedInRange, siteB.DecidedInRange),
            Is.EqualTo((0, 1, 0, 0)));
        Assert.That(siteB.AcceptedRate, Is.Null);
    }

    /// <summary>The day series buckets by the viewer's day: a winter 23:30 UTC row is on the next Copenhagen day.</summary>
    [Test]
    public async Task Summary_DayBoundary_FollowsTheViewersZone_InWinterAndSummer()
    {
        var winter = Today.AddDays(-2).AddHours(-0.5); // 6 Dec 23:30 UTC = 7 Dec 00:30 CET
        await AddRow(_siteA, _propertyX, TaskNotificationState.Failed, winter);

        var copenhagen = (await Summary(new NotificationLogRequestModel())).Days.ToDictionary(d => d.Day);
        Assert.That((copenhagen["2026-12-06"].Failed, copenhagen["2026-12-07"].Failed), Is.EqualTo((0, 1)));
        var utc = (await Summary(new NotificationLogRequestModel { TimeZone = "UTC" })).Days.ToDictionary(d => d.Day);
        Assert.That((utc["2026-12-06"].Failed, utc["2026-12-07"].Failed), Is.EqualTo((1, 0)));

        // Summer time: 14 Jul 22:30 UTC = 15 Jul 00:30 CEST (UTC+2); 21:30 UTC is still 14 Jul.
        var summer = new DateTime(2026, 7, 14, 22, 30, 0, DateTimeKind.Utc);
        await AddRow(_siteA, _propertyX, TaskNotificationState.Expired, summer);
        await AddRow(_siteA, _propertyX, TaskNotificationState.Expired, summer.AddHours(-1));
        var july = (await Summary(new NotificationLogRequestModel
        {
            FromUtc = new DateTime(2026, 7, 13, 22, 0, 0, DateTimeKind.Utc),
            ToUtc = new DateTime(2026, 7, 15, 22, 0, 0, DateTimeKind.Utc)
        })).Days;
        Assert.That(july.Select(d => (d.Day, d.Expired)),
            Is.EqualTo(new[] { ("2026-07-14", 1), ("2026-07-15", 1) }));
    }

    [Test]
    public async Task Summary_SeriesFollowsAnExplicitRange()
    {
        // The client sends local midnights: 6 Dec 00:00 CET to 8 Dec 00:00 CET.
        var summary = await Summary(new NotificationLogRequestModel
        {
            FromUtc = Today.AddDays(-3).AddHours(-1), ToUtc = Today.AddDays(-1).AddHours(-1)
        });

        Assert.That(summary.Days.Select(d => d.Day), Is.EqualTo(new[] { "2026-12-06", "2026-12-07" }));
    }

    // --------------------------------------------------------------- status

    [Test]
    public async Task Status_SaysWhetherTheKeyIsSet_AndNeverReturnsIt()
    {
        await AddRow(_siteA, _propertyX, TaskNotificationState.Pending, Today.AddDays(-2).AddHours(6));
        await AddRow(_siteA, _propertyX, TaskNotificationState.Pending, Today.AddHours(6));
        await AddRow(_siteB, _propertyX, TaskNotificationState.Pending, Today.AddHours(13)); // not due yet
        await AddRow(_siteB, _propertyX, TaskNotificationState.Failed, Today.AddDays(-3));

        var missing = await _sut.Status();
        Assert.That(missing.Success, Is.True, missing.Message);
        Assert.That(missing.Model.FirebaseConfigured, Is.False);
        Assert.That(missing.Model.OverduePendingCount, Is.EqualTo(2));
        Assert.That(missing.Model.OldestOverdueSendAtUtc, Is.EqualTo(Today.AddDays(-2).AddHours(6)));
        Assert.That(missing.Model.OldestOverdueSendAtUtc!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));

        await SetServiceAccount("   ");
        Assert.That((await _sut.Status()).Model.FirebaseConfigured, Is.False, "whitespace is not a key");

        const string secret = "{\"type\":\"service_account\",\"private_key\":\"-----BEGIN PRIVATE KEY-----TOPSECRET\"}";
        await SetServiceAccount(secret);
        var configured = await _sut.Status();
        Assert.That(configured.Model.FirebaseConfigured, Is.True);
        var json = JsonSerializer.Serialize(configured);
        Assert.That(json, Does.Not.Contain("TOPSECRET").And.Not.Contain("service_account"));
    }

    [Test]
    public async Task Status_WithNothingOverdue_HasNoOldestTime()
    {
        var status = await _sut.Status();

        Assert.That((status.Model.OverduePendingCount, status.Model.OldestOverdueSendAtUtc), Is.EqualTo((0, (DateTime?)null)));
    }

    // -------------------------------------------------------------- devices

    [Test]
    public async Task Devices_ListsEformInstallsPerWorker_WithoutTheirTokens()
    {
        // Generated per run so no token-shaped literal lives in the source.
        var pushRegistration = System.Guid.NewGuid().ToString("N");
        await AddDevice(_siteA, "install-1", pushRegistration, "SM-S901B", lastSeen: Now.AddHours(-1));
        await AddDevice(_siteA, "install-2", null, "iPhone 14", lastSeen: Now.AddDays(-2));
        await AddDevice(_siteA, "install-3", "other-token", "Removed phone", removed: true);
        await AddDevice(_siteB, "install-4", "adhoc-token", "Adhoc tablet", appId: DeviceAppIds.Adhoc);
        // Site B has no eForm install, but reminders in the strip.
        await AddRow(_siteB, _propertyX, TaskNotificationState.Failed, Today.AddDays(-1).AddHours(6));
        await AddRow(_siteB, _propertyX, TaskNotificationState.Expired, Today.AddDays(-1).AddHours(7));
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddHours(6), sentAt: Today.AddHours(6));
        await AddRow(_siteA, _propertyX, TaskNotificationState.Withdrawn, Today.AddHours(8), sentAt: Today.AddHours(8));
        await AddRow(_siteA, _propertyX, TaskNotificationState.Pending, Today.AddHours(13));
        // 23:30 UTC yesterday is today in Copenhagen; 22:30 UTC 13 days earlier is just before the strip.
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddHours(-0.5), sentAt: Today.AddHours(-0.5));
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today.AddDays(-13).AddHours(-1.5),
            sentAt: Today.AddDays(-13).AddHours(-1.5));

        var result = await _sut.Devices(null!);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.Model.Workers.Select(w => w.SdkSiteId), Is.EqualTo(new[] { _siteA, _siteB }),
            "by name: Mette before Søren");

        var a = result.Model.Workers[0];
        Assert.That(a.WorkerName, Is.EqualTo(_siteAName));
        Assert.That(a.Devices.Select(d => (d.DeviceModel, d.HasPushToken)),
            Is.EqualTo(new[] { ("SM-S901B", true), ("iPhone 14", false) }),
            "eForm installs only, newest first; the removed one and the Adhoc app are left out");
        var phone = a.Devices[0];
        Assert.That((phone.Platform, phone.OsVersion, phone.AppVersion, phone.TaskReminders, phone.AppBadge),
            Is.EqualTo(("android", "Android 14", "3.18.2", true, false)));
        Assert.That(phone.LastSeenAt!.Value.Kind, Is.EqualTo(DateTimeKind.Utc));
        Assert.That(a.Days, Has.Count.EqualTo(14));
        Assert.That(a.Days.First().Day, Is.EqualTo("2026-11-26"));
        var today = a.Days.Last();
        Assert.That((today.Day, today.Sent, today.Pending), Is.EqualTo(("2026-12-09", 3, 1)));
        Assert.That(a.Days.Sum(d => d.Sent), Is.EqualTo(3), "the reminder on 25 November (local) is outside the strip");
        Assert.That((await _sut.Devices("UTC")).Model.Workers[0].Days.Single(d => d.Day == "2026-12-08").Sent,
            Is.EqualTo(1), "for a UTC viewer the 23:30 reminder was yesterday");

        var b = result.Model.Workers[1];
        Assert.That(b.Devices, Is.Empty, "no eForm app: the card says so");
        var yesterday = b.Days.Single(d => d.Day == "2026-12-08");
        Assert.That((yesterday.Failed, yesterday.Expired), Is.EqualTo((1, 1)));

        var json = JsonSerializer.Serialize(result);
        Assert.That(json, Does.Not.Contain(pushRegistration).And.Not.Contain("other-token").And.Not.Contain("adhoc-token")
            .And.Not.Contain("FcmToken"));
    }

    // ------------------------------------------------------- filter options

    [Test]
    public async Task FilterOptions_ListsTheWorkersAndPropertiesInTheLog()
    {
        await AddRow(_siteB, _propertyY, TaskNotificationState.Sent, Today, sentAt: Today);
        await AddRow(_siteA, _propertyY, TaskNotificationState.Pending, Today.AddHours(13));

        var options = (await _sut.FilterOptions()).Model;

        Assert.That(options.Workers.Select(w => (w.Id, w.Name)),
            Is.EqualTo(new[] { ((int?)_siteA, _siteAName), (_siteB, _siteBName) }));
        Assert.That(options.Properties.Select(p => (p.Id, p.Name)),
            Is.EqualTo(new[] { ((int?)_propertyY, "Lindegården") }));
    }

    // --------------------------------------------------------------- errors

    [Test]
    public async Task AFailure_IsReturnedAsAnUnsuccessfulResult_WithTheLocalizedMessage()
    {
        await AddRow(_siteA, _propertyX, TaskNotificationState.Sent, Today, sentAt: Today);
        _coreHelper.GetCore().Returns<Task<eFormCore.Core>>(_ => throw new InvalidOperationException("sdk down"));

        var result = await _sut.Index(new NotificationLogRequestModel());

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Does.StartWith("ErrorWhileReadingNotificationLog").And.Contain("sdk down"));
    }

    // -------------------------------------------------------------- helpers

    private async Task<NotificationLogListModel> Index(NotificationLogRequestModel request)
    {
        var result = await _sut.Index(request);
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<NotificationLogSummaryModel> Summary(NotificationLogRequestModel request)
    {
        var result = await _sut.Summary(request);
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task AddRow(int site, int property, TaskNotificationState state, DateTime sendAt,
        DateTime? sentAt = null, DateTime? withdrawnAt = null, DateTime? updatedAt = null,
        string title = "Vask foderkrybber", int attempts = 0, string? lastError = null)
    {
        var db = BackendConfigurationPnDbContext!;
        db.TaskNotifications.Add(new TaskNotification
        {
            SdkSiteId = site,
            PropertyId = property,
            AreaRulePlanningId = _nextPlanningId++,
            PlanDayKey = sendAt.ToString("yyyy-MM-dd"),
            Kind = TaskNotificationKinds.TaskDue,
            PlannedStartUtc = sendAt.AddMinutes(15),
            SendAtUtc = sendAt,
            NextAttemptAtUtc = sendAt,
            Title = title,
            Body = "Starter kl. 07:00",
            State = state,
            Attempts = attempts,
            SentAtUtc = sentAt,
            WithdrawnAtUtc = withdrawnAt,
            LastError = lastError,
            CreatedAtUtc = sendAt.AddDays(-1),
            UpdatedAtUtc = updatedAt ?? sendAt
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private async Task AddDevice(int site, string installationId, string? fcmToken, string model,
        DateTime? lastSeen = null, bool removed = false, string appId = DeviceAppIds.Eform)
    {
        var db = BackendConfigurationPnDbContext!;
        var device = new DeviceToken
        {
            AppId = appId,
            InstallationId = installationId,
            SdkSiteId = site,
            FcmToken = fcmToken,
            Platform = "android",
            DeviceModel = model,
            OsVersion = "Android 14",
            AppVersion = "3.18.2",
            LastSeenAt = lastSeen,
            TaskReminders = true,
            AppBadge = false
        };
        await device.Create(db);
        if (removed)
        {
            await device.Delete(db);
        }

        db.ChangeTracker.Clear();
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

    /// <summary>Upserts the key row (never deletes it); "" is "not configured".</summary>
    private async Task SetServiceAccount(string value)
    {
        var db = BackendConfigurationPnDbContext!;
        var row = await db.PluginConfigurationValues.FirstOrDefaultAsync(x => x.Name == ServiceAccountKey);
        if (row == null)
        {
            db.PluginConfigurationValues.Add(new PluginConfigurationValue
            {
                Name = ServiceAccountKey, Value = value, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow,
                Version = 1, WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1
            });
        }
        else
        {
            row.Value = value;
        }

        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }
}
