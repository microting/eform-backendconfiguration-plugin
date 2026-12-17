#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// Every controller of the compliance module (route under <c>api/backend-configuration-pn/compliance-module</c>) is
/// admin only and answers 404 while the module is off (<see cref="ComplianceModuleFilter"/>). The status controller
/// is the one exception to the filter: GET reports the switch, and PUT, which turns it on, cannot sit behind a
/// filter that refuses while off; PUT is first user only instead. Enumerated by reflection, so the controllers of
/// later tasks are covered too.
/// </summary>
[TestFixture]
public class ComplianceModuleControllersTests
{
    internal const string RoutePrefix = "api/backend-configuration-pn/compliance-module";

    internal static List<Type> ComplianceModuleControllers() =>
        typeof(EformBackendConfigurationPlugin).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => t.GetCustomAttributes<RouteAttribute>().Any(r =>
                r.Template == RoutePrefix || r.Template.StartsWith(RoutePrefix + "/", StringComparison.Ordinal)))
            .ToList();

    internal static IEnumerable<MethodInfo> Actions(Type controller) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.IsDefined(typeof(HttpMethodAttribute), true));

    private static bool HasFilter(MemberInfo member) =>
        member.GetCustomAttributes<ServiceFilterAttribute>().Any(f => f.ServiceType == typeof(ComplianceModuleFilter));

    [Test]
    public void TheStatusControllerIsFound()
    {
        Assert.That(ComplianceModuleControllers(), Does.Contain(typeof(ComplianceModuleStatusController)));
        Assert.That(ComplianceModuleControllers(), Does.Not.Contain(typeof(ComplianceReportController)),
            "the existing compliance-report route is not part of the module");
    }

    [Test]
    public void EveryComplianceModuleController_HasAdminRoleAndFilter()
    {
        Assert.Multiple(() =>
        {
            foreach (var controller in ComplianceModuleControllers())
            {
                var authorize = controller.GetCustomAttributes<AuthorizeAttribute>().ToList();
                Assert.That(authorize.Any(a => a.Roles == EformRole.Admin), Is.True, $"{controller.Name}: admin only");
                Assert.That(controller.IsDefined(typeof(AllowAnonymousAttribute)), Is.False, controller.Name);

                foreach (var action in Actions(controller))
                {
                    Assert.That(action.IsDefined(typeof(AllowAnonymousAttribute)), Is.False,
                        $"{controller.Name}.{action.Name}");
                    if (controller == typeof(ComplianceModuleStatusController))
                    {
                        continue;
                    }

                    Assert.That(HasFilter(controller) || HasFilter(action), Is.True,
                        $"{controller.Name}.{action.Name} answers 404 while the module is off");
                }
            }
        });
    }

    [Test]
    public void StatusController_IsNotBehindTheFilter()
    {
        var controller = typeof(ComplianceModuleStatusController);
        Assert.That(HasFilter(controller), Is.False, "GET status must answer while the module is off");
        Assert.That(Actions(controller).Where(HasFilter), Is.Empty, "PUT status turns the module on while it is off");
        Assert.That(controller.GetCustomAttributes<RouteAttribute>().Single().Template,
            Is.EqualTo(RoutePrefix + "/status"));
    }

    [Test]
    public async System.Threading.Tasks.Task StatusPut_WithoutBody_IsRefused_AndChangesNothing()
    {
        var service = Substitute.For<BackendConfiguration.Pn.Services.ComplianceModule.IComplianceModuleSwitchService>();
        var controller = new ComplianceModuleStatusController(service);

        var result = await controller.Put(null);

        Assert.That(result.Success, Is.False);
        await service.DidNotReceiveWithAnyArgs().SetAsync(default);
    }

    [Test]
    public void StatusPut_HasFirstUserOnly()
    {
        var actions = Actions(typeof(ComplianceModuleStatusController)).ToList();
        var put = actions.Single(m => m.IsDefined(typeof(HttpPutAttribute)));
        var get = actions.Single(m => m.IsDefined(typeof(HttpGetAttribute)));

        Assert.That(put.IsDefined(typeof(FirstUserOnlyAttribute)), Is.True);
        Assert.That(get.IsDefined(typeof(FirstUserOnlyAttribute)), Is.False, "any admin may read the switch");
        Assert.That(typeof(ComplianceModuleStatusController).IsDefined(typeof(FirstUserOnlyAttribute)), Is.False);
    }
}
