#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using System.Text.Json;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

/// <summary>
/// A tenant with the compliance module off (every tenant today) after p3s2: no place route is reachable, and
/// Halebid's own location tree reads exactly as before. The switch is never written here.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselineLocationsTests : ControlSetsTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    private static readonly (string Method, string Template)[] Routes =
    [
        ("GET", "properties/{propertyId:int}/locations"), ("POST", "properties/{propertyId:int}/locations"),
        ("PUT", "locations/{id:int}"), ("DELETE", "locations/{id:int}"),
        ("GET", "properties/{propertyId:int}/locations/import-tanks"),
        ("POST", "properties/{propertyId:int}/locations/import-tanks")
    ];

    private static IEnumerable<(MethodInfo Action, string Method, string Template)> Actions() =>
        typeof(ComplianceLocationsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .SelectMany(a => a.HttpMethods.Select(method => (m, method, a.Template ?? ""))));

    [Test]
    public async Task EveryLocationRoute_Answers404()
    {
        var controller = typeof(ComplianceLocationsController);
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
            Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin));
            Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                Is.EqualTo(typeof(ComplianceModuleFilter)));
            Assert.That(Actions().Select(x => (x.Method, x.Template)), Is.EquivalentTo(Routes));
        });

        // The fixture's other test writes places on the tenant's own property; these requests name a fresh one.
        var property = await SeedPropertyAsync("Lukketgården");
        var placesBefore = await CountRowsAsync("PropertyLocations");
        var modulesBefore = await CountRowsAsync("PropertyLocationModules");
        foreach (var (action, method, template) in Actions())
        {
            var (result, reached) = await RequestThroughFilterAsync(action, property);
            Assert.That(result, Is.InstanceOf<NotFoundResult>(), $"{method} {template}");
            Assert.That(reached, Is.False, $"{method} {template}: the action did not run");
        }

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.PropertyLocations.CountAsync(x => x.PropertyId == property), Is.Zero);
        Assert.That(await CountRowsAsync("PropertyLocations"), Is.EqualTo(placesBefore));
        Assert.That(await CountRowsAsync("PropertyLocationModules"), Is.EqualTo(modulesBefore));
    }

    [Test]
    public async Task TailBiteLocations_Unchanged()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var tailBite = new TailBiteSetupService(db, new TailBitePropertyLock(db), Substitute.For<ITailBiteAccess>(),
            new TailBiteSnapshotLoader(db), TimeProvider.System);
        await tailBite.EnableAsync(0, PropertyId);
        var root = await db.TailBiteLocations.Where(x => x.PropertyId == PropertyId && x.ParentId == null)
            .Select(x => x.Id).SingleAsync();
        var stable = new TailBiteLocation { PropertyId = PropertyId, ParentId = root, Name = "Stald 1", SortOrder = 1, QrCode = "QR-STALD-1" };
        await stable.Create(db);
        await new TailBiteLocation { PropertyId = PropertyId, ParentId = stable.Id, Name = "Sti 1", SortOrder = 1, QrCode = "QR-STI-1" }
            .Create(db);
        // The read as it was before p3s2: no shared place exists yet.
        var before = JsonSerializer.Serialize(await tailBite.GetTreeAsync(SiteId, PropertyId));

        // Every location route, as a tenant with the module off would send it.
        foreach (var (action, _, _) in Actions())
        {
            await RequestThroughFilterAsync(action, PropertyId);
        }

        Assert.That(JsonSerializer.Serialize(await tailBite.GetTreeAsync(SiteId, PropertyId)), Is.EqualTo(before));

        // Shared places on the same property, with the same names, do not reach Halebid's tree either.
        var stableId = (await RequestAsync((IComplianceLocationService x) => x.CreateAsync(PropertyId,
            new PropertyLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald 1" }))).Model;
        await RequestAsync((IComplianceLocationService x) => x.CreateAsync(PropertyId,
            new PropertyLocationCreateModel { ParentId = stableId, Kind = PropertyLocationKind.Room, Name = "Sti 1" }));
        db.ChangeTracker.Clear();
        Assert.That(JsonSerializer.Serialize(await tailBite.GetTreeAsync(SiteId, PropertyId)), Is.EqualTo(before));
    }

    /// <summary>
    /// One request as MVC runs it once routing has picked the action: the controller is built from the request's
    /// services, then <see cref="ComplianceModuleFilter"/> runs, and the action only if the filter lets it.
    /// </summary>
    private async Task<(IActionResult? Result, bool Reached)> RequestThroughFilterAsync(MethodInfo action, int propertyId)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => CreateFreshBackendConfigurationDbContext());
        services.AddSingleton(Substitute.For<IBackendConfigurationLocalizationService>());
        services.AddTransient<IComplianceLocationService, ComplianceLocationService>();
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
                    .Select(p => p.ParameterType == typeof(int) ? propertyId
                        : p.ParameterType == typeof(bool) ? true
                        : p.ParameterType == typeof(List<string>) ? new List<string> { "Gylletank 1" }
                        : p.ParameterType == typeof(PropertyLocationCreateModel)
                            ? new PropertyLocationCreateModel { Kind = PropertyLocationKind.Stable, Name = "Stald" }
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
