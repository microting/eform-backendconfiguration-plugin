#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Services.CalendarChangeNotification;
using BackendConfiguration.Pn.Services.PushNotificationService;
using BackendConfiguration.Pn.Services.TailBite;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The plugin's two FCM senders write the notification send log (base package): one dispatch per send with its
/// counters, one failure row per failed device (never the token itself), and for the silent calendar push only the
/// site's daily count. The FCM call is replaced as in PushNotificationServiceTests; the log writes to the real
/// test database. Rows accumulate across this fixture, so every test uses its own SdkSiteIds.
/// </summary>
[TestFixture]
public class NotificationSendLogSendersTests : TestBaseSetup
{
    // ---- PushNotificationService (flutter-eform) ---------------------------

    [Test]
    public async Task Send_MixedResults_LogsOneDispatchWithCounters_AndFailureRowsWithoutTheToken()
    {
        const int site = 9101;
        var ok = await SeedToken("ok-device-token-value-0123456789abcdefghijklmnopqrstuvwxyz", site);
        var dead = await SeedToken("dead-device-token-value-0123456789abcdefghijklmnopqrstuvwxyz", site);
        var flaky = await SeedToken("flaky-device-token-value-0123456789abcdefghijklmnopqrstuvwxyz", site);
        var sent = new List<int>();

        await CreatePushService(CreateSendLog()).SendAndPruneAsync(site, device =>
        {
            sent.Add(device.Id);
            if (device.Id == dead.Id) return Task.FromException(Fcm(MessagingErrorCode.Unregistered));
            if (device.Id == flaky.Id) return Task.FromException(new HttpRequestException($"reset {device.FcmToken}"));
            return Task.CompletedTask;
        }, VisibleSubject(site));

        Assert.That(sent, Is.EquivalentTo(new[] { ok.Id, dead.Id, flaky.Id }));
        var dispatch = (await ReadDispatches(site)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(dispatch.Kind, Is.EqualTo(NotificationDispatchKind.AdhocReminder));
            Assert.That(dispatch.Sender, Is.EqualTo(NotificationSender.PluginHost));
            Assert.That(dispatch.AppId, Is.EqualTo(DeviceAppIds.Eform));
            Assert.That(dispatch.DeviceCount, Is.EqualTo(3));
            Assert.That(dispatch.SuccessCount, Is.EqualTo(1));
            Assert.That(dispatch.FailureCount, Is.EqualTo(2));
            Assert.That(dispatch.PrunedCount, Is.EqualTo(1));
            Assert.That(dispatch.ErrorCode, Is.AnyOf("unregistered", "send-error"));
            Assert.That(dispatch.DispatchedAtUtc, Is.EqualTo(DateTime.UtcNow).Within(TimeSpan.FromMinutes(5)));
        });

