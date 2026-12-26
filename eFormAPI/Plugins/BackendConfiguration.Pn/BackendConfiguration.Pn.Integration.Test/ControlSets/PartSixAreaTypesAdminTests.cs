#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using System.Security.Claims;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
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
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NSubstitute;

/// <summary>
/// The area types' routes answer 404 while the compliance module is off, also with the shared-areas setting on,
/// without running their action or writing a row, and only an admin passes their authorization. A tenant that never
/// turned the module on sees nothing new.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartSixAreaTypesAdminTests : AreaTypesTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    private static readonly (string Action, string Method, string Template)[] Routes =
    [
        ("Index", "GET", "area-types"),
        // R2: the "n navne · Bruges på n ejendomme" line.
        ("Usage", "GET", "area-types/usage"),
        ("Create", "POST", "area-types"),
        ("Update", "PUT", "area-types/{id:int}"),
        ("Close", "PUT", "area-types/{id:int}/close"),
        ("Reopen", "PUT", "area-types/{id:int}/reopen"),
        ("Delete", "DELETE", "area-types/{id:int}"),
        ("SetLocationType", "PUT", "shared-locations/{id:int}/type")
    ];

    private static MethodInfo ActionOf(string name) =>
        typeof(AreaTypesController).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(m => m.Name == name);

    [Test]
    public void AreaTypesController_Routes_AdminAndFilter()
    {
        var controller = typeof(AreaTypesController);
        var actions = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .SelectMany(a => a.HttpMethods.Select(method => (m.Name, method, a.Template!))))
            .OrderBy(x => x.Name)
            .ToList();
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
            Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin));
            Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                Is.EqualTo(typeof(ComplianceModuleFilter)));
            Assert.That(actions, Is.EqualTo(Routes.OrderBy(x => x.Action).ToList()));
        });
    }

    [TestCase("off")]
    [TestCase("sharedOnModuleOff")]
    public async Task EveryNewRoute_Answers404(string state)
    {
        await SetSwitchStateAsync(state);
        // A type to act on, written as the module would have before it was switched off.
        int typeId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var type = new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.AreaType
            {
                Name = "Farestald", NameKey = "farestald", Kind = PropertyLocationKind.Stable, SortOrder = 1024
            };
            await type.Create(db);
            typeId = type.Id;
        }

        var typesBefore = await CountRowsAsync("AreaTypes");
        var versionsBefore = await CountRowsAsync("AreaTypeVersions");
        var modulesBefore = await CountRowsAsync("AreaTypeModules");

        foreach (var (name, method, template) in Routes)
        {
            var (result, reached) = await RequestThroughFilterAsync(ActionOf(name), typeId);
            Assert.That(result, Is.InstanceOf<NotFoundResult>(), $"{state}: {method} {template}");
            Assert.That(reached, Is.False, $"{state}: {method} {template}: the action did not run");
        }

        Assert.That(await CountRowsAsync("AreaTypes"), Is.EqualTo(typesBefore));
        Assert.That(await CountRowsAsync("AreaTypeVersions"), Is.EqualTo(versionsBefore));
        Assert.That(await CountRowsAsync("AreaTypeModules"), Is.EqualTo(modulesBefore));
        await using var read = CreateFreshBackendConfigurationDbContext();
        var row = read.AreaTypes.Single(x => x.Id == typeId);
        Assert.That((row.Name, row.ClosedAt, row.WorkflowState),
            Is.EqualTo(("Farestald", (DateTime?)null, (string?)Microting.eForm.Infrastructure.Constants.Constants.WorkflowStates.Created)));
    }

    [Test]
    public async Task NonAdmin_Forbidden()
    {
        await using var provider = new ServiceCollection().AddLogging().AddAuthorizationCore().BuildServiceProvider();
        var authorization = provider.GetRequiredService<IAuthorizationService>();
        var policies = new DefaultAuthorizationPolicyProvider(Options.Create(new AuthorizationOptions()));
        var controller = typeof(AreaTypesController);
        foreach (var (name, method, template) in Routes)
        {
            var action = ActionOf(name);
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
    /// services, then <see cref="ComplianceModuleFilter"/> runs, and the action only if the filter lets it. Copied
    /// from <see cref="PartSixBaselineAdminTests"/>, with the area types' services.
    /// </summary>
    private async Task<(IActionResult? Result, bool Reached)> RequestThroughFilterAsync(MethodInfo action, int typeId)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton(Substitute.For<IBackendConfigurationLocalizationService>());
        services.AddSingleton(Substitute.For<IUserService>());
        AreaTypesRegistrations.Add(services);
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
                    .Select(p => p.ParameterType == typeof(int) ? typeId
                        : p.ParameterType == typeof(AreaTypeCreateModel)
                            ? new AreaTypeCreateModel { Name = "Klimastald", Kind = PropertyLocationKind.Stable }
                        : p.ParameterType == typeof(AreaTypeUpdateModel)
                            ? new AreaTypeUpdateModel { Name = "Omdøbt" }
                        : p.ParameterType == typeof(SharedLocationService)
                            ? scope.ServiceProvider.GetRequiredService<SharedLocationService>()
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
