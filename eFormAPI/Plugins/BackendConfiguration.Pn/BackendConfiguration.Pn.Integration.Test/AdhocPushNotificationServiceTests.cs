using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.PushNotificationService;
using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The adhoc silent-push sender: eform's sender keyed to the adhoc app. Every
/// name is pinned as a literal (see <see cref="PushNotificationServiceTests"/>):
/// the FirebaseApp name is a process-wide key, the credential key is written
/// out of band by a fleet script, and the AppId comes from flutter-adhoc.
///
/// Deliberately NOT [Parallelizable]: it creates and deletes apps in the
/// process-wide FirebaseApp registry.
/// </summary>
[TestFixture]
public class AdhocPushNotificationServiceTests : TestBaseSetup
{
    private const string AdhocFirebaseAppName = "microting-adhoc";
    private const string EformFirebaseAppName = "microting-eform";

    private const string AdhocServiceAccountKeyName =
        "BackendConfigurationSettings:AdhocFirebaseServiceAccountJson";

    private const string EformServiceAccountKeyName =
        "BackendConfigurationSettings:EformFirebaseServiceAccountJson";

    [SetUp]
    [TearDown]
    public void ResetProcessWideState()
    {
        FirebaseApp.GetInstance(AdhocFirebaseAppName)?.Delete();
        FirebaseApp.GetInstance(EformFirebaseAppName)?.Delete();
        PushNotificationService.ResetUnconfiguredWarningsForTests();
    }

    [Test]
    public async Task Missing_credential_warns_once_per_process_and_sends_nothing()
    {
        await SetServiceAccount(AdhocServiceAccountKeyName, "");
        var token = await SeedToken("adhoc-unconfigured", sdkSiteId: 7810, appId: "adhoc");
        var firstLogger = Substitute.For<ILogger<AdhocPushNotificationService>>();
        var secondLogger = Substitute.For<ILogger<AdhocPushNotificationService>>();
        var data = new Dictionary<string, string> { ["type"] = "adhoc_changed" };

        var first = new AdhocPushNotificationService(BackendConfigurationPnDbContext!, firstLogger);
        await first.SendSilentToSiteAsync(7810, data);
        var second = new AdhocPushNotificationService(BackendConfigurationPnDbContext!, secondLogger);
        await second.SendSilentToSiteAsync(7810, data);

        var warnings = Warnings(firstLogger).Concat(Warnings(secondLogger)).ToList();
        var state = await ReadWorkflowState(token.Id);
        Assert.Multiple(() =>
        {
            Assert.That(warnings, Has.Count.EqualTo(1),
                "an unconfigured adhoc sender warns once per process, not per request");
            Assert.That(warnings.Single(), Does.Contain(AdhocServiceAccountKeyName),
                "the warning must name the key an operator has to set");
            Assert.That(state, Is.EqualTo(Constants.WorkflowStates.Created),
                "a disabled sender must not touch the tokens it never sent to");
        });
    }

    [Test]
    public async Task TargetTokenQuery_selects_only_live_adhoc_tokens_of_the_site()
    {
        await SetServiceAccount(AdhocServiceAccountKeyName, "");
        await SeedToken("q-eform", sdkSiteId: 7820, appId: "eform");
        await SeedToken("q-time", sdkSiteId: 7820, appId: "time");
        var removed = await SeedToken("q-adhoc-removed", sdkSiteId: 7820, appId: "adhoc");
        await removed.Delete(BackendConfigurationPnDbContext!);
        var reportOnly = await SeedToken("q-adhoc-report-only", sdkSiteId: 7820, appId: "adhoc");
        reportOnly.FcmToken = "";
        await reportOnly.Update(BackendConfigurationPnDbContext!);
        var live = await SeedToken("q-adhoc-live", sdkSiteId: 7820, appId: "adhoc");
        await SeedToken("q-adhoc-other-site", sdkSiteId: 7821, appId: "adhoc");

        var tokens = await CreateService().TargetTokenQuery(7820).ToListAsync();

        Assert.That(tokens.Select(t => t.FcmToken), Is.EquivalentTo(new[] { live.FcmToken }),
            "the adhoc sender holds the adhoc project's credential: only live adhoc "
            + "tokens of the site may be targeted");
    }

