#nullable enable
using System.Linq;
using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// R6's property card reads: under the compliance module (so <see cref="ComplianceModuleControllersTests"/> holds them
/// to admin only and the module switch), read-only, and on the paths the card calls.
/// </summary>
[TestFixture]
public class CompliancePropertyCardControllerTests
{
    private static string? GetTemplate(string action) =>
        typeof(CompliancePropertyCardController).GetMethod(action)!.GetCustomAttribute<HttpGetAttribute>()?.Template;

    [Test]
    public void Routes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ComplianceModuleControllersTests.ComplianceModuleControllers(),
                Does.Contain(typeof(CompliancePropertyCardController)));
            Assert.That(typeof(CompliancePropertyCardController).GetCustomAttribute<RouteAttribute>()!.Template,
                Is.EqualTo(ComplianceModuleControllersTests.RoutePrefix));
            Assert.That(GetTemplate("Get"), Is.EqualTo("properties/{id:int}/card"));
            Assert.That(GetTemplate("ClosedAreas"), Is.EqualTo("properties/{id:int}/card/closed-areas"));
            Assert.That(GetTemplate("Controls"), Is.EqualTo("properties/{id:int}/card/controls"));
            Assert.That(ComplianceModuleControllersTests.Actions(typeof(CompliancePropertyCardController))
                .Select(m => m.Name).Order(), Is.EqualTo(new[] { "ClosedAreas", "Controls", "Get" }));
        });
    }
}
