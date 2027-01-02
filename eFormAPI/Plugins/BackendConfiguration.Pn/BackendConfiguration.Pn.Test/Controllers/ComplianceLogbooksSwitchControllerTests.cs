#nullable enable
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// The "Logbøger" switch of the plugin settings page: PUT compliance-module/logbooks-switch. Unlike the module's own
/// status controller it sits behind <see cref="ComplianceModuleFilter"/> (404 while the module is off, so the switch
/// can only be written while it counts), and PUT is first user only, the same 403 as PUT compliance-module/status.
/// </summary>
[TestFixture]
public class ComplianceLogbooksSwitchControllerTests
{
    private static ComplianceLogbooksSwitchController Controller(IComplianceModuleSwitchService service) =>
        new(service) { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };

    [Test]
    public void TheRouteIsUnderTheModule_BehindTheFilter_AndPutIsFirstUserOnly()
    {
        var controller = typeof(ComplianceLogbooksSwitchController);
        var put = ComplianceModuleControllersTests.Actions(controller).Single();

        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttributes(typeof(RouteAttribute), false).Cast<RouteAttribute>().Single().Template,
                Is.EqualTo(ComplianceModuleControllersTests.RoutePrefix + "/logbooks-switch"));
            Assert.That(ComplianceModuleControllersTests.ComplianceModuleControllers(), Does.Contain(controller));
            Assert.That(controller.GetCustomAttributes(typeof(ServiceFilterAttribute), false).Cast<ServiceFilterAttribute>()
                .Any(f => f.ServiceType == typeof(ComplianceModuleFilter)), Is.True, "404 while the module is off");
            Assert.That(put.IsDefined(typeof(HttpPutAttribute), false), Is.True);
            Assert.That(put.IsDefined(typeof(FirstUserOnlyAttribute), false), Is.True, "the same 403 as the module switch");
        });
    }

    [Test]
    public async Task Put_WithoutBody_IsRefused_AndChangesNothing()
    {
        var service = Substitute.For<IComplianceModuleSwitchService>();

        var result = await Controller(service).Put(null);

        Assert.That(result.Success, Is.False);
        await service.DidNotReceiveWithAnyArgs().SetLogbooksAsync(default);
    }

    [TestCase(true)]
    [TestCase(false)]
    public async Task Put_PassesTheWantedStateToTheService(bool enabled)
    {
        var service = Substitute.For<IComplianceModuleSwitchService>();
        service.SetLogbooksAsync(enabled, Arg.Any<CancellationToken>()).Returns(new OperationResult(true));

        var result = await Controller(service).Put(new ComplianceLogbooksSwitchModel { Enabled = enabled });

        Assert.That(result.Success, Is.True);
        await service.Received(1).SetLogbooksAsync(enabled, Arg.Any<CancellationToken>());
        await service.DidNotReceiveWithAnyArgs().SetAsync(default);
    }
}