        var failures = dispatch.DeviceFailures.ToDictionary(f => f.DeviceTokenId);
        Assert.That(failures.Keys, Is.EquivalentTo(new[] { dead.Id, flaky.Id }));
        Assert.Multiple(() =>
        {
            Assert.That(failures[dead.Id].ErrorCode, Is.EqualTo("unregistered"));
            Assert.That(failures[dead.Id].Pruned, Is.True);
            Assert.That(failures[dead.Id].Platform, Is.EqualTo("android"));
            Assert.That(failures[flaky.Id].ErrorCode, Is.EqualTo("send-error"));
            Assert.That(failures[flaky.Id].Pruned, Is.False);
        });
        AssertNoTokenValueStored(dispatch, ok, dead, flaky);
        Assert.That(await ReadWorkflowState(dead.Id), Is.EqualTo(Constants.WorkflowStates.Removed));
    }

    [Test]
    public async Task Send_SystemicSenderIdMismatch_LogsFailuresNotPruned()
    {
        const int site = 9102;
        var a = await SeedToken("mismatch-a", site);
        var b = await SeedToken("mismatch-b", site);

        await CreatePushService(CreateSendLog()).SendAndPruneAsync(site,
            _ => Task.FromException(Fcm(MessagingErrorCode.SenderIdMismatch)), VisibleSubject(site));

        var dispatch = (await ReadDispatches(site)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(dispatch.DeviceCount, Is.EqualTo(2));
            Assert.That(dispatch.FailureCount, Is.EqualTo(2));
            Assert.That(dispatch.PrunedCount, Is.Zero, "a systemic fault keeps the tokens");
            Assert.That(dispatch.ErrorCode, Is.EqualTo("sender-id-mismatch"));
            Assert.That(dispatch.DeviceFailures.Select(f => f.Pruned), Is.All.False);
            Assert.That(dispatch.DeviceFailures.Select(f => f.DeviceTokenId), Is.EquivalentTo(new[] { a.Id, b.Id }));
        });
    }

    [Test]
    public async Task Send_NoDevices_LogsDispatchWithZeroDevices()
    {
        const int site = 9103;

        await CreatePushService(CreateSendLog()).SendAndPruneAsync(site, _ => Task.CompletedTask, VisibleSubject(site));

        var dispatch = (await ReadDispatches(site)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(dispatch.DeviceCount, Is.Zero);
            Assert.That(dispatch.SuccessCount + dispatch.FailureCount + dispatch.PrunedCount, Is.Zero);
            Assert.That(dispatch.DeviceFailures, Is.Empty);
        });
    }

    [Test]
    public async Task Send_WithoutLogSubject_WritesNothing()
    {
        const int site = 9104;
        await SeedToken("no-subject", site);

        await CreatePushService(CreateSendLog()).SendAndPruneAsync(site, _ => Task.CompletedTask, logSubject: null);

        Assert.That(await ReadDispatches(site), Is.Empty);
        Assert.That(await ReadDailyCounts(site), Is.Empty);
    }

    [Test]
    public async Task Send_PushDisabled_WritesNothing()
    {
        const int site = 9105;
        await SeedToken("disabled", site);
        await ClearEformServiceAccount();

        await CreatePushService(CreateSendLog()).SendToSiteAsync(site, "Title", "Body", null, VisibleSubject(site));

        Assert.That(await ReadDispatches(site), Is.Empty, "a send skipped because push is off is not a dispatch");
    }

    /// <summary>
    /// The calendar push end to end: the real notifier passes the silent subject, and the per-event pushes and the
    /// coarse (over-cap) push of one operation add up in the site's single daily row - no dispatch rows.
    /// </summary>
    [Test]
    public async Task CalendarSilentPush_IncrementsTheDailyCount_NotADispatchRow()
    {
        const int site = 9106;
        const int coarseSite = 9107;
        await SeedToken("cal-a", site);
        await SeedToken("cal-b", site);
        await SeedToken("cal-coarse", coarseSite);
        var push = new FakeFcmPush(CreatePushService(CreateSendLog()));
        var notifier = new CalendarChangeNotifier(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<CalendarChangeNotifier>.Instance);
        var overCap = Enumerable.Range(1, CalendarChangeNotifier.MaxEventsPerSitePerOperation + 1)
            .Select(e => new CalendarChangePair(coarseSite, e));

        await notifier.SendAsync(push, new[] { new CalendarChangePair(site, 1), new CalendarChangePair(site, 2) }
            .Concat(overCap).ToList());

        Assert.That(await ReadDispatches(site), Is.Empty);
        Assert.That(await ReadDispatches(coarseSite), Is.Empty);
        var daily = (await ReadDailyCounts(site)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(daily.Kind, Is.EqualTo(NotificationDispatchKind.CalendarChangeSilent));
            Assert.That(daily.AppId, Is.EqualTo(DeviceAppIds.Eform));
            Assert.That(daily.DayUtc, Is.EqualTo(DateOnly.FromDateTime(DateTime.UtcNow)));
            Assert.That(daily.DispatchCount, Is.EqualTo(2), "two per-event pushes");
            Assert.That(daily.DeviceCount, Is.EqualTo(4), "two devices each");
            Assert.That(daily.SuccessCount, Is.EqualTo(4));
        });
        var coarse = (await ReadDailyCounts(coarseSite)).Single();
        Assert.That(coarse.DispatchCount, Is.EqualTo(1), "the over-cap events collapse to one coarse push");
    }

    [Test]
    public async Task Send_WhenTheLogThrows_StillSendsAndPrunes()
    {
        const int site = 9108;
        var ok = await SeedToken("throw-ok", site);
        var dead = await SeedToken("throw-dead", site);
        var throwing = Substitute.For<INotificationSendLog>();
        throwing.RecordAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("log is down"));
        var sent = new List<int>();
        var reported = new List<string>();
        var writer = Track(new NotificationSendLogWriter(throwing, (_, message) => reported.Add(message)));

        await Assert.DoesNotThrowAsync(() => CreatePushService(writer).SendAndPruneAsync(site, device =>
        {
            sent.Add(device.Id);
            return device.Id == dead.Id ? Task.FromException(Fcm(MessagingErrorCode.Unregistered)) : Task.CompletedTask;
        }, VisibleSubject(site)));

        Assert.That(sent, Is.EquivalentTo(new[] { ok.Id, dead.Id }));
        Assert.That(await ReadWorkflowState(dead.Id), Is.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That(await ReadWorkflowState(ok.Id), Is.EqualTo(Constants.WorkflowStates.Created));
        await writer.WhenIdleAsync();
        await throwing.ReceivedWithAnyArgs(1).RecordAsync(default!, default);
        Assert.That(reported, Has.Count.EqualTo(1), "the faulted write is reported once");
    }

    [Test]
    public async Task Send_WhenTheLogDatabaseFails_StillSends_AndReportsTheError()
    {
        const int site = 9109;
        var ok = await SeedToken("db-fails", site);
        var reported = new List<string>();
        var log = new NotificationSendLog(new ThrowingContextFactory(), (_, message) => reported.Add(message));
        var writer = Track(new NotificationSendLogWriter(log, (_, message) => reported.Add(message)));
        var sent = 0;

        await Assert.DoesNotThrowAsync(() => CreatePushService(writer).SendAndPruneAsync(site, _ =>
        {
            sent++;
            return Task.CompletedTask;
        }, VisibleSubject(site)));

        Assert.That(sent, Is.EqualTo(1));
        await writer.WhenIdleAsync();
        Assert.That(reported, Has.Count.EqualTo(1));
        Assert.That(await ReadWorkflowState(ok.Id), Is.EqualTo(Constants.WorkflowStates.Created));
    }

    /// <summary>The production wiring: the DI singleton built from the plugin's connection string writes rows.</summary>
    [Test]
    public async Task ProductionSendLog_FromTheConnectionString_WritesTheDispatch()
    {
        const int site = 9110;
        await SeedToken("prod-wiring", site);
        var log = Track(NotificationSendLogging.CreateWriter(ConnectionStringFor("420_eform-backend-configuration-plugin")));

        await CreatePushService(log).SendAndPruneAsync(site, _ => Task.CompletedTask, VisibleSubject(site));

        var dispatch = (await ReadDispatches(site)).Single();
        Assert.That(dispatch.SuccessCount, Is.EqualTo(1));
    }

    // ---- TailBitePushSender (halebid) -------------------------------------

    [Test]
    public async Task TailBite_Send_LogsDispatchWithKindAppIdAndProperty()
    {
        const int site = 9111;
        var ok = await SeedToken("halebid-ok", site, DeviceAppIds.Halebid);
        var dead = await SeedToken("halebid-dead", site, DeviceAppIds.Halebid);
        await SeedToken("eform-not-mine", site);
        var sender = new TailBitePushSender(BackendConfigurationPnDbContext!, NullLogger<TailBitePushSender>.Instance,
            CreateSendLog());

        await sender.SendAndPruneAsync(site,
            device => device.Id == dead.Id ? Task.FromException(Fcm(MessagingErrorCode.Unregistered)) : Task.CompletedTask,
            new NotificationDispatchSubject(NotificationDispatchKind.TailBiteOutbreak, NotificationSender.PluginHost,
                DeviceAppIds.Halebid, site, PropertyId: 77),
            "Udbrud af halebid", "Sti 14: risikovurdering mangler.", NotificationDispatchSubjectType.TailBiteOutbreak, 4711);

        var dispatch = (await ReadDispatches(site)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(dispatch.Title, Is.EqualTo("Udbrud af halebid"));
            Assert.That(dispatch.Body, Is.EqualTo("Sti 14: risikovurdering mangler."));
            Assert.That(dispatch.SubjectType, Is.EqualTo(NotificationDispatchSubjectType.TailBiteOutbreak));
            Assert.That(dispatch.SubjectId, Is.EqualTo(4711));
            Assert.That(dispatch.Kind, Is.EqualTo(NotificationDispatchKind.TailBiteOutbreak));
            Assert.That(dispatch.AppId, Is.EqualTo(DeviceAppIds.Halebid));
            Assert.That(dispatch.PropertyId, Is.EqualTo(77));
            Assert.That(dispatch.DeviceCount, Is.EqualTo(2), "only the halebid devices are targeted");
            Assert.That(dispatch.SuccessCount, Is.EqualTo(1));
            Assert.That(dispatch.FailureCount, Is.EqualTo(1));
            Assert.That(dispatch.PrunedCount, Is.EqualTo(1));
            Assert.That(dispatch.DeviceFailures.Single().DeviceTokenId, Is.EqualTo(dead.Id));
            Assert.That(dispatch.DeviceFailures.Single().Pruned, Is.True);
        });
        AssertNoTokenValueStored(dispatch, ok, dead);
    }

    [Test]
    public async Task TailBite_NoDevices_LogsZeroDeviceDispatch_AndAThrowingLogNeverBreaksTheSend()
    {
        const int site = 9112;
        var sender = new TailBitePushSender(BackendConfigurationPnDbContext!, NullLogger<TailBitePushSender>.Instance,
            CreateSendLog());
        var subject = new NotificationDispatchSubject(NotificationDispatchKind.TailBiteOutbreak,
            NotificationSender.PluginHost, DeviceAppIds.Halebid, site, PropertyId: 5);

        await sender.SendAndPruneAsync(site, _ => Task.CompletedTask, subject,
            "Udbrud af halebid", "Sektion B: risikovurdering mangler.", NotificationDispatchSubjectType.TailBiteOutbreak, 12);

        var empty = (await ReadDispatches(site)).Single();
        Assert.Multiple(() =>
        {
            Assert.That(empty.DeviceCount, Is.Zero);
            Assert.That(empty.Title, Is.EqualTo("Udbrud af halebid"), "a send without devices still records its text");
            Assert.That(empty.Body, Is.EqualTo("Sektion B: risikovurdering mangler."));
            Assert.That(empty.SubjectType, Is.EqualTo(NotificationDispatchSubjectType.TailBiteOutbreak));
            Assert.That(empty.SubjectId, Is.EqualTo(12));
        });

        var throwing = Substitute.For<INotificationSendLog>();
        throwing.RecordAsync(default!, default).ThrowsAsyncForAnyArgs(new InvalidOperationException("log is down"));
        var device = await SeedToken("halebid-throw", site, DeviceAppIds.Halebid);
        var sent = 0;
        var throwingSender = new TailBitePushSender(BackendConfigurationPnDbContext!,
            NullLogger<TailBitePushSender>.Instance, Track(new NotificationSendLogWriter(throwing, (_, _) => { })));

        await Assert.DoesNotThrowAsync(() => throwingSender.SendAndPruneAsync(site, _ =>
        {
            sent++;
            return Task.CompletedTask;
        }, subject));
        Assert.That(sent, Is.EqualTo(1));
        Assert.That(await ReadWorkflowState(device.Id), Is.EqualTo(Constants.WorkflowStates.Created));
    }

    // ---- fixture plumbing --------------------------------------------------

    private static NotificationDispatchSubject VisibleSubject(int site) =>
        new(NotificationDispatchKind.AdhocReminder, NotificationSender.PluginHost, DeviceAppIds.Eform, site);

    // Every writer a test hands to a sender; reads wait for their writes to land (the senders never wait).
    private readonly List<NotificationSendLogWriter> _writers = new();

    private NotificationSendLogWriter Track(NotificationSendLogWriter writer)
    {
        _writers.Add(writer);
        return writer;
    }

    private NotificationSendLogWriter CreateSendLog() =>
        Track(new NotificationSendLogWriter(
            new NotificationSendLog(new FreshContextFactory(this), ReportToTestOutput), ReportToTestOutput));

    private static void ReportToTestOutput(Exception? e, string m) =>
        TestContext.Out.WriteLine($"send log error: {m}: {e}");

    private PushNotificationService CreatePushService(NotificationSendLogWriter sendLog) =>
        new(BackendConfigurationPnDbContext!, NullLogger<PushNotificationService>.Instance, sendLog);

    private async Task WritesLanded()
    {
        foreach (var writer in _writers)
        {
            await writer.WhenIdleAsync();
        }
    }

    private async Task<List<NotificationDispatch>> ReadDispatches(int site)
    {
        await WritesLanded();
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.NotificationDispatches.AsNoTracking().Include(d => d.DeviceFailures)
            .Where(d => d.SdkSiteId == site).ToListAsync();
    }

    private async Task<List<SilentPushDailyCount>> ReadDailyCounts(int site)
    {
        await WritesLanded();
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.SilentPushDailyCounts.AsNoTracking().Where(d => d.SdkSiteId == site).ToListAsync();
    }

    private static void AssertNoTokenValueStored(NotificationDispatch dispatch, params DeviceToken[] tokens)
    {
        var stored = new List<string?> { dispatch.AppId, dispatch.ErrorCode, dispatch.PlanDayKey };
        foreach (var f in dispatch.DeviceFailures)
        {
            stored.AddRange([f.Platform, f.AppVersion, f.DeviceModel, f.OsVersion, f.ErrorCode]);
        }

        foreach (var token in tokens)
        {
            Assert.That(stored.Where(s => s != null && s.Contains(token.FcmToken)), Is.Empty,
                "the log must never store an FCM token");
        }
    }

    private async Task ClearEformServiceAccount()
    {
        var row = await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .FirstOrDefaultAsync(x => x.Name == PushNotificationService.ServiceAccountConfigurationKey);
        if (row != null)
        {
            row.Value = "";
            await BackendConfigurationPnDbContext.SaveChangesAsync();
        }
    }

    private async Task<DeviceToken> SeedToken(string token, int sdkSiteId, string appId = DeviceAppIds.Eform)
    {
        var deviceToken = new DeviceToken
        {
            AppId = appId,
            InstallationId = $"inst-{appId}-{token}",
            FcmToken = token,
            SdkSiteId = sdkSiteId,
            Platform = "android"
        };
        await deviceToken.Create(BackendConfigurationPnDbContext!);
        return deviceToken;
    }

    private async Task<string> ReadWorkflowState(int deviceTokenId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.DeviceTokens.AsNoTracking().SingleAsync(t => t.Id == deviceTokenId)).WorkflowState;
    }

    private static readonly ConstructorInfo FirebaseMessagingExceptionCtor =
        typeof(FirebaseMessagingException)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();

    private static FirebaseMessagingException Fcm(MessagingErrorCode code) =>
        (FirebaseMessagingException)FirebaseMessagingExceptionCtor.Invoke(
            [ErrorCode.InvalidArgument, code.ToString(), (MessagingErrorCode?)code, null, null]);

    private sealed class FreshContextFactory(NotificationSendLogSendersTests fixture)
        : IDbContextFactory<BackendConfigurationPnDbContext>
    {
        public BackendConfigurationPnDbContext CreateDbContext() => fixture.CreateFreshBackendConfigurationDbContext();
    }

    private sealed class ThrowingContextFactory : IDbContextFactory<BackendConfigurationPnDbContext>
    {
        public BackendConfigurationPnDbContext CreateDbContext() => throw new InvalidOperationException("no database");
    }

    /// <summary>
    /// An IPushNotificationService that runs the real send loop and log of <paramref name="inner"/> with the FCM call
    /// replaced by a delivery, so the calendar notifier can be driven end to end without a Firebase project.
    /// </summary>
    private sealed class FakeFcmPush(PushNotificationService inner) : IPushNotificationService
    {
        public Task SendToSiteAsync(int targetSdkSiteId, string title, string body,
            Dictionary<string, string>? data = null, NotificationDispatchSubject? logSubject = null) =>
            inner.SendAndPruneAsync(targetSdkSiteId, _ => Task.CompletedTask, logSubject);
    }
}