    [Test]
    public async Task Initialisation_creates_microting_adhoc_and_leaves_microting_eform_alone()
    {
        await SetServiceAccount(AdhocServiceAccountKeyName, SyntheticServiceAccountJson.Value);
        await SetServiceAccount(EformServiceAccountKeyName, SyntheticServiceAccountJson.Value);
        try
        {
            var logger = Substitute.For<ILogger<AdhocPushNotificationService>>();

            _ = new AdhocPushNotificationService(BackendConfigurationPnDbContext!, logger);

            Assert.Multiple(() =>
            {
                Assert.That(FirebaseApp.GetInstance(AdhocFirebaseAppName), Is.Not.Null,
                    $"the adhoc sender must own a Firebase app named '{AdhocFirebaseAppName}'");
                Assert.That(FirebaseApp.GetInstance(EformFirebaseAppName), Is.Null,
                    "the adhoc sender must never create (or reuse) the eform sender's app");
                Assert.That(FirebaseApp.DefaultInstance, Is.Null,
                    "the process-wide default app is shared with every other plugin");
                Assert.That(logger.ReceivedCalls().Count(c => LevelOf(c) >= LogLevel.Warning), Is.Zero,
                    "a usable credential must initialise without warnings or errors");
            });
        }
        finally
        {
            await SetServiceAccount(AdhocServiceAccountKeyName, "");
            await SetServiceAccount(EformServiceAccountKeyName, "");
        }
    }

    [Test]
    public async Task Unregistered_adhoc_token_is_pruned()
    {
        await SetServiceAccount(AdhocServiceAccountKeyName, "");
        var gone = await SeedToken("prune-gone", sdkSiteId: 7830, appId: "adhoc");
        var healthy = await SeedToken("prune-healthy", sdkSiteId: 7830, appId: "adhoc");

        await CreateService().SendAndPruneAsync(7830, deviceToken =>
                deviceToken.FcmToken == gone.FcmToken
                    ? Task.FromException(Fcm(MessagingErrorCode.Unregistered))
                    : Task.CompletedTask,
            logSubject: null);

        var goneState = await ReadWorkflowState(gone.Id);
        var healthyState = await ReadWorkflowState(healthy.Id);
        Assert.Multiple(() =>
        {
            Assert.That(goneState, Is.EqualTo(Constants.WorkflowStates.Removed),
                "an unregistered adhoc token is retired by the shared prune rule");
            Assert.That(healthyState, Is.EqualTo(Constants.WorkflowStates.Created),
                "a delivered token must never be pruned");
        });
    }

    // ---- fixture plumbing --------------------------------------------------

    private AdhocPushNotificationService CreateService() =>
        new(BackendConfigurationPnDbContext!, Substitute.For<ILogger<AdhocPushNotificationService>>());

    private static LogLevel? LevelOf(NSubstitute.Core.ICall call) =>
        call.GetMethodInfo().Name == nameof(ILogger.Log) ? (LogLevel)call.GetArguments()[0]! : null;

    private static IEnumerable<string> Warnings(ILogger logger) =>
        logger.ReceivedCalls()
            .Where(c => LevelOf(c) == LogLevel.Warning)
            .Select(c => c.GetArguments()[2]?.ToString() ?? "");

    /// <summary>Built like PushNotificationServiceTests' key: synthetic, per run, never leaves the process.</summary>
    private static readonly Lazy<string> SyntheticServiceAccountJson = new(() =>
    {
        using var rsa = RSA.Create(2048);
        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["project_id"] = "microting-adhoc-test",
            ["private_key_id"] = "test-key-id",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = "adhoc-test@example.com",
            ["client_id"] = "1234567890",
            ["token_uri"] = "https://oauth2.googleapis.com/token"
        });
    });

    /// <summary>Upserts the configuration row; the SQL dump may not hold it.</summary>
    private async Task SetServiceAccount(string name, string value)
    {
        var row = await BackendConfigurationPnDbContext!.PluginConfigurationValues
            .FirstOrDefaultAsync(x => x.Name == name);

        if (row == null)
        {
            BackendConfigurationPnDbContext.PluginConfigurationValues.Add(new PluginConfigurationValue
            {
                Name = name,
                Value = value,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
                Version = 1,
                WorkflowState = Constants.WorkflowStates.Created,
                CreatedByUserId = 1
            });
        }
        else
        {
            row.Value = value;
        }

        await BackendConfigurationPnDbContext.SaveChangesAsync();
    }

    /// <summary>See PushNotificationServiceTests: FirebaseAdmin exposes no public constructor.</summary>
    private static readonly ConstructorInfo FirebaseMessagingExceptionCtor =
        typeof(FirebaseMessagingException)
            .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic)
            .Single();

    private static FirebaseMessagingException Fcm(MessagingErrorCode code) =>
        (FirebaseMessagingException)FirebaseMessagingExceptionCtor.Invoke(
            [ErrorCode.InvalidArgument, code.ToString(), (MessagingErrorCode?)code, null, null]);

    private async Task<DeviceToken> SeedToken(string token, int sdkSiteId, string appId)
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

    private async Task<string> ReadWorkflowState(int deviceTokenId) =>
        (await BackendConfigurationPnDbContext!.DeviceTokens.AsNoTracking()
            .SingleAsync(t => t.Id == deviceTokenId)).WorkflowState;
}
