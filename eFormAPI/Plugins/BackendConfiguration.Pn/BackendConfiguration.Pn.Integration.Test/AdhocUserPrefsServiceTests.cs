#nullable enable
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>A web user's own e-mail mode for submitted tasks (phase 4): default daily summary, own row only.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocUserPrefsServiceTests : TestBaseSetup
{
    [SetUp]
    public async Task CleanPrefs()
    {
        await BackendConfigurationPnDbContext!.UserNotificationPreferenceVersions.ExecuteDeleteAsync();
        await BackendConfigurationPnDbContext.UserNotificationPreferences.ExecuteDeleteAsync();
    }

    private AdhocUserPrefsService As(int userId)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(userId);
        return new AdhocUserPrefsService(BackendConfigurationPnDbContext!, user);
    }

    [Test]
    public async Task Get_NoRow_IsDailySummary()
    {
        Assert.That(await As(41).GetEmailModeAsync(), Is.EqualTo(AdhocEmailMode.DailySummary));
    }

    [Test]
    public async Task Put_ThenGet_ReturnsTheMode()
    {
        await As(41).SetEmailModeAsync(AdhocEmailMode.PerEvent);
        Assert.That(await As(41).GetEmailModeAsync(), Is.EqualTo(AdhocEmailMode.PerEvent));

        await As(41).SetEmailModeAsync(AdhocEmailMode.None);
        Assert.That(await As(41).GetEmailModeAsync(), Is.EqualTo(AdhocEmailMode.None));
        Assert.That(await BackendConfigurationPnDbContext!.UserNotificationPreferences.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Put_WritesOnlyTheCallersRow()
    {
        await As(41).SetEmailModeAsync(AdhocEmailMode.None);

        Assert.That(await As(42).GetEmailModeAsync(), Is.EqualTo(AdhocEmailMode.DailySummary));
        var row = await BackendConfigurationPnDbContext!.UserNotificationPreferences.AsNoTracking().SingleAsync();
        Assert.That((row.EformUserId, row.SdkSiteId, row.AppId), Is.EqualTo(((int?)41, (int?)null, (string?)null)));
    }

    [Test]
    public async Task Put_SameModeTwice_WritesOneVersion()
    {
        await As(41).SetEmailModeAsync(AdhocEmailMode.PerEvent);
        await As(41).SetEmailModeAsync(AdhocEmailMode.PerEvent);

        Assert.That(await BackendConfigurationPnDbContext!.UserNotificationPreferenceVersions.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Put_RevivesARemovedRow()
    {
        await As(41).SetEmailModeAsync(AdhocEmailMode.PerEvent);
        var row = await BackendConfigurationPnDbContext!.UserNotificationPreferences.SingleAsync();
        await row.Delete(BackendConfigurationPnDbContext);
        Assert.That(await As(41).GetEmailModeAsync(), Is.EqualTo(AdhocEmailMode.DailySummary));

        await As(41).SetEmailModeAsync(AdhocEmailMode.PerEvent);

        Assert.That((await BackendConfigurationPnDbContext.UserNotificationPreferences.AsNoTracking().ToListAsync())
            .Select(r => r.Id), Is.EqualTo(new[] { row.Id }));
        Assert.That(await As(41).GetEmailModeAsync(), Is.EqualTo(AdhocEmailMode.PerEvent));
    }
}
