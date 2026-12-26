#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using System.Security.Claims;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NSubstitute;

/// <summary>
/// Part 6, release 6a: every route that "Områder" changed or added answers 404 while the compliance module is off, also
/// with the shared-areas setting on, without running its action or writing a row, and only an admin passes its
/// authorization. A tenant that never turned the module on sees nothing new.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartSixBaselineAdminTests : SharedAreasTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    /// <summary>The four part 3 actions that now run on the shared areas, and the two "set modules" actions.</summary>
    private static readonly (Type Controller, string Action, string Method, string Template)[] Routes =
    [
        (typeof(ComplianceLocationsController), "GetTree", "GET", "properties/{propertyId:int}/locations"),
        (typeof(ComplianceLocationsController), "Create", "POST", "properties/{propertyId:int}/locations"),
        (typeof(ComplianceLocationsController), "Update", "PUT", "locations/{id:int}"),
        (typeof(ComplianceLocationsController), "Delete", "DELETE", "locations/{id:int}"),
        (typeof(SharedLocationsController), "SetModules", "PUT", "shared-locations/{id:int}/modules"),
        // R2: "+ / − ‹modul›" on several areas.
        (typeof(SharedLocationsController), "SetModuleOnMany", "PUT", "properties/{propertyId:int}/shared-locations/modules")
    ];

    private static MethodInfo ActionOf(Type controller, string name) =>
        controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(m => m.Name == name);

    [Test]
    public void SharedLocationsController_HasOnlyModuleActions()
    {
        var controller = typeof(SharedLocationsController);
        var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .SelectMany(a => a.HttpMethods.Select(method => (m.Name, method, a.Template))))
            .ToList();
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
            Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin));
            Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                Is.EqualTo(typeof(ComplianceModuleFilter)));
            Assert.That(actions, Is.EqualTo(new[]
            {
                ("SetModules", "PUT", (string?)"shared-locations/{id:int}/modules"),
                ("SetModuleOnMany", "PUT", (string?)"properties/{propertyId:int}/shared-locations/modules")
            }));
            foreach (var (type, name, method, template) in Routes)
            {
                var attribute = ActionOf(type, name).GetCustomAttribute<HttpMethodAttribute>()!;
                Assert.That((attribute.HttpMethods.Single(), attribute.Template), Is.EqualTo((method, template)), name);
            }
        });
    }

    [TestCase("off")]
    [TestCase("sharedOnModuleOff")]
    public async Task EveryChangedOrNewRoute_Answers404(string state)
    {
        await SetSwitchStateAsync(state);
        await SeedHalebidPropertyAsync(PropertyId);
        var placesBefore = await CountRowsAsync("PropertyLocations");
        var modulesBefore = await CountRowsAsync("PropertyLocationModules");

        foreach (var (controller, name, method, template) in Routes)
        {
            var (result, reached) = await RequestThroughFilterAsync(ActionOf(controller, name));
            Assert.That(result, Is.InstanceOf<NotFoundResult>(), $"{state}: {method} {template}");
            Assert.That(reached, Is.False, $"{state}: {method} {template}: the action did not run");
        }

        Assert.That(await CountRowsAsync("PropertyLocations"), Is.EqualTo(placesBefore));
        Assert.That(await CountRowsAsync("PropertyLocationModules"), Is.EqualTo(modulesBefore));
    }

    [Test]
    public async Task NonAdmin_Forbidden()
    {
        await using var provider = new ServiceCollection().AddLogging().AddAuthorizationCore().BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var policies = new DefaultAuthorizationPolicyProvider(Options.Create(new AuthorizationOptions()));
        foreach (var (controller, name, method, template) in Routes)
        {
            var action = ActionOf(controller, name);
            Assert.That(action.IsDefined(typeof(AllowAnonymousAttribute)) || controller.IsDefined(typeof(AllowAnonymousAttribute)),
                Is.False, name);
            var data = controller.GetCustomAttributes(true).OfType<IAuthorizeData>()
                .Concat(action.GetCustomAttributes(true).OfType<IAuthorizeData>()).ToList();
            var policy = (await AuthorizationPolicy.CombineAsync(policies, data))!;
            foreach (var (role, allowed) in new[] { (EformRole.User, false), (EformRole.Admin, true) })
            {
                var principal = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.Name, $"{role}@example.test"), new Claim(ClaimTypes.Role, role)], "Test"));
                Assert.That((await authorization.AuthorizeAsync(principal, null, policy)).Succeeded, Is.EqualTo(allowed),
                    $"{role}: {method} {template}");
            }
        }
    }

    /// <summary>
    /// One request as MVC runs it once routing has picked the action: the controller is built from the request's
    /// services, then <see cref="ComplianceModuleFilter"/> runs, and the action only if the filter lets it.
    /// </summary>
    private async Task<(IActionResult? Result, bool Reached)> RequestThroughFilterAsync(MethodInfo action)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton(Substitute.For<IBackendConfigurationLocalizationService>());
        services.AddTransient<IComplianceLocationService, ComplianceLocationService>();
        services.AddTransient<ITailBiteAreaGuard, TailBiteAreaGuard>();
        services.AddTransient<ITailBitePropertyLock, TailBitePropertyLock>();
        services.AddTransient<SharedLocationService>();
        services.AddScoped<ComplianceModuleFilter>();
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();

        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var controller = (Controller)ActivatorUtilities.CreateInstance(scope.ServiceProvider, action.DeclaringType!);
        var actionContext = new ActionContext(httpContext, new RouteData(),
            new ControllerActionDescriptor { MethodInfo = action, ControllerTypeInfo = action.DeclaringType!.GetTypeInfo() });
        controller.ControllerContext = new ControllerContext(actionContext);
        var context = new ActionExecutingContext(actionContext, new List<IFilterMetadata>(),
            new Dictionary<string, object?>(), controller);

        var reached = false;
        await scope.ServiceProvider.GetRequiredService<ComplianceModuleFilter>().OnActionExecutionAsync(context,
            async () =>
            {
                reached = true;
                var arguments = action.GetParameters()
                    .Select(p => p.ParameterType == typeof(int) ? PropertyId
                        : p.ParameterType == typeof(bool) ? true
                        : p.ParameterType == typeof(SharedLocationService)
                            ? scope.ServiceProvider.GetRequiredService<SharedLocationService>()
                        : p.ParameterType == typeof(SharedLocationCreateModel)
                            ? new SharedLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald" }
                        : p.ParameterType == typeof(SharedLocationModulesModel)
                            ? new SharedLocationModulesModel { Modules = [LocationModule.Compliance] }
                        : (object?)Activator.CreateInstance(p.ParameterType))
                    .ToArray();
                if (action.Invoke(controller, arguments) is Task task)
                {
                    await task;
                }

                return new ActionExecutedContext(actionContext, new List<IFilterMetadata>(), controller);
            });
        return (context.Result, reached);
    }
}
