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
/// The discard route of fix round 1 answers 404 while the module is switched off, as every set and draft route does in
/// <see cref="ControlSetsBaselineSetsTests"/> (which pins its own route list and is not edited).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateDraftDiscardBaselineTests : ControlSetsTestBase
{
    [Test]
    public async Task DeleteDraft_SwitchedOff_Answers404()
    {
        await SwitchOffAsync();
        var action = typeof(ComplianceTemplateDraftDiscardController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(m => m.IsDefined(typeof(HttpMethodAttribute), true));
        Assert.That(action.GetCustomAttribute<HttpDeleteAttribute>()?.Template, Is.EqualTo("templates/{id:int}/draft"));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var context = new ActionExecutingContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(),
                new ControllerActionDescriptor { MethodInfo = action, ControllerTypeInfo = action.DeclaringType!.GetTypeInfo() }),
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

        Assert.Multiple(async () =>
        {
            Assert.That(filters, Has.Count.EqualTo(1), "the action carries the module filter");
            Assert.That(reached, Is.False, "the action is not run");
            Assert.That(context.Result, Is.InstanceOf<NotFoundResult>());
            Assert.That(await CountRowsAsync("ControlTemplateDrafts"), Is.Zero);
        });
    }
}
