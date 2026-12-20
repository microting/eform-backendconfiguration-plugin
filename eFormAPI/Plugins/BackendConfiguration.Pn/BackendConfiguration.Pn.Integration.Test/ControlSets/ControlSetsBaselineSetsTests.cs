#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

/// <summary>
/// A tenant with the compliance module switched off sees no change from p3s1: every set and draft route answers 404,
/// and every recording of <see cref="ControlSetsBaselineRecordingTests"/> is reproduced byte for byte with the switch
/// row present and off and the set and draft services registered. Inherits those recordings, so each runs again here;
/// never rewrite a recording from this class.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselineSetsTests : ControlSetsBaselineRecordingTests
{
    private static readonly Type[] Controllers =
        [typeof(ComplianceControlSetsController), typeof(ComplianceTemplateDraftsController)];

    private static readonly string[] NewTables = ["ControlSets", "ControlSetTemplates", "ControlTemplateDrafts"];

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<IComplianceFormWriter, ComplianceFormWriter>();
        services.AddTransient<ITemplateTranslationFiller>(_ => new TemplateTranslationFiller(
            (text, target) => Task.FromResult(new OperationDataResult<string>(true, "", $"[{target}] {text}")),
            NullLogger<TemplateTranslationFiller>.Instance));
        services.AddTransient<ComplianceTemplateService>();
        services.AddTransient<IComplianceTemplateService>(sp => sp.GetRequiredService<ComplianceTemplateService>());
        services.AddTransient<IComplianceControlSetService, ComplianceControlSetService>();
        services.AddTransient<IComplianceTemplateDraftService, ComplianceTemplateDraftService>();
    }

    /// <summary>Runs after the inherited scene: the switch row exists and reads off.</summary>
    [SetUp]
    public async Task SwitchedOff() => await SwitchOffAsync();

    private static IEnumerable<MethodInfo> Actions() => Controllers
        .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        .Where(m => m.IsDefined(typeof(HttpMethodAttribute), true));

    [Test]
    public async Task EverySetAndDraftRoute_Answers404()
    {
        var routes = Actions().SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>())
            .Select(a => $"{a.HttpMethods.Single()} {a.Template}").ToList();
        Assert.That(routes, Is.EquivalentTo(new[]
        {
            "GET sets", "GET sets/{id:int}", "POST sets", "PUT sets/{id:int}", "DELETE sets/{id:int}",
            "POST sets/{id:int}/copy", "PUT sets/{id:int}/templates", "PUT templates/{id:int}/draft",
            "GET templates/{id:int}/draft", "POST templates/{id:int}/publish"
        }), "every route of the step is checked");

        foreach (var action in Actions())
        {
            var hasFilter = new MemberInfo[] { action, action.DeclaringType! }
                .Any(m => m.GetCustomAttributes<ServiceFilterAttribute>().Any(f => f.ServiceType == typeof(ComplianceModuleFilter)));
            Assert.That(hasFilter, Is.True, $"{action.DeclaringType!.Name}.{action.Name} carries the filter");
            Assert.That(action.DeclaringType!.GetCustomAttributes<RouteAttribute>().Single().Template,
                Is.EqualTo("api/backend-configuration-pn/compliance-module"));

            await using var db = CreateFreshBackendConfigurationDbContext();
            var context = new ActionExecutingContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(),
                    new ControllerActionDescriptor { MethodInfo = action, ControllerTypeInfo = action.DeclaringType.GetTypeInfo() }),
                new List<IFilterMetadata>(), new Dictionary<string, object?>(), controller: new object());
            var reached = false;
            await new ComplianceModuleFilter(db).OnActionExecutionAsync(context, () =>
            {
                reached = true;
                return Task.FromResult<ActionExecutedContext>(null!);
            });
            Assert.That(reached, Is.False, action.Name);
            Assert.That(context.Result, Is.InstanceOf<NotFoundResult>(), action.Name);
        }

        foreach (var table in NewTables)
        {
            Assert.That(await CountRowsAsync(table), Is.Zero, $"{table} stays empty");
        }
    }

    /// <summary>
    /// The read recordings once more in one test, after every new route was refused: refusing writes nothing, so the
    /// tenant's screens are as recorded and the new tables stay empty. (Each recording also runs on its own here, by
    /// inheritance.)
    /// </summary>
    [Test]
    public async Task Recordings_StillMatch()
    {
        await EverySetAndDraftRoute_Answers404();

        await Record_NavigationMenu();
        foreach (var property in new[] { "p1", "p2", "p3" })
        {
            await Record_CalendarGetTasksForWeek(property);
            await Record_CalendarIndex(property);
            await Record_TaskWizardIndex(property);
            await Record_CompliancesIndex(property);
        }

        await Record_WorkerTags("null");
        await Record_WorkerTags("p1");
        await Record_ReportPickers();

        foreach (var table in NewTables)
        {
            Assert.That(await CountRowsAsync(table), Is.Zero, $"{table} stays empty");
        }
    }
}
