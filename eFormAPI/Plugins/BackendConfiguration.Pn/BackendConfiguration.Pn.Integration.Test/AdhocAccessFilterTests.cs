#nullable enable
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>§7.4: with AdhocAccessEnforced on, a web user without any Adhoc role gets 403; everyone else reaches the action.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocAccessFilterTests : TestBaseSetup
{
    private async Task<(IActionResult? Result, bool NextCalled)> RunAsync(AdhocActor actor)
    {
        var actors = Substitute.For<IAdhocActorResolver>();
        actors.ResolveWebAsync().Returns(actor);
        var filter = new AdhocAccessFilter(actors, new AdhocAccessResolver(BackendConfigurationPnDbContext!));
        var actionContext = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
        var context = new ActionExecutingContext(actionContext, [], new Dictionary<string, object?>(), new object());
        var nextCalled = false;

        await filter.OnActionExecutionAsync(context, () =>
        {
            nextCalled = true;
            return Task.FromResult(new ActionExecutedContext(actionContext, [], new object()));
        });

        return (context.Result, nextCalled);
    }

    [Test]
    public async Task AdhocAccessFilter_Enforced_NoRole_Is403()
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);

        var (result, nextCalled) = await RunAsync(AdhocTestKit.WebUser(42));

        Assert.That(result, Is.TypeOf<StatusCodeResult>());
        Assert.That(((StatusCodeResult)result!).StatusCode, Is.EqualTo(403));
        Assert.That(nextCalled, Is.False);
    }

    [Test]
    public async Task AdhocAccessFilter_Enforced_AdhocEnable_Passes()
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);

        var (result, nextCalled) = await RunAsync(AdhocTestKit.WebUser(42, adhocEnable: true));

        Assert.That(result, Is.Null);
        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task AdhocAccessFilter_Enforced_EmployeeSite_Passes()
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, true);
        var property = await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!);
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, property.Id, 84001);

        var (_, nextCalled) = await RunAsync(AdhocTestKit.WebUser(42, false, 84001));

        Assert.That(nextCalled, Is.True);
    }

    [Test]
    public async Task AdhocAccessFilter_NotEnforced_Passes()
    {
        await AdhocTestKit.SetAccessEnforcedAsync(BackendConfigurationPnDbContext!, false);

        var (result, nextCalled) = await RunAsync(AdhocTestKit.WebUser(42));

        Assert.That(result, Is.Null);
        Assert.That(nextCalled, Is.True);
    }
}
