#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// A property's own points follow a rename of their main template on a run again, with the module switched on: the
/// own-points task gets the Danish name "&lt;new name&gt; – egne punkter" through the same rename path as the main
/// control (other languages kept), at once in every state as the main's rename is, within 250 characters, and the
/// preview warns when that overwrites a local edit of the own-points task. Every test works on a property of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceOwnPointsRenameTests : ComplianceRolloutRerunTestBase
{
    private const string OwnSuffix = " – egne punkter";

    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        ComplianceOwnPointsRegistrations.Add(services);
    }

    private sealed record Control(int Property, int Template, int RolloutId, int MainId, int OwnId);

    /// <summary>A weekly control made by a rollout, with an own-points form of one field and its task.</summary>
    private async Task<Control> ControlWithOwnPointsAsync(string name, bool running)
    {
        var (property, group) = await PropertyWithGroupAsync(name);
        var template = await WeeklyTemplateAsync(name);
        var rolloutId = await RolledOutAsync(property, group, (template, ControlAppliesTo.Property));
        var main = await LinkOfAsync(property, template);
        if (running)
        {
            var started = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(
                new ControlPlanningActionModel { Action = ControlPlanningAction.Start, LinkIds = [main.Id] }));
            Assert.That(started.Model.All(x => x.Success), Is.True, started.Model.FirstOrDefault()?.Message);
        }

        var made = await RequestAsync((IComplianceOwnPointsService x) => x.CreateAsync(main.Id));
        Assert.That(made.Success, Is.True, made.Message);
        var model = (await TemplatesAsync(x => x.GetAsync(made.Model))).Model;
        model.Fields = [NewField(new SeedField("Egen måler"))];
        var saved = await TemplatesAsync(x => x.UpdateAsync(made.Model, model));
        Assert.That(saved.Success, Is.True, saved.Message);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var own = await db.ControlTaskLinks.AsNoTracking()
            .SingleAsync(x => x.PropertyId == property && x.Part == ControlTaskPart.OwnPoints);
        Assert.That(own.AreaRulePlanningId, Is.GreaterThan(0));
        Assert.That(own.WrittenName, Is.EqualTo(name + OwnSuffix));
        return new Control(property, template, rolloutId, main.Id, own.Id);
    }

    private async Task<ControlTaskLink> LinkAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.Id == linkId);
    }

    private async Task SetTaskNamesAsync(int areaRulePlanningId, bool danish, string name)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.AreaRuleTranslations
            .Where(x => (x.LanguageId == DanishLanguageId) == danish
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

    [Test]
    public async Task Rerun_MainRenamed_NotStarted_OwnPointsRenamed_OtherLanguagesKept()
    {
        var control = await ControlWithOwnPointsAsync("Navnefølge", running: false);
        var ownTask = (await LinkAsync(control.OwnId)).AreaRulePlanningId;
        await SetTaskNamesAsync(ownTask, danish: false, "Local name");

        await EditTemplateAsync(control.Template, danishName: "Drikkevand");
        var result = await RunAgainAsync(control.RolloutId, control.Property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var own = await LinkAsync(control.OwnId);
        Assert.That(own.WrittenName, Is.EqualTo("Drikkevand" + OwnSuffix));
        Assert.That(await TaskNameAsync(ownTask), Is.EqualTo("Drikkevand" + OwnSuffix));
        Assert.That(await TaskNameAsync((await LinkAsync(control.MainId)).AreaRulePlanningId), Is.EqualTo("Drikkevand"));
        var others = await OtherLanguageNamesAsync(ownTask);
        Assert.That(others, Is.Not.Empty);
        Assert.That(others, Is.All.EqualTo("Local name"), "only the Danish name is the rollout's");

        var again = await RunAgainAsync(control.RolloutId, control.Property);
        Assert.That((again.Changed, again.Unchanged), Is.EqualTo((0, 1)), "renamed once");
    }

    [Test]
    public async Task Rerun_MainRenamed_Running_BothWaitForAnvend_OneAnvendRenamesBoth()
    {
        var control = await ControlWithOwnPointsAsync("Navnekører", running: true);

        await EditTemplateAsync(control.Template, danishName: "Drikkevand kører");
        var result = await RunAgainAsync(control.RolloutId, control.Property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var (main, own) = (await LinkAsync(control.MainId), await LinkAsync(control.OwnId));
        Assert.That(await TaskNameAsync(main.AreaRulePlanningId), Is.EqualTo("Navnekører"), "waits for Anvend");
        Assert.That(await TaskNameAsync(own.AreaRulePlanningId), Is.EqualTo("Navnekører" + OwnSuffix),
            "the own points wait with the main control");
        Assert.That(PendingOf(main).GetProperty("name").GetString(), Is.EqualTo("Drikkevand kører"));
        Assert.That(PendingOf(own).GetProperty("name").GetString(), Is.EqualTo("Drikkevand kører" + OwnSuffix));
        Assert.That((main.State, own.State), Is.EqualTo((ControlState.Running, ControlState.Running)));

        var applied = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = ControlPlanningAction.ApplyPending, LinkIds = [control.MainId]
        }));
        Assert.That(applied.Model.Select(x => (x.LinkId, x.Success)),
            Is.EqualTo(new[] { (control.MainId, true), (control.OwnId, true) }),
            string.Join("; ", applied.Model.Select(x => x.Message)));
        (main, own) = (await LinkAsync(control.MainId), await LinkAsync(control.OwnId));
        Assert.That(await TaskNameAsync(main.AreaRulePlanningId), Is.EqualTo("Drikkevand kører"));
        Assert.That(await TaskNameAsync(own.AreaRulePlanningId), Is.EqualTo("Drikkevand kører" + OwnSuffix));
        Assert.That((main.WrittenName, own.WrittenName), Is.EqualTo(("Drikkevand kører", "Drikkevand kører" + OwnSuffix)));
        Assert.That((main.PendingChange, own.PendingChange), Is.EqualTo(((string?)null, (string?)null)));
    }

    [Test]
    public async Task Rerun_MainRenamedLong_OwnPointsNameFits250()
    {
        var control = await ControlWithOwnPointsAsync("Langtnavn", running: false);
        var longName = new string('L', 245);

        await EditTemplateAsync(control.Template, danishName: longName);
        var result = await RunAgainAsync(control.RolloutId, control.Property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var own = await LinkAsync(control.OwnId);
        var expected = new string('L', 250 - OwnSuffix.Length - 1) + "…" + OwnSuffix;
        Assert.That(expected, Has.Length.EqualTo(250));
        Assert.That(own.WrittenName, Is.EqualTo(expected), "the template part is shortened, the suffix kept");
        Assert.That(await TaskNameAsync(own.AreaRulePlanningId), Is.EqualTo(expected));
        Assert.That(await TaskNameAsync((await LinkAsync(control.MainId)).AreaRulePlanningId), Is.EqualTo(longName));
    }

    [Test]
    public async Task Preview_OwnPointsRenamedLocally_WarnsOverwritesLocalEdit()
    {
        var control = await ControlWithOwnPointsAsync("Navnelokal", running: false);
        await SetTaskNamesAsync((await LinkAsync(control.OwnId)).AreaRulePlanningId, danish: true, "Mit eget navn");

        var unchanged = (await RolloutsAsync(x => x.PreviewAsync(control.RolloutId))).Model
            .Single(x => x.PropertyId == control.Property);
        Assert.That(unchanged.OverwritesLocalEdit, Is.False, "no template change: nothing is overwritten");

        await EditTemplateAsync(control.Template, danishName: "Drikkevand lokal");
        var row = (await RolloutsAsync(x => x.PreviewAsync(control.RolloutId))).Model
            .Single(x => x.PropertyId == control.Property);

        Assert.That(row.Change, Is.EqualTo(ControlChange.Changed));
        Assert.That(row.OverwritesLocalEdit, Is.True, "the own points' local name would be overwritten");
    }
}
