#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceOfficeRegistration;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceStatus;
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
/// A tenant with the compliance module never switched on sees no change from p4s3: every Status route answers 404
/// (the filter refuses, and so does the service), and every recording of <see cref="StatusBaselineRecordingTests"/>
/// is reproduced byte for byte with the Status service registered. Inherits those recordings, so each runs again
/// here; never rewrite a recording from this class. Its own name does not start with a part 4 prefix, so the part 4
/// table guard holds it to no read or write of a part 4 table.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class StatusBaselineRoutesTests : StatusBaselineRecordingTests
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    /// <summary>
    /// The Status routes of p4s3 and the office-registration routes of p4s4 (their controllers are
    /// <see cref="Controllers"/>).
    /// </summary>
    private static readonly string[] NewRoutes =
    [
        "GET control-status",
        "GET control-status/sets/{id:int}",
        "GET control-status/controls/{linkId:int}/rounds",
        "GET control-status/rounds/{complianceId:int}/office-registration",
        "POST control-status/rounds/{complianceId:int}/office-registration"
    ];

    private static readonly Type[] Controllers =
        [typeof(ComplianceStatusController), typeof(ComplianceOfficeRegistrationController)];

    private static IEnumerable<(Type Controller, MethodInfo Action, string Route)> Actions() =>
        Controllers.SelectMany(c => c.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Select(a => (c, m, $"{a.HttpMethods.Single()} {a.Template}"))));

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
    /// The service refuses as well, so no caller can go round the filter; nothing is read. The key is "module off",
    /// not "not found", so the refusal is the switch's and not a missing set or control.
    /// </summary>
    [Test]
    public async Task EveryNewServiceCall_Answers404()
    {
        var from = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2025, 1, 31, 0, 0, 0, DateTimeKind.Utc);
        var calls = new Func<IComplianceStatusService, Task>[]
        {
            x => x.ListAsync(from, to, CancellationToken.None),
            x => x.GetSetAsync(1, from, to, CancellationToken.None),
            x => x.GetRoundsAsync(1, from, to, CancellationToken.None)
        };
        foreach (var call in calls)
        {
            ComplianceRequestException? refused = null;
            try
            {
                await RequestAsync(async (IComplianceStatusService x) =>
                {
                    await call(x);
                    return 0;
                });
            }
            catch (ComplianceRequestException e)
            {
                refused = e;
            }

            Assert.That(refused, Is.Not.Null, "the service answered while the module is off");
            Assert.That((refused!.StatusCode, refused.ErrorKeys.Single()),
                Is.EqualTo((404, ComplianceRolloutErrors.ModuleOff)));
        }

        var officeCalls = new Func<IComplianceOfficeRegistrationService, Task>[]
        {
            x => x.GetAsync(1, CancellationToken.None),
            x => x.RegisterAsync(1, new OfficeRegistrationModel { SiteId = 1, DoneDate = from }, CancellationToken.None)
        };
        foreach (var call in officeCalls)
        {
            ComplianceRequestException? refused = null;
            try
            {
                await RequestAsync(async (IComplianceOfficeRegistrationService x) =>
                {
                    await call(x);
                    return 0;
                });
            }
            catch (ComplianceRequestException e)
            {
                refused = e;
            }

            Assert.That(refused, Is.Not.Null, "the office registration answered while the module is off");
            Assert.That((refused!.StatusCode, refused.ErrorKeys.Single()),
                Is.EqualTo((404, ComplianceRolloutErrors.ModuleOff)));
        }
    }

    /// <summary>
    /// Every read recording of the Task 0 fixture once more in one test, after every new route was refused: refusing
    /// writes nothing, so what the tenant sees is as recorded. (Each recording, the M6 follow-up's included, also runs
    /// on its own here, by inheritance; the follow-up is left out of this replay because it writes.)
    /// </summary>
    [Test]
    public async Task StatusBaseline_RecordingsStillMatch()
    {
        foreach (var route in NewRoutes)
        {
            Assert.That(await ReachesActionAsync(route), Is.False, route);
        }

        foreach (var property in new[] { "p1", "p2", "p3", "all" })
        {
            await Record_Overview(property);
            await Record_Overview_IsTheSameWhenTodayMoves(property);
        }

        foreach (var property in new[] { "p1", "p2", "p3" })
        {
            await Record_Index(property);
            await Record_Index_IsTheSameWhenTodayMoves(property);
            await Record_EformColumns(property);
        }

        foreach (var viewMode in new[]
                 {
                     Services.BackendConfigurationComplianceExportService.BackendConfigurationComplianceExportService.ViewModeOverview,
                     Services.BackendConfigurationComplianceExportService.BackendConfigurationComplianceExportService.ViewModeDetails,
                     Services.BackendConfigurationComplianceExportService.BackendConfigurationComplianceExportService.ViewModeReport
                 })
        {
            await Record_Export(viewMode);
        }
    }

    /// <summary>Whether <see cref="ComplianceModuleFilter"/> lets the route's action run, as the tenant is now.</summary>
    private async Task<bool> ReachesActionAsync(string route)
    {
        var (controller, action, _) = Actions().Single(x => x.Route == route);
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
        if (!reached)
        {
            Assert.That(context.Result, Is.InstanceOf<NotFoundResult>(), route);
        }

        return reached;
    }
}
