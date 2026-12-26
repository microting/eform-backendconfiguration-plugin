#nullable enable
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// Q-R7a: the old "Ny ejendom" endpoint needs the properties_create claim, the claim that already shows the button.
/// The host registers every plugin claim as a policy requiring that claim; the test does the same and asks the
/// authorization service, so a user without the claim is refused and an administrator (who gets all plugin claims) is
/// not. The other actions of the controller keep their attributes.
/// </summary>
[TestFixture]
public class PropertiesCreatePolicyTests
{
    private static AuthorizeAttribute CreatePolicy() =>
        typeof(PropertiesController).GetMethod(nameof(PropertiesController.Create))!
            .GetCustomAttributes<AuthorizeAttribute>().Single();

    private static async Task<bool> AllowedAsync(params Claim[] claims)
    {
        var services = new ServiceCollection().AddLogging().AddAuthorizationCore(options =>
            options.AddPolicy(BackendConfigurationClaims.CreateProperties,
                policy => policy.RequireClaim(BackendConfigurationClaims.CreateProperties, AuthConsts.ClaimDefaultValue)));
        await using var provider = services.BuildServiceProvider();
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        var result = await provider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(user, null, CreatePolicy().Policy!);
        return result.Succeeded;
    }

    [Test]
    public void Create_RequiresTheCreatePropertiesPolicy()
    {
        Assert.That(CreatePolicy().Policy, Is.EqualTo(BackendConfigurationClaims.CreateProperties));
        Assert.That(BackendConfigurationClaims.CreateProperties, Is.EqualTo("properties_create"));
        Assert.That(typeof(PropertiesController).GetCustomAttributes<AuthorizeAttribute>().Single().Policy, Is.Null,
            "the controller keeps its plain [Authorize]");
    }

    [Test]
    public async Task Create_RefusesAUserWithoutTheClaim_AndAllowsOneWithIt()
    {
        Assert.That(await AllowedAsync(), Is.False);
        Assert.That(await AllowedAsync(new Claim(BackendConfigurationClaims.CreateProperties, AuthConsts.ClaimDefaultValue)),
            Is.True);
    }

    [Test]
    public void TheOtherActionsAreUnchanged()
    {
        var withPolicy = typeof(PropertiesController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<AuthorizeAttribute>().Any(a => a.Policy != null))
            .Select(m => m.Name);
        Assert.That(withPolicy, Is.EqualTo(new[] { nameof(PropertiesController.Create) }));
        Assert.That(typeof(PropertiesController).GetMethod(nameof(PropertiesController.Create))!
            .IsDefined(typeof(HttpPostAttribute)), Is.True);
    }
}
