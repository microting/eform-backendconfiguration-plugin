#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using System.Text.Json;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.ComplianceLocations;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using BcCompliance = Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities.Compliance;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using SdkCase = Microting.eForm.Infrastructure.Data.Entities.Case;

/// <summary>
/// The "Planlægning" tab (p3s6) with the module switched on: start, pause, resume, close, "Opret igen", "Anvend" and
/// a group change, each through today's task-list rail with one id; the state the tab shows when the task was edited
/// in today's task list; and the group warnings. Every test works on properties of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class CompliancePlanningServiceTests : ComplianceRolloutTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private const int OpenStatus = 66;
    private const int CompletedStatus = 100;

    private static DateTime Today => DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);

    private sealed record Control(int Property, int Group, int LinkId, int TaskId, int PlanningId, int TemplateId);

    // ------------------------------------------------------------------ helpers

    /// <summary>A property with the tenant's worker in a group, and one control per template made by a rollout run.</summary>
    private async Task<List<Control>> ControlsAsync(string name, int count = 1,
        ControlAppliesTo appliesTo = ControlAppliesTo.Property, Func<int, Task>? beforeRun = null)
    {
        var property = await SeedPropertyAsync(name);
        var group = await SeedWorkerTagAsync($"Hold {name}", property, SiteId);
        if (beforeRun != null)
        {
            await beforeRun(property);
        }

        var templates = new List<int>();
        for (var i = 0; i < count; i++)
        {
            templates.Add(await TemplateAsync($"{name} kontrol {i + 1}",
                new SeedField("Aflæst", FieldFrequencyUnit.Week, 1)));
        }

        var setId = await SetWithAsync($"{name} sæt", templates.Select(t => (t, appliesTo)).ToArray());
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, group, property));
        var run = await StartRunAsync(rolloutId);
        var ran = await RunPropertyAsync(rolloutId, run.RunId, property);
        Assert.That(ran.Success, Is.True, ran.Message);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var links = await db.ControlTaskLinks.AsNoTracking().Where(x => x.PropertyId == property)
            .OrderBy(x => x.Id).ToListAsync();
        Assert.That(links, Has.Count.EqualTo(count), "one control per template");
        return links.Select(x => new Control(property, group, x.Id, x.AreaRulePlanningId, x.ItemPlanningId,
            x.ControlTemplateId)).ToList();
    }

    private async Task<Control> ControlAsync(string name) => (await ControlsAsync(name)).Single();

    private Task<List<ControlActionResultModel>> ActAsync(ControlPlanningAction action, params int[] linkIds) =>
        ActAsync(action, null, null, linkIds);

    private async Task<List<ControlActionResultModel>> ActAsync(ControlPlanningAction action, DateTime? startDate,
        int? workerTagId, params int[] linkIds)
    {
        var result = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = action, LinkIds = linkIds.ToList(), StartDate = startDate, WorkerTagId = workerTagId
        }));
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<ControlActionResultModel> ActOneAsync(ControlPlanningAction action, int linkId,
        DateTime? startDate = null, int? workerTagId = null) =>
        (await ActAsync(action, startDate, workerTagId, linkId)).Single();

    private async Task<CompliancePlanningModel> PlanningAsync(int propertyId)
    {
        var result = await RequestAsync((ICompliancePlanningService x) => x.GetAsync(propertyId));
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private Task<string> LocalizedAsync(string key) =>
        RequestAsync((IBackendConfigurationLocalizationService x) => Task.FromResult(x.GetString(key)));

    private static string Danish(string key)
    {
        var assembly = typeof(EformBackendConfigurationPlugin).Assembly;
        var name = assembly.GetManifestResourceNames().Single(x => x.EndsWith("localization.json"));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var json = JsonDocument.Parse(stream);
        return json.RootElement.EnumerateArray()
            .Single(x => x.GetProperty("Key").GetString() == key)
            .GetProperty("LocalizedValue").GetProperty("da").GetString()!;
    }

    private async Task<ControlTaskLink> LinkAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.Id == linkId);
    }

    private async Task<AreaRulePlanning> TaskAsync(int taskId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == taskId);
    }

    private async Task<List<int>> TaskTagsAsync(int taskId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRulePlanningWorkerTags.AsNoTracking()
            .Where(x => x.AreaRulePlanningId == taskId && x.WorkflowState != Removed)
            .Select(x => x.TagId).ToListAsync();
    }

    private async Task RemoveWorkerFromPropertyAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.PropertyWorkers.Where(x => x.PropertyId == propertyId && x.WorkerId == SiteId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
    }

    /// <summary>An edit in today's task list.</summary>
    private async Task TaskListAsync(Func<IBackendConfigurationTaskListService,
        Task<Microting.eFormApi.BasePn.Infrastructure.Models.API.OperationResult>> call)
    {
        var result = await RequestAsync(call);
        Assert.That(result.Success, Is.True, result.Message);
    }

    private sealed record Occurrence(int SdkCaseId, int ComplianceId);

    /// <summary>
    /// One deployed round of the control's task: SDK case (MicrotingUid null, so no cloud call), PlanningCase,
    /// PlanningCaseSite and Compliance row, as TaskWizardDeactivateRetractionTests seeds them.
    /// </summary>
    private async Task<Occurrence> SeedRoundAsync(Control control, DateTime deadline, int status)
    {
        var sdkCase = new SdkCase
        {
            SiteId = SiteId, Status = status, MicrotingUid = null, WorkflowState = Constants.WorkflowStates.Created,
            DoneAt = status == CompletedStatus ? deadline : null
        };
        await MicrotingDbContext!.Cases.AddAsync(sdkCase);
        await MicrotingDbContext.SaveChangesAsync();

        await using var ip = CreateFreshItemsPlanningDbContext();
        var planningCase = new PlanningCase
        {
            PlanningId = control.PlanningId, Status = status, MicrotingSdkeFormId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await ip.PlanningCases.AddAsync(planningCase);
        await ip.SaveChangesAsync();
        await ip.PlanningCaseSites.AddAsync(new PlanningCaseSite
        {
            PlanningId = control.PlanningId, PlanningCaseId = planningCase.Id, MicrotingSdkSiteId = SiteId,
            MicrotingSdkeFormId = 0, MicrotingSdkCaseId = sdkCase.Id, Status = status,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        });
        await ip.SaveChangesAsync();

        await using var db = CreateFreshBackendConfigurationDbContext();
        var compliance = new BcCompliance
        {
            PlanningId = control.PlanningId, PropertyId = control.Property,
            Deadline = DateTime.SpecifyKind(deadline, DateTimeKind.Utc),
            StartDate = DateTime.SpecifyKind(deadline.AddDays(-7), DateTimeKind.Utc),
            MicrotingSdkCaseId = sdkCase.Id, MicrotingSdkeFormId = 0,
            WorkflowState = Constants.WorkflowStates.Created, CreatedByUserId = 1, UpdatedByUserId = 1
        };
        await db.Compliances.AddAsync(compliance);
        await db.SaveChangesAsync();
        return new Occurrence(sdkCase.Id, compliance.Id);
    }

    private async Task<string?> ComplianceStateAsync(int complianceId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.Compliances.AsNoTracking().Where(x => x.Id == complianceId).Select(x => x.WorkflowState)
            .SingleAsync();
    }

    private async Task<SdkCase?> SdkCaseAsync(int caseId)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.Cases.AsNoTracking().FirstOrDefaultAsync(x => x.Id == caseId);
    }

    private async Task<Control> StartedAsync(string name)
    {
        var control = await ControlAsync(name);
        var started = await ActOneAsync(ControlPlanningAction.Start, control.LinkId, Today.AddDays(2));
        Assert.That(started.Success, Is.True, started.Message);
        return control;
    }

    // ------------------------------------------------------------------ start

    [Test]
    public async Task Start_SetsStartDateAndActivates()
    {
        var control = await ControlAsync("Startes");
        var before = await TaskAsync(control.TaskId);
        // The rollout seeds the task's start date as the next Wednesday on or after today (0-6 days out), so a
        // fixed offset from today can coincide with it. One day after the seeded date always moves it, and is never past.
        var start = DateTime.SpecifyKind(before.StartDate!.Value.Date.AddDays(1), DateTimeKind.Utc);

        var result = await ActOneAsync(ControlPlanningAction.Start, control.LinkId, start);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(result.LinkId, Is.EqualTo(control.LinkId));
        var task = await TaskAsync(control.TaskId);
        Assert.That(task.Status, Is.True, "active");
        Assert.That(task.StartDate!.Value.Date, Is.EqualTo(start));
        Assert.That(await TaskTagsAsync(control.TaskId), Is.EqualTo(new[] { control.Group }), "the group stays");
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.Running));
        await using var ip = CreateFreshItemsPlanningDbContext();
        Assert.That(await ip.Plannings.Where(x => x.Id == control.PlanningId).Select(x => x.Enabled).SingleAsync(),
            Is.True);
        var row = (await PlanningAsync(control.Property)).Controls.Single();
        Assert.That((row.State, row.StateText), Is.EqualTo((ControlEffectiveState.Running, "Kører")));
        Assert.That(row.StartDate!.Value.Date, Is.EqualTo(start));
    }

    [Test]
    public async Task Start_WithoutDate_KeepsTheTasksStartDate()
    {
        var control = await ControlAsync("Uden dato");
        var before = (await TaskAsync(control.TaskId)).StartDate;

        var result = await ActOneAsync(ControlPlanningAction.Start, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        var task = await TaskAsync(control.TaskId);
        Assert.That((task.Status, task.StartDate), Is.EqualTo((true, before)));
    }

    [Test]
    public async Task Start_PastStartDate_Refused()
    {
        var control = await ControlAsync("Fortid start");
        var before = await TaskAsync(control.TaskId);

        var result = await ActOneAsync(ControlPlanningAction.Start, control.LinkId, Today.AddDays(-1));

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(await LocalizedAsync(ComplianceRolloutErrors.StartDateInPast)));
        Assert.That(Danish(ComplianceRolloutErrors.StartDateInPast), Is.EqualTo("Startdatoen må ikke ligge før i dag"));
        var task = await TaskAsync(control.TaskId);
        Assert.That((task.Status, task.StartDate), Is.EqualTo((false, before.StartDate)), "nothing written");
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.NotStarted));
    }

    [Test]
    public async Task Start_GroupWithoutMembers_Refused()
    {
        var control = await ControlAsync("Tomt start");
        await RemoveWorkerFromPropertyAsync(control.Property);

        var result = await ActOneAsync(ControlPlanningAction.Start, control.LinkId, Today.AddDays(1));

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(await LocalizedAsync(ComplianceRolloutErrors.GroupHasNoMembers)));
        Assert.That((await TaskAsync(control.TaskId)).Status, Is.False);
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.NotStarted));
    }

    // ------------------------------------------------------------------ pause and resume

    [Test]
    public async Task Pause_RetractsOpenRounds_KeepsCompleted()
    {
        var control = await StartedAsync("Pause");
        var completed = await SeedRoundAsync(control, Today.AddDays(-14), CompletedStatus);
        var open = await SeedRoundAsync(control, Today.AddDays(-7), OpenStatus);

        var result = await ActOneAsync(ControlPlanningAction.Pause, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.Paused));
        Assert.That((await TaskAsync(control.TaskId)).Status, Is.False);
        Assert.That(await ComplianceStateAsync(completed.ComplianceId), Is.Not.EqualTo(Removed), "completed kept");
        Assert.That((await SdkCaseAsync(completed.SdkCaseId))?.Status, Is.EqualTo(CompletedStatus));
        Assert.That(await ComplianceStateAsync(open.ComplianceId), Is.EqualTo(Removed), "open round retracted");
        var row = (await PlanningAsync(control.Property)).Controls.Single();
        Assert.That((row.State, row.StateText), Is.EqualTo((ControlEffectiveState.Paused, "Sat på pause")));
    }

    [Test]
    public async Task Resume_ChecksGroupAgain()
    {
        var control = await StartedAsync("Genoptag");
        Assert.That((await ActOneAsync(ControlPlanningAction.Pause, control.LinkId)).Success, Is.True);
        await RemoveWorkerFromPropertyAsync(control.Property);

        var refused = await ActOneAsync(ControlPlanningAction.Resume, control.LinkId);

        Assert.That(refused.Success, Is.False);
        Assert.That(refused.Message, Is.EqualTo(await LocalizedAsync(ComplianceRolloutErrors.GroupHasNoMembers)));
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.Paused));
        Assert.That((await TaskAsync(control.TaskId)).Status, Is.False);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new PropertyWorker
            {
                PropertyId = control.Property, WorkerId = SiteId, CreatedByUserId = 1, UpdatedByUserId = 1
            }.Create(db);
        }

        var resumed = await ActOneAsync(ControlPlanningAction.Resume, control.LinkId);

        Assert.That(resumed.Success, Is.True, resumed.Message);
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.Running));
        Assert.That((await TaskAsync(control.TaskId)).Status, Is.True);
    }

    // ------------------------------------------------------------------ close and recreate

    [Test]
    public async Task Close_KeepsTaskInactive_RoundsCasesAndComplianceRowsSurvive()
    {
        var control = await StartedAsync("Lukkes");
        var completed = await SeedRoundAsync(control, Today.AddDays(-14), CompletedStatus);

        var result = await ActOneAsync(ControlPlanningAction.Close, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        var link = await LinkAsync(control.LinkId);
        Assert.That(link.State, Is.EqualTo(ControlState.Closed));
        Assert.That(link.ClosedAt, Is.Not.Null);
        Assert.That(link.WorkflowState, Is.Not.EqualTo(Removed));
        var task = await TaskAsync(control.TaskId);
        Assert.That(task.WorkflowState, Is.Not.EqualTo(Removed), "never deleted: it stays for the reports");
        Assert.That(task.Status, Is.False);
        Assert.That(await ComplianceStateAsync(completed.ComplianceId), Is.Not.EqualTo(Removed));
        var sdkCase = await SdkCaseAsync(completed.SdkCaseId);
        Assert.That(sdkCase, Is.Not.Null);
        Assert.That(sdkCase!.WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await PlanningAsync(control.Property)).Controls.Single().StateText, Is.EqualTo("Lukket"));
    }

    [Test]
    public async Task Close_NotStarted_ClosesWithoutTouchingTheTask()
    {
        var control = await ControlAsync("Lukkes før start");
        var before = await TaskAsync(control.TaskId);

        var result = await ActOneAsync(ControlPlanningAction.Close, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.Closed));
        Assert.That((await TaskAsync(control.TaskId)).Version, Is.EqualTo(before.Version), "an inactive task is not written");
    }

    [Test]
    public async Task Close_ThenStart_Refused()
    {
        var control = await StartedAsync("Lukket start");
        Assert.That((await ActOneAsync(ControlPlanningAction.Close, control.LinkId)).Success, Is.True);

        foreach (var action in new[]
                 {
                     ControlPlanningAction.Start, ControlPlanningAction.Resume, ControlPlanningAction.Pause,
                     ControlPlanningAction.Close, ControlPlanningAction.ChangeStartDate
                 })
        {
            var refused = await ActOneAsync(action, control.LinkId, Today.AddDays(1));
            Assert.That(refused.Success, Is.False, action.ToString());
            Assert.That(refused.Message, Is.EqualTo(await LocalizedAsync(CompliancePlanningErrors.ControlClosed)),
                action.ToString());
        }

        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.Closed));
        Assert.That((await TaskAsync(control.TaskId)).Status, Is.False);
    }

    [Test]
    public async Task Recreate_AfterClose_NewGenerationNotStarted()
    {
        var control = await StartedAsync("Opret igen");
        Assert.That((await ActOneAsync(ControlPlanningAction.Close, control.LinkId)).Success, Is.True);

        var result = await ActOneAsync(ControlPlanningAction.Recreate, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var links = await db.ControlTaskLinks.AsNoTracking().Where(x => x.PropertyId == control.Property)
            .OrderBy(x => x.Generation).ToListAsync();
        Assert.That(links.Select(x => (x.Generation, x.State)),
            Is.EqualTo(new[] { (1, ControlState.Closed), (2, ControlState.NotStarted) }));
        var fresh = links[1];
        Assert.That(fresh.AreaRulePlanningId, Is.Not.Zero.And.Not.EqualTo(control.TaskId));
        Assert.That((fresh.ControlTemplateId, fresh.LocationKey, fresh.Part),
            Is.EqualTo((control.TemplateId, 0, ControlTaskPart.Main)));
        Assert.That((await TaskAsync(fresh.AreaRulePlanningId)).Status, Is.False, "a new control starts inactive");
        Assert.That((await TaskAsync(control.TaskId)).WorkflowState, Is.Not.EqualTo(Removed), "the old task stays");

        var row = (await PlanningAsync(control.Property)).Controls.Single();
        Assert.That((row.LinkId, row.State), Is.EqualTo((fresh.Id, ControlEffectiveState.NotStarted)));

        var notAgain = await ActOneAsync(ControlPlanningAction.Recreate, fresh.Id);
        Assert.That(notAgain.Success, Is.False, "only a closed or deleted control is made again");
    }

    [Test]
    public async Task Recreate_DeletedOutside_NewGeneration_OldLinkClosed()
    {
        var control = await StartedAsync("Slettet opret");
        await TaskListAsync(x => x.Delete(new TaskListBatchRequestModel { TaskIds = [control.TaskId] }));

        var result = await ActOneAsync(ControlPlanningAction.Recreate, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var links = await db.ControlTaskLinks.AsNoTracking().Where(x => x.PropertyId == control.Property)
            .OrderBy(x => x.Generation).ToListAsync();
        Assert.That(links.Select(x => (x.Generation, x.State)),
            Is.EqualTo(new[] { (1, ControlState.Closed), (2, ControlState.NotStarted) }));
    }

    // ------------------------------------------------------------------ pending change and group

    /// <summary>
    /// A pending change in the shape Task 9's ControlChangeApplier.PendingJson writes: every key always present (the
    /// wanted rhythm and group, changed or not) and the Danish text.
    /// </summary>
    private async Task PendingAsync(int linkId, int repeatType, int repeatEvery, int workerTagId, string text)
    {
        var json = JsonSerializer.Serialize(new { repeatType, repeatEvery, workerTagId, text },
            new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTaskLinks.Where(x => x.Id == linkId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.PendingChange, json));
    }

    /// <summary>The next round's date as "Anvend" uses it: NextExecutionTime, else the start date; never before today.</summary>
    private async Task<DateTime> NextRoundAsync(Control control)
    {
        await using var ip = CreateFreshItemsPlanningDbContext();
        var next = await ip.Plannings.Where(x => x.Id == control.PlanningId).Select(x => x.NextExecutionTime)
            .SingleAsync();
        var from = (next ?? (await TaskAsync(control.TaskId)).StartDate!.Value).Date;
        return from < Today ? Today : from;
    }

    [Test]
    public async Task ApplyPending_ChangeRepeatFromNextRound_ClearsPending()
    {
        // Rhythm only: the group key carries the written group, unchanged, and the group has lost its members.
        var control = await StartedAsync("Anvend");
        var local = await SeedWorkerTagAsync("Lokalt hold", control.Property, SiteId);
        Assert.That((await ActOneAsync(ControlPlanningAction.ChangeGroup, control.LinkId, workerTagId: local)).Success,
            Is.True, "a local group edit in Planlægning");
        const string text = "Hver uge → Hver måned";
        await PendingAsync(control.LinkId, 3, 1, control.Group, text);
        var shown = (await PlanningAsync(control.Property)).Controls.Single();
        Assert.That(shown.PendingChangeText, Is.EqualTo(text));
        var expected = await NextRoundAsync(control);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            // The rollout's group, which this change does not touch, has no members on the property any more.
            await db.PropertyWorkers.Where(x => x.PropertyId == control.Property && x.WorkerId == SiteId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var result = await ActOneAsync(ControlPlanningAction.ApplyPending, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        var task = await TaskAsync(control.TaskId);
        Assert.That((task.RepeatType, task.RepeatEvery), Is.EqualTo(((int?)3, (int?)1)));
        Assert.That(task.StartDate!.Value.Date, Is.EqualTo(expected), "from the next round's date");
        Assert.That(task.Status, Is.True, "still running");
        Assert.That(await TaskTagsAsync(control.TaskId), Is.EqualTo(new[] { local }), "the local group edit stays");
        var link = await LinkAsync(control.LinkId);
        Assert.That(link.PendingChange, Is.Null);
        Assert.That((link.WrittenRepeatType, link.WrittenRepeatEvery, link.WrittenWorkerTagId),
            Is.EqualTo((3, 1, control.Group)));
        Assert.That(link.State, Is.EqualTo(ControlState.Running));
        var row = (await PlanningAsync(control.Property)).Controls.Single();
        Assert.That((row.PendingChangeText, row.RhythmText), Is.EqualTo(((string?)null, "Hver måned")));

        var nothing = await ActOneAsync(ControlPlanningAction.ApplyPending, control.LinkId);
        Assert.That(nothing.Success, Is.False);
        Assert.That(nothing.Message, Is.EqualTo(await LocalizedAsync(CompliancePlanningErrors.NoPendingChange)));
    }

    [Test]
    public async Task ApplyPending_GroupOnly_ChecksMembers_KeepsRhythm_UpdatesWritten()
    {
        var control = await StartedAsync("Anvend gruppe");
        var other = await SeedWorkerTagAsync("Andet hold anvend", control.Property, SiteId);
        var empty = await SeedWorkerTagAsync("Tomt hold anvend", control.Property);
        var before = await TaskAsync(control.TaskId);

        // The rhythm keys carry the written weekly rhythm, unchanged.
        await PendingAsync(control.LinkId, 2, 1, empty, "Gruppe: Hold → Tomt hold");
        var refused = await ActOneAsync(ControlPlanningAction.ApplyPending, control.LinkId);
        Assert.That(refused.Success, Is.False);
        Assert.That(refused.Message, Is.EqualTo(await LocalizedAsync(ComplianceRolloutErrors.GroupHasNoMembers)));
        Assert.That(await TaskTagsAsync(control.TaskId), Is.EqualTo(new[] { control.Group }));
        Assert.That((await LinkAsync(control.LinkId)).PendingChange, Is.Not.Null, "kept for a later Anvend");

        await PendingAsync(control.LinkId, 2, 1, other, "Gruppe: Hold → Andet hold");
        await using (var ip = CreateFreshItemsPlanningDbContext())
        {
            // A next round apart from the start date, so a ChangeRepeat (which re-anchors there) would show.
            await ip.Plannings.Where(x => x.Id == control.PlanningId).ExecuteUpdateAsync(s => s.SetProperty(
                x => x.NextExecutionTime, DateTime.SpecifyKind(before.StartDate!.Value.Date.AddDays(14), DateTimeKind.Utc)));
        }

        var applied = await ActOneAsync(ControlPlanningAction.ApplyPending, control.LinkId);

        Assert.That(applied.Success, Is.True, applied.Message);
        Assert.That(await TaskTagsAsync(control.TaskId), Is.EqualTo(new[] { other }));
        var task = await TaskAsync(control.TaskId);
        Assert.That((task.RepeatType, task.RepeatEvery, task.StartDate), Is.EqualTo((2, 1, before.StartDate)),
            "no ChangeRepeat: the field cycle is not restarted");
        var link = await LinkAsync(control.LinkId);
        Assert.That((link.WrittenRepeatType, link.WrittenRepeatEvery, link.WrittenWorkerTagId, link.PendingChange),
            Is.EqualTo((2, 1, other, (string?)null)));
    }

    [Test]
    public async Task ApplyPending_RhythmAndGroup_BothApplied()
    {
        var control = await StartedAsync("Anvend begge");
        var other = await SeedWorkerTagAsync("Begge hold", control.Property, SiteId);
        await PendingAsync(control.LinkId, 3, 3, other, "Hver uge → Hver 3. måned; Gruppe: Hold → Begge hold");
        var expected = await NextRoundAsync(control);

        var result = await ActOneAsync(ControlPlanningAction.ApplyPending, control.LinkId);

        Assert.That(result.Success, Is.True, result.Message);
        var task = await TaskAsync(control.TaskId);
        Assert.That((task.RepeatType, task.RepeatEvery), Is.EqualTo(((int?)3, (int?)3)));
        Assert.That(task.StartDate!.Value.Date, Is.EqualTo(expected));
        Assert.That(await TaskTagsAsync(control.TaskId), Is.EqualTo(new[] { other }));
        var link = await LinkAsync(control.LinkId);
        Assert.That((link.WrittenRepeatType, link.WrittenRepeatEvery, link.WrittenWorkerTagId, link.PendingChange),
            Is.EqualTo((3, 3, other, (string?)null)));
    }

    // ------------------------------------------------------------------ a task not made yet

    [Test]
    public async Task NotCreated_ReadsIkkeOprettetEndnu_RecreateRefused_CloseAllowed()
    {
        var property = await SeedPropertyAsync("Ikke oprettet");
        var group = await SeedWorkerTagAsync("Hold Ikke oprettet", property, SiteId);
        var template = await TemplateAsync("Ikke oprettet kontrol", new SeedField("Aflæst", FieldFrequencyUnit.Week, 1));
        var rolloutId = await CreateRolloutAsync(NewRollout(
            await SetWithAsync("Ikke oprettet sæt", (template, ControlAppliesTo.Property)), group, property));
        var run = await StartRunAsync(rolloutId);
        WizardFails = true;
        Assert.That((await RunPropertyAsync(rolloutId, run.RunId, property)).Model.Failed, Is.EqualTo(1));
        WizardFails = false;
        int linkId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var link = await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.PropertyId == property);
            Assert.That(link.AreaRulePlanningId, Is.Zero, "the create failed");
            linkId = link.Id;
        }

        var row = (await PlanningAsync(property)).Controls.Single();
        Assert.That((row.State, row.StateText), Is.EqualTo((ControlEffectiveState.NotCreated, "Ikke oprettet endnu")));
        Assert.That(row.Warnings, Is.Empty);

        var recreate = await ActOneAsync(ControlPlanningAction.Recreate, linkId);
        var start = await ActOneAsync(ControlPlanningAction.Start, linkId, Today.AddDays(1));

        Assert.That(recreate.Success, Is.False, "creation is left to Kør igen, so no second task can appear");
        Assert.That(recreate.Message, Is.EqualTo(await LocalizedAsync(CompliancePlanningErrors.TaskNotCreated)));
        Assert.That(start.Success, Is.False);
        Assert.That(start.Message, Is.EqualTo(await LocalizedAsync(CompliancePlanningErrors.TaskNotCreated)));
        Assert.That(Danish(CompliancePlanningErrors.TaskNotCreated),
            Is.EqualTo("Kontrollens opgave er ikke oprettet endnu. Brug Kør igen"));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlTaskLinks.CountAsync(x => x.PropertyId == property), Is.EqualTo(1));
            Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(template)), Is.Empty);
        }

        var close = await ActOneAsync(ControlPlanningAction.Close, linkId);
        Assert.That(close.Success, Is.True, close.Message);
        Assert.That((await LinkAsync(linkId)).State, Is.EqualTo(ControlState.Closed));
    }

    [Test]
    public async Task ChangeGroup_ToGroupWithMembers_UpdatesTaskTag_KeepsWritten()
    {
        var control = await StartedAsync("Skift hold");
        var other = await SeedWorkerTagAsync("Nyt hold", control.Property, SiteId);

        var result = await ActOneAsync(ControlPlanningAction.ChangeGroup, control.LinkId, workerTagId: other);

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That(await TaskTagsAsync(control.TaskId), Is.EqualTo(new[] { other }));
        Assert.That((await TaskAsync(control.TaskId)).Status, Is.True, "still running");
        var link = await LinkAsync(control.LinkId);
        Assert.That(link.WrittenWorkerTagId, Is.EqualTo(control.Group), "a local edit: what the rollout wrote stays");
        var row = (await PlanningAsync(control.Property)).Controls.Single();
        Assert.That((row.WorkerTagId, row.WorkerTagName), Is.EqualTo((other, "Nyt hold")));
    }

    [Test]
    public async Task ChangeGroup_ToEmptyGroup_Refused()
    {
        var control = await StartedAsync("Tomt skift");
        var empty = await SeedWorkerTagAsync("Tomt nyt hold", control.Property);

        var result = await ActOneAsync(ControlPlanningAction.ChangeGroup, control.LinkId, workerTagId: empty);
        var none = await ActOneAsync(ControlPlanningAction.ChangeGroup, control.LinkId);

        Assert.That(result.Success, Is.False);
        Assert.That(result.Message, Is.EqualTo(await LocalizedAsync(ComplianceRolloutErrors.GroupHasNoMembers)));
        Assert.That(none.Success, Is.False, "a group is required");
        Assert.That(await TaskTagsAsync(control.TaskId), Is.EqualTo(new[] { control.Group }));
    }

    [Test]
    public async Task ChangeStartDate_MovesTheTask_PastRefused()
    {
        var control = await ControlAsync("Startdato");
        var refused = await ActOneAsync(ControlPlanningAction.ChangeStartDate, control.LinkId, Today.AddDays(-2));
        var moved = await ActOneAsync(ControlPlanningAction.ChangeStartDate, control.LinkId, Today.AddDays(9));

        Assert.That(refused.Success, Is.False);
        Assert.That(moved.Success, Is.True, moved.Message);
        var task = await TaskAsync(control.TaskId);
        Assert.That((task.StartDate!.Value.Date, task.Status), Is.EqualTo((Today.AddDays(9), false)));
        Assert.That((await LinkAsync(control.LinkId)).State, Is.EqualTo(ControlState.NotStarted));
    }

    // ------------------------------------------------------------------ today's task list decides

    [Test]
    public async Task EffectiveStates_FromTaskListEdits()
    {
        var controls = await ControlsAsync("Udenfor", 3);
        var (paused, started, deleted) = (controls[0], controls[1], controls[2]);
        Assert.That((await ActOneAsync(ControlPlanningAction.Start, paused.LinkId, Today.AddDays(1))).Success, Is.True);
        Assert.That((await ActOneAsync(ControlPlanningAction.Start, deleted.LinkId, Today.AddDays(1))).Success, Is.True);

        await TaskListAsync(x => x.SetStatus(new TaskListBatchStatusModel { TaskIds = [paused.TaskId], Active = false }));
        await TaskListAsync(x => x.SetStatus(new TaskListBatchStatusModel { TaskIds = [started.TaskId], Active = true }));
        await TaskListAsync(x => x.Delete(new TaskListBatchRequestModel { TaskIds = [deleted.TaskId] }));

        var rows = (await PlanningAsync(paused.Property)).Controls.ToDictionary(x => x.LinkId);
        Assert.Multiple(() =>
        {
            Assert.That((rows[paused.LinkId].State, rows[paused.LinkId].StateText),
                Is.EqualTo((ControlEffectiveState.PausedOutside, "Sat på pause uden for Compliance")));
            Assert.That((rows[started.LinkId].State, rows[started.LinkId].StateText),
                Is.EqualTo((ControlEffectiveState.RunningOutside, "Kører (startet uden for Compliance)")));
            Assert.That((rows[deleted.LinkId].State, rows[deleted.LinkId].StateText),
                Is.EqualTo((ControlEffectiveState.DeletedOutside, "Slettet uden for Compliance")));
        });
        Assert.That((await LinkAsync(paused.LinkId)).State, Is.EqualTo(ControlState.Running), "reading writes nothing");

        // The next action sets the link from the task first.
        var resumed = await ActOneAsync(ControlPlanningAction.Resume, paused.LinkId);
        var pausedAgain = await ActOneAsync(ControlPlanningAction.Pause, started.LinkId);
        var startDeleted = await ActOneAsync(ControlPlanningAction.Start, deleted.LinkId, Today.AddDays(1));

        Assert.That(resumed.Success, Is.True, resumed.Message);
        Assert.That(pausedAgain.Success, Is.True, pausedAgain.Message);
        Assert.That(startDeleted.Success, Is.False, "a deleted task can only be made again");
        Assert.That((await LinkAsync(paused.LinkId)).State, Is.EqualTo(ControlState.Running));
        Assert.That((await TaskAsync(paused.TaskId)).Status, Is.True);
        Assert.That((await LinkAsync(started.LinkId)).State, Is.EqualTo(ControlState.Paused));
        Assert.That((await TaskAsync(started.TaskId)).Status, Is.False);
    }

    // ------------------------------------------------------------------ warnings

    [Test]
    public async Task Warnings_GroupLostLastMember_And_GroupDeleted()
    {
        var lost = await ControlAsync("Mistet medlem");
        var gone = await ControlAsync("Slettet hold");
        Assert.That((await PlanningAsync(lost.Property)).Controls.Single().Warnings, Is.Empty);

        await RemoveWorkerFromPropertyAsync(lost.Property);
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            await sdk.Tags.Where(x => x.Id == gone.Group)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        Assert.That((await PlanningAsync(lost.Property)).Controls.Single().Warnings,
            Is.EqualTo(new[] { "Gruppen har ingen medarbejdere på ejendommen" }));
        Assert.That((await PlanningAsync(gone.Property)).Controls.Single().Warnings,
            Is.EqualTo(new[] { "Gruppen findes ikke længere" }));
    }

    // ------------------------------------------------------------------ batches

    [Test]
    public async Task OneLinkFails_OthersStillApplied()
    {
        var controls = await ControlsAsync("Blandet", 3);
        await TaskListAsync(x => x.Delete(new TaskListBatchRequestModel { TaskIds = [controls[1].TaskId] }));

        var results = await ActAsync(ControlPlanningAction.Start, Today.AddDays(1), null,
            controls[0].LinkId, 999_999, controls[1].LinkId, controls[2].LinkId);

        Assert.That(results.Select(x => (x.LinkId, x.Success)), Is.EqualTo(new[]
        {
            (controls[0].LinkId, true), (999_999, false), (controls[1].LinkId, false), (controls[2].LinkId, true)
        }));
        Assert.That(results[1].Message, Is.EqualTo(await LocalizedAsync(CompliancePlanningErrors.ControlNotFound)));
        Assert.That((await LinkAsync(controls[0].LinkId)).State, Is.EqualTo(ControlState.Running));
        Assert.That((await LinkAsync(controls[2].LinkId)).State, Is.EqualTo(ControlState.Running));
        Assert.That((await TaskAsync(controls[2].TaskId)).Status, Is.True);
    }

    [Test]
    public async Task Get_ListsRows_WithPlaceRhythmGroupAndLeftOut()
    {
        var controls = await ControlsAsync("Rækker", 2);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == controls[1].LinkId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastChange, ControlChange.LeftOut)
                    .SetProperty(x => x.State, ControlState.Running));
        }

        var planning = await PlanningAsync(controls[0].Property);

        var row = planning.Controls.Single();
        Assert.That((row.LinkId, row.Name, row.PlaceName, row.RhythmText, row.WorkerTagId, row.WorkerTagName),
            Is.EqualTo((controls[0].LinkId, "Rækker kontrol 1", (string?)null, "Hver uge", controls[0].Group,
                "Hold Rækker")));
        Assert.That((row.State, row.LastChange, row.OwnPointsCount, row.OwnPointsLinkId),
            Is.EqualTo((ControlEffectiveState.NotStarted, ControlChange.New, 0, (int?)null)));
        Assert.That(planning.LeftOut.Select(x => x.LinkId), Is.EqualTo(new[] { controls[1].LinkId }));
    }

    [Test]
    public async Task Get_UnknownProperty_404()
    {
        Assert.That(await StatusOfAsync(() => RequestAsync((ICompliancePlanningService x) => x.GetAsync(987_654))),
            Is.EqualTo(404));
    }

    // ------------------------------------------------------------------ the shared area's close

    [Test]
    public async Task DeletingAPlace_ClosesItsControls_ThroughTheCloseAction()
    {
        var tank = 0;
        var controls = await ControlsAsync("Tankested", 1, ControlAppliesTo.EachOutdoor,
            async property => tank = await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 1"));
        var control = controls.Single();
        Assert.That((await ActOneAsync(ControlPlanningAction.Start, control.LinkId, Today.AddDays(1))).Success, Is.True);

        var deleted = await RequestAsync((IComplianceLocationService x) => x.DeleteAsync(tank, true));

        Assert.That(deleted.Success, Is.True, deleted.Message);
        var link = await LinkAsync(control.LinkId);
        Assert.That((link.State, link.ClosedAt != null), Is.EqualTo((ControlState.Closed, true)));
        var task = await TaskAsync(control.TaskId);
        Assert.That((task.Status, task.WorkflowState != Removed), Is.EqualTo((false, true)), "closed, never deleted");
        var closed = await RequestAsync((CloseLinksAtLocation close) => close(tank));
        Assert.That(closed, Is.Empty, "nothing left to close");
    }

    // ------------------------------------------------------------------ admin only

    [Test]
    public void Planning_NonAdmin_Refused()
    {
        var controller = typeof(CompliancePlanningController);
        Assert.That(controller.GetCustomAttribute<AuthorizeAttribute>()!.Roles, Is.EqualTo(EformRole.Admin));
        Assert.That(controller.IsDefined(typeof(AllowAnonymousAttribute)), Is.False);
        Assert.That(controller.GetCustomAttribute<ServiceFilterAttribute>()!.ServiceType,
            Is.EqualTo(typeof(ComplianceModuleFilter)));
        Assert.That(controller.GetCustomAttribute<RouteAttribute>()!.Template,
            Is.EqualTo("api/backend-configuration-pn/compliance-module"));
    }
}
