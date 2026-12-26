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

/// <summary>
/// The Skabeloner library routes of roadmap S2 answer 404 while the module is switched off, as every folder and
/// template route does in <see cref="ComplianceModuleBaselineTemplatesTests"/> (which pins its own route list and is
/// not edited).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateLibraryBaselineTests : ControlSetsTestBase
{
    private static readonly (string Method, string Template)[] Routes =
    [
        ("DELETE", "folders/{id:int}/tree"), ("POST", "templates/move"), ("GET", "templates/{id:int}/usage")
    ];

    private static IEnumerable<(MethodInfo Action, string Method, string Template)> Actions() =>
        typeof(ComplianceTemplateLibraryController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .SelectMany(a => a.HttpMethods.Select(method => (m, method, a.Template ?? ""))));

    [Test]
    public void EveryRoute_IsOneActionUnderTheModuleRoot()
    {
        Assert.That(typeof(ComplianceTemplateLibraryController).GetCustomAttribute<RouteAttribute>()!.Template,
            Is.EqualTo("api/backend-configuration-pn/compliance-module"));
        Assert.That(Actions().Select(x => (x.Method, x.Template)), Is.EquivalentTo(Routes));
    }

    [Test]
    public async Task EveryRoute_SwitchedOff_Answers404()
    {
        await SwitchOffAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        foreach (var (action, method, template) in Actions())
        {
            var context = new ActionExecutingContext(
                new ActionContext(new DefaultHttpContext(), new RouteData(),
                    new ControllerActionDescriptor
                        { MethodInfo = action, ControllerTypeInfo = action.DeclaringType!.GetTypeInfo() }),
                new List<IFilterMetadata>(), new Dictionary<string, object?>(), controller: new object());
            // Run the filters the action declares, as MVC would: without the module filter the action is reached.
            var filters = new MemberInfo[] { action, action.DeclaringType }
                .SelectMany(m => m.GetCustomAttributes<ServiceFilterAttribute>())
                .Where(f => f.ServiceType == typeof(ComplianceModuleFilter))
                .Select(_ => new ComplianceModuleFilter(db))
                .ToList();
            var reached = false;
            ActionExecutionDelegate next = () =>
            {
                reached = true;
                return Task.FromResult<ActionExecutedContext>(null!);
            };
            foreach (var filter in Enumerable.Reverse(filters))
            {
                var inner = next;
                next = async () =>
                {
                    await filter.OnActionExecutionAsync(context, inner);
                    return null!;
                };
            }
            await next();

            Assert.Multiple(() =>
            {
                Assert.That(filters, Has.Count.EqualTo(1), $"{method} {template}: the action carries the module filter");
                Assert.That(reached, Is.False, $"{method} {template}: the action is not run");
                Assert.That(context.Result, Is.InstanceOf<NotFoundResult>(), $"{method} {template}");
            });
        }
    }
}
