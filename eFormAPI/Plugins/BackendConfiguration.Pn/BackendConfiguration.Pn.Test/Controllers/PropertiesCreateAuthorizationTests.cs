#nullable enable
using System.Linq;
using System.Reflection;
using System.Security.Claims;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// Q-R7a (René: A): the old "Ny ejendom" endpoint is for the admin role only. A non-admin is refused even when their
/// group holds the properties_create permission. The controller's class and method attributes are combined as MVC's
/// authorization filter does and checked by the real authorization service. The other actions keep their attributes.
/// </summary>
[TestFixture]
public class PropertiesCreateAuthorizationTests
{
    private static MethodInfo CreateAction =>
        typeof(PropertiesController).GetMethod(nameof(PropertiesController.Create))!;

    private static async Task<bool> CreateAllowedAsync(params Claim[] claims)
    {
        await using var provider = new ServiceCollection().AddLogging().AddAuthorizationCore().BuildServiceProvider();
        var policyProvider = new DefaultAuthorizationPolicyProvider(Options.Create(new AuthorizationOptions()));
        var attributes = typeof(PropertiesController).GetCustomAttributes<AuthorizeAttribute>()
            .Concat(CreateAction.GetCustomAttributes<AuthorizeAttribute>());
        var policy = await AuthorizationPolicy.CombineAsync(policyProvider, attributes);
        var user = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        var result = await provider.GetRequiredService<IAuthorizationService>().AuthorizeAsync(user, null, policy!);
        return result.Succeeded;
    }

    private static Claim Role(string role) => new(ClaimTypes.Role, role);

    [Test]
    public void Create_IsAdminRoleOnly()
    {
        var attribute = CreateAction.GetCustomAttributes<AuthorizeAttribute>().Single();
        Assert.That(attribute.Roles, Is.EqualTo(EformRole.Admin));
        Assert.That(attribute.Policy, Is.Null);
        Assert.That(CreateAction.IsDefined(typeof(HttpPostAttribute)), Is.True);
    }

    [Test]
    public async Task Create_AllowsAnAdmin()
    {
        Assert.That(await CreateAllowedAsync(Role(EformRole.Admin)), Is.True);
    }

    [Test]
    public async Task Create_RefusesANonAdmin_EvenWithTheCreatePropertiesPermission()
    {
        Assert.That(await CreateAllowedAsync(Role(EformRole.User)), Is.False);
        Assert.That(await CreateAllowedAsync(Role(EformRole.User),
            new Claim(BackendConfigurationClaims.CreateProperties, AuthConsts.ClaimDefaultValue)), Is.False);
    }
}
