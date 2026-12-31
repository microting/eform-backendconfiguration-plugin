#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;

/// <summary>
/// A tenant with the compliance module never switched on sees no change from p4s5: every route of the "Rapporter" tab
/// answers 404 (the filter refuses, and so does the service), and every recording of
/// <see cref="ControlReportsBaselineRecordingTests"/> (today's exports, the "controls" refusal and the archive) is
/// reproduced byte for byte with the 4c services registered. Inherits those recordings, so each runs again here; never
/// rewrite a recording from this class.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportRoutesTests : ControlReportsBaselineRecordingTests
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    private static readonly string[] NewRoutes = ControlReportRoutes.NewRoutes;

    private static readonly Type[] Controllers = ControlReportRoutes.Controllers;

    private static IEnumerable<(Type Controller, MethodInfo Action, string Route)> Actions() =>
        ControlReportRoutes.Actions();

    [Test]
    public void TheNewRoutes_AreAdminOnlyBehindTheFilter()
    {
        Assert.Multiple(() =>
        {
            foreach (var controller in Controllers)
            {
                Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
                Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin),
                    "administrators only");
                Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                    Is.EqualTo(typeof(ComplianceModuleFilter)));
            }

            Assert.That(Actions().Select(x => x.Route), Is.EquivalentTo(NewRoutes));
        });
    }

    [TestCaseSource(nameof(NewRoutes))]
    public async Task EveryNewRoute_Answers404(string route)
    {
        Assert.That(await ReachesActionAsync(route), Is.False, $"{route}: the filter refuses while off");

        // The control case: the same route is reached once the switch is on, so the refusal above is the filter's.
        await SwitchOnAsync();
        Assert.That(await ReachesActionAsync(route), Is.True, $"{route}: reached with the switch on");
    }

    /// <summary>
    /// The service refuses as well, so no caller can go round the filter; nothing is rendered. The key is "module
    /// off", not "not found", so the refusal is the switch's and not a missing set.
    /// </summary>
    [Test]
    public async Task EveryNewServiceCall_Answers404()
    {
        var calls = new Func<IControlReportService, Task>[]
        {
            x => x.GetFormAsync(null, CancellationToken.None),
            x => x.GetFormAsync(1, CancellationToken.None),
            x => x.RenderAsync(new ControlReportSpecModel { SetId = 1 }, CancellationToken.None)
        };
        foreach (var call in calls)
        {
            ComplianceRequestException? refused = null;
            try
            {
                await RequestAsync(async (IControlReportService x) =>
                {
                    await call(x);
                    return 0;
                });
            }
            catch (ComplianceRequestException e)
            {
                refused = e;
            }

            Assert.That(refused, Is.Not.Null, "the report service answered while the module is off");
            Assert.That((refused!.StatusCode, refused.ErrorKeys.Single()),
                Is.EqualTo((404, ComplianceRolloutErrors.ModuleOff)));
        }

        Assert.That(FakePdf.Converted, Is.Empty);
    }

    /// <summary>
    /// Every read recording of the Task 0 fixture once more in one test, after every new route and service call was
    /// refused: refusing writes nothing, so what the tenant sees is as recorded. (Each recording, the archive's
    /// included, also runs on its own here, by inheritance; the archive is left out of this replay because it writes.)
    /// </summary>
    [Test]
    public async Task ExistingExportAndBaselines_StillMatch()
    {
        foreach (var route in NewRoutes)
        {
            Assert.That(await ReachesActionAsync(route), Is.False, route);
        }

        await EveryNewServiceCall_Answers404();

        foreach (var viewMode in new[]
                 {
                     BackendConfigurationComplianceExportService.ViewModeOverview,
                     BackendConfigurationComplianceExportService.ViewModeDetails,
                     BackendConfigurationComplianceExportService.ViewModeReport
                 })
        {
            await Record_ExportDocx(viewMode);
        }

        foreach (var format in new[]
                 {
                     BackendConfigurationComplianceExportService.FormatPdf,
                     BackendConfigurationComplianceExportService.FormatCsv
                 })
        {
            await Export_ControlsViewMode_StillRefused(format);
        }
    }

    private async Task<bool> ReachesActionAsync(string route)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await ControlReportRoutes.ReachesActionAsync(db, route);
    }
}

/// <summary>The routes of the "Rapporter" tab, and whether the module filter lets one run.</summary>
internal static class ControlReportRoutes
{
    internal static readonly string[] NewRoutes =
    [
        "GET reports/form", "POST reports/preview", "POST reports/render", "GET reports/saved", "POST reports/saved",
        "PUT reports/saved/{id}/auto-update", "DELETE reports/saved/{id}"
    ];

    internal static readonly Type[] Controllers = [typeof(ComplianceReportsController)];

    internal static IEnumerable<(Type Controller, MethodInfo Action, string Route)> Actions() =>
        Controllers.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Select(a => (c, m, $"{a.HttpMethods.Single()} {a.Template}"))));

    /// <summary>Whether <see cref="ComplianceModuleFilter"/> lets the route's action run, as the tenant is now.</summary>
    internal static async Task<bool> ReachesActionAsync(
        Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext db, string route)
    {
        var (controller, action, _) = Actions().Single(x => x.Route == route);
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
        if (!reached)
        {
            Assert.That(context.Result, Is.InstanceOf<NotFoundResult>(), route);
        }

        return reached;
    }
}
