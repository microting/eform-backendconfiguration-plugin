#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CreateTaskRequest = BackendConfiguration.Pn.Grpc.Adhoc.CreateTaskRequest;
using UpdateTaskRequest = BackendConfiguration.Pn.Grpc.Adhoc.UpdateTaskRequest;
using ExecutionRule = BackendConfiguration.Pn.Grpc.Adhoc.ExecutionRule;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// "Medarbejdere sender kun opgaver ind" on every write path (spec §9.3, decisions J2/J3): a locked caller's create
/// or copy is a submission to "Til fordeling", its update keeps the stored assignees, deadline and execution rule, and
/// nothing is ever refused - an old app build is stripped silently.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceSubmitOnlyTests : TestBaseSetup
{
    private int _property;
    private int _employee;
    private int _recipient;
    private int _added;
    private int _leader;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_employee, _recipient, _added, _leader) =
            (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _employee, _recipient, _added, _leader);
        await AdhocTestKit.MakeLeaderAsync(db, _leader);
    }

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

    private Task LockAsync() => AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);

    private AdhocTaskCreateModel Model(List<int>? assigned = null, List<int>? groups = null,
        DateOnly? deadline = null, int rule = 0) => new()
    {
        Title = "Leaking tap",
        Description = "Kitchen",
        PropertyId = _property,
        AssignedWorkerIds = assigned ?? [],
        GroupIds = groups ?? [],
        DeadlineDate = deadline,
        ExecutionRule = rule,
    };

    /// <summary>What an app sends back on save: the task as it read it.</summary>
    private static AdhocTaskCreateModel Echo(AdhocTaskModel task) => new()
    {
        Title = task.Title,
        Description = task.Description,
        Urgent = task.Urgent,
        PropertyId = task.PropertyId,
        AreaId = task.AreaId,
        TagIds = task.TagIds,
        VisibleFrom = task.VisibleFrom,
        Deadline = task.Deadline,
        VisibleReminder = task.VisibleReminder,
        DeadlineReminder = task.DeadlineReminder,
        DeadlineReminderRepeat = task.DeadlineReminderRepeat,
        VisibleReminderTimeMinutes = task.VisibleReminderTimeMinutes,
        DeadlineReminderTimeMinutes = task.DeadlineReminderTimeMinutes,
        ExecutionRule = task.ExecutionRule,
        AssignedWorkerIds = [..task.AssignedWorkerIds],
    };

    private async Task<List<AdhocTaskEvent>> EventsAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == taskId).OrderBy(e => e.Id).ToListAsync();

    private async Task<AdhocTaskEntity> RowAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);

    private async Task<List<int>> AssignedAsync(int taskId) =>
        await BackendConfigurationPnDbContext!.AdhocTaskAssignments.AsNoTracking()
            .Where(a => a.AdhocTaskId == taskId && a.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(a => a.WorkerId).OrderBy(id => id).ToListAsync();

    private static string[] Stripped(AdhocTaskEvent ruleApplied)
    {
        Assert.That(ruleApplied.Type, Is.EqualTo(AdhocEventType.RuleApplied));
        using var payload = JsonDocument.Parse(ruleApplied.PayloadJson);
        return payload.RootElement.GetProperty("stripped").EnumerateArray().Select(e => e.GetString()!).ToArray();
    }

    [Test]
    public async Task RuleOff_CreateAndUpdate_AreUnchanged()
    {
        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);
        await new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Rules.AdhocRuleService(
                BackendConfigurationPnDbContext!,
                new BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access.AdhocAccessResolver(
                    BackendConfigurationPnDbContext!))
            .UpdateSubmitOnlyAsync(AdhocTestKit.Owner(), new AdhocRuleUpdateModel { Enabled = false, AppliesToAll = true });

        var app = await Sut().CreateTask(AdhocTestKit.Worker(_employee), Model([_recipient]));
        var web = await Sut().CreateTask(AdhocTestKit.Owner(), Model([_recipient]));
        var echo = Echo(app);
        echo.AssignedWorkerIds = [_recipient, _added];
        await Sut().UpdateTask(AdhocTestKit.Worker(_employee), app.Id, echo);

        Assert.That((await RowAsync(app.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That((await RowAsync(web.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That((await EventsAsync(app.Id)).Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Edited }));
        Assert.That((await EventsAsync(web.Id)).Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Created, AdhocEventType.Dispatched }));
        Assert.That(await AssignedAsync(app.Id), Is.EqualTo(new[] { _recipient, _added }.Order()));
    }

    [Test]
    public async Task LockedAppCreate_WithRecipientsAndDeadline_LandsInToDistribute_Stripped()
    {
        await LockAsync();

        var task = await Sut().CreateTask(AdhocTestKit.Worker(_employee, newClient: true),
            Model([_recipient], [55], new DateOnly(2027, 1, 15)));

        var row = await RowAsync(task.Id);
        Assert.That((row.Status, row.DeadlineDate, row.Deadline, row.ExecutionRule),
            Is.EqualTo((AdhocTaskStatus.ToDistribute, (DateOnly?)null, (DateTime?)null, 0)));
        Assert.That(await AssignedAsync(task.Id), Is.Empty);
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskGroupAssignments.CountAsync(g => g.AdhocTaskId == task.Id),
            Is.Zero);
        var events = await EventsAsync(task.Id);
        Assert.That(events.Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Submitted, AdhocEventType.RuleApplied }));
        Assert.That(Stripped(events[1]), Is.EqualTo(new[] { "assignees", "groups", "deadline" }));
    }

    [Test]
    public async Task LockedNewClientCreate_NobodyChosen_WritesOnlySubmitted()
    {
        await LockAsync();

        var task = await Sut().CreateTask(AdhocTestKit.Worker(_employee, newClient: true), Model());

        var row = await RowAsync(task.Id);
        Assert.That((row.Status, row.ExecutionRule), Is.EqualTo((AdhocTaskStatus.ToDistribute, 0)),
            "D-11 (everyone) is not applied to a submission");
        Assert.That((await EventsAsync(task.Id)).Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Submitted }));
    }

    [Test]
    public async Task LockedOldClientCreate_IsAcceptedNotRefused()
    {
        await LockAsync();
        var request = new CreateTaskRequest
        {
            Title = "Leaking tap",
            PropertyId = _property.ToString(),
            VisibleReminderMinutes = 480,
            DeadlineReminderMinutes = 480,
            ExecutionRule = ExecutionRule.Everyone,
        };
        request.AssignedWorkerIds.Add(_recipient.ToString());

        var created = (await AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _employee)
            .CreateTask(request, new AdhocCallContext())).Task;

        Assert.That((created.Completed, created.Archived, created.AssignedWorkerIds.Count),
            Is.EqualTo((false, false, 0)));
        var events = await EventsAsync(int.Parse(created.Id));
        Assert.That(Stripped(events[1]), Is.EqualTo(new[] { "assignees", "executionRule" }));
    }

    [Test]
    public async Task LockedCopy_IsStripped()
    {
        var source = await Sut().CreateTask(AdhocTestKit.Owner(), Model([_employee], deadline: new DateOnly(2027, 1, 15)));
        await LockAsync();

        var copy = await Sut().CopyTask(AdhocTestKit.Worker(_employee), source.Id, false);

        var row = await RowAsync(copy.Id);
        Assert.That((row.Status, row.DeadlineDate), Is.EqualTo((AdhocTaskStatus.ToDistribute, (DateOnly?)null)));
        Assert.That(await AssignedAsync(copy.Id), Is.Empty);
        var events = await EventsAsync(copy.Id);
        Assert.That(events.Select(e => e.Type),
            Is.EqualTo(new[] { AdhocEventType.Submitted, AdhocEventType.RuleApplied }));
        Assert.That(Stripped(events[1]), Is.EqualTo(new[] { "assignees", "deadline" }));
    }

    [Test]
    public async Task LockedUpdate_EchoOfStoredValues_WritesNoRuleApplied()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_employee),
            Model([_recipient], deadline: new DateOnly(2027, 1, 15)));
        await LockAsync();
        var before = (await EventsAsync(task.Id)).Count;

        await Sut().UpdateTask(AdhocTestKit.Worker(_employee), task.Id, Echo(task));

        Assert.That(await EventsAsync(task.Id), Has.Count.EqualTo(before), "nothing changed, nothing stripped");
        Assert.That(await AssignedAsync(task.Id), Is.EqualTo(new[] { _recipient }));
        Assert.That((await RowAsync(task.Id)).DeadlineDate, Is.EqualTo(new DateOnly(2027, 1, 15)));
    }

    [Test]
    public async Task LockedOldClientUpdate_AddingAWorker_IsStrippedNotRefused()
    {
        var grpc = AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _employee);
        var create = new CreateTaskRequest
        {
            Title = "Leaking tap",
            PropertyId = _property.ToString(),
            VisibleReminderMinutes = 480,
            DeadlineReminderMinutes = 480,
        };
        create.AssignedWorkerIds.Add(_recipient.ToString());
        var task = (await grpc.CreateTask(create, new AdhocCallContext())).Task;
        await LockAsync();
        var before = (await EventsAsync(int.Parse(task.Id))).Count;

        var update = new UpdateTaskRequest
        {
            Id = task.Id,
            Title = task.Title,
            Description = task.Description,
            PropertyId = task.PropertyId,
            VisibleReminderMinutes = task.VisibleReminderMinutes,
            DeadlineReminderMinutes = task.DeadlineReminderMinutes,
            ExecutionRule = task.ExecutionRule,
        };
        update.AssignedWorkerIds.AddRange([_recipient.ToString(), _added.ToString()]);
        var saved = (await AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _employee)
            .UpdateTask(update, new AdhocCallContext())).Task;

        Assert.That(saved.AssignedWorkerIds, Is.EqualTo(new[] { _recipient.ToString() }));
        Assert.That(await AssignedAsync(int.Parse(task.Id)), Is.EqualTo(new[] { _recipient }));
        var events = await EventsAsync(int.Parse(task.Id));
        Assert.That(events, Has.Count.EqualTo(before + 1));
        Assert.That(Stripped(events[^1]), Is.EqualTo(new[] { "assignees" }));
    }

    [Test]
    public async Task LockedUpdate_TitleAndDeadline_EditsTitle_KeepsDeadline()
    {
        var task = await Sut().CreateTask(AdhocTestKit.Worker(_employee, newClient: true),
            Model([_recipient], deadline: new DateOnly(2027, 1, 15)));
        await LockAsync();
        var before = (await EventsAsync(task.Id)).Count;
        var edit = Echo(task);
        edit.Title = "Dripping tap";
        edit.Deadline = null;
        edit.DeadlineDate = new DateOnly(2027, 2, 1);

        await Sut().UpdateTask(AdhocTestKit.Worker(_employee, newClient: true), task.Id, edit);

        var row = await RowAsync(task.Id);
        Assert.That((row.Title, row.DeadlineDate), Is.EqualTo(("Dripping tap", (DateOnly?)new DateOnly(2027, 1, 15))));
        var events = (await EventsAsync(task.Id)).Skip(before).ToList();
        Assert.That(events.Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Edited, AdhocEventType.RuleApplied }));
        using var edited = JsonDocument.Parse(events[0].PayloadJson);
        Assert.That(edited.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetString()),
            Is.EqualTo(new[] { "title" }));
        Assert.That(Stripped(events[1]), Is.EqualTo(new[] { "deadline" }));
    }

    [Test]
    public async Task LeaderAndOwner_AreNeverLocked()
    {
        await LockAsync();

        var leader = await Sut().CreateTask(AdhocTestKit.Worker(_leader), Model([_recipient]));
        var owner = await Sut().CreateTask(AdhocTestKit.Owner(), Model([_recipient]));

        Assert.That((await RowAsync(leader.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That((await RowAsync(owner.Id)).Status, Is.EqualTo(AdhocTaskStatus.New));
        Assert.That(await AssignedAsync(leader.Id), Is.EqualTo(new[] { _recipient }));
        Assert.That((await EventsAsync(leader.Id)).Select(e => e.Type), Is.EqualTo(new[] { AdhocEventType.Created }));
    }
}
