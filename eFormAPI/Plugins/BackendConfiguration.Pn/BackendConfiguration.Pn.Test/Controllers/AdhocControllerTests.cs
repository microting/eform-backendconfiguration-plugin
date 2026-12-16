using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using System;
using System.Reflection;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Controllers;

/// <summary>
/// Wiring tests for <see cref="AdhocController"/>: the shared <see cref="IBackendConfigurationAdhocService"/> and the
/// <see cref="IAdhocActorResolver"/> are faked (NSubstitute), so these pin only what the REST façade forwards - the web
/// actor the resolver returns, unchanged, on every one of the routes. What that actor may do is the service's
/// <see cref="AdhocPolicy"/> (pinned in AdhocPolicyMatrixTests and the integration tests). The class-level plugin
/// policy is pinned by <see cref="Controller_RequiresBackendConfigurationPluginAccessPolicy"/>.
/// </summary>
[TestFixture]
public class AdhocControllerTests
{
    private static readonly AdhocActor Actor = AdhocActor.WebUser(7, "Jane Doe", false, true);

    private static AdhocController CreateSut(
        IBackendConfigurationAdhocService adhocService = null,
        IBackendConfigurationLocalizationService localizationService = null,
        IAdhocAdminService adminService = null,
        AdhocActor actor = null,
        IAdhocKpiService kpiService = null)
    {
        adhocService ??= Substitute.For<IBackendConfigurationAdhocService>();
        localizationService ??= Substitute.For<IBackendConfigurationLocalizationService>();
        var actorResolver = Substitute.For<IAdhocActorResolver>();
        actorResolver.ResolveWebAsync().Returns(actor ?? Actor);
        return new AdhocController(adhocService, actorResolver, localizationService,
            adminService ?? Substitute.For<IAdhocAdminService>(), kpiService ?? Substitute.For<IAdhocKpiService>());
    }

    // ---- KPIs (WS-U contract) ----

    [Test]
    public void Kpis_Route()
    {
        var method = typeof(AdhocController).GetMethod(nameof(AdhocController.GetKpis))!;
        Assert.That(method.GetCustomAttribute<Microsoft.AspNetCore.Mvc.RouteAttribute>()!.Template, Is.EqualTo("kpis"));
        Assert.That(method.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpGetAttribute>(), Is.Not.Null);
    }

    [Test]
    public async Task Kpis_ForwardsTheQuery_AndWrapsTheModel()
    {
        var kpis = Substitute.For<IAdhocKpiService>();
        var model = new AdhocKpisModel(1, 0, 0, 2, 1, [], "followUp");
        kpis.GetKpis(Actor, new DateOnly(2026, 10, 19), new DateOnly(2026, 12, 10), 5).Returns(model);

        var result = await CreateSut(kpiService: kpis).GetKpis(new DateOnly(2026, 10, 19), new DateOnly(2026, 12, 10), 5);

        var ok = (Microsoft.AspNetCore.Mvc.OkObjectResult)result;
        Assert.That(((OperationDataResult<AdhocKpisModel>)ok.Value!).Model, Is.SameAs(model));
    }

    [Test]
    public async Task Kpis_NotALeader_OrOtherProperty_Is403()
    {
        var kpis = Substitute.For<IAdhocKpiService>();
        kpis.GetKpis(default!, default, default, default).ReturnsForAnyArgs<Task<AdhocKpisModel>>(
            _ => throw new AdhocTaskUnauthorizedException("no"));

        var result = await CreateSut(kpiService: kpis).GetKpis(null, null, 9);

        Assert.That(((Microsoft.AspNetCore.Mvc.StatusCodeResult)result).StatusCode, Is.EqualTo(403));
    }

    [Test]
    public async Task Kpis_FromAfterTo_Is400()
    {
        var kpis = Substitute.For<IAdhocKpiService>();
        kpis.GetKpis(default!, default, default, default).ReturnsForAnyArgs<Task<AdhocKpisModel>>(
            _ => throw new ArgumentException("from must not be after to."));

        var result = await CreateSut(kpiService: kpis).GetKpis(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1), null);

