#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// A rename from a run again waits for "Anvend" on a Running or Paused control, like a changed rhythm or group
/// (René, 18 Dec): the preview shows it Changed, the run writes it to PendingChange and leaves the task's name, and
/// "Anvend" in "Planlægning" renames the task in Danish only (other languages kept) together with every other waiting
/// change; the control's own points wait and are applied with it. Every test works on a property of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceRenameWaitTests : ComplianceRolloutRerunTestBase
{
    private const string OwnSuffix = " – egne punkter";

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        ComplianceOwnPointsRegistrations.Add(services);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<(int Property, int Template, int RolloutId, ControlTaskLink Link)> StartedControlAsync(
        string name, ControlPlanningAction then = ControlPlanningAction.Start)
    {
        var (property, group) = await PropertyWithGroupAsync(name);
        var template = await WeeklyTemplateAsync(name);
        var rolloutId = await RolledOutAsync(property, group, (template, ControlAppliesTo.Property));
        var link = await LinkOfAsync(property, template);
        Assert.That((await ActAsync(ControlPlanningAction.Start, link.Id)).All(x => x.Success), Is.True);
        if (then == ControlPlanningAction.Pause)
        {
            Assert.That((await ActAsync(ControlPlanningAction.Pause, link.Id)).All(x => x.Success), Is.True);
        }

        return (property, template, rolloutId, await LinkOfAsync(property, template));
    }

    private async Task<List<ControlActionResultModel>> ActAsync(ControlPlanningAction action, int linkId)
    {
        var result = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = action, LinkIds = [linkId]
        }));
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    private async Task<ControlTaskLink> LinkAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.Id == linkId);
    }

    private async Task SetOtherLanguageNamesAsync(int areaRulePlanningId, string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.AreaRuleTranslations
            .Where(x => x.LanguageId != DanishLanguageId
                        && x.AreaRule.AreaRulesPlannings.Any(p => p.Id == areaRulePlanningId))
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, name));
    }

    private async Task<List<string>> OtherLanguageNamesAsync(int areaRulePlanningId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.AreaRuleTranslations
            .Where(x => x.LanguageId != DanishLanguageId && x.WorkflowState != Removed
                        && x.AreaRule.AreaRulesPlannings.Any(p => p.Id == areaRulePlanningId))
            .Select(x => x.Name).ToListAsync();
    }

    // ------------------------------------------------------------------ the main control

    [Test]
    public async Task Running_Rename_PreviewChanged_RunWaits_AnvendRenamesDanishOnly()
    {
        var (property, template, rolloutId, link) = await StartedControlAsync("Ventenavn");
        await SetOtherLanguageNamesAsync(link.AreaRulePlanningId, "Local name");
        await EditTemplateAsync(template, danishName: "Drikkevand");

        var preview = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single(x => x.PropertyId == property);
        Assert.That(preview.Change, Is.EqualTo(ControlChange.Changed));
        Assert.That(preview.Details, Is.EqualTo(new[] { "Navn: Ventenavn → Drikkevand" }));

        var result = await RunAgainAsync(rolloutId, property);
        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var waiting = await LinkAsync(link.Id);
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Ventenavn"), "the task is untouched");
        Assert.That(waiting.WrittenName, Is.EqualTo("Ventenavn"));
        Assert.That(PendingOf(waiting).GetProperty("name").GetString(), Is.EqualTo("Drikkevand"));

        var again = await RunAgainAsync(rolloutId, property);
        Assert.That((again.Changed, again.Unchanged), Is.EqualTo((0, 1)), "the waiting rename is already on the link");
        var stillWaiting = (await RolloutsAsync(x => x.PreviewAsync(rolloutId))).Model.Single(x => x.PropertyId == property);
        Assert.That(stillWaiting.Change, Is.EqualTo(ControlChange.Unchanged));
        var row = (await RequestAsync((ICompliancePlanningService x) => x.GetAsync(property))).Model.Controls.Single();
        Assert.That(row.PendingChangeText, Is.EqualTo("Navn: Ventenavn → Drikkevand"), "Planlægning shows it waiting");

        var applied = (await ActAsync(ControlPlanningAction.ApplyPending, link.Id)).Single();
        Assert.That(applied.Success, Is.True, applied.Message);
        var after = await LinkAsync(link.Id);
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Drikkevand"));
        Assert.That((after.WrittenName, after.PendingChange, after.State),
            Is.EqualTo(("Drikkevand", (string?)null, ControlState.Running)));
        var others = await OtherLanguageNamesAsync(link.AreaRulePlanningId);
        Assert.That(others, Is.Not.Empty);
        Assert.That(others, Is.All.EqualTo("Local name"), "only the Danish name is the rollout's");
        Assert.That((await TaskAsync(link.AreaRulePlanningId)).Status, Is.True, "still running");

        var settled = await RunAgainAsync(rolloutId, property);
        Assert.That((settled.Changed, settled.Unchanged), Is.EqualTo((0, 1)));
    }

    [Test]
    public async Task Paused_RenameAndRhythm_OneAnvendAppliesBoth()
    {
        var (property, template, rolloutId, link) = await StartedControlAsync("Pausenavn", ControlPlanningAction.Pause);
        Assert.That(link.State, Is.EqualTo(ControlState.Paused));
        await EditTemplateAsync(template, danishName: "Drikkevand pause", unit: FieldFrequencyUnit.Month, every: 1);

        var result = await RunAgainAsync(rolloutId, property);
        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var waiting = await LinkAsync(link.Id);
        Assert.That(PendingOf(waiting).GetProperty("text").GetString(),
            Is.EqualTo("Navn: Pausenavn → Drikkevand pause; Hver uge → Hver måned"));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Pausenavn"));

        var applied = (await ActAsync(ControlPlanningAction.ApplyPending, link.Id)).Single();
        Assert.That(applied.Success, Is.True, applied.Message);
        var after = await LinkAsync(link.Id);
        var task = await TaskAsync(link.AreaRulePlanningId);
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Drikkevand pause"));
        Assert.That(((int?)task.RepeatType, task.RepeatEvery), Is.EqualTo(((int?)3, (int?)1)));
        Assert.That((after.WrittenName, after.WrittenRepeatType, after.PendingChange, after.State),
            Is.EqualTo(("Drikkevand pause", 3, (string?)null, ControlState.Paused)));
        Assert.That(task.Status, Is.False, "still paused");
    }

    [Test]
    public async Task Running_RenamedBackWhilePending_PendingRenameCleared()
    {
        var (property, template, rolloutId, link) = await StartedControlAsync("Tilbagenavn");
        await EditTemplateAsync(template, danishName: "Drikkevand");
        Assert.That((await RunAgainAsync(rolloutId, property)).Changed, Is.EqualTo(1));
        Assert.That((await LinkAsync(link.Id)).PendingChange, Is.Not.Null);

        // Back to the original name, and the rhythm changed meanwhile: only the rhythm waits.
        await EditTemplateAsync(template, danishName: "Tilbagenavn", unit: FieldFrequencyUnit.Month, every: 1);
        Assert.That((await RunAgainAsync(rolloutId, property)).Changed, Is.EqualTo(1));
        var rhythmOnly = await LinkAsync(link.Id);
        Assert.That(PendingOf(rhythmOnly).GetProperty("name").GetString(), Is.EqualTo("Tilbagenavn"));
        Assert.That(PendingOf(rhythmOnly).GetProperty("text").GetString(), Is.EqualTo("Hver uge → Hver måned"));

        // Back to the original rhythm too: nothing waits any more.
        await EditTemplateAsync(template, unit: FieldFrequencyUnit.Week, every: 1);
        var result = await RunAgainAsync(rolloutId, property);
        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var cleared = await LinkAsync(link.Id);
        Assert.That((cleared.PendingChange, cleared.WrittenName), Is.EqualTo(((string?)null, "Tilbagenavn")));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Tilbagenavn"));
    }

    [Test]
    public async Task Anvend_PendingWrittenBeforeNamesWaited_RhythmApplied_NameKept()
    {
        var (_, _, _, link) = await StartedControlAsync("Gammelventer");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == link.Id).ExecuteUpdateAsync(s => s.SetProperty(
                x => x.PendingChange,
                "{\"repeatType\":3,\"repeatEvery\":1,\"workerTagId\":" + link.WrittenWorkerTagId +
                ",\"text\":\"Hver uge → Hver måned\"}"));
        }

        var applied = (await ActAsync(ControlPlanningAction.ApplyPending, link.Id)).Single();

        Assert.That(applied.Success, Is.True, applied.Message);
        var after = await LinkAsync(link.Id);
        Assert.That((after.WrittenName, after.WrittenRepeatType, after.PendingChange),
            Is.EqualTo(("Gammelventer", 3, (string?)null)));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Gammelventer"), "no rename to an empty name");
        Assert.That((int?)(await TaskAsync(link.AreaRulePlanningId)).RepeatType, Is.EqualTo((int?)3));
    }

    [Test]
    public async Task Anvend_WaitsForTheRunsPropertyLock()
    {
        var (property, template, rolloutId, link) = await StartedControlAsync("Låsventer");
        await EditTemplateAsync(template, danishName: "Drikkevand låst");
        Assert.That((await RunAgainAsync(rolloutId, property)).Changed, Is.EqualTo(1));

        // A run holds the property's lock (the same name a run takes) on a connection of its own.
        await using var holder = CreateFreshBackendConfigurationDbContext();
        await holder.Database.OpenConnectionAsync();
        var database = (await holder.Database.SqlQueryRaw<string>("SELECT DATABASE() AS `Value`").ToListAsync()).Single();
        var lockName = Services.ComplianceRollouts.ComplianceRolloutService.PropertyLockNameFor(database, property);
        Assert.That((await holder.Database.SqlQueryRaw<int?>("SELECT GET_LOCK({0}, 0) AS `Value`", lockName)
            .ToListAsync()).Single(), Is.EqualTo(1));

        var anvend = ActAsync(ControlPlanningAction.ApplyPending, link.Id);
        await using (var watch = CreateFreshBackendConfigurationDbContext())
        {
            // Bounded: Anvend shows up waiting for the user lock in the process list.
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while ((await watch.Database.SqlQueryRaw<int>(
                       "SELECT COUNT(*) AS `Value` FROM information_schema.PROCESSLIST WHERE STATE = 'User lock'")
                   .ToListAsync()).Single() == 0)
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "Anvend never waited for the property lock");
                Assert.That(anvend.IsCompleted, Is.False, "Anvend ran without the property lock");
                await Task.Delay(100);
            }
        }

        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Låsventer"), "nothing while the run holds it");
        await holder.Database.ExecuteSqlRawAsync("SELECT RELEASE_LOCK({0})", lockName);

        var applied = (await anvend).Single();
        Assert.That(applied.Success, Is.True, applied.Message);
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo("Drikkevand låst"));
    }

    // ------------------------------------------------------------------ its own points

    [Test]
    public async Task Running_LongRename_OwnPointsWaitWithMain_AnvendFits250()
    {
        var (property, template, rolloutId, link) = await StartedControlAsync("Langventer");
        var made = await RequestAsync((IComplianceOwnPointsService x) => x.CreateAsync(link.Id));
        Assert.That(made.Success, Is.True, made.Message);
        var model = (await TemplatesAsync(x => x.GetAsync(made.Model))).Model;
        model.Fields = [NewField(new SeedField("Egen måler"))];
        Assert.That((await TemplatesAsync(x => x.UpdateAsync(made.Model, model))).Success, Is.True);
        ControlTaskLink own;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            own = await db.ControlTaskLinks.AsNoTracking()
                .SingleAsync(x => x.PropertyId == property && x.Part == ControlTaskPart.OwnPoints);
        }

        Assert.That(own.State, Is.EqualTo(ControlState.Running));
        var longName = new string('L', 245);
        var ownName = new string('L', 250 - OwnSuffix.Length - 1) + "…" + OwnSuffix;

        await EditTemplateAsync(template, danishName: longName);
        var result = await RunAgainAsync(rolloutId, property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That(PendingOf(await LinkAsync(own.Id)).GetProperty("name").GetString(), Is.EqualTo(ownName));
        Assert.That(await TaskNameAsync(own.AreaRulePlanningId), Is.EqualTo("Langventer" + OwnSuffix));

        var applied = await ActAsync(ControlPlanningAction.ApplyPending, link.Id);
        Assert.That(applied.Select(x => (x.LinkId, x.Success)), Is.EqualTo(new[] { (link.Id, true), (own.Id, true) }),
            string.Join("; ", applied.Select(x => x.Message)));
        Assert.That(await TaskNameAsync(link.AreaRulePlanningId), Is.EqualTo(longName));
        Assert.That(await TaskNameAsync(own.AreaRulePlanningId), Is.EqualTo(ownName));
        Assert.That(ownName, Has.Length.EqualTo(250));
        Assert.That((await LinkAsync(own.Id)).PendingChange, Is.Null);
    }
}
