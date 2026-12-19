#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

/// <summary>
/// A tenant with the compliance module off after p3s5: the own points route is unreachable (404), the service
/// refuses as well, part 2's template list reads and writes no own points table, and nothing is created.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselineOwnPointsTests : ControlSetsTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IComplianceFormWriter, ComplianceFormWriter>();
        services.AddTransient<ITaskWizardCoreCreator>(sp =>
            (BackendConfigurationTaskWizardService)sp.GetRequiredService<IBackendConfigurationTaskWizardService>());
        ComplianceRolloutRegistrations.Add(services);
        ComplianceOwnPointsRegistrations.Add(services);
    }

    [SetUp]
    public async Task SwitchedOff() => await SwitchOffAsync();

    private static IEnumerable<(MethodInfo Action, string Route)> Actions() =>
        typeof(ComplianceOwnPointsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Select(a => (m, $"{a.HttpMethods.Single()} {a.Template}")));

    [Test]
    public async Task EveryOwnPointsRoute_Answers404()
    {
        var controller = typeof(ComplianceOwnPointsController);
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
            Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin),
                "administrators only");
            Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                Is.EqualTo(typeof(ComplianceModuleFilter)));
            Assert.That(Actions().Select(x => x.Route), Is.EquivalentTo(new[] { "POST controls/{linkId:int}/own-points" }));
        });

        foreach (var (action, route) in Actions())
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            var context = new ActionExecutingContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(),
                    new ControllerActionDescriptor { MethodInfo = action, ControllerTypeInfo = controller.GetTypeInfo() }),
                new List<IFilterMetadata>(), new Dictionary<string, object?>(), controller: new object());
            var reached = false;
            await new ComplianceModuleFilter(db).OnActionExecutionAsync(context, () =>
            {
                reached = true;
                return Task.FromResult<ActionExecutedContext>(null!);
            });
            Assert.That(reached, Is.False, route);
            Assert.That(context.Result, Is.InstanceOf<NotFoundResult>(), route);
        }

        // The service refuses as well, so no caller can go round the filter.
        Assert.That(await ComplianceTemplateTestKit.StatusOfAsync(() => RequestAsync(
            (IComplianceOwnPointsService x) => x.CreateAsync(1))), Is.EqualTo(404));
        Assert.That(await CountRowsAsync("ControlOwnPointForms"), Is.Zero, "the table stays empty");
    }
}
