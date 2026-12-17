namespace BackendConfiguration.Pn.Integration.Test;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// A tenant with the compliance module off, as every tenant is today, sees nothing new: no action of the module
/// answers, the status reads off, and the startup seed plus the host's template pass write no menu row, no flag row
/// and no module data. These tests never touch the flag.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceModuleBaselineTests : ComplianceModuleTestBase
{
    private const string RoutePrefix = "api/backend-configuration-pn/compliance-module";

    /// <summary>Every action of every compliance-module controller except the status one (Tasks 6+ add them).</summary>
    private static List<MethodInfo> GatedActions() =>
        typeof(EformBackendConfigurationPlugin).Assembly.GetTypes()
            .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
            .Where(t => t != typeof(ComplianceModuleStatusController))
            .Where(t => t.GetCustomAttributes<RouteAttribute>().Any(r =>
                r.Template == RoutePrefix || r.Template.StartsWith(RoutePrefix + "/", StringComparison.Ordinal)))
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.IsDefined(typeof(HttpMethodAttribute), true))
            .ToList();

    private async Task<IActionResult?> RunFilterAsync(MethodInfo? action)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var descriptor = action == null
            ? new ActionDescriptor()
            : new ControllerActionDescriptor { MethodInfo = action, ControllerTypeInfo = action.DeclaringType!.GetTypeInfo() };
        var context = new ActionExecutingContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), descriptor),
            new List<IFilterMetadata>(), new Dictionary<string, object?>(), controller: new object());
        var reachedTheAction = false;
        await new ComplianceModuleFilter(db).OnActionExecutionAsync(context, () =>
        {
            reachedTheAction = true;
            return Task.FromResult<ActionExecutedContext>(null!);
        });
        Assert.That(reachedTheAction, Is.False, action?.Name ?? "the filter");
        return context.Result;
    }

    [Test]
    public async Task EveryNewAction_Answers404()
    {
        // The filter itself, so the test means something before the first gated controller exists.
        Assert.That(await RunFilterAsync(null), Is.InstanceOf<NotFoundResult>());

        foreach (var action in GatedActions())
        {
            var hasFilter = new MemberInfo[] { action, action.DeclaringType! }
                .Any(m => m.GetCustomAttributes<ServiceFilterAttribute>().Any(f => f.ServiceType == typeof(ComplianceModuleFilter)));
            Assert.That(hasFilter, Is.True, $"{action.DeclaringType!.Name}.{action.Name} carries the filter");
            Assert.That(await RunFilterAsync(action), Is.InstanceOf<NotFoundResult>(), $"{action.DeclaringType.Name}.{action.Name}");
        }
    }

    [Test]
    public async Task GetStatus_ReturnsFalse()
    {
        var result = await CreateService().GetStatusAsync();

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Enabled, Is.False);
        Assert.That(await FlagRowCountAsync(), Is.EqualTo(0), "reading writes nothing");
    }

    [Test]
    public async Task SeedDatabase_ThenHostTemplatePass_WritesNoRowWithNewE2EId()
    {
        RunSeedDatabase();
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().GetNavigationMenu(null!));
        RunSeedDatabase();

        Assert.That(await EntryItemsAsync(), Is.Empty);
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(0));
        // The seed's menu sync really ran (it swallows its own failures): it gave the Kemi group its icon.
        Assert.That(await BaseDbContext.MenuItems.AsNoTracking()
            .Where(x => x.E2EId == "backend-configuration-pn-chemicals").Select(x => x.IconName).SingleAsync(),
            Is.EqualTo("science"));

        // Control: the pass helper does add a listed template the tenant lacks, so the empty result above is real.
        await HostMenuTemplatePassAsync(new EformBackendConfigurationPlugin().BuildNavigationMenu(true));
        Assert.That(await EntryTemplateCountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task SeedDatabase_WritesNoFlagRow()
    {
        RunSeedDatabase();

        Assert.That(await FlagRowCountAsync(), Is.EqualTo(0));
    }

    [Test]
    public async Task NoControlFoldersOrControlTemplatesOrNewCheckLists()
    {
        await using var before = CreateFreshBackendConfigurationDbContext();
        var folders = await before.ControlFolders.CountAsync();
        var templates = await before.ControlTemplates.CountAsync();
        var checkLists = await MicrotingDbContext!.CheckLists.CountAsync();

        RunSeedDatabase();
        await CreateService().GetStatusAsync();

        await using var after = CreateFreshBackendConfigurationDbContext();
        Assert.That(await after.ControlFolders.CountAsync(), Is.EqualTo(folders));
        Assert.That(await after.ControlTemplates.CountAsync(), Is.EqualTo(templates));
        Assert.That(await MicrotingDbContext.CheckLists.CountAsync(), Is.EqualTo(checkLists));
    }
}
