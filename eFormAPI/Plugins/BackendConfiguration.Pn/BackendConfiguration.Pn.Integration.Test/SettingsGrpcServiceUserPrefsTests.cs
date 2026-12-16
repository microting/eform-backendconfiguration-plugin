#nullable enable
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.GrpcServices;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.Settings.V1;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>GetUserPrefs / SetUserPrefs (WS-T contract S1, S2, S7): per-worker prefs per (site, app), defaults otherwise.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SettingsGrpcServiceUserPrefsTests : TestBaseSetup
{
    private const int Site = 4301;

    [SetUp]
    public async Task CleanPrefs()
    {
        await BackendConfigurationPnDbContext!.UserNotificationPreferenceVersions.ExecuteDeleteAsync();
        await BackendConfigurationPnDbContext.UserNotificationPreferences.ExecuteDeleteAsync();
    }

    private SettingsGrpcService Sut(int site = Site)
    {
        var resolver = Substitute.For<IGrpcSiteResolver>();
        resolver.GetSdkSiteIdAsync().Returns(site);
        return new SettingsGrpcService(BackendConfigurationPnDbContext!, resolver,
            TestContextLogger<SettingsGrpcService>.Instance);
    }

    private static AdhocCallContext Ctx() => new();

    private static AppPrefs Prefs(bool? assigned = null, bool? commented = null, bool? completed = null,
        bool? overdue = null, QuietHours? quiet = null, bool? location = null)
    {
        var prefs = new AppPrefs { QuietHours = quiet };
        if (location != null)
        {
            prefs.LocationOnCompletion = location.Value;
        }

        void Add(NotificationCategory c, bool? on)
        {
            if (on != null) prefs.Categories.Add(new NotificationCategoryPref { Category = c, Enabled = on.Value });
        }

        Add(NotificationCategory.TaskAssigned, assigned);
        Add(NotificationCategory.TaskCommented, commented);
        Add(NotificationCategory.TaskCompleted, completed);
        Add(NotificationCategory.TaskOverdue, overdue);
        return prefs;
    }

    private Task SetAsync(AppPrefs? prefs, string appId = "adhoc", int site = Site) =>
        Sut(site).SetUserPrefs(new SetUserPrefsRequest { AppId = appId, AppPrefs = prefs }, Ctx());

    private async Task<AppPrefs> GetAsync(string appId = "adhoc", int site = Site) =>
        (await Sut(site).GetUserPrefs(new GetUserPrefsRequest { AppId = appId }, Ctx())).AppPrefs;

    private static object[] Shape(AppPrefs p) =>
    [
        string.Join(",", p.Categories.Select(c => $"{(int)c.Category}:{c.Enabled}")),
        p.QuietHours.Enabled, p.QuietHours.StartMinutes, p.QuietHours.EndMinutes, p.LocationOnCompletion,
    ];

    [Test]
    public async Task GetUserPrefs_NoRow_ReturnsTheDefaults()
    {
        Assert.That(Shape(await GetAsync()), Is.EqualTo(new object[] { "1:True,2:True,3:True,4:True", true, 1260, 420, false }));
    }

    [Test]
    public async Task GetUserPrefs_EformApp_ListsNoCategories()
    {
        var prefs = await GetAsync("eform");

        Assert.That(prefs.Categories, Is.Empty);
        Assert.That(prefs.QuietHours.StartMinutes, Is.EqualTo(1260));
    }

    [Test]
    public async Task SetUserPrefs_ReplacesAppPrefs()
    {
        await SetAsync(Prefs(false, true, false, false,
            new QuietHours { Enabled = false, StartMinutes = 1320, EndMinutes = 360 }, location: true));

        Assert.That(Shape(await GetAsync()),
            Is.EqualTo(new object[] { "1:False,2:True,3:False,4:False", false, 1320, 360, true }));
        var row = await BackendConfigurationPnDbContext!.UserNotificationPreferences.AsNoTracking().SingleAsync();
        Assert.That((row.SdkSiteId, row.AppId, row.EformUserId), Is.EqualTo(((int?)Site, "adhoc", (int?)null)));
    }

    [Test]
    public async Task SetUserPrefs_MissingCategory_KeepsStoredValue()
    {
        await SetAsync(Prefs(commented: false));
        await SetAsync(Prefs(overdue: false));

        Assert.That((string)Shape(await GetAsync())[0], Is.EqualTo("1:True,2:False,3:True,4:False"));
    }

    [Test]
    public async Task SetUserPrefs_NonApplicableCategory_IsIgnored()
    {
        var prefs = Prefs(commented: false);
        prefs.Categories.Add(new NotificationCategoryPref { Category = NotificationCategory.Unspecified, Enabled = false });
        await SetAsync(prefs);
        await SetAsync(Prefs(false, false, false, false), "eform");

        Assert.That((string)Shape(await GetAsync())[0], Is.EqualTo("1:True,2:False,3:True,4:True"));
        var eform = await BackendConfigurationPnDbContext!.UserNotificationPreferences.AsNoTracking()
            .SingleAsync(p => p.AppId == "eform");
        Assert.That(new[] { eform.NewTaskEnabled, eform.CommentEnabled, eform.CompletedEnabled, eform.OverdueEnabled },
            Is.All.True);
    }

    [TestCase(1440, 420)]
    [TestCase(-1, 420)]
    [TestCase(1260, 1440)]
    public async Task SetUserPrefs_InvalidMinutes_IsInvalidQuietHours(int start, int end)
    {
        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            SetAsync(Prefs(quiet: new QuietHours { Enabled = true, StartMinutes = start, EndMinutes = end })));

        Assert.That((ex!.StatusCode, ex.Status.Detail), Is.EqualTo((StatusCode.InvalidArgument, "invalid_quiet_hours")));
    }

    [Test]
    public async Task SetUserPrefs_StartEqualsEnd_IsAccepted()
    {
        await SetAsync(Prefs(quiet: new QuietHours { Enabled = true, StartMinutes = 600, EndMinutes = 600 }));

        var prefs = await GetAsync();
        Assert.That((prefs.QuietHours.StartMinutes, prefs.QuietHours.EndMinutes), Is.EqualTo((600, 600)));
    }

    [Test]
    public async Task SetUserPrefs_Twice_IsANoOp()
    {
        var prefs = Prefs(false, quiet: new QuietHours { Enabled = true, StartMinutes = 1200, EndMinutes = 360 });
        await SetAsync(prefs);
        var first = await BackendConfigurationPnDbContext!.UserNotificationPreferences.AsNoTracking().SingleAsync();

        await SetAsync(prefs);

        var again = await BackendConfigurationPnDbContext.UserNotificationPreferences.AsNoTracking().SingleAsync();
        Assert.That((again.Version, again.UpdatedAt), Is.EqualTo((first.Version, first.UpdatedAt)));
        Assert.That(await BackendConfigurationPnDbContext.UserNotificationPreferenceVersions.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task SetUserPrefs_LegacyFieldsOnly_WriteNothing()
    {
        await Sut().SetUserPrefs(new SetUserPrefsRequest
        {
            Language = "da", BiometricEnabled = true, PushEnabled = true, AppId = "adhoc",
        }, Ctx());
        // An old app sends no app_id either.
        await Sut().SetUserPrefs(new SetUserPrefsRequest { Language = "da" }, Ctx());

        Assert.That(await BackendConfigurationPnDbContext!.UserNotificationPreferences.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task SetUserPrefs_EmptyAppId_IsInvalidArgument()
    {
        var ex = await Assert.ThrowsAsync<RpcException>(() => SetAsync(Prefs(false), ""));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
    }

    [Test]
    public async Task GetUserPrefs_EmptyAppId_IsInvalidArgument()
    {
        var ex = await Assert.ThrowsAsync<RpcException>(() => GetAsync(""));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.InvalidArgument));
    }

    [Test]
    public async Task SetUserPrefs_RevivesRemovedRow()
    {
        await SetAsync(Prefs(false));
        var row = await BackendConfigurationPnDbContext!.UserNotificationPreferences.SingleAsync();
        await row.Delete(BackendConfigurationPnDbContext);
        Assert.That((string)Shape(await GetAsync())[0], Is.EqualTo("1:True,2:True,3:True,4:True"), "removed = defaults");

        await SetAsync(Prefs(commented: false));

        var revived = await BackendConfigurationPnDbContext.UserNotificationPreferences.AsNoTracking().SingleAsync();
        Assert.That((revived.Id, revived.WorkflowState), Is.EqualTo((row.Id, Constants.WorkflowStates.Created)));
        Assert.That((string)Shape(await GetAsync())[0], Is.EqualTo("1:False,2:False,3:True,4:True"));
    }

    [Test]
    public async Task SetUserPrefs_UnknownCaller_IsUnauthenticated()
    {
        var ex = await Assert.ThrowsAsync<RpcException>(() => SetAsync(Prefs(false), site: 0));
        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.Unauthenticated));

        var get = await Assert.ThrowsAsync<RpcException>(() => GetAsync(site: 0));
        Assert.That(get!.StatusCode, Is.EqualTo(StatusCode.Unauthenticated));
    }

    [Test]
    public async Task Prefs_FollowTheWorkerAcrossInstalls()
    {
        // The row is keyed on the worker's site, not the install: a second phone reads the same prefs.
        await SetAsync(Prefs(overdue: false));

        Assert.That((string)Shape(await GetAsync())[0], Is.EqualTo("1:True,2:True,3:True,4:False"));
        Assert.That((string)Shape(await GetAsync(site: Site + 1))[0], Is.EqualTo("1:True,2:True,3:True,4:True"));
    }

    [Test]
    public async Task SetUserPrefs_LocationAbsent_KeepsStoredValue()
    {
        await SetAsync(Prefs(location: true));
        await SetAsync(Prefs(commented: false));

        Assert.That((await GetAsync()).LocationOnCompletion, Is.True, "absent = unchanged");

        await SetAsync(Prefs(location: false));
        var prefs = await GetAsync();
        Assert.That((prefs.HasLocationOnCompletion, prefs.LocationOnCompletion), Is.EqualTo((true, false)),
            "an explicit false is stored, and Get always sets the field");
    }
}
