#nullable enable
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>Wiring of <see cref="AdhocNotificationPrefsController"/> (the WS-U contract for the e-mail select).</summary>
[TestFixture]
public class AdhocNotificationPrefsControllerTests
{
    [Test]
    public void Controller_RoutesAndPolicy()
    {
        var type = typeof(AdhocNotificationPrefsController);
        Assert.That(type.GetCustomAttribute<AuthorizeAttribute>()?.Policy,
            Is.EqualTo(BackendConfigurationClaims.AccessBackendConfigurationPlugin));
        Assert.That(type.GetCustomAttribute<RouteAttribute>()?.Template,
            Is.EqualTo("api/backend-configuration-pn/adhoc/notification-prefs"));
        Assert.That(type.GetCustomAttribute<TypeFilterAttribute>(), Is.Null, "any plugin user manages their own");

        string Verb(string method) => type.GetMethod(method)!.GetCustomAttributes()
            .OfType<Microsoft.AspNetCore.Mvc.Routing.HttpMethodAttribute>().Single().HttpMethods.Single();
        Assert.That((Verb("Get"), Verb("Put")), Is.EqualTo(("GET", "PUT")));
    }

    [TestCase(AdhocEmailMode.None, "none")]
    [TestCase(AdhocEmailMode.PerEvent, "perEvent")]
    [TestCase(AdhocEmailMode.DailySummary, "dailySummary")]
    public async Task Get_ReturnsTheModeName(AdhocEmailMode mode, string name)
    {
        var prefs = Substitute.For<IAdhocUserPrefsService>();
        prefs.GetEmailModeAsync().Returns(mode);

        var result = await new AdhocNotificationPrefsController(prefs).Get();

        Assert.That((result.Success, result.Model.EmailMode), Is.EqualTo((true, name)));
    }

    [Test]
    public async Task Put_StoresTheMode()
    {
        var prefs = Substitute.For<IAdhocUserPrefsService>();

        var result = await new AdhocNotificationPrefsController(prefs).Put(new AdhocEmailPrefsModel { EmailMode = "perEvent" });

        Assert.That(result, Is.InstanceOf<OkObjectResult>());
        await prefs.Received(1).SetEmailModeAsync(AdhocEmailMode.PerEvent);
    }

    [TestCase("weekly")]
    [TestCase("PerEvent")]
    [TestCase("")]
    [TestCase(null)]
    public async Task Put_UnknownMode_Is400(string? name)
    {
        var prefs = Substitute.For<IAdhocUserPrefsService>();

        var result = await new AdhocNotificationPrefsController(prefs).Put(new AdhocEmailPrefsModel { EmailMode = name! });

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
        await prefs.DidNotReceiveWithAnyArgs().SetEmailModeAsync(default);
    }
}
