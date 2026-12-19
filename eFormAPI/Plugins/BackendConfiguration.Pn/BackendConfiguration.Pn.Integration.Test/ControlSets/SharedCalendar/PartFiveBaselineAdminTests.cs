#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Services.ComplianceSharedCalendar;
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

/// <summary>
/// A tenant with the compliance module off (spec, baseline 3): every admin route of the shared calendar answers 404
/// at the filter, and the service refuses as well, so no caller can go round it. The routes are found by reflection,
/// so the routes of later steps (link, sets) are covered as they land.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class PartFiveBaselineAdminTests : SharedCalendarTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        SharedCalendarRegistrations.Add(services);
    }

    [SetUp]
    public async Task SwitchedOff() => await SwitchOffAsync();

    private static IEnumerable<(MethodInfo Action, string Route)> Actions() =>
        typeof(ComplianceSharedCalendarController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Select(a => (m, $"{a.HttpMethods.Single()} {a.Template}")));

    [Test]
    public async Task EveryAdminRoute_Answers404()
    {
        var controller = typeof(ComplianceSharedCalendarController);
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
            Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin));
            Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                Is.EqualTo(typeof(ComplianceModuleFilter)));
            Assert.That(Actions().Select(x => x.Route),
                Is.SupersetOf(new[] { "GET shared-calendars", "GET shared-calendars/{propertyId:int}" }),
                "p5s1's routes are among those checked");
            Assert.That(Actions().Select(x => x.Route), Has.All.Match(@"^[A-Z]+ shared-calendars(/|$)"),
                "under shared-calendars only, clear of status and control-status");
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

        // The service refuses as well, before it reads anything.
        var from = Key(Day(1, DayOfWeek.Monday));
        var to = Key(Day(1, DayOfWeek.Sunday));
        var calls = new Func<SharedCalendarService, Task>[]
        {
            x => x.ListAsync(CancellationToken.None),
            x => x.GetCalendarAsync(PropertyId, from, to, CancellationToken.None),
            x => x.GetCalendarAsync(PropertyId, "bad", null, CancellationToken.None)
        };
        foreach (var call in calls)
        {
            Assert.That(await ComplianceTemplateTestKit.StatusOfAsync(() => RequestAsync(
                async (SharedCalendarService x) => { await call(x); return true; })), Is.EqualTo(404));
        }
    }
}
