#nullable enable
using System;
using System.Linq;
using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// The plugin's anonymous surface grows by exactly one action, the public shared calendar (part 5). The actions that
/// were anonymous on stable before part 5 are listed by hand, so a new anonymous action anywhere fails this test.
/// </summary>
[TestFixture]
public class AnonymousSurfaceTests
{
    /// <summary>The [AllowAnonymous] actions on origin/stable at 099a30173 (by grep), as "Controller.Action".</summary>
    private static readonly string[] OnStable =
    [
        "CompliancesController.Stats",
        "GoogleDriveController.Notify",
        "InboxHubController.Arrived",
        "InboxHubController.Catalog",
        "InboxHubController.Deliver",
        "InboxHubController.Failed",
        "InboxHubController.Tags",
        "PropertiesController.GetChrInformation",
        "PropertiesController.GetCompanyType"
    ];

    private static readonly Assembly Plugin = typeof(EformBackendConfigurationPlugin).Assembly;

    /// <summary>
    /// Every action (a public instance method MVC would route, inherited from a base controller of the plugin
    /// included) that is anonymous on it or on its controller (or a base of it). Methods of the framework's
    /// <see cref="Controller"/>, <see cref="ControllerBase"/> and <see cref="object"/> are not actions.
    /// </summary>
    private static string[] AnonymousActions() =>
        Plugin.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.DeclaringType?.Assembly == Plugin && m.GetBaseDefinition().DeclaringType?.Assembly == Plugin)
                .Where(m => !m.IsSpecialName && !m.IsDefined(typeof(NonActionAttribute), true))
                .Where(m => t.IsDefined(typeof(AllowAnonymousAttribute), true)
                            || m.IsDefined(typeof(AllowAnonymousAttribute), true))
                .Select(m => $"{t.Name}.{m.Name}"))
            .Distinct()
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

    [Test]
    public void NewAnonymousActions_AreExactlyPublicSharedCalendarGet()
    {
        var anonymous = AnonymousActions();

        Assert.That(anonymous, Is.SupersetOf(OnStable), "the stable list is still found");
        Assert.That(anonymous.Except(OnStable), Is.EqualTo(new[] { "PublicSharedCalendarController.Get" }));
    }

    [Test]
    public void PublicSharedCalendar_IsAnonymous_BehindTheSwitch_OutsideTheAdminRoute()
    {
        var controller = typeof(PublicSharedCalendarController);

        Assert.Multiple(() =>
        {
            Assert.That(controller.IsDefined(typeof(AllowAnonymousAttribute)), Is.True);
            Assert.That(controller.GetCustomAttributes<ServiceFilterAttribute>().Select(x => x.ServiceType),
                Is.EqualTo(new[] { typeof(ComplianceModuleFilter) }));
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template,
                Is.EqualTo("api/backend-configuration-pn/public/shared-calendar"));
            Assert.That(ComplianceModuleControllersTests.ComplianceModuleControllers(), Does.Not.Contain(controller));
        });
    }
}
