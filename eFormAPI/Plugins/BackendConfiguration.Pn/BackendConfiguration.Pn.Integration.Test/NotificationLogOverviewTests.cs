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
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using TaskNotificationKinds = Microting.EformBackendConfigurationBase.Infrastructure.Const.TaskNotificationKinds;
using LocationModule = Microting.EformBackendConfigurationBase.Infrastructure.Const.LocationModule;
using PropertyLocationKind = Microting.EformBackendConfigurationBase.Infrastructure.Const.PropertyLocationKind;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The overview table's mixed rows (<see cref="NotificationLogService.Index"/>): task reminders from TaskNotifications
/// merged with the logged sends of the other visible kinds, sorted and paged together on the server, with each send's
/// title and subtitle read from its subject. The clock is fixed at 2026-12-09 12:00 UTC (13:00 in Copenhagen); the
/// fixture empties the outbox, the send log and the tail-bite tables it seeds before each test.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class NotificationLogOverviewTests : TestBaseSetup
{
    private static readonly DateTime Now = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Today = Now.Date;

    private NotificationLogService _sut = null!;
    private IEFormCoreService _coreHelper = null!;
    private IBackendConfigurationLocalizationService _localization = null!;
    private int _siteA;
    private int _siteB;
    private string _siteAName = "";
    private string _siteBName = "";
    private int _propertyX;
    private int _propertyY;
    private int _nextPlanningId = 1;

    [SetUp]
    public async Task SetUpOverview()
    {
        var db = BackendConfigurationPnDbContext!;
        // Test data only: each test counts exactly what it seeded.
        await db.NotificationDispatchDeviceFailures.ExecuteDeleteAsync();
        await db.NotificationDispatches.ExecuteDeleteAsync();
        await db.TaskNotifications.ExecuteDeleteAsync();
        await db.TailBiteOutbreaks.ExecuteDeleteAsync();
        await db.TailBiteRegistrations.ExecuteDeleteAsync();

        var core = await GetCore();
        _coreHelper = Substitute.For<IEFormCoreService>();
        _coreHelper.GetCore().Returns(Task.FromResult(core));
        _localization = Substitute.For<IBackendConfigurationLocalizationService>();
        _localization.GetString(Arg.Any<string>()).Returns(c => c.Arg<string>());
        _sut = new NotificationLogService(db, _coreHelper, _localization, new FakeTimeProvider(Now),
            TestContextLogger<NotificationLogService>.Instance);

        (_siteA, _siteAName) = await SeedSdkSite("Mette Kjær Jensen");
        (_siteB, _siteBName) = await SeedSdkSite("Søren Brandt");
        _propertyX = await SeedProperty("Grønhøj Svineproduktion");
        _propertyY = await SeedProperty("Lindegården");
    }

    // ------------------------------------------------------------ merge and paging

    [Test]
    public async Task Index_MergesRemindersAndSends_SortedAndPagedTogether()
    {
        // Planlagt, newest first: 09:00 send, 08:00 reminder, 07:00 send, 06:00 reminder, 05:00 send.
        var r8 = await AddReminder(_siteA, "Reminder 08", Today.AddHours(8));
        var r6 = await AddReminder(_siteA, "Reminder 06", Today.AddHours(6));
        var d9 = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(9), 1, 1, 0);
        var d7 = await AddDispatch(_siteB, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(7), 1, 1, 0);
        var d5 = await AddDispatch(_siteB, NotificationDispatchKind.ChemicalAlert, Today.AddHours(5), 1, 0, 1);

        var expected = new[]
        {
            (NotificationDispatchKind.AdhocReminder, d9), (NotificationDispatchKind.TaskReminder, r8),
            (NotificationDispatchKind.TailBiteOutbreak, d7), (NotificationDispatchKind.TaskReminder, r6),
            (NotificationDispatchKind.ChemicalAlert, d5)
        };

        var first = await Index(new NotificationLogRequestModel { PageSize = 2 });
        var second = await Index(new NotificationLogRequestModel { Offset = 2, PageSize = 2 });
        var third = await Index(new NotificationLogRequestModel { Offset = 4, PageSize = 2 });
        Assert.That((first.Total, second.Total, third.Total), Is.EqualTo((5, 5, 5)), "the total counts both sources");
        Assert.That(first.Rows.Concat(second.Rows).Concat(third.Rows).Select(r => (r.Kind, r.Id)),
            Is.EqualTo(expected), "pages of the merged order, none lost or repeated across sources");

        var ascending = await Index(new NotificationLogRequestModel { IsSortDsc = false, PageSize = 3 });
        Assert.That(ascending.Rows.Select(r => (r.Kind, r.Id)), Is.EqualTo(expected.Reverse().Take(3)));
    }

    [Test]
    public async Task Index_SortsBothSourcesByEveryColumn_AndKeepsEqualIdsApart()
    {
        var reminder = await AddReminder(_siteA, "B reminder", Today.AddHours(8), attempts: 3);
        var accepted = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(9), 1, 1, 0,
            title: "A adhoc");
        var failed = await AddDispatch(_siteA, NotificationDispatchKind.ChemicalAlert, Today.AddHours(7), 1, 0, 1,
            title: "C chemical");

        async Task<IEnumerable<(NotificationDispatchKind, long)>> Order(string sort, bool desc = false) =>
            (await Index(new NotificationLogRequestModel { Sort = sort, IsSortDsc = desc })).Rows
            .Select(r => (r.Kind, r.Id));

        Assert.That(await Order(NotificationLogSortColumns.Title), Is.EqualTo(new[]
        {
            (NotificationDispatchKind.AdhocReminder, accepted), (NotificationDispatchKind.TaskReminder, reminder),
            (NotificationDispatchKind.ChemicalAlert, failed)
        }));
        Assert.That((await Order(NotificationLogSortColumns.Attempts, desc: true)).First(),
            Is.EqualTo((NotificationDispatchKind.TaskReminder, reminder)), "a send is one attempt");
        Assert.That((await Order(NotificationLogSortColumns.State, desc: true)).First(),
            Is.EqualTo((NotificationDispatchKind.ChemicalAlert, failed)), "a failed send sorts as Failed");
        Assert.That((await Order(NotificationLogSortColumns.SentAtUtc, desc: true)).First(),
            Is.EqualTo((NotificationDispatchKind.AdhocReminder, accepted)));
        Assert.That((await Order(NotificationLogSortColumns.CreatedAtUtc)).Last(),
            Is.EqualTo((NotificationDispatchKind.AdhocReminder, accepted)), "a send is created when it is sent");
        Assert.That(await Order(NotificationLogSortColumns.PlannedStartUtc), Has.Exactly(3).Items);

        // The id spaces overlap: a reminder and a send with the same id are two rows.
        await BackendConfigurationPnDbContext!.TaskNotifications.ExecuteDeleteAsync();
        await BackendConfigurationPnDbContext!.NotificationDispatches.ExecuteDeleteAsync();
        var sameId = 900_001L;
        await AddReminder(_siteA, "Same id", Today.AddHours(8), id: sameId);
        await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(8), 1, 1, 0, id: sameId,
            plannedStart: Today.AddHours(8));
        var both = await Index(new NotificationLogRequestModel());
        Assert.That(both.Rows.Select(r => (r.Kind, r.Id)), Is.EquivalentTo(new[]
        {
            (NotificationDispatchKind.TaskReminder, sameId), (NotificationDispatchKind.AdhocReminder, sameId)
        }));
        Assert.That(both.Rows.Single(r => r.Kind == NotificationDispatchKind.TaskReminder).Dispatches, Is.Empty,
            "the send with the reminder's id is not taken for the reminder's own send");
    }

    [Test]
    public async Task Index_ListsTheVisibleKinds_ButNotSilentPushesOrTaskReminderSends()
    {
        var reminder = await AddReminder(_siteA, "Reminder", Today.AddHours(6));
        await AddDispatch(_siteA, NotificationDispatchKind.TaskReminder, Today.AddHours(6), 1, 1, 0,
            taskNotificationId: reminder);
        await AddDispatch(_siteA, NotificationDispatchKind.TaskReminderWithdraw, Today.AddHours(7), 1, 1, 0,
            taskNotificationId: reminder);
        await AddDispatch(_siteA, NotificationDispatchKind.CalendarChangeSilent, Today.AddHours(7), 1, 1, 0);
        var listed = new Dictionary<NotificationDispatchKind, long>();
        foreach (var kind in NotificationLogOverviewKinds.Dispatched)
        {
            listed[kind] = await AddDispatch(_siteA, kind, Today.AddHours(8), 1, 1, 0);
        }

        var page = await Index(new NotificationLogRequestModel());

        Assert.That(page.Total, Is.EqualTo(6));
        Assert.That(page.Rows.Select(r => (r.Kind, r.Id)), Is.EquivalentTo(
            listed.Select(x => (x.Key, x.Value)).Append((NotificationDispatchKind.TaskReminder, reminder))));
        Assert.That(page.Rows.Single(r => r.Kind == NotificationDispatchKind.TaskReminder).Dispatches,
            Has.Count.EqualTo(2), "the reminder's own sends stay on its row");
    }

    [Test]
    public async Task Index_ShapesASendLikeAReminderRow()
    {
        var accepted = await AddDispatch(_siteA, NotificationDispatchKind.ChemicalAlert, Today.AddHours(9), 2, 2, 0,
            propertyId: _propertyX, title: "Roundup", body: "Udløber om 7 dage");
        var partial = await AddDispatch(_siteA, NotificationDispatchKind.ChemicalAlert, Today.AddHours(8), 3, 1, 2,
            prunedCount: 1, errorCode: "unregistered", failures: [Failure(11, "unregistered", pruned: true)]);
        var failed = await AddDispatch(_siteB, NotificationDispatchKind.AdhocReminder, Today.AddHours(7), 1, 0, 1,
            errorCode: "quota-exceeded");
        var noDevice = await AddDispatch(_siteB, NotificationDispatchKind.AdhocReminder, Today.AddHours(6), 0, 0, 0,
            errorCode: "no-devices");
        var noDeviceNoCode = await AddDispatch(_siteB, NotificationDispatchKind.AdhocReminder, Today.AddHours(5), 0,
            0, 0);
        var planned = await AddDispatch(_siteB, NotificationDispatchKind.TailBiteDailyReminder, Today.AddHours(4), 1,
            1, 0, plannedStart: Today.AddHours(3));
        var unknownSite = await AddDispatch(987_654, NotificationDispatchKind.ChemicalAlertSummary, Today.AddHours(3),
            1, 1, 0);

        var rows = (await Index(new NotificationLogRequestModel())).Rows.ToDictionary(r => r.Id);

        var ok = rows[accepted];
        Assert.That((ok.Kind, ok.Title, ok.Body, ok.State, ok.Attempts, ok.LastError),
            Is.EqualTo((NotificationDispatchKind.ChemicalAlert, "Roundup", "Udløber om 7 dage", TaskNotificationState.Sent,
                1, (string?)null)));
        Assert.That((ok.SendAtUtc, ok.SentAtUtc, ok.PlannedStartUtc, ok.CreatedAtUtc),
            Is.EqualTo((Today.AddHours(9), (DateTime?)Today.AddHours(9), Today.AddHours(9), Today.AddHours(9))));
        Assert.That(new[] { ok.SendAtUtc, ok.SentAtUtc!.Value, ok.PlannedStartUtc, ok.UpdatedAtUtc }.Select(t => t.Kind),
            Is.All.EqualTo(DateTimeKind.Utc));
        Assert.That((ok.WorkerName, ok.PropertyId, ok.PropertyName),
            Is.EqualTo((_siteAName, _propertyX, "Grønhøj Svineproduktion")));
        Assert.That(ok.Dispatches.Select(d => (d.Id, d.Kind, d.DeviceCount, d.SuccessCount, d.Outcome)),
            Is.EqualTo(new[] { (accepted, NotificationDispatchKind.ChemicalAlert, 2, 2, NotificationDispatchOutcome.AllAccepted) }));
        Assert.That(ok.TargetDeviceCount, Is.Null);

        var some = rows[partial];
        Assert.That((some.State, some.LastError), Is.EqualTo((TaskNotificationState.Sent, (string?)null)),
            "accepted by some devices: the row is accepted, the dots show the rest");
        var send = some.Dispatches.Single();
        Assert.That((send.Outcome, send.UnansweredCount, send.ErrorCode),
            Is.EqualTo((NotificationDispatchOutcome.Partial, 1, "unregistered")));
        Assert.That(send.Failures.Select(f => (f.DeviceTokenId, f.Pruned)), Is.EqualTo(new[] { (11, true) }));

        Assert.That((rows[failed].State, rows[failed].LastError),
            Is.EqualTo((TaskNotificationState.Failed, "quota-exceeded")));
        Assert.That((rows[noDevice].State, rows[noDevice].LastError, rows[noDevice].Dispatches.Single().Outcome),
            Is.EqualTo((TaskNotificationState.Failed, "no-devices", NotificationDispatchOutcome.NoDevices)));
        Assert.That((rows[noDeviceNoCode].State, rows[noDeviceNoCode].LastError),
            Is.EqualTo((TaskNotificationState.Failed, (string?)null)));
        Assert.That((rows[noDevice].PropertyId, rows[noDevice].PropertyName), Is.EqualTo((0, (string?)null)));

        Assert.That((rows[planned].SendAtUtc, rows[planned].PlannedStartUtc, rows[planned].SentAtUtc),
            Is.EqualTo((Today.AddHours(3), Today.AddHours(3), (DateTime?)Today.AddHours(4))),
            "Planlagt is the planned start when the send has one, Sendt its dispatch time");
        Assert.That(rows[unknownSite].WorkerName, Is.Null, "a gone site has no name, as on a reminder row");
        Assert.That(JsonSerializer.Serialize(rows.Values), Does.Not.Contain("FcmToken"));
    }

    // ------------------------------------------------------------ titles and subtitles

    [Test]
    public async Task Index_DescribesAnOutbreakAlert_FromItsOutbreak_AndFallsBackWhenItIsGone()
    {
        var db = BackendConfigurationPnDbContext!;
        var root = await AddLocation(_propertyX, null, "Grønhøj");
        var barn = await AddLocation(_propertyX, root, "Stald 3");
        var pen = await AddLocation(_propertyX, barn, "Sti 14, sektion B", removed: true);
        // 05:12 UTC is 06:12 in Copenhagen.
        var registration = await AddRegistration(_propertyX, _siteB, Today.AddHours(5).AddMinutes(12));
        var outbreak = await AddOutbreak(_propertyX, pen, registration);
        var earlier = await AddRegistration(_propertyX, 876_543, Today.AddDays(-2).AddHours(5));
        var olderOutbreak = await AddOutbreak(_propertyX, barn, earlier, removed: true);
        var unknownPen = await AddOutbreak(_propertyX, await AddLocation(_propertyY, null, "Lindegården"), registration);
        // One open outbreak per pen (OpenKey): this one is on the barn, whose other outbreak is removed.
        var noRegistration = await AddOutbreak(_propertyX, barn, 999_999);

        var alert = await AddOutbreakAlert(_siteA, outbreak);
        var older = await AddOutbreakAlert(_siteA, olderOutbreak);
        var gone = await AddOutbreakAlert(_siteA, 999_999);
        var noSubject = await AddOutbreakAlert(_siteA, null);
        var penGone = await AddOutbreakAlert(_siteA, unknownPen);
        var regGone = await AddOutbreakAlert(_siteA, noRegistration);

        var rows = (await Index(new NotificationLogRequestModel())).Rows.ToDictionary(r => r.Id);

        var subject = rows[alert].Subject;
        Assert.That(subject, Is.Not.Null);
        Assert.That(subject!.LocationPath, Is.EqualTo($"Stald 3{TailBiteComplianceReportService.PathSeparator}Sti 14, sektion B"),
            "the path below the root, a removed pen included");
        Assert.That((subject.RegisteredByName, subject.RegisteredAtUtc),
            Is.EqualTo((_siteBName, (DateTime?)Today.AddHours(5).AddMinutes(12))));
        Assert.That(subject.RegisteredAtUtc!.Value.Kind, Is.EqualTo(DateTimeKind.Utc), "UTC in transport");
        Assert.That((subject.PlanDayKey, subject.DueDaysAgo), Is.EqualTo(((string?)null, (int?)null)));
        Assert.That((rows[alert].Title, rows[alert].Body), Is.EqualTo(("Udbrud af halebid", "Stored body")),
            "the stored text stays on the row for the fallback");

        var removed = rows[older].Subject!;
        Assert.That((removed.LocationPath, removed.RegisteredByName, removed.RegisteredAtUtc),
            Is.EqualTo(("Stald 3", "#876543", (DateTime?)Today.AddDays(-2).AddHours(5))),
            "a removed outbreak is still described; an unknown registrar is #id");

        Assert.That(rows[gone].Subject, Is.Null, "the outbreak is gone: the page shows the stored title and body");
        Assert.That(rows[noSubject].Subject, Is.Null, "logged before 11.0.9: no subject");
        Assert.That(rows[penGone].Subject!.LocationPath, Is.Null, "an unknown pen gives no path");
        Assert.That(rows[penGone].Subject!.RegisteredByName, Is.EqualTo(_siteBName));
        Assert.That((rows[regGone].Subject!.RegisteredByName, rows[regGone].Subject!.RegisteredAtUtc),
            Is.EqualTo(((string?)null, (DateTime?)null)));
        Assert.That(db.ChangeTracker.Entries().Any(), Is.False, "read-only");
    }

    [Test]
    public async Task Index_DescribesAnAdhocReminder_ByItsDayRelativeToCopenhagenToday()
    {
        var today = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(6), 1, 1, 0,
            title: "Kontrol af nødbelysning", body: "Påmindelse: Opgaven har deadline 09-12-2026",
            planDayKey: "2026-12-09", subjectType: NotificationDispatchSubjectType.AdhocTask, subjectId: 1);
        var yesterday = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(5), 1, 1, 0,
            planDayKey: "2026-12-08");
        var older = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(4), 1, 1, 0,
            planDayKey: "2026-12-01");
        var ahead = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(3), 1, 1, 0,
            planDayKey: "2026-12-11");
        var noDay = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(2), 1, 1, 0,
            body: "Påmindelse: Opgaven er synlig fra 01-12-2026");
        var badDay = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(1), 1, 1, 0,
            planDayKey: "12/9/2026");

        var rows = (await Index(new NotificationLogRequestModel())).Rows.ToDictionary(r => r.Id);

        Assert.That((rows[today].Title, rows[today].Subject!.PlanDayKey, rows[today].Subject!.DueDaysAgo),
            Is.EqualTo(("Kontrol af nødbelysning", "2026-12-09", (int?)0)));
        Assert.That(rows[yesterday].Subject!.DueDaysAgo, Is.EqualTo(1));
        Assert.That(rows[older].Subject!.DueDaysAgo, Is.EqualTo(8));
        Assert.That(rows[ahead].Subject!.DueDaysAgo, Is.EqualTo(-2));
        Assert.That((rows[noDay].Subject, rows[noDay].Body),
            Is.EqualTo(((NotificationLogSubjectModel?)null, "Påmindelse: Opgaven er synlig fra 01-12-2026")),
            "no day: the page shows the stored body");
        Assert.That(rows[badDay].Subject, Is.Null);

        // 23:30 UTC on the 9th is already the 10th in Copenhagen, still the 9th in UTC.
        var late = new NotificationLogService(BackendConfigurationPnDbContext!, _coreHelper, _localization,
            new FakeTimeProvider(Today.AddHours(23).AddMinutes(30)), TestContextLogger<NotificationLogService>.Instance);
        var copenhagen = (await late.Index(new NotificationLogRequestModel { FromUtc = Today })).Model.Rows
            .Single(r => r.Id == today);
        Assert.That(copenhagen.Subject!.DueDaysAgo, Is.EqualTo(1));
        var utc = (await late.Index(new NotificationLogRequestModel { FromUtc = Today, TimeZone = "UTC" })).Model.Rows
            .Single(r => r.Id == today);
        Assert.That(utc.Subject!.DueDaysAgo, Is.EqualTo(0));
    }

    [Test]
    public async Task Index_KeepsTheStoredTextOfDailyAndChemicalPushes()
    {
        var daily = await AddDispatch(_siteA, NotificationDispatchKind.TailBiteDailyReminder, Today.AddHours(6), 1, 1,
            0, title: "Opfølgning på halebid", body: "Tjek rodemateriale i sti 14",
            subjectType: NotificationDispatchSubjectType.TailBiteAssessmentAction, subjectId: 5);
        var alert = await AddDispatch(_siteA, NotificationDispatchKind.ChemicalAlert, Today.AddHours(5), 1, 1, 0,
            title: "Roundup", body: "Godkendelsen udløber 01-01-2027",
            subjectType: NotificationDispatchSubjectType.ChemicalPlacement, subjectId: 7);
        var summary = await AddDispatch(_siteA, NotificationDispatchKind.ChemicalAlertSummary, Today.AddHours(4), 1, 1,
            0, title: "3 produkter", body: "Udløber snart");

        var rows = (await Index(new NotificationLogRequestModel())).Rows.ToDictionary(r => r.Id);

        Assert.That(new[] { daily, alert, summary }.Select(id => (rows[id].Title, rows[id].Body, rows[id].Subject)),
            Is.EqualTo(new[]
            {
                ("Opfølgning på halebid", "Tjek rodemateriale i sti 14", (NotificationLogSubjectModel?)null),
                ("Roundup", "Godkendelsen udløber 01-01-2027", null), ("3 produkter", "Udløber snart", null)
            }));
    }

    // ------------------------------------------------------------ filters

    [Test]
    public async Task Index_FiltersBothSources_ByTypePeriodStatusSearchWorkerAndProperty()
    {
        var reminder = await AddReminder(_siteA, "Vask foderkrybber", Today.AddHours(6));
        var pending = await AddReminder(_siteA, "Pending", Today.AddHours(13), TaskNotificationState.Pending);
        var adhoc = await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(7), 1, 1, 0,
            propertyId: _propertyY, title: "Kontrol af nødbelysning");
        var outbreak = await AddDispatch(_siteB, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(8), 1, 0, 1,
            propertyId: _propertyX, title: "Udbrud af halebid", body: "Sti 14: risikovurdering mangler.");
        var old = await AddDispatch(_siteB, NotificationDispatchKind.ChemicalAlert, Today.AddDays(-20), 1, 1, 0);

        async Task<IEnumerable<long>> Ids(NotificationLogRequestModel request) =>
            (await Index(request)).Rows.Select(r => r.Id);

        Assert.That(await Ids(new NotificationLogRequestModel()), Is.EquivalentTo(new[] { reminder, pending, adhoc, outbreak }),
            "the 20-day-old send is outside the 14-day default period");
        Assert.That(await Ids(new NotificationLogRequestModel { FromUtc = Today.AddDays(-30) }), Does.Contain(old));
        Assert.That(await Ids(new NotificationLogRequestModel { ToUtc = Today.AddHours(7) }),
            Is.EquivalentTo(new[] { reminder }), "ToUtc is exclusive for a send's dispatch time too");

        Assert.That(await Ids(new NotificationLogRequestModel { Kinds = [NotificationDispatchKind.TaskReminder] }),
            Is.EquivalentTo(new[] { reminder, pending }));
        Assert.That(await Ids(new NotificationLogRequestModel { Kinds = [NotificationDispatchKind.AdhocReminder] }),
            Is.EquivalentTo(new[] { adhoc }));
        Assert.That(await Ids(new NotificationLogRequestModel
            {
                Kinds = [NotificationDispatchKind.TaskReminder, NotificationDispatchKind.TailBiteOutbreak]
            }), Is.EquivalentTo(new[] { reminder, pending, outbreak }));
        Assert.That(await Ids(new NotificationLogRequestModel { Kinds = [NotificationDispatchKind.CalendarChangeSilent] }),
            Is.Empty, "a kind the overview does not list matches nothing");

        Assert.That(await Ids(new NotificationLogRequestModel { States = [TaskNotificationState.Sent] }),
            Is.EquivalentTo(new[] { reminder, adhoc }));
        Assert.That(await Ids(new NotificationLogRequestModel { States = [TaskNotificationState.Failed] }),
            Is.EquivalentTo(new[] { outbreak }));
        Assert.That(await Ids(new NotificationLogRequestModel { States = [TaskNotificationState.Pending] }),
            Is.EquivalentTo(new[] { pending }), "a send is never pending");

        Assert.That(await Ids(new NotificationLogRequestModel { SearchText = " nødbelysning " }),
            Is.EquivalentTo(new[] { adhoc }));
        Assert.That(await Ids(new NotificationLogRequestModel { SearchText = "STI 14" }), Is.EquivalentTo(new[] { outbreak }),
            "a send matches on its body too");
        Assert.That(await Ids(new NotificationLogRequestModel { SdkSiteIds = [_siteB] }),
            Is.EquivalentTo(new[] { outbreak }));
        Assert.That(await Ids(new NotificationLogRequestModel { PropertyIds = [_propertyY] }),
            Is.EquivalentTo(new[] { adhoc }), "the seeded reminders are on property X");
        Assert.That((await Index(new NotificationLogRequestModel { States = [TaskNotificationState.Sent], PageSize = 1 }))
            .Total, Is.EqualTo(2));
    }

    [Test]
    public async Task Summary_CountsSendsNextToReminders_AndHonoursTheTypeFilter()
    {
        await AddReminder(_siteA, "Sent today", Today.AddHours(6));
        await AddDispatch(_siteA, NotificationDispatchKind.AdhocReminder, Today.AddHours(7), 2, 1, 1);
        await AddDispatch(_siteB, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(8), 1, 0, 1);
        await AddDispatch(_siteB, NotificationDispatchKind.TailBiteOutbreak, Today.AddDays(-3).AddHours(8), 1, 1, 0);
        await AddDispatch(_siteB, NotificationDispatchKind.CalendarChangeSilent, Today.AddHours(8), 1, 0, 1);
        await AddDispatch(_siteB, NotificationDispatchKind.TaskReminderWithdraw, Today.AddHours(8), 1, 0, 1);

        var all = await Summary(new NotificationLogRequestModel());
        Assert.That((all.SentToday, all.SentLast7Days, all.FailedToday, all.PendingNow), Is.EqualTo((2, 3, 1, 0)));
        Assert.That((all.AcceptedInRange, all.FailedInRange, all.DecidedInRange), Is.EqualTo((3, 1, 4)));
        var byDay = all.Days.ToDictionary(d => d.Day);
        Assert.That((byDay["2026-12-09"].Sent, byDay["2026-12-09"].Failed), Is.EqualTo((2, 1)));
        Assert.That(byDay["2026-12-06"].Sent, Is.EqualTo(1));

        var outbreaks = await Summary(new NotificationLogRequestModel { Kinds = [NotificationDispatchKind.TailBiteOutbreak] });
        Assert.That((outbreaks.SentToday, outbreaks.FailedToday, outbreaks.AcceptedInRange), Is.EqualTo((0, 1, 1)));
        var reminders = await Summary(new NotificationLogRequestModel { Kinds = [NotificationDispatchKind.TaskReminder] });
        Assert.That((reminders.SentToday, reminders.FailedToday, reminders.AcceptedInRange), Is.EqualTo((1, 0, 1)));
    }

    [Test]
    public async Task FilterOptions_IncludeTheWorkersAndPropertiesOfListedSends()
    {
        await AddReminder(_siteA, "Reminder", Today.AddHours(6));
        await AddDispatch(_siteB, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(8), 1, 1, 0,
            propertyId: _propertyY);
        await AddDispatch(876_543, NotificationDispatchKind.CalendarChangeSilent, Today, 1, 1, 0, propertyId: 765_432);
        await AddDispatch(654_321, NotificationDispatchKind.AdhocReminder, Today.AddDays(-40), 1, 1, 0);

        var options = (await _sut.FilterOptions()).Model;

        Assert.That(options.Workers.Select(w => w.Id), Is.EquivalentTo(new int?[] { _siteA, _siteB }),
            "not a silent push's worker, not a send older than the longest period");
        Assert.That(options.Properties.Select(p => p.Id), Is.EquivalentTo(new int?[] { _propertyX, _propertyY }));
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

    private static NotificationDispatchDeviceFailure Failure(int tokenId, string code, bool pruned = false) => new()
    {
        DeviceTokenId = tokenId, ErrorCode = code, Pruned = pruned, DeviceModel = "SM-A536B", Platform = "android",
        OsVersion = "Android 14", AppVersion = "3.16.4"
    };

    private async Task<long> AddDispatch(int site, NotificationDispatchKind kind, DateTime at, int devices,
        int accepted, int failed, int prunedCount = 0, string? errorCode = null, long? taskNotificationId = null,
        int? propertyId = null, DateTime? plannedStart = null, string? title = null, string? body = null,
        string? planDayKey = null, NotificationDispatchSubjectType? subjectType = null, int? subjectId = null,
        List<NotificationDispatchDeviceFailure>? failures = null, long id = 0)
    {
        var db = BackendConfigurationPnDbContext!;
        var dispatch = new NotificationDispatch
        {
            Id = id, DispatchedAtUtc = at, Kind = kind, Sender = NotificationSender.ServiceContainer, AppId = "eform",
            SdkSiteId = site, TaskNotificationId = taskNotificationId, PropertyId = propertyId,
            PlannedStartUtc = plannedStart, PlanDayKey = planDayKey, DeviceCount = devices, SuccessCount = accepted,
            FailureCount = failed, PrunedCount = prunedCount, ErrorCode = errorCode, Title = title, Body = body,
            SubjectType = subjectType, SubjectId = subjectId, DeviceFailures = failures ?? []
        };
        db.NotificationDispatches.Add(dispatch);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return dispatch.Id;
    }

    private Task<long> AddOutbreakAlert(int site, int? outbreakId) =>
        AddDispatch(site, NotificationDispatchKind.TailBiteOutbreak, Today.AddHours(5).AddMinutes(12), 1, 1, 0,
            propertyId: _propertyX, title: "Udbrud af halebid", body: "Stored body",
            subjectType: outbreakId == null ? null : NotificationDispatchSubjectType.TailBiteOutbreak,
            subjectId: outbreakId);

    private async Task<long> AddReminder(int site, string title, DateTime sendAt,
        TaskNotificationState state = TaskNotificationState.Sent, int attempts = 1, long id = 0)
    {
        var db = BackendConfigurationPnDbContext!;
        var reminder = new TaskNotification
        {
            Id = id, SdkSiteId = site, PropertyId = _propertyX, AreaRulePlanningId = _nextPlanningId++,
            PlanDayKey = "2026-12-09", Kind = TaskNotificationKinds.TaskDue, PlannedStartUtc = sendAt.AddMinutes(15),
            SendAtUtc = sendAt, NextAttemptAtUtc = sendAt, Title = title, Body = "Starter kl. 07:00", State = state,
            Attempts = attempts, SentAtUtc = state == TaskNotificationState.Sent ? sendAt : null,
            CreatedAtUtc = Today.AddDays(-1), UpdatedAtUtc = sendAt
        };
        db.TaskNotifications.Add(reminder);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return reminder.Id;
    }

    private async Task<int> AddLocation(int propertyId, int? parentId, string name, bool removed = false)
    {
        var db = BackendConfigurationPnDbContext!;
        var location = new PropertyLocation { PropertyId = propertyId, ParentId = parentId, Name = name, QrCode = TailBiteDefaults.NewQrCode(), Kind = parentId == null ? PropertyLocationKind.PropertyRoot : PropertyLocationKind.Room };
        await location.Create(db);
        await new PropertyLocationModule { PropertyLocationId = location.Id, Module = LocationModule.TailBite }.Create(db);
        if (removed)
        {
            await location.Delete(db);
        }

        db.ChangeTracker.Clear();
        return location.Id;
    }

    private async Task<int> AddRegistration(int propertyId, int siteId, DateTime registeredAt)
    {
        var db = BackendConfigurationPnDbContext!;
        var registration = new TailBiteRegistration
        {
            PropertyId = propertyId, SiteId = siteId, ClientUuid = Guid.NewGuid(), RegisteredAt = registeredAt,
            ReceivedAt = registeredAt, EffectiveAt = registeredAt
        };
        await registration.Create(db);
        db.ChangeTracker.Clear();
        return registration.Id;
    }

    private async Task<int> AddOutbreak(int propertyId, int locationId, int registrationId, bool removed = false)
    {
        var db = BackendConfigurationPnDbContext!;
        var outbreak = new TailBiteOutbreak
        {
            PropertyId = propertyId, PropertyLocationId = locationId, RuleId = 1, RuleVersion = 1, OpenedAt = Now,
            OpenedByRegistrationId = registrationId
        };
        await outbreak.Create(db);
        if (removed)
        {
            await outbreak.Delete(db);
        }

        db.ChangeTracker.Clear();
        return outbreak.Id;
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
