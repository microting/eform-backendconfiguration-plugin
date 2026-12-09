#nullable enable
using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Helpers.PluginDbOptions;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Per-customer minimum app versions: anyone signed in reads, only the first user writes. No database.</summary>
[TestFixture]
public class AppVersionPolicyControllerTests
{
    private const int FirstUser = 3;
    private const int OtherUser = 9;

    private static (AppVersionPolicyController Controller, BackendConfigurationBaseSettings Settings) Build(int userId)
    {
        var settings = new BackendConfigurationBaseSettings { MinAppVersionAndroid = "4.0.0", MinAppVersionIos = "4.0.1" };
        var options = Substitute.For<IPluginDbOptions<BackendConfigurationBaseSettings>>();
        options.Value.Returns(settings);
        options.UpdateDb(Arg.Any<Action<BackendConfigurationBaseSettings>>(), Arg.Any<IPluginDbContext>(), Arg.Any<int>())
            .Returns(ci =>
            {
                ci.Arg<Action<BackendConfigurationBaseSettings>>()(settings);
                return Task.CompletedTask;
            });
        var controller = new AppVersionPolicyController(options, LederTestData.Caller(userId, firstUserId: FirstUser), null!);
        return (controller, settings);
    }

    [Test]
    public async Task Get_FirstUser_CanEditTrue()
    {
        var (c, _) = Build(FirstUser);
        var result = await c.Get();
        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.CanEdit, Is.True);
        Assert.That(result.Model.MinAppVersionAndroid, Is.EqualTo("4.0.0"));
        Assert.That(result.Model.MinAppVersionIos, Is.EqualTo("4.0.1"));
    }

    [Test]
    public async Task Get_OtherAdmin_CanEditFalse()
    {
        var (c, _) = Build(OtherUser);
        var result = await c.Get();
        Assert.That(result.Model.CanEdit, Is.False);
    }

    [Test]
    public async Task Put_Valid_PersistsAndGetReturnsNewValues()
    {
        var (c, s) = Build(FirstUser);
        var put = await c.Put(new AppVersionPolicyModel { MinAppVersionAndroid = " 4.1.28 ", MinAppVersionIos = "4.1" });
        Assert.That(put.Success, Is.True);
        Assert.That(s.MinAppVersionAndroid, Is.EqualTo("4.1.28"));
        Assert.That(s.MinAppVersionIos, Is.EqualTo("4.1"));
        var get = await c.Get();
        Assert.That(get.Model.MinAppVersionAndroid, Is.EqualTo("4.1.28"));
        Assert.That(get.Model.MinAppVersionIos, Is.EqualTo("4.1"));
    }

    [TestCase("4.x")]
    [TestCase("latest")]
    [TestCase("4.1.28.1.2")]
    public async Task Put_Invalid_FailsAndLeavesValues(string bad)
    {
        foreach (var model in new[]
                 {
                     new AppVersionPolicyModel { MinAppVersionAndroid = bad, MinAppVersionIos = "4.1.0" },
                     new AppVersionPolicyModel { MinAppVersionAndroid = "4.1.0", MinAppVersionIos = bad }
                 })
        {
            var (c, s) = Build(FirstUser);
            var result = await c.Put(model);
            Assert.That(result.Success, Is.False);
            Assert.That(s.MinAppVersionAndroid, Is.EqualTo("4.0.0"));
            Assert.That(s.MinAppVersionIos, Is.EqualTo("4.0.1"));
        }
    }

    [Test]
    public async Task Put_Empty_ClearsMinimum()
    {
        var (c, s) = Build(FirstUser);
        var put = await c.Put(new AppVersionPolicyModel { MinAppVersionAndroid = "", MinAppVersionIos = "  " });
        Assert.That(put.Success, Is.True);
        Assert.That(s.MinAppVersionAndroid, Is.EqualTo(""));
        Assert.That(s.MinAppVersionIos, Is.EqualTo(""));
    }

    [Test]
    public async Task Put_NullBody_FailsAndLeavesValues()
    {
        var (c, s) = Build(FirstUser);
        var result = await c.Put(null);
        Assert.That(result.Success, Is.False);
        Assert.That(s.MinAppVersionAndroid, Is.EqualTo("4.0.0"));
        Assert.That(s.MinAppVersionIos, Is.EqualTo("4.0.1"));
    }

    [Test]
    public void Put_CarriesFirstUserOnly_GetIsOpenToSignedInUsers()
    {
        var put = typeof(AppVersionPolicyController).GetMethod(nameof(AppVersionPolicyController.Put))!;
        Assert.That(put.IsDefined(typeof(FirstUserOnlyAttribute)), Is.True);
        Assert.That(typeof(AppVersionPolicyController).IsDefined(typeof(FirstUserOnlyAttribute)), Is.False, "GET stays open to any signed-in user");
        Assert.That(typeof(AppVersionPolicyController).GetCustomAttribute<AuthorizeAttribute>(), Is.Not.Null);
        Assert.That(typeof(AppVersionPolicyController).GetCustomAttribute<RouteAttribute>()!.Template,
            Is.EqualTo("api/backend-configuration-pn/app-version-policy"));
    }

    [TestCase(OtherUser, true)]
    [TestCase(FirstUser, false)]
    public async Task FirstUserOnlyFilter_RefusesEveryoneButTheFirstUser(int userId, bool forbidden)
    {
        var context = ArchiveManagerAttributeTests.Context(ArchiveManagerAttributeTests.SignedIn(),
            Substitute.For<BackendConfiguration.Pn.Services.ArchiveAccess.IArchiveAccessService>(),
            LederTestData.Caller(userId, firstUserId: FirstUser));
        await new FirstUserOnlyAttribute().OnAuthorizationAsync(context);
        if (forbidden)
        {
            Assert.That(context.Result, Is.TypeOf<StatusCodeResult>()
                .With.Property(nameof(StatusCodeResult.StatusCode)).EqualTo(StatusCodes.Status403Forbidden));
        }
        else
        {
            Assert.That(context.Result, Is.Null);
        }
    }
}
