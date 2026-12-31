#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// "Planlægning" as Skallen's list of saved setups (E2): the list with its counts, a property's controls of one
/// setup, "Start planlagte", and "Nulstil" (decision E0-reset A: not started controls deleted, running and paused
/// ones closed with their history, the setup removed, its runs kept). Every test works on properties of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class CompliancePlanningSetupsTests : ComplianceRolloutRerunTestBase
{
    private static DateTime Today => DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);

    private Task<T> SetupsAsync<T>(Func<ICompliancePlanningSetupsService, Task<T>> call) => RequestAsync(call);

    /// <summary>The base's set-up empties the rollouts, which a Miljøtilsyn step-1 choice (E3) of a test refers to.</summary>
    [TearDown]
    public async Task RemoveSetupElements()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlSetupElements.ExecuteDeleteAsync();
    }

    private async Task<PlanningSetupModel> SetupAsync(int rolloutId)
    {
        var list = await SetupsAsync(x => x.ListAsync());
        Assert.That(list.Success, Is.True, list.Message);
        return list.Model.Single(x => x.RolloutId == rolloutId);
    }

    private async Task<ControlActionResultModel> ActAsync(ControlPlanningAction action, int linkId,
        DateTime? startDate = null)
    {
        var result = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = action, LinkIds = [linkId], StartDate = startDate
        }));
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model.First(x => x.LinkId == linkId);
    }

    /// <summary>A rollout of the set with one (start date, group) per set row, as the run's step 2 saves it.</summary>
    private async Task<int> PlannedRolloutAsync(int setId, int[] propertyIds, params (DateTime StartDate, int Group)[] tasks)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rows = await db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.WorkflowState != Removed)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(x => x.Id).ToListAsync();
        var model = NewRollout(setId, 0, propertyIds);
        model.Templates = rows.Select((row, i) => new ControlRolloutTemplateModel
        {
            ControlSetTemplateId = row, StartDate = tasks[i].StartDate, WorkerTagId = tasks[i].Group
        }).ToList();
        return await CreateRolloutAsync(model);
    }

    private async Task<(bool Live, bool Active)> TaskStateAsync(int taskId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var task = await db.AreaRulePlannings.AsNoTracking().SingleAsync(x => x.Id == taskId);
        return (task.WorkflowState != Removed, task.Status);
    }

    // ------------------------------------------------------------------ the list

    [Test]
    public async Task List_CountsTheSetupsControlsByState_AndListsItsProperties()
    {
        // The group's one member is on the first property only (the tenant's worker is on every property).
        var property = await SeedPropertyAsync("Liste A");
        var second = await SeedPropertyAsync("Liste B");
        var group = await SeedWorkerTagAsync("Hold Liste A", property, await SeedSiteAsync("Kun Liste A", property));
        var water = await WeeklyTemplateAsync("Vand liste");
        var silo = await WeeklyTemplateAsync("Silo liste");
        var setId = await SetWithAsync("Listesæt", (water, ControlAppliesTo.Property), (silo, ControlAppliesTo.Property));
        // The group has no member on the second property: its controls are made there unassigned (not planned).
        var rolloutId = await PlannedRolloutAsync(setId, [property, second], (Today.AddDays(2), group),
            (Today.AddDays(3), group));
        var run = await StartRunAsync(rolloutId);
        foreach (var p in new[] { property, second })
        {
            var ran = await RunPropertyAsync(rolloutId, run.RunId, p);
            Assert.That(ran.Success, Is.True, ran.Message);
        }

        Assert.That((await ActAsync(ControlPlanningAction.Start, (await LinkOfAsync(property, water)).Id)).Success);

        var setup = await SetupAsync(rolloutId);

        Assert.Multiple(() =>
        {
            Assert.That(setup.Name, Is.EqualTo("Udrulning"));
            Assert.That(setup.ControlSetId, Is.EqualTo(setId));
            Assert.That(setup.IsMiljoetilsyn, Is.False);
            Assert.That(setup.ControlRemoved, Is.False);
            Assert.That(setup.Properties.Select(x => x.PropertyName), Is.EqualTo(new[] { "Liste A", "Liste B" }));
            Assert.That(setup.TaskCount, Is.EqualTo(4), "the live controls the setup made: two tasks on two properties");
            Assert.That(setup.Properties.Select(x => (x.TaskCount, x.NotStartedCount, x.RunningCount, x.PausedCount)),
                Is.EqualTo(new[] { (2, 1, 1, 0), (2, 2, 0, 0) }));
            Assert.That(setup.OwnPointsCount, Is.Zero);
            Assert.That((setup.RunningCount, setup.PausedCount, setup.NotStartedCount), Is.EqualTo((1, 0, 3)));
            Assert.That(setup.PlannedCount, Is.EqualTo(2),
                "the controls with a start date and a group in any state: the running one and the not started one on the first property");
            Assert.That(setup.RunCount, Is.EqualTo(1));
            Assert.That(setup.SavedAt, Is.GreaterThan(DateTime.UtcNow.AddHours(-1)));
        });
    }

    [Test]
    public async Task List_MiljoetilsynFirst()
    {
        var (property, group) = await PropertyWithGroupAsync("Øverst");
        var water = await WeeklyTemplateAsync("Vand øverst");
        var own = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            // A name that sorts first, so only the Miljøtilsyn rule can put the locked control's setup before it.
            await db.ControlRollouts.Where(x => x.Id == own).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "AAA"));
        }

        // The tenant's Miljøtilsyn control (one per tenant: SourceKey is unique), made here when it has none.
        int lockedSet;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            lockedSet = await db.ControlSets.Where(x => x.SourceKey == CompliancePlanningSetupsService.MiljoetilsynKey)
                .Select(x => x.Id).FirstOrDefaultAsync();
        }

        if (lockedSet == 0)
        {
            lockedSet = await NewSetAsync($"Miljø {Guid.NewGuid():N}");
        }

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSets.Where(x => x.Id == lockedSet).ExecuteUpdateAsync(s => s
                .SetProperty(x => x.IsLocked, true)
                .SetProperty(x => x.SourceKey, CompliancePlanningSetupsService.MiljoetilsynKey));
        }

        var locked = await RolloutAsync(lockedSet);

        var list = (await SetupsAsync(x => x.ListAsync())).Model;

        Assert.That(list.First().RolloutId, Is.EqualTo(locked));
        Assert.That(list.First().IsMiljoetilsyn, Is.True);
        Assert.That(list.Single(x => x.RolloutId == own).IsMiljoetilsyn, Is.False);
    }

    [Test]
    public async Task Planning_WithRolloutId_ShowsOnlyThatSetupsControls()
    {
        var (property, group) = await PropertyWithGroupAsync("Filter");
        var water = await WeeklyTemplateAsync("Vand filter");
        var silo = await WeeklyTemplateAsync("Silo filter");
        var first = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var second = await RolledOutAsync(property, group, (silo, ControlAppliesTo.Property));

        var all = await RequestAsync((ICompliancePlanningService x) => x.GetAsync(property));
        var only = await RequestAsync((ICompliancePlanningService x) => x.GetAsync(property, second));

        Assert.That(all.Model.Controls, Has.Count.EqualTo(2), "without a setup, as before");
        Assert.That(only.Model.Controls.Select(x => x.LinkId),
            Is.EqualTo(new[] { (await LinkOfAsync(property, silo)).Id }));
        Assert.That(first, Is.Not.EqualTo(second));
    }

    // ------------------------------------------------------------------ Start planlagte

    [Test]
    public async Task StartPlanned_StartsTheControlsWithAGroup_LeavesTheUnassignedOnes()
    {
        var property = await SeedPropertyAsync("Start A");
        var without = await SeedPropertyAsync("Start B");
        var group = await SeedWorkerTagAsync("Hold Start A", property, await SeedSiteAsync("Kun Start A", property));
        var water = await WeeklyTemplateAsync("Vand start");
        var setId = await SetWithAsync("Startsæt", (water, ControlAppliesTo.Property));
        var date = Today.AddDays(4);
        var rolloutId = await PlannedRolloutAsync(setId, [property, without], (date, group));
        var run = await StartRunAsync(rolloutId);
        foreach (var p in new[] { property, without })
        {
            Assert.That((await RunPropertyAsync(rolloutId, run.RunId, p)).Success, Is.True);
        }

        var result = await SetupsAsync(x => x.StartPlannedAsync(new PlanningStartPlannedModel
        {
            RolloutIds = [rolloutId]
        }));

        Assert.That(result.Success, Is.True, result.Message);
        Assert.That((result.Model.Started, result.Model.NotPlanned), Is.EqualTo((1, 1)),
            string.Join("; ", result.Model.Failures));
        var started = await LinkOfAsync(property, water);
        var unassigned = await LinkOfAsync(without, water);
        Assert.Multiple(async () =>
        {
            Assert.That(started.State, Is.EqualTo(ControlState.Running));
            Assert.That(await TaskStateAsync(started.AreaRulePlanningId), Is.EqualTo((true, true)));
            Assert.That((await TaskAsync(started.AreaRulePlanningId)).StartDate, Is.EqualTo(date), "the planned date");
            Assert.That(unassigned.State, Is.EqualTo(ControlState.NotStarted));
            Assert.That(await TaskStateAsync(unassigned.AreaRulePlanningId), Is.EqualTo((true, false)));
        });

        var again = await SetupsAsync(x => x.StartPlannedAsync(new PlanningStartPlannedModel { RolloutIds = [rolloutId] }));
        Assert.That((again.Model.Started, again.Model.NotPlanned, again.Model.Failures.Count), Is.EqualTo((0, 1, 0)),
            "a started control is not started twice");
    }

    [Test]
    public async Task StartPlanned_PassedDate_RefusedPerControl()
    {
        var (property, group) = await PropertyWithGroupAsync("Passeret");
        var water = await WeeklyTemplateAsync("Vand passeret");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AreaRulePlannings.Where(x => x.Id == link.AreaRulePlanningId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.StartDate, Today.AddDays(-3)));
        }

        var result = await SetupsAsync(x => x.StartPlannedAsync(new PlanningStartPlannedModel { RolloutIds = [rolloutId] }));

        Assert.That(result.Model.Started, Is.Zero);
        Assert.That(result.Model.Failures, Has.Count.EqualTo(1));
        Assert.That(result.Model.Failures[0], Does.StartWith("Passeret: "));
        Assert.That((await LinkOfAsync(property, water)).State, Is.EqualTo(ControlState.NotStarted));
    }

    // ------------------------------------------------------------------ Nulstil

    [Test]
    public async Task Reset_DeletesNotStarted_ClosesRunningAndPaused_RemovesTheSetup_KeepsItsRuns()
    {
        var (property, group) = await PropertyWithGroupAsync("Nulstil");
        var water = await WeeklyTemplateAsync("Vand nulstil");
        var silo = await WeeklyTemplateAsync("Silo nulstil");
        var feed = await WeeklyTemplateAsync("Foder nulstil");
        // A rollout saved without a plan (before E2): reset treats it alike.
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property),
            (silo, ControlAppliesTo.Property), (feed, ControlAppliesTo.Property));
        var notStarted = await LinkOfAsync(property, water);
        var running = await LinkOfAsync(property, silo);
        var paused = await LinkOfAsync(property, feed);
        Assert.That((await ActAsync(ControlPlanningAction.Start, running.Id, Today.AddDays(1))).Success);
        Assert.That((await ActAsync(ControlPlanningAction.Start, paused.Id, Today.AddDays(1))).Success);
        Assert.That((await ActAsync(ControlPlanningAction.Pause, paused.Id)).Success);
        // A Miljøtilsyn step-1 choice (E3) of the setup.
        await using (var seed = CreateFreshBackendConfigurationDbContext())
        {
            var setTemplateId = await seed.ControlSetTemplates.Where(x => x.ControlTemplateId == water)
                .Select(x => x.Id).FirstAsync();
            await new ControlSetupElement
            {
                ControlRolloutId = rolloutId, PropertyId = property, ControlSetTemplateId = setTemplateId, LocationKey = 0
            }.Create(seed);
        }

        var reset = await SetupsAsync(x => x.ResetAsync(rolloutId));

        Assert.That(reset.Success, Is.True, reset.Message);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var links = await db.ControlTaskLinks.AsNoTracking().Where(x => x.ControlRolloutId == rolloutId)
            .ToDictionaryAsync(x => x.Id);
        Assert.Multiple(async () =>
        {
            Assert.That(links[notStarted.Id].WorkflowState, Is.EqualTo(Removed), "not started: link deleted");
            Assert.That((await TaskStateAsync(notStarted.AreaRulePlanningId)).Live, Is.False, "and its task");
            foreach (var kept in new[] { running, paused })
            {
                Assert.That(links[kept.Id].WorkflowState, Is.Not.EqualTo(Removed), "closed, never deleted");
                Assert.That(links[kept.Id].State, Is.EqualTo(ControlState.Closed));
                Assert.That(links[kept.Id].ClosedAt, Is.Not.Null);
                Assert.That(await TaskStateAsync(kept.AreaRulePlanningId), Is.EqualTo((true, false)),
                    "the task stays with its rounds, inactive");
            }

            Assert.That((await db.ControlRollouts.AsNoTracking().SingleAsync(x => x.Id == rolloutId)).WorkflowState,
                Is.EqualTo(Removed));
            Assert.That(await db.ControlRolloutProperties.AnyAsync(x => x.ControlRolloutId == rolloutId
                && x.WorkflowState != Removed), Is.False);
            Assert.That(await db.ControlSetupElements.AnyAsync(x => x.ControlRolloutId == rolloutId
                && x.WorkflowState != Removed), Is.False, "the setup's step-1 choices go with it");
            Assert.That(await db.ControlRolloutRuns.AnyAsync(x => x.ControlRolloutId == rolloutId
                && x.WorkflowState != Removed), Is.True, "runs are kept for the record");
        });

        var list = (await SetupsAsync(x => x.ListAsync())).Model;
        Assert.That(list.Select(x => x.RolloutId), Does.Not.Contain(rolloutId));
    }

    [Test]
    public async Task Reset_PlannedSetup_RemovesItsPlan_AndTheNextRunMakesANewSetup()
    {
        var (property, group) = await PropertyWithGroupAsync("Forfra");
        var water = await WeeklyTemplateAsync("Vand forfra");
        var setId = await SetWithAsync("Forfrasæt", (water, ControlAppliesTo.Property));
        var rolloutId = await PlannedRolloutAsync(setId, [property], (Today.AddDays(2), group));
        await RunAgainAsync(rolloutId, property);

        Assert.That((await SetupsAsync(x => x.ResetAsync(rolloutId))).Success, Is.True);

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlRolloutTemplates.AnyAsync(x => x.ControlRolloutId == rolloutId
                && x.WorkflowState != Removed), Is.False, "the plan goes with the setup");
        }

        var next = await PlannedRolloutAsync(setId, [property], (Today.AddDays(5), group));
        var result = await RunAgainAsync(next, property);
        Assert.That((result.New, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That((await SetupAsync(next)).RunCount, Is.EqualTo(1), "kørsel 1");
    }

    [Test]
    public async Task Reset_UnknownSetup_404()
    {
        Assert.That(await StatusOfAsync(() => SetupsAsync(x => x.ResetAsync(987_654))), Is.EqualTo(404));
    }

    [Test]
    public async Task Reset_DeletedSetupWithControlsLeft_ResetsThem_ThenIsGone()
    {
        var (property, group) = await PropertyWithGroupAsync("Nulstil rest");
        var water = await WeeklyTemplateAsync("Vand rest");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, water);
        // As after a reset whose last pass failed: the setup is deleted, a control of it is still live.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlRollouts.Where(x => x.Id == rolloutId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
            await db.ControlRolloutProperties.Where(x => x.ControlRolloutId == rolloutId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var listed = (await SetupsAsync(x => x.ListAsync())).Model.SingleOrDefault(x => x.RolloutId == rolloutId);
        Assert.That(listed, Is.Not.Null, "still listed, so it can be deleted again");
        Assert.That(listed!.Properties.Select(x => x.PropertyId), Is.EqualTo(new[] { property }),
            "with the property its control is on");

        var reset = await SetupsAsync(x => x.ResetAsync(rolloutId));

        Assert.That(reset.Success, Is.True, reset.Message);
        Assert.That((await SetupsAsync(x => x.ListAsync())).Model.Select(x => x.RolloutId), Does.Not.Contain(rolloutId));
        await using var check = CreateFreshBackendConfigurationDbContext();
        Assert.That((await check.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.Id == link.Id)).WorkflowState,
            Is.EqualTo(Removed), "the left-over control is deleted");
        Assert.That(await StatusOfAsync(() => SetupsAsync(x => x.ResetAsync(rolloutId))), Is.EqualTo(404),
            "with nothing left the deleted setup is gone");
    }

    [Test]
    public async Task Reset_ARunOfTheDeletedSetup_MakesNothing()
    {
        var (property, group) = await PropertyWithGroupAsync("Nulstil kørsel");
        var water = await WeeklyTemplateAsync("Vand kørsel");
        var rolloutId = await RolledOutAsync(property, group, (water, ControlAppliesTo.Property));
        var run = await StartRunAsync(rolloutId);
        Assert.That((await SetupsAsync(x => x.ResetAsync(rolloutId))).Success);

        Assert.That(await StatusOfAsync(() => RunPropertyAsync(rolloutId, run.RunId, property)), Is.EqualTo(404));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTaskLinks.AnyAsync(x => x.ControlRolloutId == rolloutId
            && x.WorkflowState != Removed), Is.False, "no control of the deleted setup");
    }
}
