#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationCalendarService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;

/// <summary>
/// A tenant with the compliance module off after p3s6: no planning route is reachable, the planning service refuses
/// every call with 404, and today's task-list batch actions (status, start date, repeat) on a task of today's
/// calendar do what they did, with the planning services registered. The new tables stay empty.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ControlSetsBaselinePlanningTests : ControlSetsTestBase
{
    private const string Prefix = "api/backend-configuration-pn/compliance-module";

    private static readonly string[] NewTables =
        ["ControlRollouts", "ControlRolloutProperties", "ControlRolloutRuns", "ControlTaskLinks"];

    [SetUp]
    public async Task SwitchedOff() => await SwitchOffAsync();

    private static IEnumerable<(MethodInfo Action, string Route)> Actions() =>
        typeof(CompliancePlanningController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .SelectMany(m => m.GetCustomAttributes<HttpMethodAttribute>()
                .Select(a => (m, $"{a.HttpMethods.Single()} {a.Template}")));

    [Test]
    public async Task EveryPlanningRoute_Answers404()
    {
        var controller = typeof(CompliancePlanningController);
        Assert.Multiple(() =>
        {
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template, Is.EqualTo(Prefix));
            Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin));
            Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
                Is.EqualTo(typeof(ComplianceModuleFilter)));
            Assert.That(Actions().Select(x => x.Route), Is.EquivalentTo(new[] { "GET planning", "POST planning/actions" }),
                "every route of the step is checked");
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
        var calls = new Func<ICompliancePlanningService, Task>[]
        {
            x => x.GetAsync(PropertyId),
            x => x.ApplyAsync(new ControlPlanningActionModel { Action = ControlPlanningAction.Close, LinkIds = [1] })
        };
        foreach (var call in calls)
        {
            Assert.That(await ComplianceTemplateTestKit.StatusOfAsync(() => RequestAsync(
                async (ICompliancePlanningService x) => { await call(x); return true; })), Is.EqualTo(404));
        }

        foreach (var table in NewTables)
        {
            Assert.That(await CountRowsAsync(table), Is.Zero, $"{table} stays empty");
        }
    }

    /// <summary>
    /// The batch actions the planning tab calls into, on a task of today's calendar: each still succeeds and writes
    /// what it wrote before. The TaskListBatch* fixtures pin the details; this one runs them with part 3 registered.
    /// </summary>
    [Test]
    public async Task TaskListBatchActions_Unchanged()
    {
        var propertyId = await SeedPropertyAsync("Opgavelisten");
        var form = await CreateFormAsync("Skema", "Note");
        var danish = await MicrotingDbContext!.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).SingleAsync();
        var start = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(7), DateTimeKind.Utc);
        var created = await RequestAsync((IBackendConfigurationCalendarService x) => x.CreateTask(
            new CalendarTaskCreateRequestModel
            {
                PropertyId = propertyId, FolderId = FolderOf(propertyId), EformId = form,
                Translates = [new CommonTranslationsModel { LanguageId = danish, Name = "Ugentlig kontrol" }],
                StartDate = start, RepeatType = 2, RepeatEvery = 1, Status = 1, Sites = [SiteId],
                ComplianceEnabled = true, StartHour = 9, Duration = 1
            }));
        Assert.That(created.Success, Is.True, created.Message);
        var taskId = created.Model;

        async Task<(bool Status, DateTime? StartDate, int? RepeatType, int? RepeatEvery)> TaskAsync()
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            return await db.AreaRulePlannings.AsNoTracking().Where(x => x.Id == taskId)
                .Select(x => new ValueTuple<bool, DateTime?, int?, int?>(x.Status, x.StartDate, x.RepeatType,
                    x.RepeatEvery))
                .SingleAsync();
        }

        async Task RunAsync(Func<IBackendConfigurationTaskListService,
            Task<Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationResult>> call)
        {
            var result = await RequestAsync(call);
            Assert.That(result.Success, Is.True, result.Message);
        }

        await RunAsync(x => x.SetStatus(new TaskListBatchStatusModel { TaskIds = [taskId], Active = false }));
        Assert.That((await TaskAsync()).Status, Is.False);
        await RunAsync(x => x.SetStatus(new TaskListBatchStatusModel { TaskIds = [taskId], Active = true }));
        Assert.That((await TaskAsync()).Status, Is.True);
        var moved = start.AddDays(7);
        await RunAsync(x => x.ChangeStartDate(new TaskListBatchStartDateModel { TaskIds = [taskId], StartDate = moved }));
        Assert.That((await TaskAsync()).StartDate!.Value.Date, Is.EqualTo(moved));
        await RunAsync(x => x.ChangeRepeat(new TaskListBatchRepeatModel
        {
            TaskIds = [taskId], StartDate = moved, RepeatType = 3, RepeatEvery = 1, DayOfMonth = moved.Day
        }));
        var task = await TaskAsync();
        Assert.That((task.Status, task.RepeatType, task.RepeatEvery), Is.EqualTo((true, (int?)3, (int?)1)));

        foreach (var table in NewTables)
        {
            Assert.That(await CountRowsAsync(table), Is.Zero, $"{table} stays empty");
        }
    }
}
