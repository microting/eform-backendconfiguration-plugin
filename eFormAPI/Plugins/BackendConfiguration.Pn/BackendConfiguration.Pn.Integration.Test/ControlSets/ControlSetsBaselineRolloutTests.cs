#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskWizardService;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;

/// <summary>
/// A tenant with the compliance module off after p3s3: no rollout route is reachable, the rollout service refuses
/// every call with 404, and today's calendar create writes exactly the recorded rows with the rollout services
/// registered. The new tables stay empty. The switch row is present and off.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselineRolloutTests : ControlSetsTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    private static readonly string[] NewTables =
        ["ControlRollouts", "ControlRolloutProperties", "ControlRolloutRuns", "ControlTaskLinks"];

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<ITaskWizardCoreCreator>(sp =>
            (BackendConfigurationTaskWizardService)sp.GetRequiredService<IBackendConfigurationTaskWizardService>());
        ComplianceRolloutRegistrations.Add(services);
    }

    [SetUp]
    public async Task SwitchedOff() => await SwitchOffAsync();

    private static IEnumerable<(MethodInfo Action, string Route)> Actions() =>
        typeof(ComplianceRolloutsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Select(a => (m, $"{a.HttpMethods.Single()} {a.Template}")));

    [Test]
    public async Task EveryRolloutRoute_Answers404()
    {
        var controller = typeof(ComplianceRolloutsController);
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
            Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin));
            Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                Is.EqualTo(typeof(ComplianceModuleFilter)));
            Assert.That(Actions().Select(x => x.Route), Is.EquivalentTo(new[]
            {
                "GET rollouts", "GET rollouts/{id:int}", "POST rollouts", "PUT rollouts/{id:int}",
                "GET rollouts/group-check", "POST rollouts/plan", "POST rollouts/{id:int}/preview",
                "POST rollouts/{id:int}/runs",
                "POST rollouts/{id:int}/runs/{runId:int}/properties/{propertyId:int}"
            }), "every route of the step is checked");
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
        var model = new ControlRolloutModel
        {
            ControlSetId = 1, Name = "Udrulning", DefaultStartDate = DateTime.UtcNow.Date, DefaultWorkerTagId = 1,
            StartHour = 9, Duration = 1, Properties = [new ControlRolloutPropertyModel { PropertyId = PropertyId }]
        };
        var calls = new Func<IComplianceRolloutService, Task>[]
        {
            x => x.ListAsync(), x => x.GetAsync(1), x => x.CreateAsync(model), x => x.UpdateAsync(1, model),
            x => x.CheckGroupAsync(1, [PropertyId]), x => x.PreviewAsync(1), x => x.StartRunAsync(1),
            x => x.RunPropertyAsync(1, 1, PropertyId),
            x => x.PlanAsync(new ControlRolloutPlanRequestModel { ControlSetId = 1, PropertyIds = [PropertyId] })
        };
        foreach (var call in calls)
        {
            Assert.That(await ComplianceTemplateTestKit.StatusOfAsync(() => RequestAsync(
                async (IComplianceRolloutService x) => { await call(x); return true; })), Is.EqualTo(404));
        }

        foreach (var table in NewTables)
        {
            Assert.That(await CountRowsAsync(table), Is.Zero, $"{table} stays empty");
        }
    }

    /// <summary>
    /// Task 0's wizard inputs sent through today's calendar CreateTask (which the rollout does not use): the rows it
    /// writes are recorded, so a change of the calendar path by part 3 shows here.
    /// </summary>
    [TestCase("sites")]
    [TestCase("teamOnly")]
    [TestCase("inactive")]
    [TestCase("monthly")]
    [TestCase("yearly")]
    public async Task CalendarCreateTask_WritesTheRecordedRows(string input)
    {
        var propertyId = await SeedPropertyAsync("Kalenderen");
        var second = await SeedSiteAsync("Anna Medarbejder", propertyId);
        var form = await CreateFormAsync("Skema", "Note");
        var danish = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).SingleAsync();
        var model = new CalendarTaskCreateRequestModel
        {
            PropertyId = propertyId, FolderId = FolderOf(propertyId), EformId = form,
            Translates = [new CommonTranslationsModel { LanguageId = danish, Name = "Kontrol af skema", Description = "Se skemaet" }],
            StartDate = new DateTime(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc), RepeatType = 2, RepeatEvery = 1,
            Status = 1, Sites = [SiteId, second], ComplianceEnabled = true, StartHour = 9, Duration = 1
        };
        switch (input)
        {
            case "teamOnly":
                model.Sites = [];
                model.WorkerTagIds = [await SeedWorkerTagAsync("Hold", propertyId, SiteId)];
                break;
            case "inactive":
                model.Status = 0;
                break;
            case "monthly":
                model.RepeatType = 3;
                model.RepeatEvery = 3;
                model.StartDate = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);
                model.DayOfMonth = 31;
                break;
            case "yearly":
                model.RepeatType = 4;
                model.StartDate = new DateTime(2026, 2, 10, 0, 0, 0, DateTimeKind.Utc);
                model.DayOfMonth = 10;
                break;
        }

        var result = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(model));

        Assert.That(result.Success, Is.True, result.Message);
        await using var pn = CreateFreshBackendConfigurationDbContext();
        await using var ip = CreateFreshItemsPlanningDbContext();
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var snapshot = new JsonObject
        {
            ["Result"] = new JsonObject
            {
                ["Success"] = result.Success, ["Message"] = result.Message,
                ["IdIsTheNewTask"] = await pn.AreaRulePlannings.AnyAsync(x => x.Id == result.Model && x.PropertyId == propertyId)
            },
            ["Rows"] = JsonNode.Parse(await WizardRowSnapshot.TakeAsync(pn, ip, sdk, propertyId))
        };
        await ControlSetsRecording.AssertTextAsync(snapshot.ToJsonString(RowWriter.Options) + "\n",
            "ControlSetsBaseline", $"CalendarCreate_{input}");

        foreach (var table in NewTables)
        {
            Assert.That(await CountRowsAsync(table), Is.Zero, $"{table} stays empty");
        }
    }
}
