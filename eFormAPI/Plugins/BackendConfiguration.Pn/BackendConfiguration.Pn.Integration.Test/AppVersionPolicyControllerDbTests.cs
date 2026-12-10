#nullable enable
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The PUT must write the plugin's "BackendConfigurationSettings:*" rows itself (UpdateDb keys on the class
/// name and never inserts, so it would silently change nothing).
/// </summary>
[TestFixture]
public class AppVersionPolicyControllerDbTests : TestBaseSetup
{
    private const int FirstUser = 3;
    private const string AndroidKey = "BackendConfigurationSettings:MinAppVersionAndroid";
    private const string IosKey = "BackendConfigurationSettings:MinAppVersionIos";

    [SetUp]
    public async Task CleanRows()
    {
        var db = BackendConfigurationPnDbContext!;
        db.PluginConfigurationValueVersions.RemoveRange(
            db.PluginConfigurationValueVersions.Where(x => x.Name == AndroidKey || x.Name == IosKey));
        db.PluginConfigurationValues.RemoveRange(
            db.PluginConfigurationValues.Where(x => x.Name == AndroidKey || x.Name == IosKey));
        await db.SaveChangesAsync();
    }

    private AppVersionPolicyController Build() =>
        new(Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>(),
            LederTestData.Caller(FirstUser, firstUserId: FirstUser),
            BackendConfigurationPnDbContext!);

    private async Task<string?> ValueOf(string key)
    {
        var db = CreateFreshBackendConfigurationDbContext();
        return (await db.PluginConfigurationValues.AsNoTracking().SingleAsync(x => x.Name == key)).Value;
    }

    [Test]
    public async Task Put_WithNoRows_InsertsBoth()
    {
        var result = await Build().Put(new AppVersionPolicyModel { MinAppVersionAndroid = " 4.1.28 ", MinAppVersionIos = "4.1" });

        Assert.That(result.Success, Is.True);
        Assert.That(await ValueOf(AndroidKey), Is.EqualTo("4.1.28"));
        Assert.That(await ValueOf(IosKey), Is.EqualTo("4.1"));
    }

    [Test]
    public async Task Put_ChangedValue_UpdatesAndKeepsOldValueAsVersion()
    {
        await Build().Put(new AppVersionPolicyModel { MinAppVersionAndroid = "4.0.0", MinAppVersionIos = "4.0.1" });
        var result = await Build().Put(new AppVersionPolicyModel { MinAppVersionAndroid = "5.0.0", MinAppVersionIos = "4.0.1" });

        Assert.That(result.Success, Is.True);
        Assert.That(await ValueOf(AndroidKey), Is.EqualTo("5.0.0"));
        Assert.That(await ValueOf(IosKey), Is.EqualTo("4.0.1"));
        var db = CreateFreshBackendConfigurationDbContext();
        var versions = await db.PluginConfigurationValueVersions.AsNoTracking()
            .Where(x => x.Name == AndroidKey || x.Name == IosKey).ToListAsync();
        Assert.That(versions, Has.Count.EqualTo(1));
        Assert.That(versions[0].Name, Is.EqualTo(AndroidKey));
        Assert.That(versions[0].Value, Is.EqualTo("4.0.0"));
    }

    [Test]
    public async Task Put_Empty_ClearsMinimum()
    {
        await Build().Put(new AppVersionPolicyModel { MinAppVersionAndroid = "4.0.0", MinAppVersionIos = "4.0.1" });
        var result = await Build().Put(new AppVersionPolicyModel { MinAppVersionAndroid = "", MinAppVersionIos = "  " });

        Assert.That(result.Success, Is.True);
        Assert.That(await ValueOf(AndroidKey), Is.EqualTo(""));
        Assert.That(await ValueOf(IosKey), Is.EqualTo(""));
    }
}
