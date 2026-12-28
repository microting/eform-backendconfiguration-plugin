#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

/// <summary>
/// The two-step run of a control (E2, Skallen's "Vælg ejendomme" and "Planlæg"): a rollout saved with a plan per task
/// (start date and group per set row, ControlRolloutTemplates). Each task gets its own group and planned start date; a
/// group with no member on a property makes the control there unassigned instead of refusing the property; a rerun
/// moves a NotStarted control's start date and marks it changed; a groupless control that must change is made again.
/// The fixture's database is shared by its tests, so every test works on properties of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRolloutPlanTests : ComplianceRolloutRerunTestBase
{
    private static DateTime Today => DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);

    /// <summary>The set's live row ids, in run order.</summary>
    private async Task<List<int>> SetRowsAsync(int setId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => x.Id).ToListAsync();
    }

    /// <summary>A rollout of the set to the properties with one (start date, group) per set row, in order.</summary>
    private async Task<ControlRolloutModel> PlannedRolloutAsync(int setId, int[] propertyIds,
        params (DateTime? StartDate, int? Group)[] tasks)
    {
        var rows = await SetRowsAsync(setId);
        Assert.That(rows, Has.Count.EqualTo(tasks.Length));
        var model = NewRollout(setId, 0, propertyIds);
        model.DefaultStartDate = default;
        model.Templates = rows.Select((row, i) => new ControlRolloutTemplateModel
        {
            ControlSetTemplateId = row, StartDate = tasks[i].StartDate, WorkerTagId = tasks[i].Group
        }).ToList();
        return model;
    }

    private static async Task<IReadOnlyList<string>> RefusalOfAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return e.ErrorKeys;
        }

        Assert.Fail("expected a refusal");
        return [];
    }

    // ------------------------------------------------------------------ a run with a plan per task

    [Test]
    public async Task Run_GroupAndStartDatePerTask_EachTaskGetsItsOwn()
    {
        var (property, first) = await PropertyWithGroupAsync("Plan1");
        var second = await SeedWorkerTagAsync("Andet hold Plan1", property, SiteId);
        var water = await WeeklyTemplateAsync("Vand plan1");
        var silo = await WeeklyTemplateAsync("Silo plan1");
        var setId = await SetWithAsync("Plansæt1", (water, ControlAppliesTo.Property), (silo, ControlAppliesTo.Property));
        var (d1, d2) = (Today.AddDays(3), Today.AddDays(10));
        var model = await PlannedRolloutAsync(setId, [property], (d1, first), (d2, second));
        var rolloutId = await CreateRolloutAsync(model);

        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.New, result.Failed), Is.EqualTo((2, 0)), string.Join("; ", result.Messages));
        var waterLink = await LinkOfAsync(property, water);
        var siloLink = await LinkOfAsync(property, silo);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rollout = await db.ControlRollouts.AsNoTracking().SingleAsync(x => x.Id == rolloutId);
        Assert.Multiple(async () =>
        {
            Assert.That((waterLink.WrittenWorkerTagId, waterLink.PlannedStartDate), Is.EqualTo((first, (DateTime?)d1)));
            Assert.That((siloLink.WrittenWorkerTagId, siloLink.PlannedStartDate), Is.EqualTo((second, (DateTime?)d2)));
            Assert.That(await WorkerTagsOfAsync(waterLink.AreaRulePlanningId), Is.EqualTo(new[] { first }));
            Assert.That(await WorkerTagsOfAsync(siloLink.AreaRulePlanningId), Is.EqualTo(new[] { second }));
            Assert.That((await TaskAsync(waterLink.AreaRulePlanningId)).StartDate, Is.EqualTo(d1));
            Assert.That((await TaskAsync(siloLink.AreaRulePlanningId)).StartDate, Is.EqualTo(d2));
            Assert.That((await TaskAsync(waterLink.AreaRulePlanningId)).Status, Is.False, "inactive until Start");
            Assert.That((rollout.DefaultStartDate, rollout.DefaultWorkerTagId), Is.EqualTo((d1, first)),
                "the defaults are the first task's");
            Assert.That(await db.ControlRolloutTemplates.CountAsync(x => x.ControlRolloutId == rolloutId), Is.EqualTo(2));
        });

        var read = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        Assert.That(read.Templates!.Select(x => (x.StartDate, x.WorkerTagId)),
            Is.EqualTo(new[] { ((DateTime?)d1, (int?)first), (d2, second) }));
        Assert.That(read.RunCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Run_GroupWithoutMembersOnProperty_MakesTheControlUnassignedThere()
    {
        // The group's one member is linked to the first property only.
        var withAccess = await SeedPropertyAsync("Adgang");
        var without = await SeedPropertyAsync("Uden adgang");
        var group = await SeedWorkerTagAsync("Hold adgang", withAccess, await SeedSiteAsync("Kun adgang", withAccess));
        var water = await WeeklyTemplateAsync("Vand adgang");
        var setId = await SetWithAsync("Adgangsæt", (water, ControlAppliesTo.Property));
        var rolloutId = await CreateRolloutAsync(
            await PlannedRolloutAsync(setId, [withAccess, without], (Today.AddDays(2), group)));
        var run = await StartRunAsync(rolloutId);

        var assigned = await RunPropertyAsync(rolloutId, run.RunId, withAccess);
        var unassigned = await RunPropertyAsync(rolloutId, run.RunId, without);

        Assert.That(assigned.Success, Is.True, assigned.Message);
        Assert.That(unassigned.Success, Is.True, unassigned.Message);
        Assert.That((unassigned.Model.New, unassigned.Model.Failed), Is.EqualTo((1, 0)));
        var link = await LinkOfAsync(without, water);
        Assert.Multiple(async () =>
        {
            Assert.That(link.WrittenWorkerTagId, Is.Zero, "Ikke tildelt");
            Assert.That(link.State, Is.EqualTo(ControlState.NotStarted));
            Assert.That(link.AreaRulePlanningId, Is.GreaterThan(0));
            Assert.That(await WorkerTagsOfAsync(link.AreaRulePlanningId), Is.Empty, "no group row for group 0");
            Assert.That((await TaskAsync(link.AreaRulePlanningId)).Status, Is.False);
            Assert.That((await LinkOfAsync(withAccess, water)).WrittenWorkerTagId, Is.EqualTo(group));
        });
    }

    [Test]
    public async Task Rerun_NewStartDateOnNotStarted_MovesTheTaskAndMarksItChanged_RunningKeepsItsOwn()
    {
        var (property, group) = await PropertyWithGroupAsync("Flyt");
        var water = await WeeklyTemplateAsync("Vand flyt");
        var silo = await WeeklyTemplateAsync("Silo flyt");
        var setId = await SetWithAsync("Flytsæt", (water, ControlAppliesTo.Property), (silo, ControlAppliesTo.Property));
        var model = await PlannedRolloutAsync(setId, [property], (Today.AddDays(3), group), (Today.AddDays(3), group));
        var rolloutId = await CreateRolloutAsync(model);
        model.Id = rolloutId;
        await RunAgainAsync(rolloutId, property);
        var running = await LinkOfAsync(property, silo);
        await SetStateAsync(running.Id, ControlState.Running);

        var moved = Today.AddDays(17);
        model.Templates!.ForEach(x => x.StartDate = moved);
        var updated = await RolloutsAsync(x => x.UpdateAsync(rolloutId, model));
        Assert.That(updated.Success, Is.True, updated.Message);
        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Unchanged, result.Failed), Is.EqualTo((1, 1, 0)),
            string.Join("; ", result.Messages));
        var waterLink = await LinkOfAsync(property, water);
        var siloLink = await LinkOfAsync(property, silo);
        Assert.Multiple(async () =>
        {
            Assert.That(waterLink.PlannedStartDate, Is.EqualTo(moved));
            Assert.That(waterLink.LastChange, Is.EqualTo(ControlChange.Changed));
            Assert.That((await TaskAsync(waterLink.AreaRulePlanningId)).StartDate, Is.EqualTo(moved));
            Assert.That(siloLink.PlannedStartDate, Is.EqualTo(Today.AddDays(3)), "a started control keeps its date");
            Assert.That(siloLink.PendingChange, Is.Null, "a start date never waits for Anvend");
        });
    }

    [Test]
    public async Task Rerun_UnassignedControlGetsAGroup_IsMadeAgainWithTheGroup()
    {
        var property = await SeedPropertyAsync("Uden hold");
        var nobody = await SeedWorkerTagAsync("Tomt plan", property);
        var water = await WeeklyTemplateAsync("Vand igen");
        var setId = await SetWithAsync("Igensæt", (water, ControlAppliesTo.Property));
        var model = await PlannedRolloutAsync(setId, [property], (Today.AddDays(4), nobody));
        var rolloutId = await CreateRolloutAsync(model);
        model.Id = rolloutId;
        await RunAgainAsync(rolloutId, property);
        var before = await LinkOfAsync(property, water);
        Assert.That(before.WrittenWorkerTagId, Is.Zero);

        var group = await SeedWorkerTagAsync("Nyt hold plan", property, SiteId);
        model.Templates!.Single().WorkerTagId = group;
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, model))).Success, Is.True);
        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var after = await LinkOfAsync(property, water);
        Assert.Multiple(async () =>
        {
            Assert.That(after.Id, Is.EqualTo(before.Id), "the same control");
            Assert.That(after.AreaRulePlanningId, Is.Not.EqualTo(before.AreaRulePlanningId), "a new task");
            Assert.That(after.WrittenWorkerTagId, Is.EqualTo(group));
            Assert.That(after.LastChange, Is.EqualTo(ControlChange.Changed));
            Assert.That(await WorkerTagsOfAsync(after.AreaRulePlanningId), Is.EqualTo(new[] { group }));
            await using var db = CreateFreshBackendConfigurationDbContext();
            Assert.That(await db.AreaRulePlannings.AnyAsync(x => x.Id == before.AreaRulePlanningId
                && x.WorkflowState != Removed), Is.False, "the old task is deleted");
        });
    }

    // ------------------------------------------------------------------ validation

    [Test]
    public async Task Save_PlanMissingDateGroupOrTask_Refused()
    {
        var (property, group) = await PropertyWithGroupAsync("Mangler");
        var water = await WeeklyTemplateAsync("Vand mangler");
        var silo = await WeeklyTemplateAsync("Silo mangler");
        var setId = await SetWithAsync("Manglersæt", (water, ControlAppliesTo.Property), (silo, ControlAppliesTo.Property));

        var noDate = await PlannedRolloutAsync(setId, [property], (null, group), (Today, group));
        var noGroup = await PlannedRolloutAsync(setId, [property], (Today, group), (Today, null));
        var past = await PlannedRolloutAsync(setId, [property], (Today.AddDays(-1), group), (Today, group));
        var oneTask = await PlannedRolloutAsync(setId, [property], (Today, group), (Today, group));
        oneTask.Templates!.RemoveAt(1);

        Assert.Multiple(async () =>
        {
            Assert.That(await RefusalOfAsync(() => RolloutsAsync(x => x.CreateAsync(noDate))),
                Does.Contain(ComplianceRolloutErrors.TaskStartDateRequired));
            Assert.That(await RefusalOfAsync(() => RolloutsAsync(x => x.CreateAsync(noGroup))),
                Does.Contain(ComplianceRolloutErrors.TaskGroupRequired));
            Assert.That(await RefusalOfAsync(() => RolloutsAsync(x => x.CreateAsync(past))),
                Does.Contain(ComplianceRolloutErrors.StartDateInPast));
            Assert.That(await RefusalOfAsync(() => RolloutsAsync(x => x.CreateAsync(oneTask))),
                Does.Contain(ComplianceRolloutErrors.TasksInvalid));
        });
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlRollouts.CountAsync(x => x.ControlSetId == setId), Is.Zero, "nothing saved");
    }

    [Test]
    public async Task Get_RolloutSavedWithoutPlan_GivesNoPlan_AndARoundTripKeepsItWithout()
    {
        var (property, group) = await PropertyWithGroupAsync("Gammel");
        var water = await WeeklyTemplateAsync("Vand gammel");
        var setId = await SetWithAsync("Gammelsæt", (water, ControlAppliesTo.Property));
        var rolloutId = await CreateRolloutAsync(NewRollout(setId, group, property));

        var read = (await RolloutsAsync(x => x.GetAsync(rolloutId))).Model;
        Assert.That((read.Templates, read.RunCount), Is.EqualTo(((List<ControlRolloutTemplateModel>?)null, 0)));
        Assert.That((await RolloutsAsync(x => x.UpdateAsync(rolloutId, read))).Success, Is.True);

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlRolloutTemplates.CountAsync(x => x.ControlRolloutId == rolloutId), Is.Zero,
            "the dialog's GET and PUT never switch an old rollout to plan mode");
    }

    // ------------------------------------------------------------------ step 2's facts

    [Test]
    public async Task Plan_GivesTasksGroupsWithCountsAndOtherSetupsThatHaveTheTask()
    {
        var first = await SeedPropertyAsync("Trin2 a");
        var second = await SeedPropertyAsync("Trin2 b");
        var group = await SeedWorkerTagAsync("Hold Trin2 a", first, await SeedSiteAsync("Kun trin2", first));
        var water = await WeeklyTemplateAsync("Vand trin2");
        var other = await RolledOutAsync(first, group, (water, ControlAppliesTo.Property));
        var setId = await SetWithAsync("Trin2sæt", (water, ControlAppliesTo.Property));

        var plan = (await RolloutsAsync(x => x.PlanAsync(new ControlRolloutPlanRequestModel
        {
            ControlSetId = setId, PropertyIds = [first, second]
        }))).Model;

        var task = plan.Tasks.Single();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var otherName = await db.ControlRollouts.Where(x => x.Id == other).Select(x => x.Name).SingleAsync();
        Assert.Multiple(() =>
        {
            Assert.That(task.ControlTemplateId, Is.EqualTo(water));
            Assert.That(task.Name, Is.EqualTo("Vand trin2"));
            Assert.That(task.FieldCount, Is.EqualTo(1));
            Assert.That(task.RhythmText, Is.Not.Empty);
            Assert.That(task.ExistsVia.Select(x => (x.RolloutName, x.PropertyCount)),
                Is.EqualTo(new[] { (otherName, 1) }));
            var row = plan.Groups.Single(x => x.Id == group);
            Assert.That((row.Name, row.PropertyCount, row.PropertyIdsWithout),
                Is.EqualTo(("Hold Trin2 a", 1, new List<int> { second })));
        });
    }
}
