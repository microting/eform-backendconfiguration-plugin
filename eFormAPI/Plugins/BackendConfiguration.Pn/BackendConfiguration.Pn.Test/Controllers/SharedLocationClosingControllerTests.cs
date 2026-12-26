#nullable enable
using System.Linq;
using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Mvc;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// R3's "Afslut" and "Genåbn" routes: under the compliance module (so <see cref="ComplianceModuleControllersTests"/>
/// holds them to admin only and the module switch), and on the paths the property card calls.
/// </summary>
[TestFixture]
public class SharedLocationClosingControllerTests
{
    private static string? PutTemplate(string action) =>
        typeof(SharedLocationClosingController).GetMethod(action)!.GetCustomAttribute<HttpPutAttribute>()?.Template;

    [Test]
    public void Routes()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ComplianceModuleControllersTests.ComplianceModuleControllers(),
                Does.Contain(typeof(SharedLocationClosingController)));
            Assert.That(typeof(SharedLocationClosingController).GetCustomAttribute<RouteAttribute>()!.Template,
                Is.EqualTo(ComplianceModuleControllersTests.RoutePrefix));
            Assert.That(PutTemplate("Close"), Is.EqualTo("shared-locations/{id:int}/close"));
            Assert.That(PutTemplate("Reopen"), Is.EqualTo("shared-locations/{id:int}/reopen"));
            Assert.That(ComplianceModuleControllersTests.Actions(typeof(SharedLocationClosingController))
                .Select(m => m.Name).Order(), Is.EqualTo(new[] { "Close", "Reopen" }));
        });
    }
}
