#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Infrastructure.Models.TaskList;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationTaskListService;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// A rollout run again (p3s4), with the module switched on: what was last written is compared with what the set and
/// templates want now, and each control is left alone, changed by its state, or left out; a task is never made twice.
/// The fixture's database is shared by its tests, so every test works on a property of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRolloutRerunTests : ComplianceRolloutRerunTestBase
{
    // ------------------------------------------------------------------ nothing changed

    [Test]
    public async Task SecondRun_CreatesNothing_AllUnchanged()
    {
        var (property, group) = await PropertyWithGroupAsync("Igen");
        await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 1");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var slurry = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag", FieldFrequencyUnit.Month, 1));
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (slurry, ControlAppliesTo.EachOutdoor));
        var tasksBefore = await CountRowsAsync("AreaRulePlannings");

        var second = await RunAgainAsync(rolloutId, property);

        Assert.That((second.New, second.Changed, second.Unchanged, second.LeftOut, second.Failed),
            Is.EqualTo((0, 0, 2, 0, 0)), string.Join("; ", second.Messages));
        Assert.That(await CountRowsAsync("AreaRulePlannings"), Is.EqualTo(tasksBefore));
        Assert.That((await RunCountAsync(rolloutId, x => x.Unchanged), await RunCountAsync(rolloutId, x => x.Changed)),
            Is.EqualTo((2, 0)));
        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model;
        Assert.That(preview.Select(x => x.Change), Is.All.EqualTo(ControlChange.Unchanged));
        Assert.That(preview.Select(x => x.OverwritesLocalEdit), Is.All.False);
    }

    // ------------------------------------------------------------------ name and form

    [Test]
    public async Task TemplateRenamed_NotStarted_TaskRenamed()
    {
        var (property, group) = await PropertyWithGroupAsync("Omdøbt");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        await EditTemplateAsync(water, danishName: "Drikkevand");

        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single();
        Assert.That(preview.Change, Is.EqualTo(ControlChange.Changed));
        Assert.That(preview.Details, Does.Contain("Navn: Vandsystem → Drikkevand"));
        Assert.That(preview.OverwritesLocalEdit, Is.False);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Unchanged, result.Failed), Is.EqualTo((1, 0, 0)),
            string.Join("; ", result.Messages));
        var link = await LinkOfAsync(property, water);
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Drikkevand"));
        Assert.That((link.WrittenName, link.LastChange), Is.EqualTo(("Drikkevand", ControlChange.Changed)));
        Assert.That(await RunCountAsync(rolloutId, x => x.Changed), Is.EqualTo(1));
        Assert.That((await RunAgainAsync(rolloutId, property)).Unchanged, Is.EqualTo(1), "applied once");
    }

    [Test]
    public async Task TemplateRenamed_Running_RenameWaitsForAnvend()
    {
        var (property, group) = await PropertyWithGroupAsync("Omdøbt kører");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await SetStateAsync(link.Id, ControlState.Running);
        await EditTemplateAsync(water, danishName: "Drikkevand");

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Vandsystem"), "the rename waits for Anvend");
        var after = await LinkOfAsync(property, water);
        Assert.That(after.WrittenName, Is.EqualTo("Vandsystem"));
        Assert.That(PendingOf(after).GetProperty("name").GetString(), Is.EqualTo("Drikkevand"));
        Assert.That(PendingOf(after).GetProperty("text").GetString(), Is.EqualTo("Navn: Vandsystem → Drikkevand"));
    }

    [Test]
    public async Task FormReplaced_AppliesEformChangeToSeries()
    {
        var (property, group) = await PropertyWithGroupAsync("Nyt skema");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var newForm = await CheckListOfAsync(await WeeklyTemplateAsync("Vandsystem"));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == water)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CheckListId, newForm));
        }

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var link = await LinkOfAsync(property, water);
        Assert.That((await TaskAsync(link.AreaRulePlanningId)).AreaRule.EformId, Is.EqualTo(newForm));
        Assert.That(link.WrittenCheckListId, Is.EqualTo(newForm));
        await using var ip = CreateFreshItemsPlanningDbContext();
        Assert.That(await ip.Plannings.Where(x => x.Id == link.ItemPlanningId).Select(x => x.RelatedEFormId)
            .SingleAsync(), Is.EqualTo(newForm));
    }

    // ------------------------------------------------------------------ rhythm and group

    [Test]
    public async Task RhythmChanged_NotStarted_ChangeRepeatApplied()
    {
        var (property, group) = await PropertyWithGroupAsync("Ny rytme");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        var startBefore = (await TaskAsync(link.AreaRulePlanningId)).StartDate;
        await EditTemplateAsync(water, unit: FieldFrequencyUnit.Month, every: 1);

        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single();
        Assert.That(preview.Details, Does.Contain("Hver uge → Hver måned"));

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var task = await TaskAsync(link.AreaRulePlanningId);
        Assert.That((task.RepeatType, task.RepeatEvery), Is.EqualTo(((int?)3, (int?)1)));
        Assert.That(task.StartDate, Is.EqualTo(startBefore), "the task's own start date");
        Assert.That(task.Status, Is.False, "still not started");
        var after = await LinkOfAsync(property, water);
        Assert.That((after.WrittenRepeatType, after.WrittenRepeatEvery, after.PendingChange),
            Is.EqualTo((3, 1, (string?)null)));
    }

    [Test]
    public async Task RhythmChanged_Running_PendingChangeSet_TaskUntouched()
    {
        var (property, group) = await PropertyWithGroupAsync("Rytme kører");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await SetStateAsync(link.Id, ControlState.Running);
        await EditTemplateAsync(water, unit: FieldFrequencyUnit.Month, every: 1);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var task = await TaskAsync(link.AreaRulePlanningId);
        Assert.That((task.RepeatType, task.RepeatEvery), Is.EqualTo(((int?)2, (int?)1)), "the task is untouched");
        var after = await LinkOfAsync(property, water);
        var pending = PendingOf(after);
        Assert.That(pending.GetProperty("repeatType").GetInt32(), Is.EqualTo(3));
        Assert.That(pending.GetProperty("repeatEvery").GetInt32(), Is.EqualTo(1));
        Assert.That(pending.GetProperty("workerTagId").GetInt32(), Is.EqualTo(group));
        Assert.That(pending.GetProperty("text").GetString(), Is.EqualTo("Hver uge → Hver måned"));
        Assert.That((after.WrittenRepeatType, after.WrittenRepeatEvery), Is.EqualTo((2, 1)),
            "written only when Anvend applies it");
        Assert.That((await RunAgainAsync(rolloutId, property)).Unchanged, Is.EqualTo(1),
            "the same pending change is not counted again");
    }

    [Test]
    public async Task GroupChanged_Paused_PendingChangeSet()
    {
        var (property, group) = await PropertyWithGroupAsync("Gruppe pause");
        var other = await SeedWorkerTagAsync("Andet hold", property, SiteId);
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await SetStateAsync(link.Id, ControlState.Paused);
        var model = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        model.Properties.Single().WorkerTagId = other;
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, model))).Success, Is.True);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That(await WorkerTagsOfAsync(link.AreaRulePlanningId), Is.EqualTo(new[] { group }), "task untouched");
        var pending = PendingOf(await LinkOfAsync(property, water));
        Assert.That(pending.GetProperty("workerTagId").GetInt32(), Is.EqualTo(other));
        Assert.That(pending.GetProperty("text").GetString(), Is.EqualTo($"Gruppe: Hold Gruppe pause → Andet hold"));
    }

    [Test]
    public async Task GroupChanged_NotStarted_UpdateTaskWithNewGroup()
    {
        var (property, group) = await PropertyWithGroupAsync("Gruppe ny");
        var other = await SeedWorkerTagAsync("Nyt hold", property, SiteId);
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        var model = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        model.Properties.Single().WorkerTagId = other;
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, model))).Success, Is.True);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That(await WorkerTagsOfAsync(link.AreaRulePlanningId), Is.EqualTo(new[] { other }));
        Assert.That((await LinkOfAsync(property, water)).WrittenWorkerTagId, Is.EqualTo(other));
    }

    [Test]
    public async Task Closed_IsUntouched_EvenWhenTemplateChanged()
    {
        var (property, group) = await PropertyWithGroupAsync("Lukket");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await SetStateAsync(link.Id, ControlState.Closed);
        await EditTemplateAsync(water, danishName: "Drikkevand", unit: FieldFrequencyUnit.Month, every: 1);
        var tasksBefore = await CountRowsAsync("AreaRulePlannings");

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Changed, result.Unchanged, result.LeftOut, result.Failed),
            Is.EqualTo((0, 0, 0, 0, 0)), "not counted");
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Vandsystem"));
        var task = await TaskAsync(link.AreaRulePlanningId);
        Assert.That(task.RepeatType, Is.EqualTo(2));
        Assert.That(task.WorkflowState, Is.Not.EqualTo(Removed));
        var after = await LinkOfAsync(property, water);
        Assert.That((after.WrittenName, after.PendingChange, after.State),
            Is.EqualTo(("Vandsystem", (string?)null, ControlState.Closed)));
        Assert.That(await CountRowsAsync("AreaRulePlannings"), Is.EqualTo(tasksBefore), "no new control");
    }

    // ------------------------------------------------------------------ local edits

    [Test]
    public async Task LocalRenameInTaskList_NotReset_WhenTemplateUnchanged()
    {
        var (property, group) = await PropertyWithGroupAsync("Lokalt navn");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        var renamed = await RequestAsync((IBackendConfigurationTaskListService x) =>
            x.Rename(new TaskListRenameModel { TaskIds = [link.AreaRulePlanningId], Title = "Vores vand" }));
        Assert.That(renamed.Success, Is.True, renamed.Message);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Unchanged, result.Changed), Is.EqualTo((1, 0)));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Vores vand"));
    }

    [Test]
    public async Task Preview_WarnsWhenChangeOverwritesLocalEdit()
    {
        var (property, group) = await PropertyWithGroupAsync("Advarsel");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        Assert.That((await RequestAsync((IBackendConfigurationTaskListService x) =>
            x.Rename(new TaskListRenameModel { TaskIds = [link.AreaRulePlanningId], Title = "Vores vand" }))).Success);

        var onlyLocal = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single();
        Assert.That((onlyLocal.Change, onlyLocal.OverwritesLocalEdit), Is.EqualTo(((ControlChange?)ControlChange.Unchanged, false)),
            "a local edit alone is no warning: nothing would overwrite it");

        await EditTemplateAsync(water, danishName: "Drikkevand");
        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single();

        Assert.That(preview.Change, Is.EqualTo(ControlChange.Changed));
        Assert.That(preview.OverwritesLocalEdit, Is.True);
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Vores vand"), "the preview writes nothing");
    }

    // ------------------------------------------------------------------ left out

    [Test]
    public async Task TemplateRemovedFromSet_NotStarted_TaskDeleted_LinkRemoved()
    {
        var (property, group) = await PropertyWithGroupAsync("Udeladt ny");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        var setId = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model.ControlSetId;
        Assert.That((await SetsAsync(x => x.ReplaceTemplatesAsync(setId,
            [new ControlSetTemplateModel { ControlTemplateId = water, AppliesTo = ControlAppliesTo.Property }]))).Success);

        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model;
        Assert.That(preview.Single(x => x.ControlTemplateId == feed).Change, Is.EqualTo(ControlChange.LeftOut));

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Unchanged, result.LeftOut, result.Failed), Is.EqualTo((1, 1, 0)),
            string.Join("; ", result.Messages));
        Assert.That((await TaskAsync(feedLink.AreaRulePlanningId)).WorkflowState, Is.EqualTo(Removed));
        var after = await LinkOfAsync(property, feed);
        Assert.That((after.WorkflowState, after.LastChange), Is.EqualTo((Removed, ControlChange.LeftOut)));
        Assert.That(await RunCountAsync(rolloutId, x => x.LeftOut), Is.EqualTo(1));
        Assert.That((await RunAgainAsync(rolloutId, property)).LeftOut, Is.Zero, "gone; not left out again");
    }

    [Test]
    public async Task TemplateRemovedFromSet_Running_KeepsRunning_ListedLeftOut()
    {
        var (property, group) = await PropertyWithGroupAsync("Udeladt kører");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        await SetStateAsync(feedLink.Id, ControlState.Running);
        var setId = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model.ControlSetId;
        Assert.That((await SetsAsync(x => x.ReplaceTemplatesAsync(setId,
            [new ControlSetTemplateModel { ControlTemplateId = water, AppliesTo = ControlAppliesTo.Property }]))).Success);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.LeftOut, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That((await TaskAsync(feedLink.AreaRulePlanningId)).WorkflowState, Is.Not.EqualTo(Removed));
        var after = await LinkOfAsync(property, feed);
        Assert.That((after.WorkflowState, after.State, after.LastChange),
            Is.EqualTo((Constants.WorkflowStates.Created, ControlState.Running, ControlChange.LeftOut)));
        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single(x => x.ControlTemplateId == feed);
        Assert.That((preview.Change, preview.Name), Is.EqualTo(((ControlChange?)ControlChange.LeftOut, "Fodersystem")));
    }

    [Test]
    public async Task PlaceDeleted_And_PropertyRemovedFromRollout_GiveLeftOut()
    {
        var (property, group) = await PropertyWithGroupAsync("Sted væk");
        var (second, secondGroup) = await PropertyWithGroupAsync("Ejendom væk");
        var tank1 = await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 1");
        var tank2 = await PlaceAsync(property, PropertyLocationKind.Outdoor, "Tank 2");
        var slurry = await TemplateAsync("Gyllebeholder", new SeedField("Flydelag", FieldFrequencyUnit.Month, 1));
        var water = await WeeklyTemplateAsync("Vandsystem");
        var model = NewRollout(await SetWithAsync("Væksæt",
            (slurry, ControlAppliesTo.EachOutdoor), (water, ControlAppliesTo.Property)), group, property, second);
        model.Properties.Single(x => x.PropertyId == second).WorkerTagId = secondGroup;
        var rolloutId = await CreateRolloutAsync(model);
        var first = await StartRunAsync(rolloutId);
        foreach (var id in first.PropertyIds)
        {
            Assert.That((await RunPropertyAsync(rolloutId, first.RunId, id)).Model.New, Is.GreaterThan(0));
        }

        var tank2Link = await LinkOfAsync(property, slurry, tank2);
        var secondLink = await LinkOfAsync(second, water);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.PropertyLocations.Where(x => x.Id == tank2)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var edit = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        edit.Properties = edit.Properties.Where(x => x.PropertyId == property).ToList();
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, edit))).Success, Is.True);

        var run = await StartRunAsync(rolloutId);
        Assert.That(run.PropertyIds, Is.EqualTo(new[] { property, second }),
            "a property out of the rollout is still run while it has live controls");
        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model;
        Assert.That(preview.Where(x => x.Change == ControlChange.LeftOut).Select(x => (x.PropertyId, x.Name)),
            Is.EquivalentTo(new[] { (property, "Gyllebeholder – Tank 2"), (second, "Vandsystem") }));
        var onPlace = (await RunPropertyAsync(rolloutId, run.RunId, property)).Model;
        var onProperty = (await RunPropertyAsync(rolloutId, run.RunId, second)).Model;

        Assert.That((onPlace.Unchanged, onPlace.LeftOut, onPlace.Failed), Is.EqualTo((2, 1, 0)),
            string.Join("; ", onPlace.Messages));
        Assert.That((onProperty.Unchanged, onProperty.LeftOut, onProperty.Failed), Is.EqualTo((0, 1, 0)),
            string.Join("; ", onProperty.Messages));
        Assert.That((await TaskAsync(tank2Link.AreaRulePlanningId)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await TaskAsync(secondLink.AreaRulePlanningId)).WorkflowState, Is.EqualTo(Removed));
        Assert.That((await LinkOfAsync(property, slurry, tank1)).WorkflowState, Is.Not.EqualTo(Removed));
        Assert.That((await StartRunAsync(rolloutId)).PropertyIds, Is.EqualTo(new[] { property }),
            "once its controls are gone the property is no longer run");
    }

    [Test]
    public async Task DeletedOutsideCompliance_NotRecreatedByRerun()
    {
        var (property, group) = await PropertyWithGroupAsync("Slettet udenfor");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        var deleted = await RequestAsync((IBackendConfigurationTaskListService x) =>
            x.Delete(new TaskListBatchRequestModel { TaskIds = [link.AreaRulePlanningId] }));
        Assert.That(deleted.Success, Is.True, deleted.Message);
        await EditTemplateAsync(water, danishName: "Drikkevand");

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Changed, result.Failed), Is.EqualTo((0, 0, 0)),
            string.Join("; ", result.Messages));
        Assert.That(await TasksOfFormAsync(property, await CheckListOfAsync(water)), Is.Empty, "not recreated");
        var after = await LinkOfAsync(property, water);
        Assert.That((after.WorkflowState, after.AreaRulePlanningId), Is.EqualTo((Constants.WorkflowStates.Created,
            link.AreaRulePlanningId)), "the link remembers; Opret igen makes it again");
    }

    // ------------------------------------------------------------------ failures

    [Test]
    public async Task CreatorThrows_FixedMessage_NeverTheExceptionText()
    {
        var (property, group) = await PropertyWithGroupAsync("Hemmelig");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Hemmeligt sæt", (water, ControlAppliesTo.Property)), group, property));
        WizardThrows = true;

        var result = await RunAgainAsync(rolloutId, property);

        var fixedText = await RequestAsync((IBackendConfigurationLocalizationService x) =>
            Task.FromResult(x.GetString(ComplianceRolloutErrors.TaskNotCreated)));
        Assert.That(Danish(ComplianceRolloutErrors.TaskNotCreated), Is.EqualTo("Opgaven kunne ikke oprettes"));
        Assert.That((result.New, result.Failed), Is.EqualTo((0, 1)));
        Assert.That(result.Messages, Is.EqualTo(new[] { $"Vandsystem: {fixedText}" }));
        Assert.That(string.Join(" ", result.Messages), Does.Not.Contain("secret-sql-detail"));
        var link = await LinkOfAsync(property, water);
        Assert.That(link.PendingChange, Is.EqualTo(fixedText));
        Assert.That(link.AreaRulePlanningId, Is.Zero);
    }

    [Test]
    public async Task WriterThrows_TaskNotLeftUnlinked_RetriedOnNextRun()
    {
        var (property, group) = await PropertyWithGroupAsync("Skriver fejler");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var form = await CheckListOfAsync(water);
        var rolloutId = await CreateRolloutAsync(
            NewRollout(await SetWithAsync("Skriversæt", (water, ControlAppliesTo.Property)), group, property));
        WriterThrows = true;

        var failed = await RunAgainAsync(rolloutId, property);

        Assert.That((failed.New, failed.Failed), Is.EqualTo((0, 1)));
        Assert.That(string.Join(" ", failed.Messages), Does.Not.Contain("secret-sql-detail"));
        Assert.That(await TasksOfFormAsync(property, form), Is.Empty, "the half-made task is not left behind");

        WriterThrows = false;
        var retried = await RunAgainAsync(rolloutId, property);

        Assert.That((retried.New, retried.Unchanged, retried.Failed), Is.EqualTo((1, 0, 0)),
            "a recorded failure is retried at once, not reported Unchanged");
        var link = await LinkOfAsync(property, water);
        Assert.That(await TasksOfFormAsync(property, form), Is.EqualTo(new[] { link.AreaRulePlanningId }));
        Assert.That(link.PendingChange, Is.Null);
        Assert.That(await WorkerTagsOfAsync(link.AreaRulePlanningId), Is.EqualTo(new[] { group }));
    }

    [Test]
    public async Task UnexpectedException_CountedFailed_NextControlsStillRun()
    {
        var (property, group) = await PropertyWithGroupAsync("Uventet");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await EditTemplateAsync(water, danishName: "Drikkevand");
        // A task without a start date: the task list's update model throws for it.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AreaRulePlannings.Where(x => x.Id == link.AreaRulePlanningId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.StartDate, (DateTime?)null));
        }

        var setId = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model.ControlSetId;
        Assert.That((await SetsAsync(x => x.ReplaceTemplatesAsync(setId,
        [
            new ControlSetTemplateModel { ControlTemplateId = water, AppliesTo = ControlAppliesTo.Property },
            new ControlSetTemplateModel { ControlTemplateId = feed, AppliesTo = ControlAppliesTo.Property }
        ]))).Success);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Failed), Is.EqualTo((1, 1)), string.Join("; ", result.Messages));
        Assert.That(result.Messages.Single(), Does.StartWith("Drikkevand: "));
        Assert.That(await RunCountAsync(rolloutId, x => x.Failed), Is.EqualTo(1), "counted on the run");
        Assert.That(await RunCountAsync(rolloutId, x => x.New), Is.EqualTo(1));
        Assert.That((await LinkOfAsync(property, water)).WrittenName, Is.EqualTo("Vandsystem"), "nothing written");
    }

    // ------------------------------------------------------------------ fix round 1

    [Test]
    public async Task LeftOutRunning_TemplateBackInSet_NoLongerLeftOut()
    {
        var (property, group) = await PropertyWithGroupAsync("Tilbage i sæt");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var feed = await WeeklyTemplateAsync("Fodersystem");
        var rolloutId = await RolledOutAsync(property, group,
            (water, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var feedLink = await LinkOfAsync(property, feed);
        await SetStateAsync(feedLink.Id, ControlState.Running);
        var setId = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model.ControlSetId;
        Assert.That((await SetsAsync(x => x.ReplaceTemplatesAsync(setId,
            [new ControlSetTemplateModel { ControlTemplateId = water, AppliesTo = ControlAppliesTo.Property }]))).Success);
        Assert.That((await RunAgainAsync(rolloutId, property)).LeftOut, Is.EqualTo(1));
        Assert.That((await LinkOfAsync(property, feed)).LastChange, Is.EqualTo(ControlChange.LeftOut));

        Assert.That((await SetsAsync(x => x.ReplaceTemplatesAsync(setId,
        [
            new ControlSetTemplateModel { ControlTemplateId = water, AppliesTo = ControlAppliesTo.Property },
            new ControlSetTemplateModel { ControlTemplateId = feed, AppliesTo = ControlAppliesTo.Property }
        ]))).Success);
        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single(x => x.ControlTemplateId == feed);
        Assert.That(preview.Change, Is.EqualTo(ControlChange.Changed), "the preview agrees with the run");

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Unchanged, result.LeftOut, result.Failed), Is.EqualTo((1, 1, 0, 0)),
            string.Join("; ", result.Messages));
        var after = await LinkOfAsync(property, feed);
        Assert.That(after.LastChange, Is.Not.EqualTo(ControlChange.LeftOut));
        Assert.That((after.Id, after.State), Is.EqualTo((feedLink.Id, ControlState.Running)), "the same control");
        Assert.That((await RunAgainAsync(rolloutId, property)).Unchanged, Is.EqualTo(2), "back to Unchanged after that");
    }

    [Test]
    public async Task LeftOutPaused_PropertyBackInRollout_NoLongerLeftOut()
    {
        var (property, group) = await PropertyWithGroupAsync("Tilbage A");
        var (second, secondGroup) = await PropertyWithGroupAsync("Tilbage B");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var model = NewRollout(await SetWithAsync("Tilbagesæt", (water, ControlAppliesTo.Property)), group, property, second);
        model.Properties.Single(x => x.PropertyId == second).WorkerTagId = secondGroup;
        var rolloutId = await CreateRolloutAsync(model);
        var first = await StartRunAsync(rolloutId);
        foreach (var id in first.PropertyIds)
        {
            Assert.That((await RunPropertyAsync(rolloutId, first.RunId, id)).Model.New, Is.EqualTo(1));
        }

        var secondLink = await LinkOfAsync(second, water);
        await SetStateAsync(secondLink.Id, ControlState.Paused);
        var edit = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        var kept = edit.Properties.ToList();
        edit.Properties = edit.Properties.Where(x => x.PropertyId == property).ToList();
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, edit))).Success, Is.True);
        Assert.That((await RunAgainAsync(rolloutId, second)).LeftOut, Is.EqualTo(1));

        edit.Properties = kept;
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, edit))).Success, Is.True);
        var result = await RunAgainAsync(rolloutId, second);

        Assert.That((result.Changed, result.LeftOut, result.Failed), Is.EqualTo((1, 0, 0)), string.Join("; ", result.Messages));
        var after = await LinkOfAsync(second, water);
        Assert.That(after.LastChange, Is.Not.EqualTo(ControlChange.LeftOut));
        Assert.That((after.Id, after.State), Is.EqualTo((secondLink.Id, ControlState.Paused)));
        Assert.That((await TaskAsync(secondLink.AreaRulePlanningId)).WorkflowState, Is.Not.EqualTo(Removed));
    }

    [Test]
    public async Task TemplateRenamed_OnlyDanishName_OtherLanguagesKept()
    {
        var (property, group) = await PropertyWithGroupAsync("Kun dansk");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AreaRuleTranslations
                .Where(x => x.LanguageId != DanishLanguageId
                            && x.AreaRule.AreaRulesPlannings.Any(p => p.Id == link.AreaRulePlanningId))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Local name"));
        }

        await EditTemplateAsync(water, danishName: "Drikkevand");

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That(result.Changed, Is.EqualTo(1), string.Join("; ", result.Messages));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Drikkevand"));
        await using var read = CreateFreshBackendConfigurationDbContext();
        var others = await read.AreaRuleTranslations
            .Where(x => x.LanguageId != DanishLanguageId && x.WorkflowState != Removed
                        && x.AreaRule.AreaRulesPlannings.Any(p => p.Id == link.AreaRulePlanningId))
            .Select(x => x.Name).ToListAsync();
        Assert.That(others, Is.Not.Empty);
        Assert.That(others, Is.All.EqualTo("Local name"), "only the Danish name is the rollout's");
    }

    [Test]
    public async Task Running_NameAndRhythmChanged_BothPending()
    {
        var (property, group) = await PropertyWithGroupAsync("Navn og rytme");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await SetStateAsync(link.Id, ControlState.Running);
        await EditTemplateAsync(water, danishName: "Drikkevand", unit: FieldFrequencyUnit.Month, every: 1);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Vandsystem"), "the name waits for Anvend");
        var task = await TaskAsync(link.AreaRulePlanningId);
        Assert.That((task.RepeatType, task.RepeatEvery), Is.EqualTo(((int?)2, (int?)1)), "rhythm waits for Anvend");
        var after = await LinkOfAsync(property, water);
        Assert.That((after.WrittenName, after.WrittenRepeatType), Is.EqualTo(("Vandsystem", 2)));
        Assert.That(PendingOf(after).GetProperty("text").GetString(),
            Is.EqualTo("Navn: Vandsystem → Drikkevand; Hver uge → Hver måned"));
    }

    [Test]
    public async Task TemplateReverted_WhilePending_PendingCleared_CountedChanged()
    {
        var (property, group) = await PropertyWithGroupAsync("Fortrudt");
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await SetStateAsync(link.Id, ControlState.Running);
        await EditTemplateAsync(water, unit: FieldFrequencyUnit.Month, every: 1);
        Assert.That((await RunAgainAsync(rolloutId, property)).Changed, Is.EqualTo(1));
        Assert.That((await LinkOfAsync(property, water)).PendingChange, Is.Not.Null);

        await EditTemplateAsync(water, unit: FieldFrequencyUnit.Week, every: 1);
        Assert.That((await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single().Change,
            Is.EqualTo(ControlChange.Changed));
        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)));
        Assert.That((await LinkOfAsync(property, water)).PendingChange, Is.Null);
        Assert.That((await RunAgainAsync(rolloutId, property)).Unchanged, Is.EqualTo(1));
    }

    [Test]
    public async Task PendingGroupChange_GroupRenamedInSdk_NotCountedAgain()
    {
        var (property, group) = await PropertyWithGroupAsync("Omdøbt hold");
        var other = await SeedWorkerTagAsync("Første navn", property, SiteId);
        var water = await WeeklyTemplateAsync("Vandsystem");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await SetStateAsync(link.Id, ControlState.Paused);
        var model = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        model.Properties.Single().WorkerTagId = other;
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, model))).Success, Is.True);
        Assert.That((await RunAgainAsync(rolloutId, property)).Changed, Is.EqualTo(1));
        var pending = (await LinkOfAsync(property, water)).PendingChange;

        await MicrotingDbContext!.Tags.Where(x => x.Id == other)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "Andet navn"));
        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Unchanged), Is.EqualTo((0, 1)), "the same change, only the group's name differs");
        Assert.That((await LinkOfAsync(property, water)).PendingChange, Is.EqualTo(pending));
    }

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
}
