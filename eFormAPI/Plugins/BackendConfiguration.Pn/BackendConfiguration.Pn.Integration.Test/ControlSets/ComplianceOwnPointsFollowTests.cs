#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceOwnPoints;
using BackendConfiguration.Pn.Services.CompliancePlanning;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microting.eForm.Infrastructure;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// A property's own points follow their main control (p3s5, Task 11b), with the module switched on: the
/// "Planlægning" actions apply to the own-points link after the main one, and a run again gives the own-points link
/// the main control's rhythm, group and "Udeladt". Every test works on a property and templates of its own.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceOwnPointsFollowTests : ComplianceRolloutRerunTestBase
{
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        ComplianceOwnPointsRegistrations.Add(services);
        services.AddTransient<ComplianceFormWriter>();
        services.AddTransient<IComplianceFormWriter>(sp =>
            new SwitchableFormWriter(this, sp.GetRequiredService<ComplianceFormWriter>()));
    }

    /// <summary>While true, creating an SDK form throws (the own-points create's form write).</summary>
    private bool FormWriteFails;

    [SetUp]
    public void FormWriteWorks() => FormWriteFails = false;

    private sealed class SwitchableFormWriter(ComplianceOwnPointsFollowTests test, IComplianceFormWriter inner)
        : IComplianceFormWriter
    {
        public Task<int> CreateFormAsync(MicrotingDbContext sdkDb, ComplianceFormSpec spec, bool locked,
            CancellationToken ct) =>
            test.FormWriteFails
                ? throw new InvalidOperationException("form write failed")
                : inner.CreateFormAsync(sdkDb, spec, locked, ct);

        public Task<IReadOnlyDictionary<string, int>> UpsertFieldsAsync(MicrotingDbContext sdkDb, int checkListId,
            IReadOnlyList<ComplianceFieldSpec> fields, CancellationToken ct) =>
            inner.UpsertFieldsAsync(sdkDb, checkListId, fields, ct);

        public Task ReplaceRulesAsync(BackendConfigurationPnDbContext pnDb, int fieldId,
            IReadOnlyList<ComplianceFieldRuleModel> rules, CancellationToken ct) =>
            inner.ReplaceRulesAsync(pnDb, fieldId, rules, ct);
    }

    private sealed record Control(int Property, int Group, int Template, int RolloutId, int MainId, int OwnId);

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// A weekly control made by a rollout, with an own-points form of one field and its task; the main control is
    /// started first when <paramref name="running"/>, so the own points start with it.
    /// </summary>
    private async Task<Control> ControlWithOwnPointsAsync(string name, bool running)
    {
        var (property, group) = await PropertyWithGroupAsync(name);
        var template = await WeeklyTemplateAsync(name);
        var rolloutId = await RolledOutAsync(property, group, (template, ControlAppliesTo.Property));
        var main = await LinkOfAsync(property, template);
        if (running)
        {
            var started = (await ActAsync(ControlPlanningAction.Start, main.Id)).Single();
            Assert.That(started.Success, Is.True, started.Message);
        }

        var made = await RequestAsync((IComplianceOwnPointsService x) => x.CreateAsync(main.Id));
        Assert.That(made.Success, Is.True, made.Message);
        var model = (await TemplatesAsync(x => x.GetAsync(made.Model))).Model;
        model.Fields = [NewField(new SeedField("Egen måler"))];
        var saved = await TemplatesAsync(x => x.UpdateAsync(made.Model, model));
        Assert.That(saved.Success, Is.True, saved.Message);

        var own = await OwnLinkAsync(property);
        Assert.That(own.AreaRulePlanningId, Is.GreaterThan(0), "the own points have their task");
        Assert.That(own.State, Is.EqualTo(running ? ControlState.Running : ControlState.NotStarted));
        return new Control(property, group, template, rolloutId, main.Id, own.Id);
    }

    private async Task<ControlTaskLink> OwnLinkAsync(int property)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking()
            .SingleAsync(x => x.PropertyId == property && x.Part == ControlTaskPart.OwnPoints);
    }

    private async Task<ControlTaskLink> LinkAsync(int linkId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking().SingleAsync(x => x.Id == linkId);
    }

    private async Task<List<ControlActionResultModel>> ActAsync(ControlPlanningAction action, params int[] linkIds)
    {
        var result = await RequestAsync((ICompliancePlanningService x) => x.ApplyAsync(new ControlPlanningActionModel
        {
            Action = action, LinkIds = linkIds.ToList()
        }));
        Assert.That(result.Success, Is.True, result.Message);
        return result.Model;
    }

    /// <summary>Takes the template out of the rollout's set.</summary>
    private async Task EmptySetAsync(int rolloutId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var setId = await db.ControlRollouts.Where(x => x.Id == rolloutId).Select(x => x.ControlSetId).SingleAsync();
        var emptied = await SetsAsync(x => x.ReplaceTemplatesAsync(setId, []));
        Assert.That(emptied.Success, Is.True, emptied.Message);
    }

    // ------------------------------------------------------------------ the own-points form

    [Test]
    public async Task CreateOwnPoints_FormWriteFailed_NextCallWritesTheMissingForm()
    {
        var (property, group) = await PropertyWithGroupAsync("Formfejl");
        var template = await WeeklyTemplateAsync("Formfejl");
        await RolledOutAsync(property, group, (template, ControlAppliesTo.Property));
        var main = await LinkOfAsync(property, template);

        FormWriteFails = true;
        await Assert.ThatAsync(() =>
            RequestAsync((IComplianceOwnPointsService x) => x.CreateAsync(main.Id)), Throws.Exception);
        FormWriteFails = false;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var claimed = await db.ControlOwnPointForms.SingleAsync(x => x.PropertyId == property);
            Assert.That(await CheckListOfAsync(claimed.ControlTemplateId), Is.Zero, "the failed create left no form");
        }

        var again = await RequestAsync((IComplianceOwnPointsService x) => x.CreateAsync(main.Id));

        Assert.That(again.Success, Is.True, again.Message);
        Assert.That(await CheckListOfAsync(again.Model), Is.GreaterThan(0), "the missing form is written");
        var opened = await TemplatesAsync(x => x.GetAsync(again.Model));
        Assert.That(opened.Success, Is.True, "the editor opens the own points");
        Assert.That(opened.Model.Texts.Single(x => x.LanguageId == DanishLanguageId).Name,
            Is.EqualTo("Formfejl – egne punkter"));
        var third = await RequestAsync((IComplianceOwnPointsService x) => x.CreateAsync(main.Id));
        Assert.That((third.Model, await CheckListOfAsync(third.Model)),
            Is.EqualTo((again.Model, await CheckListOfAsync(again.Model))), "written once");
    }

    // ------------------------------------------------------------------ "Planlægning"

    [Test]
    public async Task StateActions_ApplyToBoth_MainFirst()
    {
        var control = await ControlWithOwnPointsAsync("Følgepause", running: true);

        var paused = await ActAsync(ControlPlanningAction.Pause, control.MainId);
        Assert.That(paused.Select(x => (x.LinkId, x.Success)),
            Is.EqualTo(new[] { (control.MainId, true), (control.OwnId, true) }), "main first, then its own points");
        var (main, own) = (await LinkAsync(control.MainId), await LinkAsync(control.OwnId));
        Assert.That((main.State, own.State), Is.EqualTo((ControlState.Paused, ControlState.Paused)));
        Assert.That(((await TaskAsync(main.AreaRulePlanningId)).Status, (await TaskAsync(own.AreaRulePlanningId)).Status),
            Is.EqualTo((false, false)), "both tasks inactive");

        var resumed = await ActAsync(ControlPlanningAction.Resume, control.MainId);
        Assert.That(resumed.All(x => x.Success), Is.True, string.Join("; ", resumed.Select(x => x.Message)));
        Assert.That(((await LinkAsync(control.MainId)).State, (await LinkAsync(control.OwnId)).State),
            Is.EqualTo((ControlState.Running, ControlState.Running)));

        // The own points' task deleted in today's task list: that link fails, the main control is still paused.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AreaRulePlannings.Where(x => x.Id == own.AreaRulePlanningId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var again = await ActAsync(ControlPlanningAction.Pause, control.MainId);
        Assert.That(again.Select(x => x.LinkId), Is.EqualTo(new[] { control.MainId, control.OwnId }));
        Assert.That(again[0].Success, Is.True, again[0].Message);
        Assert.That(again[1].Success, Is.False, "the failing own-points link is reported");
        Assert.That(again[1].Message, Is.Not.Empty);
        Assert.That((await LinkAsync(control.MainId)).State, Is.EqualTo(ControlState.Paused));
        Assert.That((await TaskAsync(main.AreaRulePlanningId)).Status, Is.False);
    }

    // ------------------------------------------------------------------ run again

    [Test]
    public async Task Rerun_SecondRun_OwnPointsKept_CountsOnlyTheControl()
    {
        var control = await ControlWithOwnPointsAsync("Følgeigen", running: false);
        var ownBefore = await LinkAsync(control.OwnId);

        var result = await RunAgainAsync(control.RolloutId, control.Property);

        Assert.That((result.New, result.Changed, result.Unchanged, result.LeftOut, result.Failed),
            Is.EqualTo((0, 0, 1, 0, 0)), string.Join("; ", result.Messages));
        var own = await LinkAsync(control.OwnId);
        Assert.That((own.WorkflowState, own.LastChange, own.AreaRulePlanningId),
            Is.EqualTo((ownBefore.WorkflowState, ownBefore.LastChange, ownBefore.AreaRulePlanningId)),
            "an own-points link is never left out while its main control is wanted");
        Assert.That((await TaskAsync(own.AreaRulePlanningId)).WorkflowState, Is.Not.EqualTo(Removed));

        var preview = (await RolloutsAsync(x => x.PreviewAsync(control.RolloutId))).Model;
        Assert.That(preview.Where(x => x.PropertyId == control.Property).Select(x => x.Change),
            Is.EqualTo(new ControlChange?[] { ControlChange.Unchanged }), "the preview shows one control");
    }

    [Test]
    public async Task Rerun_RhythmChangeOnMain_OwnPointsFollows()
    {
        var control = await ControlWithOwnPointsAsync("Følgerytme", running: false);

        await EditTemplateAsync(control.Template, unit: FieldFrequencyUnit.Month, every: 1);
        var result = await RunAgainAsync(control.RolloutId, control.Property);

        Assert.That((result.Changed, result.LeftOut, result.Failed), Is.EqualTo((1, 0, 0)),
            string.Join("; ", result.Messages));
        var (main, own) = (await LinkAsync(control.MainId), await LinkAsync(control.OwnId));
        Assert.That((own.WrittenRepeatType, own.WrittenRepeatEvery), Is.EqualTo((3, 1)));
        Assert.That(own.PendingChange, Is.Null);
        var ownTask = await TaskAsync(own.AreaRulePlanningId);
        var mainTask = await TaskAsync(main.AreaRulePlanningId);
        Assert.That((ownTask.RepeatType, ownTask.RepeatEvery), Is.EqualTo((mainTask.RepeatType, mainTask.RepeatEvery)));
        Assert.That(((int?)ownTask.RepeatType, ownTask.RepeatEvery), Is.EqualTo(((int?)3, 1)));
    }

    [Test]
    public async Task Rerun_RhythmChangeOnRunningMain_PendingForBoth_OneAnvendAppliesBoth()
    {
        var control = await ControlWithOwnPointsAsync("Følgeanvend", running: true);

        await EditTemplateAsync(control.Template, unit: FieldFrequencyUnit.Month, every: 1);
        var result = await RunAgainAsync(control.RolloutId, control.Property);
        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));

        var (main, own) = (await LinkAsync(control.MainId), await LinkAsync(control.OwnId));
        Assert.That(PendingOf(main).GetProperty("repeatType").GetInt32(), Is.EqualTo(3));
        Assert.That(PendingOf(own).GetProperty("repeatType").GetInt32(), Is.EqualTo(3), "pending for the own points too");
        Assert.That((int?)(await TaskAsync(own.AreaRulePlanningId)).RepeatType, Is.EqualTo((int?)2), "untouched until Anvend");

        var applied = await ActAsync(ControlPlanningAction.ApplyPending, control.MainId);
        Assert.That(applied.Select(x => (x.LinkId, x.Success)),
            Is.EqualTo(new[] { (control.MainId, true), (control.OwnId, true) }),
            string.Join("; ", applied.Select(x => x.Message)));
        (main, own) = (await LinkAsync(control.MainId), await LinkAsync(control.OwnId));
        Assert.That((main.PendingChange, own.PendingChange), Is.EqualTo(((string?)null, (string?)null)));
        Assert.That((own.WrittenRepeatType, own.WrittenRepeatEvery), Is.EqualTo((3, 1)));
        Assert.That((int?)(await TaskAsync(own.AreaRulePlanningId)).RepeatType, Is.EqualTo((int?)3));
    }

    [Test]
    public async Task Rerun_GroupChangeOnMain_OwnPointsFollows()
    {
        var control = await ControlWithOwnPointsAsync("Følgegruppe", running: false);
        var other = await SeedWorkerTagAsync("Hold Følgegruppe 2", control.Property, SiteId);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlRollouts.Where(x => x.Id == control.RolloutId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.DefaultWorkerTagId, other));
        }

        var result = await RunAgainAsync(control.RolloutId, control.Property);

        Assert.That((result.Changed, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var own = await LinkAsync(control.OwnId);
        Assert.That(own.WrittenWorkerTagId, Is.EqualTo(other));
        Assert.That(await WorkerTagsOfAsync(own.AreaRulePlanningId), Is.EqualTo(new[] { other }));
    }

    [Test]
    public async Task Rerun_MainLeftOut_OwnPointsLeftOut()
    {
        var notStarted = await ControlWithOwnPointsAsync("Følgeudeladt", running: false);
        var ownTask = (await LinkAsync(notStarted.OwnId)).AreaRulePlanningId;

        await EmptySetAsync(notStarted.RolloutId);
        var result = await RunAgainAsync(notStarted.RolloutId, notStarted.Property);

        Assert.That((result.LeftOut, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        Assert.That(((await LinkAsync(notStarted.MainId)).WorkflowState, (await LinkAsync(notStarted.OwnId)).WorkflowState),
            Is.EqualTo((Removed, Removed)), "a NotStarted control goes with its own points");
        Assert.That((await TaskAsync(ownTask)).WorkflowState, Is.EqualTo(Removed));
    }

    [Test]
    public async Task Rerun_RunningMainLeftOut_OwnPointsLeftOutAndKeepRunning()
    {
        var control = await ControlWithOwnPointsAsync("Følgekører", running: true);

        await EmptySetAsync(control.RolloutId);
        var result = await RunAgainAsync(control.RolloutId, control.Property);

        Assert.That((result.LeftOut, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
        var (main, own) = (await LinkAsync(control.MainId), await LinkAsync(control.OwnId));
        Assert.That((main.LastChange, own.LastChange), Is.EqualTo(((ControlChange?)ControlChange.LeftOut,
            (ControlChange?)ControlChange.LeftOut)));
        Assert.That((main.State, own.State), Is.EqualTo((ControlState.Running, ControlState.Running)));
        Assert.That((await TaskAsync(own.AreaRulePlanningId)).Status, Is.True, "a rollout never stops a running check");
    }
}
