#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Notifications;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The per-endpoint coverage matrix (ENDPOINT-COVERAGE.md, p1-s0-02) for the Adhoc REST controllers: every action
/// through the REAL service and database, as a real non-leader actor (a web employee on the property who neither
/// created nor received the task), the real leader, and the owner. Each endpoint gets a permission-refused case, a happy
/// path asserting the stored effect, and a validation case. The controller maps a refusal to <c>success=false</c>
/// (HTTP 200), except kpis and admin which answer 403; the cases pin what the controllers do today.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocRestEndpointMatrixTests : TestBaseSetup
{
    private int _property;
    private int _leaderSite;
    private int _employeeSite;
    private int _recipientSite;

    private AdhocActor _leader = null!;
    private AdhocActor _employee = null!;
    private AdhocActor _noRole = null!;
    private AdhocActor _owner = null!;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, true);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_leaderSite, _employeeSite, _recipientSite) =
            (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _leaderSite, _employeeSite, _recipientSite);
        await AdhocTestKit.MakeLeaderAsync(db, _leaderSite);
        _leader = AdhocActor.WebUser(8101, "Jane Doe", false, false, [_leaderSite]);
        _employee = AdhocActor.WebUser(8102, "John Roe", false, false, [_employeeSite]);
        _noRole = AdhocActor.WebUser(8103, "Max Mustermann", false, false);
        _owner = AdhocActor.WebUser(8104, "Owner", true, false);
    }

    // ------------------------------------------------------------------ fixtures

    private static IAdhocActorResolver ActorResolver(AdhocActor actor)
    {
        var actors = Substitute.For<IAdhocActorResolver>();
        actors.ResolveWebAsync().Returns(actor);
        return actors;
    }

    private AdhocController Rest(AdhocActor actor, IEFormCoreService? core = null, IAdhocPhotoStorage? photos = null)
    {
        var db = BackendConfigurationPnDbContext!;
        var actors = ActorResolver(actor);
        return new AdhocController(AdhocTestKit.CreateSut(db, core, photos), actors,
            Substitute.For<IBackendConfigurationLocalizationService>(), new AdhocAdminService(db),
            new AdhocKpiService(db, new AdhocAccessResolver(db)));
    }

    private AdhocFoldersController Folders(AdhocActor actor)
    {
        var db = BackendConfigurationPnDbContext!;
        var actors = ActorResolver(actor);
        return new AdhocFoldersController(new AdhocFolderService(db, new AdhocAccessResolver(db)), actors,
            Substitute.For<IBackendConfigurationLocalizationService>());
    }

    private AdhocRuleService Rules() =>
        new(BackendConfigurationPnDbContext!, new AdhocAccessResolver(BackendConfigurationPnDbContext!));

    private AdhocNotificationPrefsController Prefs(int userId)
    {
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(userId);
        return new AdhocNotificationPrefsController(new AdhocUserPrefsService(BackendConfigurationPnDbContext!, user));
    }

    private async Task<AdhocTaskModel> SeedTaskAsync(params int[] assigned)
    {
        var task = await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!).CreateTask(_leader,
            new AdhocTaskCreateModel
            {
                Title = "Skift filter",
                PropertyId = _property,
                AssignedWorkerIds = [.. assigned.Length == 0 ? [_recipientSite] : assigned],
            });
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        return task;
    }

    private Task<AdhocTaskEntity> RowAsync(int id) =>
        BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == id);

    private static void Refused(OperationResult result) => Assert.That(result.Success, Is.False);

    // ------------------------------------------------------------------ the two gates

    [Test]
    public void EveryRestController_RequiresThePluginAccessPolicy()
    {
        foreach (var type in new[]
                     { typeof(AdhocController), typeof(AdhocFoldersController), typeof(AdhocNotificationPrefsController) })
        {
            var authorize = type.GetCustomAttributes<AuthorizeAttribute>(false).Single();
            Assert.That(authorize.Policy, Is.EqualTo(BackendConfigurationClaims.AccessBackendConfigurationPlugin),
                type.Name);
        }
    }

    [Test]
    public void TaskAndFolderControllers_RunTheAdhocAccessFilter_PrefsDoNot()
    {
        bool HasFilter(Type t) => t.GetCustomAttributes<TypeFilterAttribute>(false)
            .Any(a => a.ImplementationType == typeof(AdhocAccessFilter));

        Assert.That(HasFilter(typeof(AdhocController)), Is.True);
        Assert.That(HasFilter(typeof(AdhocFoldersController)), Is.True);
        Assert.That(HasFilter(typeof(AdhocNotificationPrefsController)), Is.False);
    }

    // ------------------------------------------------------------------ GET me

    [Test]
    public async Task Me_Leader_ReportsRoleAndProperty()
    {
        var result = await Rest(_leader).GetMe();

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Role, Is.EqualTo("leader"));
        Assert.That(result.Model.PropertyIds, Does.Contain(_property));
    }

    [Test]
    public async Task Me_NoRole_AnswersRoleNone_NotAnError()
    {
        // Permission is the AdhocAccessFilter's 403 (AdhocAccessFilterTests); the action itself only reports the role.
        var result = await Rest(_noRole).GetMe();

        Assert.That((result.Success, result.Model.Role), Is.EqualTo((true, "none")));
    }

    // ------------------------------------------------------------------ GET kpis

    [Test]
    public async Task Kpis_Employee_Is403()
    {
        var result = await Rest(_employee).GetKpis(null, null, null);

        Assert.That(((StatusCodeResult)result).StatusCode, Is.EqualTo(403));
    }

    [Test]
    public async Task Kpis_LeaderOnOwnProperty_AnswersTheFigures()
    {
        await SeedTaskAsync();

        var result = await Rest(_leader).GetKpis(null, null, _property);

        var model = ((OperationDataResult<AdhocKpisModel>)((OkObjectResult)result).Value!).Model;
        Assert.That(model.Open, Is.EqualTo(1));
    }

    [Test]
    public async Task Kpis_LeaderAsksForAnotherProperty_Is403()
    {
        var other = (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;

        var result = await Rest(_leader).GetKpis(null, null, other);

        Assert.That(((StatusCodeResult)result).StatusCode, Is.EqualTo(403));
    }

    [Test]
    public async Task Kpis_FromAfterTo_Is400()
    {
        var result = await Rest(_leader).GetKpis(new DateOnly(2026, 12, 10), new DateOnly(2026, 12, 1), null);

        Assert.That(result, Is.InstanceOf<BadRequestObjectResult>());
    }

    // ------------------------------------------------------------------ POST index, POST history/index

    [Test]
    public async Task Index_Employee_SeesNothingOfSomeoneElsesTask()
    {
        await SeedTaskAsync();

        var result = await Rest(_employee).Index(new AdhocTaskFiltersModel());

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Total, Is.Zero);
    }

    [Test]
    public async Task Index_Leader_ListsTheTask()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).Index(new AdhocTaskFiltersModel());

        Assert.That(result.Model.Entities.Select(t => t.Id), Does.Contain(task.Id));
    }

    [Test]
    public async Task HistoryIndex_Employee_SeesNothingOfSomeoneElsesTask()
    {
        var task = await SeedTaskAsync();
        await Rest(_leader).SetCompleted(task.Id, new AdhocSetCompletedModel { Completed = true });

        var result = await Rest(_employee).HistoryIndex(new AdhocHistoryFiltersModel());

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Total, Is.Zero);
    }

    [Test]
    public async Task HistoryIndex_Leader_ListsTheDoneTask()
    {
        var task = await SeedTaskAsync();
        await Rest(_leader).SetCompleted(task.Id, new AdhocSetCompletedModel { Completed = true });

        var result = await Rest(_leader).HistoryIndex(new AdhocHistoryFiltersModel());

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Entities.Select(r => r.TaskId), Does.Contain(task.Id));
    }

    // ------------------------------------------------------------------ POST {id}/copy, GET {id}

    [Test]
    public async Task Copy_Employee_IsRefused_AndNothingIsCopied()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).CopyTask(task.Id, new AdhocCopyTaskModel()));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Copy_Leader_StoresASecondTask()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).CopyTask(task.Id, new AdhocCopyTaskModel());

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Id, Is.Not.EqualTo(task.Id));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.EqualTo(2));
    }

    [Test]
    public async Task Copy_UnknownId_IsRefused() =>
        Refused(await Rest(_leader).CopyTask(987654, new AdhocCopyTaskModel()));

    [Test]
    public async Task GetTask_Employee_IsRefused()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).GetTask(task.Id));
    }

    [Test]
    public async Task GetTask_Leader_ReturnsTheTask()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).GetTask(task.Id);

        Assert.That((result.Success, result.Model.Title), Is.EqualTo((true, "Skift filter")));
    }

    [Test]
    public async Task GetTask_UnknownId_IsRefused() => Refused(await Rest(_leader).GetTask(987654));

    // ------------------------------------------------------------------ POST create, PUT {id}

    [Test]
    public async Task Create_WithNoRoleOnTheProperty_IsRefused_AndNothingIsStored()
    {
        var result = await Rest(_noRole).CreateTask(new AdhocTaskCreateModel { Title = "Skift filter", PropertyId = _property });

        Refused(result);
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Create_Employee_StoresTheTaskWithItsCreator()
    {
        var result = await Rest(_employee).CreateTask(new AdhocTaskCreateModel
        {
            Title = "Skift filter", PropertyId = _property, AssignedWorkerIds = [_recipientSite],
        });

        Assert.That(result.Success, Is.True);
        var row = await RowAsync(result.Model.Id);
        Assert.That((row.Title, row.PropertyId, row.CreatedByWorkerId), Is.EqualTo(("Skift filter", _property, _employeeSite)));
    }

    [Test]
    public async Task Create_AreaOfAnotherProperty_IsRefused()
    {
        var otherProperty = (await AdhocTestKit.CreatePropertyAsync(BackendConfigurationPnDbContext!)).Id;
        var area = (await Rest(_owner).CreateAreas(new AdhocAreaCreateModel { PropertyId = otherProperty, Names = ["Lade"] }))
            .Model.Single();

        var result = await Rest(_leader).CreateTask(new AdhocTaskCreateModel
        {
            Title = "Skift filter", PropertyId = _property, AreaId = area.Id,
        });

        Refused(result);
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTasks.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task Update_Employee_IsRefused_AndTheTitleIsKept()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).UpdateTask(task.Id,
            new AdhocTaskCreateModel { Title = "Hijacked", PropertyId = _property }));

        Assert.That((await RowAsync(task.Id)).Title, Is.EqualTo("Skift filter"));
    }

    [Test]
    public async Task Update_Leader_StoresTheNewTitle()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).UpdateTask(task.Id, new AdhocTaskCreateModel
        {
            Title = "Skift filter og pakning", PropertyId = _property, AssignedWorkerIds = [_recipientSite],
        });

        Assert.That(result.Success, Is.True);
        Assert.That((await RowAsync(task.Id)).Title, Is.EqualTo("Skift filter og pakning"));
    }

    [Test]
    public async Task Update_UnknownId_IsRefused() =>
        Refused(await Rest(_leader).UpdateTask(987654, new AdhocTaskCreateModel { Title = "x", PropertyId = _property }));

    // ------------------------------------------------------------------ dispatch, reassign

    private async Task<AdhocTaskModel> ToDistributeAsync()
    {
        await AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, true);
        var task = await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!).CreateTask(_employee,
            new AdhocTaskCreateModel { Title = "Skift filter", PropertyId = _property });
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        Assert.That(task.Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
        return task;
    }

    [Test]
    public async Task Dispatch_Employee_IsRefused_AndTheTaskStaysInToDistribute()
    {
        var task = await ToDistributeAsync();

        Refused(await Rest(_employee).Dispatch(task.Id, new AdhocDispatchModel { SiteIds = [_recipientSite] }));

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
    }

    [Test]
    public async Task Dispatch_Leader_MovesTheTaskToNew_WithTheRecipient()
    {
        var task = await ToDistributeAsync();

        var result = await Rest(_leader).Dispatch(task.Id, new AdhocDispatchModel { SiteIds = [_recipientSite] });

        Assert.That(result.Success, Is.True);
        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That(result.Model.Task.AssignedWorkerIds, Is.EqualTo(new[] { _recipientSite }));
    }

    [Test]
    public async Task Dispatch_NoRecipients_IsRefused_AndTheTaskStaysInToDistribute()
    {
        var task = await ToDistributeAsync();

        Refused(await Rest(_leader).Dispatch(task.Id, new AdhocDispatchModel()));

        Assert.That((await RowAsync(task.Id)).Status, Is.EqualTo(AdhocTaskStatus.ToDistribute));
    }

    [Test]
    public async Task Reassign_Employee_IsRefused_AndTheRecipientsStay()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).Reassign(task.Id, new AdhocReassignModel { SiteIds = [_employeeSite] }));

        Assert.That((await Rest(_leader).GetTask(task.Id)).Model.AssignedWorkerIds, Is.EqualTo(new[] { _recipientSite }));
    }

    [Test]
    public async Task Reassign_Leader_ReplacesTheRecipients()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).Reassign(task.Id, new AdhocReassignModel { SiteIds = [_employeeSite] });

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.AssignedWorkerIds, Is.EqualTo(new[] { _employeeSite }));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskAssignments.AsNoTracking()
            .Where(a => a.AdhocTaskId == task.Id && a.WorkflowState != "removed").Select(a => a.WorkerId).ToListAsync(),
            Is.EqualTo(new[] { _employeeSite }));
    }

    [Test]
    public async Task Reassign_NoRecipients_IsRefused_AndTheRecipientsStay()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_leader).Reassign(task.Id, new AdhocReassignModel()));

        Assert.That((await Rest(_leader).GetTask(task.Id)).Model.AssignedWorkerIds, Is.EqualTo(new[] { _recipientSite }));
    }

    // ------------------------------------------------------------------ completed, archive, restore, reopen, delete

    [Test]
    public async Task SetCompleted_Employee_IsRefused_AndTheTaskStaysOpen()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).SetCompleted(task.Id, new AdhocSetCompletedModel { Completed = true }));

        Assert.That((await RowAsync(task.Id)).Completed, Is.False);
    }

    [Test]
    public async Task SetCompleted_Leader_StoresCompletion()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).SetCompleted(task.Id, new AdhocSetCompletedModel { Completed = true });

        Assert.That(result.Success, Is.True);
        var row = await RowAsync(task.Id);
        Assert.That((row.Completed, row.Status), Is.EqualTo((true, AdhocTaskStatus.Done)));
    }

    [Test]
    public async Task SetCompleted_UnknownId_IsRefused() =>
        Refused(await Rest(_leader).SetCompleted(987654, new AdhocSetCompletedModel()));

    [Test]
    public async Task Archive_Employee_IsRefused()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).Archive(task.Id));

        Assert.That((await RowAsync(task.Id)).ArchivedAt, Is.Null);
    }

    [Test]
    public async Task Archive_Leader_StoresArchivedAt()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).Archive(task.Id);

        Assert.That(result.Success, Is.True);
        Assert.That((await RowAsync(task.Id)).ArchivedAt, Is.Not.Null);
    }

    [Test]
    public async Task Archive_UnknownId_IsRefused() => Refused(await Rest(_leader).Archive(987654));

    [Test]
    public async Task Restore_Employee_IsRefused_AndTheTaskStaysArchived()
    {
        var task = await SeedTaskAsync();
        await Rest(_leader).Archive(task.Id);

        Refused(await Rest(_employee).Restore(task.Id));

        Assert.That((await RowAsync(task.Id)).ArchivedAt, Is.Not.Null);
    }

    [Test]
    public async Task Restore_Leader_ClearsArchivedAt()
    {
        var task = await SeedTaskAsync();
        await Rest(_leader).Archive(task.Id);

        var result = await Rest(_leader).Restore(task.Id);

        Assert.That(result.Success, Is.True);
        Assert.That((await RowAsync(task.Id)).ArchivedAt, Is.Null);
    }

    [Test]
    public async Task Restore_ATaskThatIsNotArchived_IsRefusedAsAnInvalidTransition()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).Restore(task.Id);

        Assert.That((result.Success, result.Message), Is.EqualTo((false, AdhocPreconditionException.InvalidTransition)));
    }

    [Test]
    public async Task Reopen_Employee_IsRefused_AndTheTaskStaysDone()
    {
        var task = await SeedTaskAsync();
        await Rest(_leader).SetCompleted(task.Id, new AdhocSetCompletedModel { Completed = true });

        Refused(await Rest(_employee).Reopen(task.Id));

        Assert.That((await RowAsync(task.Id)).Completed, Is.True);
    }

    [Test]
    public async Task Reopen_Leader_ClearsCompletion()
    {
        var task = await SeedTaskAsync();
        await Rest(_leader).SetCompleted(task.Id, new AdhocSetCompletedModel { Completed = true });

        var result = await Rest(_leader).Reopen(task.Id);

        Assert.That(result.Success, Is.True);
        Assert.That((await RowAsync(task.Id)).Completed, Is.False);
    }

    [Test]
    public async Task Reopen_ATaskThatIsOpen_IsRefusedAsAnInvalidTransition()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).Reopen(task.Id);

        Assert.That((result.Success, result.Message), Is.EqualTo((false, AdhocPreconditionException.InvalidTransition)));
    }

    [Test]
    public async Task Delete_Employee_IsRefused_AndTheRowStays()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).DeleteTask(task.Id));

        Assert.That((await RowAsync(task.Id)).WorkflowState, Is.Not.EqualTo("removed"));
    }

    [Test]
    public async Task Delete_Leader_RemovesTheTask()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).DeleteTask(task.Id);

        Assert.That(result.Success, Is.True);
        Assert.That((await RowAsync(task.Id)).WorkflowState, Is.EqualTo("removed"));
    }

    [Test]
    public async Task Delete_UnknownId_IsRefused() => Refused(await Rest(_leader).DeleteTask(987654));

    // ------------------------------------------------------------------ comments

    [Test]
    public async Task AddComment_Employee_IsRefused_AndNoCommentIsStored()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).AddComment(task.Id, new AdhocCommentCreateModel { Text = "looked at it" }));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskComments.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task AddComment_Leader_StoresTheComment()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).AddComment(task.Id, new AdhocCommentCreateModel { Text = "looked at it" });

        Assert.That(result.Success, Is.True);
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskComments.Select(c => c.Text).ToListAsync(),
            Is.EqualTo(new[] { "looked at it" }));
    }

    [Test]
    public async Task AddComment_ClientRequestIdTooLong_IsRefused_AndNoCommentIsStored()
    {
        var task = await SeedTaskAsync();

        var result = await Rest(_leader).AddComment(task.Id,
            new AdhocCommentCreateModel { Text = "looked at it", ClientRequestId = new string('x', 500) });

        Refused(result);
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskComments.CountAsync(), Is.Zero);
    }

    // ------------------------------------------------------------------ reference data: properties, areas, workers, groups

    [Test]
    public async Task ListProperties_NoRole_SeesNone_Leader_SeesOwn()
    {
        Assert.That((await Rest(_noRole).ListProperties()).Model, Is.Empty);
        Assert.That((await Rest(_leader).ListProperties()).Model.Select(p => p.Id), Is.EqualTo(new[] { _property }));
    }

    [Test]
    public async Task ListAreas_NoRole_IsRefused() => Refused(await Rest(_noRole).ListAreas(_property));

    [Test]
    public async Task ListAreas_Employee_ListsTheAreasOfItsProperty()
    {
        await Rest(_leader).CreateAreas(new AdhocAreaCreateModel { PropertyId = _property, Names = ["Lade", "Stald"] });

        var result = await Rest(_employee).ListAreas(_property);

        Assert.That(result.Model.Select(a => a.Name), Is.EqualTo(new[] { "Lade", "Stald" }));
    }

    [Test]
    public async Task ListAreas_UnknownProperty_IsRefused() => Refused(await Rest(_leader).ListAreas(987654));

    [Test]
    public async Task CreateAreas_NoRole_IsRefused_AndNothingIsStored()
    {
        Refused(await Rest(_noRole).CreateAreas(new AdhocAreaCreateModel { PropertyId = _property, Names = ["Lade"] }));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocAreas.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task CreateAreas_Leader_StoresTrimmedNames_SkippingBlanksAndDuplicates()
    {
        var result = await Rest(_leader).CreateAreas(new AdhocAreaCreateModel
        {
            PropertyId = _property, Names = [" Lade ", "lade", "  ", "Stald"],
        });

        Assert.That(result.Model.Select(a => a.Name), Is.EqualTo(new[] { "Lade", "Stald" }));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocAreas.AsNoTracking()
            .Where(a => a.PropertyId == _property).OrderBy(a => a.Name).Select(a => a.Name).ToListAsync(),
            Is.EqualTo(new[] { "Lade", "Stald" }));
    }

    [Test]
    public async Task CreateAreas_UnknownProperty_IsRefused() =>
        Refused(await Rest(_owner).CreateAreas(new AdhocAreaCreateModel { PropertyId = 987654, Names = ["Lade"] }));

    private async Task<int> AreaAsync(string name = "Lade") =>
        (await Rest(_leader).CreateAreas(new AdhocAreaCreateModel { PropertyId = _property, Names = [name] }))
        .Model.Single(a => a.Name == name).Id;

    [Test]
    public async Task RenameArea_NoRole_IsRefused_AndTheNameStays()
    {
        var id = await AreaAsync();

        Refused(await Rest(_noRole).RenameArea(id, new AdhocAreaRenameModel { Name = "Stald" }));

        Assert.That((await BackendConfigurationPnDbContext!.AdhocAreas.AsNoTracking().SingleAsync(a => a.Id == id)).Name,
            Is.EqualTo("Lade"));
    }

    [Test]
    public async Task RenameArea_Leader_StoresTheNewName()
    {
        var id = await AreaAsync();

        var result = await Rest(_leader).RenameArea(id, new AdhocAreaRenameModel { Name = "Stald" });

        Assert.That((result.Success, result.Model.Name), Is.EqualTo((true, "Stald")));
        Assert.That((await BackendConfigurationPnDbContext!.AdhocAreas.AsNoTracking().SingleAsync(a => a.Id == id)).Name,
            Is.EqualTo("Stald"));
    }

    [Test]
    public async Task RenameArea_EmptyName_IsRefused()
    {
        var id = await AreaAsync();

        Refused(await Rest(_leader).RenameArea(id, new AdhocAreaRenameModel { Name = "  " }));
    }

    [Test]
    public async Task DeleteArea_NoRole_IsRefused_AndTheAreaStays()
    {
        var id = await AreaAsync();

        Refused(await Rest(_noRole).DeleteArea(id));

        Assert.That((await BackendConfigurationPnDbContext!.AdhocAreas.AsNoTracking().SingleAsync(a => a.Id == id))
            .WorkflowState, Is.Not.EqualTo("removed"));
    }

    [Test]
    public async Task DeleteArea_Leader_RemovesTheArea()
    {
        var id = await AreaAsync();

        Assert.That((await Rest(_leader).DeleteArea(id)).Success, Is.True);
        Assert.That((await BackendConfigurationPnDbContext!.AdhocAreas.AsNoTracking().SingleAsync(a => a.Id == id))
            .WorkflowState, Is.EqualTo("removed"));
    }

    [Test]
    public async Task DeleteArea_UnknownId_IsRefused() => Refused(await Rest(_leader).DeleteArea(987654));

    [Test]
    public async Task ListWorkers_NoRoleOnTheProperty_IsRefused() =>
        Refused(await Rest(_noRole).ListWorkers(_property));

    [Test]
    public async Task ListWorkers_Leader_ListsTheWorkersOfTheProperty()
    {
        var result = await Rest(_leader, core: AdhocTestKit.CoreHelperFor(await GetCore())).ListWorkers(_property);

        Assert.That(result.Success, Is.True);
        Assert.That(result.Model.Select(w => w.WorkerId),
            Is.EquivalentTo(new[] { _leaderSite, _employeeSite, _recipientSite }));
    }

    [Test]
    public async Task ListWorkers_UnknownProperty_IsRefused() => Refused(await Rest(_leader).ListWorkers(987654));

    [Test]
    public async Task ListGroups_NoRole_IsRefused() => Refused(await Rest(_noRole).ListGroups(_property));

    [Test]
    public async Task ListGroups_Leader_AnswersTheGroupsOfTheProperty()
    {
        var result = await Rest(_leader).ListGroups(_property);

        Assert.That((result.Success, result.Model), Is.EqualTo((true, new List<AdhocGroupModel>())));
    }

    [Test]
    public async Task ListGroups_UnknownProperty_IsRefused() => Refused(await Rest(_leader).ListGroups(987654));

    // ------------------------------------------------------------------ rules

    [Test]
    public async Task GetRules_NoRole_IsRefused() => Refused(await Rest(_noRole).GetRules(Rules()));

    [Test]
    public async Task GetRules_Employee_ReadsTheRule_DefaultOff()
    {
        var result = await Rest(_employee).GetRules(Rules());

        Assert.That((result.Success, result.Model.Enabled), Is.EqualTo((true, false)));
    }

    [Test]
    public async Task UpdateSubmitOnlyRule_Employee_IsRefused_AndTheRuleStaysOff()
    {
        Refused(await Rest(_employee).UpdateSubmitOnlyRule(Rules(),
            new AdhocRuleUpdateModel { Enabled = true, AppliesToAll = true }));

        Assert.That((await Rules().GetSubmitOnlyAsync(_leader)).Enabled, Is.False);
    }

    [Test]
    public async Task UpdateSubmitOnlyRule_Leader_StoresTheRule()
    {
        var result = await Rest(_leader).UpdateSubmitOnlyRule(Rules(),
            new AdhocRuleUpdateModel { Enabled = true, AppliesToAll = true });

        Assert.That((result.Success, result.Model.Enabled, result.Model.AppliesToAll), Is.EqualTo((true, true, true)));
        Assert.That((await Rules().GetSubmitOnlyAsync(_leader)).Enabled, Is.True);
    }

    [Test]
    public async Task UpdateSubmitOnlyRule_EnabledForNobody_IsRefused_AndTheRuleStaysOff()
    {
        Refused(await Rest(_leader).UpdateSubmitOnlyRule(Rules(), new AdhocRuleUpdateModel { Enabled = true }));

        Assert.That((await Rules().GetSubmitOnlyAsync(_leader)).Enabled, Is.False);
    }

    // ------------------------------------------------------------------ tags

    [Test]
    public async Task ListTags_Employee_ListsTheSharedLabels()
    {
        await Rest(_leader).CreateTag(new AdhocTagCreateModel { Name = "Tag" });

        var result = await Rest(_employee).ListTags();

        Assert.That(result.Model.Select(t => t.Name), Is.EqualTo(new[] { "Tag" }));
    }

    [Test]
    public async Task CreateTag_Employee_IsRefused_AndNothingIsStored()
    {
        Refused(await Rest(_employee).CreateTag(new AdhocTagCreateModel { Name = "Tag" }));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTags.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task CreateTag_Leader_StoresTheLabel()
    {
        var result = await Rest(_leader).CreateTag(new AdhocTagCreateModel { Name = "Tag" });

        Assert.That((result.Success, result.Model.Name), Is.EqualTo((true, "Tag")));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTags.AsNoTracking().Select(t => t.Name).ToListAsync(),
            Is.EqualTo(new[] { "Tag" }));
    }

    [Test]
    public async Task CreateTag_EmptyName_IsRefused()
    {
        Refused(await Rest(_leader).CreateTag(new AdhocTagCreateModel { Name = " " }));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTags.CountAsync(), Is.Zero);
    }

    private async Task<int> TagAsync() =>
        (await Rest(_leader).CreateTag(new AdhocTagCreateModel { Name = "Tag" })).Model.Id;

    [Test]
    public async Task RenameTag_Employee_IsRefused_AndTheNameStays()
    {
        var id = await TagAsync();

        Refused(await Rest(_employee).RenameTag(id, new AdhocTagCreateModel { Name = "Other" }));

        Assert.That((await BackendConfigurationPnDbContext!.AdhocTags.AsNoTracking().SingleAsync(t => t.Id == id)).Name,
            Is.EqualTo("Tag"));
    }

    [Test]
    public async Task RenameTag_Leader_StoresTheNewName()
    {
        var id = await TagAsync();

        var result = await Rest(_leader).RenameTag(id, new AdhocTagCreateModel { Name = "Other" });

        Assert.That((result.Success, result.Model.Name), Is.EqualTo((true, "Other")));
        Assert.That((await BackendConfigurationPnDbContext!.AdhocTags.AsNoTracking().SingleAsync(t => t.Id == id)).Name,
            Is.EqualTo("Other"));
    }

    [Test]
    public async Task RenameTag_UnknownId_IsRefused() =>
        Refused(await Rest(_leader).RenameTag(987654, new AdhocTagCreateModel { Name = "Other" }));

    [Test]
    public async Task DeleteTag_Employee_IsRefused_AndTheTagStays()
    {
        var id = await TagAsync();

        Refused(await Rest(_employee).DeleteTag(id));

        Assert.That((await BackendConfigurationPnDbContext!.AdhocTags.AsNoTracking().SingleAsync(t => t.Id == id))
            .WorkflowState, Is.Not.EqualTo("removed"));
    }

    [Test]
    public async Task DeleteTag_Leader_RemovesTheTag()
    {
        var id = await TagAsync();

        Assert.That((await Rest(_leader).DeleteTag(id)).Success, Is.True);
        Assert.That((await BackendConfigurationPnDbContext!.AdhocTags.AsNoTracking().SingleAsync(t => t.Id == id))
            .WorkflowState, Is.EqualTo("removed"));
    }

    [Test]
    public async Task DeleteTag_UnknownId_IsRefused() => Refused(await Rest(_leader).DeleteTag(987654));

    // ------------------------------------------------------------------ photos

    private static IFormFile PngFile(int length = 8) =>
        new FormFile(new MemoryStream(new byte[length]), 0, length, "file", "a.png")
        {
            Headers = new HeaderDictionary(), ContentType = "image/png",
        };

    [Test]
    public async Task UploadPhoto_Employee_IsRefused_AndNoPhotoIsStored()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_employee).UploadPhoto(task.Id, PngFile()));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskPhotos.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task UploadPhoto_Leader_StoresThePhotoRow_AndTheBlob()
    {
        var task = await SeedTaskAsync();
        var storage = new FakeAdhocPhotoStorage();

        var result = await Rest(_leader, core: AdhocTestKit.CoreHelperFor(await GetCore()), photos: storage)
            .UploadPhoto(task.Id, PngFile());

        Assert.That(result.Success, Is.True);
        Assert.That((result.Model.ContentType, storage.PutCount), Is.EqualTo(("image/png", 1)));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskPhotos.CountAsync(p => p.AdhocTaskId == task.Id),
            Is.EqualTo(1));
    }

    [Test]
    public async Task UploadPhoto_EmptyFile_IsRefused_AndNothingIsStored()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_leader).UploadPhoto(task.Id, PngFile(0)));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskPhotos.CountAsync(), Is.Zero);
    }

    private async Task<int> PhotoRowAsync(int taskId)
    {
        var photo = new Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.AdhocTaskPhoto
        {
            AdhocTaskId = taskId, UploadedDataId = 0, ContentType = "image/png", UploadedByWorkerId = _leaderSite,
        };
        await photo.Create(BackendConfigurationPnDbContext!);
        return photo.Id;
    }

    [Test]
    public async Task RemovePhoto_Employee_IsRefused_AndThePhotoStays()
    {
        var task = await SeedTaskAsync();
        var photo = await PhotoRowAsync(task.Id);

        Refused(await Rest(_employee).RemovePhoto(task.Id, photo));

        Assert.That((await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking().SingleAsync(p => p.Id == photo))
            .WorkflowState, Is.Not.EqualTo("removed"));
    }

    [Test]
    public async Task RemovePhoto_Leader_RemovesThePhotoRow()
    {
        var task = await SeedTaskAsync();
        var photo = await PhotoRowAsync(task.Id);

        var result = await Rest(_leader).RemovePhoto(task.Id, photo);

        Assert.That(result.Success, Is.True);
        Assert.That((await BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking().SingleAsync(p => p.Id == photo))
            .WorkflowState, Is.EqualTo("removed"));
    }

    [Test]
    public async Task RemovePhoto_UnknownPhoto_IsRefused()
    {
        var task = await SeedTaskAsync();

        Refused(await Rest(_leader).RemovePhoto(task.Id, 987654));
    }

    [Test]
    public async Task GetPhoto_Employee_IsForbidden()
    {
        var task = await SeedTaskAsync();
        var photo = await PhotoRowAsync(task.Id);

        var result = await Rest(_employee).GetPhoto(photo);

        Assert.That(result, Is.InstanceOf<ForbidResult>());
    }

    [Test]
    public async Task GetPhoto_Leader_ReturnsTheStoredBytes()
    {
        var task = await SeedTaskAsync();
        var storage = new FakeAdhocPhotoStorage();
        var core = AdhocTestKit.CoreHelperFor(await GetCore());
        var uploaded = await Rest(_leader, core: core, photos: storage).UploadPhoto(task.Id, PngFile(5));

        var result = await Rest(_leader, core: core, photos: storage).GetPhoto(uploaded.Model.Id);

        var file = (FileStreamResult)result;
        Assert.That((file.ContentType, file.FileStream.Length), Is.EqualTo(("image/png", 5L)));
    }

    [Test]
    public async Task GetPhoto_UnknownId_IsNotFound() =>
        Assert.That(await Rest(_leader).GetPhoto(987654), Is.InstanceOf<NotFoundResult>());

    // ------------------------------------------------------------------ admin (owner only)

    [Test]
    public async Task Admin_NonOwner_Is403_ForBothRoutes()
    {
        foreach (var actor in new[] { _leader, _employee })
        {
            var sut = Rest(actor);
            Assert.That(((StatusCodeResult)await sut.BackfillDeadlines()).StatusCode, Is.EqualTo(403));
            Assert.That(((StatusCodeResult)await sut.ResyncStatus()).StatusCode, Is.EqualTo(403));
        }
    }

    [Test]
    public async Task Admin_Owner_RunsBothRoutes_DryRunByDefault()
    {
        var sut = Rest(_owner);

        var backfill = (OperationDataResult<AdhocDeadlineBackfillResult>)((OkObjectResult)await sut.BackfillDeadlines()).Value!;
        var resync = (OperationDataResult<AdhocStatusResyncResult>)((OkObjectResult)await sut.ResyncStatus()).Value!;

        Assert.That((backfill.Success, backfill.Model.DryRun, resync.Success, resync.Model.DryRun),
            Is.EqualTo((true, true, true, true)));
    }

    [Test]
    public async Task LegacyMigration_NonOwner_Is403_ForPostAndGet_AndNothingIsWritten()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LegacyMigrationRequestName, null);
        foreach (var actor in new[] { _leader, _employee })
        {
            var sut = Rest(actor);
            Assert.That(((StatusCodeResult)await sut.RequestLegacyMigration(
                new AdhocLegacyMigrationRequestModel { DryRun = false })).StatusCode, Is.EqualTo(403));
            Assert.That(((StatusCodeResult)await sut.LegacyMigrationStatus()).StatusCode, Is.EqualTo(403));
        }

        Assert.That(await db.PluginConfigurationValues.CountAsync(x => x.Name == AdhocSettings.LegacyMigrationRequestName),
            Is.EqualTo(0));
    }

    [Test]
    public async Task LegacyMigration_Owner_PostWritesTheRequestRow_GetReturnsTheStatus_DryRunByDefault()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LegacyMigrationRequestName, null);
        var sut = Rest(_owner);

        await sut.RequestLegacyMigration(null);
        var dry = (OperationDataResult<AdhocLegacyMigrationStatus>)((OkObjectResult)await sut.LegacyMigrationStatus()).Value!;
        await sut.RequestLegacyMigration(new AdhocLegacyMigrationRequestModel { DryRun = false });
        var run = (OperationDataResult<AdhocLegacyMigrationStatus>)((OkObjectResult)await sut.LegacyMigrationStatus()).Value!;

        Assert.That((dry.Success, dry.Model.Request), Is.EqualTo((true, "dryRun")));
        Assert.That(run.Model.Request, Is.EqualTo("run"));
    }

    // ------------------------------------------------------------------ folders

    [Test]
    public async Task GetFolders_NoRole_IsRefused() => Refused(await Folders(_noRole).GetFolders());

    [Test]
    public async Task GetFolders_Employee_ListsTheTree()
    {
        await Folders(_leader).CreateFolder(new AdhocFolderCreateModel { Name = "Vedligehold" });

        var result = await Folders(_employee).GetFolders();

        Assert.That(result.Model.Select(f => f.Name), Is.EqualTo(new[] { "Vedligehold" }));
    }

    [Test]
    public async Task GetFolderSummary_NoRole_IsRefused() => Refused(await Folders(_noRole).GetFolderSummary());

    [Test]
    public async Task GetFolderSummary_Leader_CountsOpenTasks()
    {
        await SeedTaskAsync();

        var result = await Folders(_leader).GetFolderSummary();

        Assert.That((result.Success, result.Model.AllOpenCount, result.Model.NoFolderOpenCount), Is.EqualTo((true, 1, 1)));
    }

    [Test]
    public async Task CreateFolder_Employee_IsRefused_AndNothingIsStored()
    {
        Refused(await Folders(_employee).CreateFolder(new AdhocFolderCreateModel { Name = "Vedligehold" }));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocFolders.CountAsync(), Is.Zero);
    }

    [Test]
    public async Task CreateFolder_Leader_StoresTheFolder()
    {
        var result = await Folders(_leader).CreateFolder(new AdhocFolderCreateModel { Name = "Vedligehold" });

        Assert.That((result.Success, result.Model.Name, result.Model.Depth), Is.EqualTo((true, "Vedligehold", 1)));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocFolders.AsNoTracking().Select(f => f.Name).ToListAsync(),
            Is.EqualTo(new[] { "Vedligehold" }));
    }

    [Test]
    public async Task CreateFolder_EmptyName_IsRefused()
    {
        Refused(await Folders(_leader).CreateFolder(new AdhocFolderCreateModel { Name = " " }));

        Assert.That(await BackendConfigurationPnDbContext!.AdhocFolders.CountAsync(), Is.Zero);
    }

    private async Task<int> FolderAsync(string name = "Vedligehold", int? parentId = null) =>
        (await Folders(_leader).CreateFolder(new AdhocFolderCreateModel { Name = name, ParentId = parentId })).Model.Id;

    [Test]
    public async Task RenameFolder_Employee_IsRefused_AndTheNameStays()
    {
        var id = await FolderAsync();

        Refused(await Folders(_employee).RenameFolder(id, new AdhocFolderRenameModel { Name = "Other" }));

        Assert.That((await Folders(_leader).GetFolders()).Model.Single().Name, Is.EqualTo("Vedligehold"));
    }

    [Test]
    public async Task RenameFolder_Leader_StoresTheNewName()
    {
        var id = await FolderAsync();

        var result = await Folders(_leader).RenameFolder(id, new AdhocFolderRenameModel { Name = "Drift" });

        Assert.That((result.Success, result.Model.Name), Is.EqualTo((true, "Drift")));
        Assert.That((await BackendConfigurationPnDbContext!.AdhocFolders.AsNoTracking().SingleAsync(f => f.Id == id)).Name,
            Is.EqualTo("Drift"));
    }

    [Test]
    public async Task RenameFolder_EmptyName_IsRefused()
    {
        var id = await FolderAsync();

        Refused(await Folders(_leader).RenameFolder(id, new AdhocFolderRenameModel { Name = "" }));
    }

    [Test]
    public async Task DeleteFolder_Employee_IsRefused_AndTheFolderStays()
    {
        var id = await FolderAsync();

        Refused(await Folders(_employee).DeleteFolder(id));

        Assert.That((await Folders(_leader).GetFolders()).Model.Select(f => f.Id), Is.EqualTo(new[] { id }));
    }

    [Test]
    public async Task DeleteFolder_Leader_RemovesIt_AndDryRunChangesNothing()
    {
        var id = await FolderAsync();

        var dry = await Folders(_leader).DeleteFolder(id, dryRun: true);
        Assert.That((dry.Success, dry.Model.DryRun, dry.Model.FolderCount), Is.EqualTo((true, true, 1)));
        Assert.That((await Folders(_leader).GetFolders()).Model, Has.Count.EqualTo(1));

        var real = await Folders(_leader).DeleteFolder(id);
        Assert.That(real.Success, Is.True);
        Assert.That((await Folders(_leader).GetFolders()).Model, Is.Empty);
    }

    [Test]
    public async Task DeleteFolder_UnknownId_IsRefused() => Refused(await Folders(_leader).DeleteFolder(987654));

    [Test]
    public async Task MoveFolder_Employee_IsRefused_AndTheParentStays()
    {
        var parent = await FolderAsync("A");
        var child = await FolderAsync("B");

        Refused(await Folders(_employee).MoveFolder(child, new AdhocFolderMoveModel { ParentId = parent }));

        Assert.That((await Folders(_leader).GetFolders()).Model.Single(f => f.Id == child).ParentId, Is.Null);
    }

    [Test]
    public async Task MoveFolder_Leader_StoresTheNewParent()
    {
        var parent = await FolderAsync("A");
        var child = await FolderAsync("B");

        var result = await Folders(_leader).MoveFolder(child, new AdhocFolderMoveModel { ParentId = parent });

        Assert.That(result.Success, Is.True);
        Assert.That((await Folders(_leader).GetFolders()).Model.Single(f => f.Id == child).ParentId, Is.EqualTo(parent));
    }

    [Test]
    public async Task MoveFolder_IntoItself_IsRefused()
    {
        var id = await FolderAsync();

        var result = await Folders(_leader).MoveFolder(id, new AdhocFolderMoveModel { ParentId = id });

        Refused(result);
    }

    [Test]
    public async Task MoveTasks_Employee_IsRefused_AndTheTaskStaysUnfiled()
    {
        var task = await SeedTaskAsync();
        var folder = await FolderAsync();

        Refused(await Folders(_employee).MoveTasks(new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = folder }));

        Assert.That((await RowAsync(task.Id)).FolderId, Is.Null);
    }

    [Test]
    public async Task MoveTasks_Leader_FilesTheTask()
    {
        var task = await SeedTaskAsync();
        var folder = await FolderAsync();

        var result = await Folders(_leader).MoveTasks(new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = folder });

        Assert.That((result.Success, result.Model.Moved), Is.EqualTo((true, 1)));
        Assert.That((await RowAsync(task.Id)).FolderId, Is.EqualTo(folder));
    }

    [Test]
    public async Task MoveTasks_UnknownTask_IsRefused_AndNothingMoves()
    {
        var folder = await FolderAsync();

        var task = await SeedTaskAsync();

        Refused(await Folders(_leader).MoveTasks(new AdhocTasksMoveModel { TaskIds = [task.Id, 987654], FolderId = folder }));

        Assert.That((await RowAsync(task.Id)).FolderId, Is.Null);
    }

    // ------------------------------------------------------------------ notification-prefs

    [Test]
    public async Task PrefsGet_NoRow_AnswersTheDefault_AnyPluginUser()
    {
        await BackendConfigurationPnDbContext!.UserNotificationPreferenceVersions.ExecuteDeleteAsync();
        await BackendConfigurationPnDbContext.UserNotificationPreferences.ExecuteDeleteAsync();

        var result = await Prefs(8103).Get();

        Assert.That((result.Success, result.Model.EmailMode), Is.EqualTo((true, "dailySummary")));
    }

    [Test]
    public async Task PrefsPut_StoresTheCallersOwnMode_AndLeavesAnotherUsersAlone()
    {
        await BackendConfigurationPnDbContext!.UserNotificationPreferenceVersions.ExecuteDeleteAsync();
        await BackendConfigurationPnDbContext.UserNotificationPreferences.ExecuteDeleteAsync();

        var put = await Prefs(8103).Put(new AdhocEmailPrefsModel { EmailMode = "none" });

        Assert.That(put, Is.InstanceOf<OkObjectResult>());
        Assert.That((await Prefs(8103).Get()).Model.EmailMode, Is.EqualTo("none"));
        Assert.That((await Prefs(8104).Get()).Model.EmailMode, Is.EqualTo("dailySummary"));
    }

    [Test]
    public async Task PrefsPut_UnknownMode_Is400_AndNothingIsStored()
    {
        await BackendConfigurationPnDbContext!.UserNotificationPreferenceVersions.ExecuteDeleteAsync();
        await BackendConfigurationPnDbContext.UserNotificationPreferences.ExecuteDeleteAsync();

        var put = await Prefs(8103).Put(new AdhocEmailPrefsModel { EmailMode = "weekly" });

        Assert.That(put, Is.InstanceOf<BadRequestObjectResult>());
        Assert.That(await BackendConfigurationPnDbContext.UserNotificationPreferences.CountAsync(), Is.Zero);
    }
}