        Assert.That(result, Is.InstanceOf<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>());
    }

    // ---- owner-only admin routes ----

    [Test]
    public async Task AdminRoutes_RefuseANonOwner_With403()
    {
        var adminService = Substitute.For<IAdhocAdminService>();
        var sut = CreateSut(adminService: adminService);

        var backfill = await sut.BackfillDeadlines(false);
        var resync = await sut.ResyncStatus(false);

        foreach (var result in new[] { backfill, resync })
        {
            Assert.That(result, Is.InstanceOf<Microsoft.AspNetCore.Mvc.StatusCodeResult>());
            Assert.That(((Microsoft.AspNetCore.Mvc.StatusCodeResult)result).StatusCode, Is.EqualTo(403));
        }
        await adminService.DidNotReceiveWithAnyArgs().BackfillDeadlinesAsync(default);
        await adminService.DidNotReceiveWithAnyArgs().ResyncStatusAsync(default);
    }

    [Test]
    public async Task AdminRoutes_RunForAnOwner_DryRunByDefault()
    {
        var adminService = Substitute.For<IAdhocAdminService>();
        adminService.ResyncStatusAsync(true).Returns(new AdhocStatusResyncResult { DryRun = true, TasksToDone = 2 });
        var owner = AdhocActor.WebUser(1, "Owner", true, false);
        var sut = CreateSut(adminService: adminService, actor: owner);

        var result = await sut.ResyncStatus();
        await sut.BackfillDeadlines();

        var body = (Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationDataResult<AdhocStatusResyncResult>)
            ((Microsoft.AspNetCore.Mvc.OkObjectResult)result).Value!;
        Assert.That((body.Success, body.Model.TasksToDone), Is.EqualTo((true, 2)));
        await adminService.Received(1).BackfillDeadlinesAsync(true);
    }

    // ---- follow-ups from inspections (phase 6) ----

    [Test]
    public void FollowUp_Route()
    {
        var method = typeof(AdhocController).GetMethod(nameof(AdhocController.CreateFollowUp))!;
        Assert.That(method.GetCustomAttribute<Microsoft.AspNetCore.Mvc.RouteAttribute>()!.Template,
            Is.EqualTo("admin/follow-ups"));
        Assert.That(method.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpPostAttribute>(), Is.Not.Null);
    }

    [Test]
    public async Task FollowUp_RefusesANonOwner_With403()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();

        var result = await CreateSut(adhocService).CreateFollowUp(new AdhocFollowUpCreateModel());

        Assert.That(((Microsoft.AspNetCore.Mvc.StatusCodeResult)result).StatusCode, Is.EqualTo(403));
        await adhocService.DidNotReceiveWithAnyArgs().CreateFollowUp(default!);
    }

    [Test]
    public async Task FollowUp_ForAnOwner_WrapsTheTask()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var model = new AdhocFollowUpCreateModel { SourceRef = "inspection-1", PropertyId = 3, Title = "Fix" };
        var task = new AdhocTaskModel { Id = 5 };
        adhocService.CreateFollowUp(model).Returns(task);
        var owner = AdhocActor.WebUser(1, "Owner", true, false);

        var result = await CreateSut(adhocService, actor: owner).CreateFollowUp(model);

        var body = (OperationDataResult<AdhocTaskModel>)((Microsoft.AspNetCore.Mvc.OkObjectResult)result).Value!;
        Assert.That((body.Success, body.Model), Is.EqualTo((true, task)));
    }

    [Test]
    public async Task FollowUp_InvalidInput_Is400_AndADeletedFollowUp_Is404()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var owner = AdhocActor.WebUser(1, "Owner", true, false);
        var invalid = new AdhocFollowUpCreateModel { SourceRef = "" };
        var deleted = new AdhocFollowUpCreateModel { SourceRef = "gone" };
        adhocService.CreateFollowUp(invalid).Returns<AdhocTaskModel>(_ => throw new ArgumentException("sourceRef"));
        adhocService.CreateFollowUp(deleted).Returns<AdhocTaskModel>(_ => throw new AdhocTaskNotFoundException(9));
        var sut = CreateSut(adhocService, actor: owner);

        Assert.That(await sut.CreateFollowUp(invalid), Is.InstanceOf<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>());
        Assert.That(await sut.CreateFollowUp(deleted), Is.InstanceOf<Microsoft.AspNetCore.Mvc.NotFoundResult>());
    }

    // ---- tasks ----

    [Test]
    public async Task Index_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.Index(new AdhocTaskFiltersModel());

        await adhocService.Received(1).IndexTasks(Actor, Arg.Any<AdhocTaskFiltersModel>());
    }

    [Test]
    public async Task GetTask_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.GetTask(42);

        await adhocService.Received(1).GetTask(Actor, 42);
    }

    [Test]
    public async Task CreateTask_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var model = new AdhocTaskCreateModel { Title = "Fix the leak", PropertyId = 10 };
        var sut = CreateSut(adhocService);

        await sut.CreateTask(model);

        await adhocService.Received(1).CreateTask(Actor, model);
    }

    [Test]
    public async Task UpdateTask_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var model = new AdhocTaskCreateModel { Title = "Fix the leak", PropertyId = 10 };
        var sut = CreateSut(adhocService);

        await sut.UpdateTask(42, model);

        await adhocService.Received(1).UpdateTask(Actor, 42, model);
    }

    [Test]
    public async Task DeleteTask_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.DeleteTask(42);

        await adhocService.Received(1).Delete(Actor, 42);
    }

    [Test]
    public async Task HistoryIndex_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.HistoryIndex(new AdhocHistoryFiltersModel());

        await adhocService.Received(1)
            .ListHistory(Actor, Arg.Any<AdhocHistoryFiltersModel>());
    }

    [Test]
    public async Task CopyTask_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.CopyTask(42, new AdhocCopyTaskModel { IncludeComments = true });

        await adhocService.Received(1).CopyTask(Actor, 42, true);
    }

    [Test]
    public async Task SetCompleted_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.SetCompleted(42, new AdhocSetCompletedModel { Completed = true, CompletedByWorkerId = 7 });

        await adhocService.Received(1).SetCompleted(Actor, 42, true, 7);
    }

    [Test]
    public async Task Archive_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.Archive(42);

        await adhocService.Received(1).Archive(Actor, 42);
    }

    [Test]
    public async Task Reopen_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.Reopen(42);

        await adhocService.Received(1).Reopen(Actor, 42);
    }

    [Test]
    public async Task AddComment_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.AddComment(42, new AdhocCommentCreateModel { Text = "looked at it" });

        await adhocService.Received(1).AddComment(Actor, 42, "looked at it", null);
    }

    // ---- reference data ----

    [Test]
    public async Task ListProperties_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.ListProperties();

        await adhocService.Received(1).ListProperties(Actor);
    }

    [Test]
    public async Task ListWorkers_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.ListWorkers(10);

        await adhocService.Received(1).ListWorkers(Actor, 10);
    }

    [Test]
    public async Task ListAreas_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.ListAreas(10);

        await adhocService.Received(1).ListAreas(Actor, 10);
    }

    [Test]
    public async Task CreateAreas_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var model = new AdhocAreaCreateModel { PropertyId = 10, Names = ["Barn", "Stald"] };
        var sut = CreateSut(adhocService);

        await sut.CreateAreas(model);

        await adhocService.Received(1).CreateAreas(Actor, 10, model.Names);
    }

    [Test]
    public async Task RenameArea_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.RenameArea(5, new AdhocAreaRenameModel { Name = "Lade" });

        await adhocService.Received(1).RenameArea(Actor, 5, "Lade");
    }

    [Test]
    public async Task DeleteArea_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.DeleteArea(5);

        await adhocService.Received(1).DeleteArea(Actor, 5);
    }

    // ---- tags ----

    [Test]
    public async Task ListTags_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.ListTags();

        await adhocService.Received(1).ListTags(Actor);
    }

    [Test]
    public async Task CreateTag_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.CreateTag(new AdhocTagCreateModel { Name = "Roof" });

        await adhocService.Received(1).CreateTag(Actor, "Roof");
    }

    [Test]
    public async Task RenameTag_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.RenameTag(7, new AdhocTagCreateModel { Name = "Facade" });

        await adhocService.Received(1).RenameTag(Actor, 7, "Facade");
    }

    [Test]
    public async Task DeleteTag_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var sut = CreateSut(adhocService);

        await sut.DeleteTag(7);

        await adhocService.Received(1).DeleteTag(Actor, 7);
    }

    // ---- the plugin boundary is enforced server-side ----

    [Test]
    public void Controller_RequiresBackendConfigurationPluginAccessPolicy()
    {
        var authorize = typeof(AdhocController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: false)
            .Cast<AuthorizeAttribute>()
            .Single();

        // Without the policy, any authenticated eForm user could call these
        // routes directly - the Angular route guard does not stop a REST call.
        Assert.That(authorize.Policy,
            Is.EqualTo(BackendConfigurationClaims.AccessBackendConfigurationPlugin));
    }

    // ---- photos ----

    [Test]
    public async Task UploadPhoto_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var file = Substitute.For<IFormFile>();
        file.Length.Returns(3L);
        file.ContentType.Returns("image/png");
        file.CopyToAsync(Arg.Any<Stream>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        var sut = CreateSut(adhocService);

        await sut.UploadPhoto(42, file);

        await adhocService.Received(1)
            .SavePhoto(Actor, 42, Arg.Any<byte[]>(), "image/png", null);
    }

    [Test]
    public async Task GetPhoto_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.GetPhoto(Actor, 99)
            .Returns(((Stream)new MemoryStream([1, 2, 3]), "image/png"));
        var sut = CreateSut(adhocService);

        await sut.GetPhoto(99);

        await adhocService.Received(1).GetPhoto(Actor, 99);
    }

    [Test]
    public async Task Dispatch_ForwardsActorAndModel_ReturnsTaskAndToast()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        var model = new AdhocDispatchModel { SiteIds = [5], ExpectedEditVersion = 2 };
        var expected = new AdhocDispatchResultModel
        {
            Task = new AdhocTaskModel { Id = 42 },
            Toast = new AdhocToastModel { Key = "AdhocToastDispatchedNoDeadline" },
        };
        adhocService.Dispatch(Actor, 42, model).Returns(expected);

        var result = await CreateSut(adhocService).Dispatch(42, model);

        Assert.That((result.Success, result.Model), Is.EqualTo((true, expected)));
    }

    [Test]
    public async Task Dispatch_PreconditionMapsToSuccessFalse()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.Dispatch(Actor, 42, Arg.Any<AdhocDispatchModel>())
            .Returns(Task.FromException<AdhocDispatchResultModel>(
                new AdhocPreconditionException(AdhocPreconditionException.InvalidTransition)));

        var result = await CreateSut(adhocService).Dispatch(42, new AdhocDispatchModel());

        Assert.That((result.Success, result.Message), Is.EqualTo((false, "invalid_transition")));
    }

    [Test]
    public async Task Precondition_IsAnsweredWithTheBareReason()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.GetTask(Actor, 42)
            .Returns(Task.FromException<AdhocTaskModel>(new AdhocPreconditionException(AdhocPreconditionException.EditConflict)));

        var result = await CreateSut(adhocService).GetTask(42);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo("edit_conflict"));
    }

    [Test]
    public async Task GetMe_PassesTheResolvedWebActor()
    {
        var adhocService = Substitute.For<IBackendConfigurationAdhocService>();
        adhocService.GetMe(Actor).Returns(new AdhocMeModel { Role = "adhoc" });

        var result = await CreateSut(adhocService).GetMe();

        Assert.That(result.Model.Role, Is.EqualTo("adhoc"));
        await adhocService.Received(1).GetMe(Actor);
    }
}
