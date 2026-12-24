#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using eFormCore;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Microting.eFormApi.BasePn.Infrastructure.Helpers;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Submit to Til fordeling (§15, phase 4): the property's leaders hear about it, by push when they have the Adhoc app,
/// else by e-mail in the mode of the web user with the worker's address (default: the daily summary at 07:00).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocNotificationSubmittedTests : TestBaseSetup
{
    private static readonly DateTime Now = new(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);

    private Core _core = null!;
    private int _property;
    private int _employee;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await db.UserNotificationPreferences.ExecuteDeleteAsync();
        await db.DeviceTokens.ExecuteDeleteAsync();
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        await AdhocTestKit.SetDispatchPushAsync(db, true);
        await AdhocTestKit.SetDispatchEmailAsync(db, true);
        await AdhocTestKit.EnableSubmitOnlyAsync(db);
        _core = await GetCore();
        _employee = AdhocTestKit.NextSiteId();
        _property = await AdhocTestKit.PropertyWithAsync(db, _employee);
    }

    private BackendConfigurationAdhocService Sut()
    {
        var coreHelper = LederTestData.CoreHelper(_core);
        return AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, coreHelper, clock: new FakeTimeProvider(Now),
            leaderEmails: new AdhocLeaderEmailResolver(coreHelper, BaseDbContext, BackendConfigurationPnDbContext!));
    }

    private Task<AdhocTaskModel> SubmitAsync() =>
        Sut().CreateTask(AdhocTestKit.Worker(_employee), new AdhocTaskCreateModel
        {
            Title = "Lækage i stald 3",
            PropertyId = _property,
        });

    private static string NewEmail() => $"{Guid.NewGuid():N}@example.com";

    /// <summary>A live SDK worker with <paramref name="email"/>, on <paramref name="propertyId"/> (default: the fixture's), as a Leder.</summary>
    private async Task<int> LeaderAsync(string email, int? propertyId = null, bool leader = true)
    {
        var site = await LederTestData.LiveWorkerAsync(_core, email);
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, propertyId ?? _property, site.Id);
        if (leader)
        {
            await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, site.Id);
        }

        return site.Id;
    }

    private async Task TokenAsync(int siteId, string appId) =>
        await new DeviceToken
        {
            AppId = appId,
            InstallationId = Guid.NewGuid().ToString("N"),
            FcmToken = $"fcm-{Guid.NewGuid():N}",
            SdkSiteId = siteId,
            Platform = "android",
            CreatedByUserId = 1,
            UpdatedByUserId = 1,
        }.Create(BackendConfigurationPnDbContext!);

    /// <summary>A web login with <paramref name="email"/> and, when given, its e-mail mode row.</summary>
    private async Task<int> WebUserAsync(string email, AdhocEmailMode? mode)
    {
        using var userManager = IdentityTestUtils.CreateRealUserManager(BaseDbContext);
        var login = await LederTestData.LoginAsync(BaseDbContext, userManager);
        await BaseDbContext.Users.Where(u => u.Id == login.Id).ExecuteUpdateAsync(x => x
            .SetProperty(u => u.Email, email).SetProperty(u => u.UserName, email)
            .SetProperty(u => u.NormalizedEmail, email.ToUpperInvariant())
            .SetProperty(u => u.NormalizedUserName, email.ToUpperInvariant()));
        if (mode != null)
        {
            var row = UserNotificationPreferenceDefaults.ForUser(login.Id);
            row.EmailMode = mode.Value;
            row.CreatedByUserId = 1;
            row.UpdatedByUserId = 1;
            await row.Create(BackendConfigurationPnDbContext!);
        }

        return login.Id;
    }

    private async Task<List<AdhocNotification>> RowsAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocNotifications.AsNoTracking()
            .Where(n => n.AdhocTaskId == taskId).OrderBy(n => n.RecipientSiteId).ToListAsync();

    private static JsonElement Payload(AdhocNotification row) => JsonDocument.Parse(row.PayloadJson).RootElement;

    [Test]
    public async Task Submit_PushDisabled_QueuesNothing()
    {
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, DeviceAppIds.Adhoc);
        await AdhocTestKit.SetDispatchPushAsync(BackendConfigurationPnDbContext!, false);

        var task = await SubmitAsync();

        Assert.That(await RowsAsync(task.Id), Is.Empty);
    }

    [Test]
    public async Task Submit_EmailFlagOff_QueuesNoLeaderEmail_EvenWithPushOn()
    {
        await LeaderAsync(NewEmail());
        await AdhocTestKit.SetDispatchEmailAsync(BackendConfigurationPnDbContext!, false);

        var task = await SubmitAsync();

        Assert.That(await RowsAsync(task.Id), Is.Empty);
    }

    [Test]
    public async Task Submit_EmailFlagOff_LeaderWithAppStillGetsPush()
    {
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, DeviceAppIds.Adhoc);
        await AdhocTestKit.SetDispatchEmailAsync(BackendConfigurationPnDbContext!, false);

        var task = await SubmitAsync();

        var row = (await RowsAsync(task.Id)).Single();
        Assert.That((row.Channel, row.RecipientSiteId), Is.EqualTo((AdhocNotificationChannel.Push, (int?)leader)));
    }

    [Test]
    public async Task Submit_EmailFlagMissing_QueuesNoLeaderEmail()
    {
        await LeaderAsync(NewEmail());
        await AdhocTestKit.SetSettingAsync(BackendConfigurationPnDbContext!, AdhocSettings.DispatchEmailEnabledName, null);

        var task = await SubmitAsync();

        Assert.That(await RowsAsync(task.Id), Is.Empty);
    }

    [Test]
    public async Task Submit_LeaderWithAdhocToken_GetsPush()
    {
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, DeviceAppIds.Adhoc);

        var task = await SubmitAsync();

        var row = (await RowsAsync(task.Id)).Single();
        Assert.That((row.Type, row.Channel, row.RecipientSiteId, row.Status, row.NextAttemptAt),
            Is.EqualTo((AdhocNotificationType.SubmittedToLeaders, AdhocNotificationChannel.Push, (int?)leader,
                AdhocNotificationStatus.Pending, Now)));
        Assert.That(Payload(row).GetProperty("title").GetString(), Is.EqualTo($"Worker {_employee} har sendt en opgave ind"));
        Assert.That(Payload(row).GetProperty("body").GetString(), Is.EqualTo("Lækage i stald 3 · Adhoc"));
    }

    [Test]
    public async Task Submit_LeaderWithEformTokenOnly_IsTreatedAsWebOnly()
    {
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, "eform");

        var task = await SubmitAsync();

        var row = (await RowsAsync(task.Id)).Single();
        Assert.That(row.Channel, Is.EqualTo(AdhocNotificationChannel.Email));
        Assert.That(Payload(row).GetProperty("mode").GetString(), Is.EqualTo("summary"));
    }

    [Test]
    public async Task Submit_WebLeader_PerEvent_GetsEmailNow()
    {
        var email = NewEmail();
        var userId = await WebUserAsync(email, AdhocEmailMode.PerEvent);
        // The worker's address differs only in case: the match is case-insensitive.
        var leader = await LeaderAsync(email.ToUpperInvariant());

        var task = await SubmitAsync();

        var row = (await RowsAsync(task.Id)).Single();
        Assert.That((row.Channel, row.RecipientSiteId, row.RecipientUserId, row.NextAttemptAt),
            Is.EqualTo((AdhocNotificationChannel.Email, (int?)leader, (int?)userId, Now)));
        var payload = Payload(row);
        Assert.That(payload.GetProperty("mode").GetString(), Is.EqualTo("event"));
        Assert.That(payload.GetProperty("to").GetString(), Is.EqualTo(email.ToUpperInvariant()));
        Assert.That(payload.GetProperty("title").GetString(), Is.EqualTo($"Worker {_employee} har sendt en opgave ind"));
        Assert.That(payload.GetProperty("body").GetString(),
            Is.EqualTo("Lækage i stald 3\n\nOpgaven venter i Adhoc under \"Til fordeling\"."));
    }

    [Test]
    public async Task Submit_WebLeader_Default_GetsSummaryAt0700()
    {
        var email = NewEmail();
        var userId = await WebUserAsync(email, null);
        var leader = await LeaderAsync(email);

        var task = await SubmitAsync();

        var row = (await RowsAsync(task.Id)).Single();
        Assert.That((row.Channel, row.RecipientSiteId, row.RecipientUserId),
            Is.EqualTo((AdhocNotificationChannel.Email, (int?)leader, (int?)userId)));
        Assert.That(row.NextAttemptAt, Is.EqualTo(new DateTime(2026, 12, 11, 6, 0, 0, DateTimeKind.Utc)));
        var payload = Payload(row);
        Assert.That(payload.GetProperty("mode").GetString(), Is.EqualTo("summary"));
        Assert.That(payload.GetProperty("to").GetString(), Is.EqualTo(email));
        Assert.That(payload.GetProperty("subject").GetString(), Is.EqualTo("Adhoc: {n} opgaver venter på fordeling"));
        Assert.That(payload.GetProperty("subjectOne").GetString(), Is.EqualTo("Adhoc: 1 opgave venter på fordeling"));
        Assert.That(payload.GetProperty("line").GetString(),
            Is.EqualTo($"Lækage i stald 3 (sendt ind af Worker {_employee})"));
    }

    [Test]
    public async Task Submit_WebLeader_None_GetsNothing()
    {
        var email = NewEmail();
        await WebUserAsync(email, AdhocEmailMode.None);
        await LeaderAsync(email);

        var task = await SubmitAsync();

        Assert.That(await RowsAsync(task.Id), Is.Empty);
    }

    [Test]
    public async Task Submit_LeaderWithoutWebUser_UsesDefaultSummary()
    {
        var email = NewEmail();
        var leader = await LeaderAsync(email);

        var task = await SubmitAsync();

        var row = (await RowsAsync(task.Id)).Single();
        Assert.That((row.Channel, row.RecipientSiteId, row.RecipientUserId),
            Is.EqualTo((AdhocNotificationChannel.Email, (int?)leader, (int?)null)));
        Assert.That(row.NextAttemptAt, Is.EqualTo(new DateTime(2026, 12, 11, 6, 0, 0, DateTimeKind.Utc)));
        Assert.That(Payload(row).GetProperty("to").GetString(), Is.EqualTo(email));
    }

    [Test]
    public async Task Submit_LeaderWithPhoneOnlyAddress_GetsNothing()
    {
        await LeaderAsync(PhoneOnlyLogin.SyntheticEmail("+4520000001"));

        var task = await SubmitAsync();

        Assert.That(await RowsAsync(task.Id), Is.Empty);
        var stored = await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == task.Id);
        Assert.That(stored.Status, Is.EqualTo(AdhocTaskStatus.ToDistribute), "the submission is saved");
    }

    [Test]
    public async Task Submit_NonLeaders_AndOtherPropertyLeaders_GetNothing()
    {
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, DeviceAppIds.Adhoc);
        var colleague = await LeaderAsync(NewEmail(), leader: false);
        await TokenAsync(colleague, DeviceAppIds.Adhoc);
        var otherProperty = (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;
        var elsewhere = await LeaderAsync(NewEmail(), otherProperty);
        await TokenAsync(elsewhere, DeviceAppIds.Adhoc);

        var task = await SubmitAsync();

        Assert.That((await RowsAsync(task.Id)).Select(r => r.RecipientSiteId), Is.EqualTo(new int?[] { leader }));
    }

    [Test]
    public async Task Submit_TheSubmittingLeader_IsNotNotified()
    {
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, DeviceAppIds.Adhoc);
        var other = await LeaderAsync(NewEmail());
        await TokenAsync(other, DeviceAppIds.Adhoc);

        var task = await Sut().CreateTask(AdhocTestKit.Worker(leader),
            new AdhocTaskCreateModel { Title = "Lækage i stald 3", PropertyId = _property });

        Assert.That((await RowsAsync(task.Id)).Select(r => r.RecipientSiteId), Is.Not.Contains((int?)leader));
    }

    [Test]
    public async Task Submit_DedupeKey_IsTypeTaskSiteEvent()
    {
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, DeviceAppIds.Adhoc);

        var task = await SubmitAsync();

        var submitted = await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .SingleAsync(e => e.AdhocTaskId == task.Id && e.Type == AdhocEventType.Submitted);
        Assert.That((await RowsAsync(task.Id)).Single().DedupeKey, Is.EqualTo($"4:{task.Id}:s{leader}:{submitted.Id}"));
    }

    [Test]
    public async Task UnlockedCreate_QueuesNoSubmitted()
    {
        var db = BackendConfigurationPnDbContext!;
        var leader = await LeaderAsync(NewEmail());
        await TokenAsync(leader, DeviceAppIds.Adhoc);
        await db.AdhocRules.ExecuteDeleteAsync();
        await db.AdhocRuleGroups.ExecuteDeleteAsync();

        var task = await Sut().CreateTask(AdhocTestKit.Worker(_employee),
            new AdhocTaskCreateModel { Title = "Skift filter", PropertyId = _property, AssignedWorkerIds = [leader] });

        Assert.That((await RowsAsync(task.Id)).Select(r => r.Type),
            Has.None.EqualTo(AdhocNotificationType.SubmittedToLeaders));
    }
}
