#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Reflection;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// What the editor needs to save a template in use without a refused live save: the draft read says whether live
/// controls use the template, and a draft can be discarded without being published. Module switched on.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateDraftStateTests : ControlSetsServiceTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private async Task<ComplianceTemplateDraftStateModel> StateAsync(int templateId)
    {
        var state = await DraftsAsync(x => x.GetDraftStateAsync(templateId));
        Assert.That(state.Success, Is.True, state.Message);
        return state.Model;
    }

    private async Task<ComplianceTemplateModel> WithNewFieldAsync(int templateId, string label)
    {
        var model = (await TemplatesAsync(x => x.GetAsync(templateId))).Model;
        model.Fields.Add(NewField(new SeedField(label, FieldFrequencyUnit.Month, 3)));
        return model;
    }

    private async Task<(int Live, int Removed)> DraftRowsAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var states = await db.ControlTemplateDrafts.Where(x => x.ControlTemplateId == templateId)
            .Select(x => x.WorkflowState).ToListAsync();
        return (states.Count(x => x != Removed), states.Count(x => x == Removed));
    }

    [Test]
    public async Task DraftState_SaysInUse_OnlyWhileALinkIsNotClosed()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        Assert.That((await StateAsync(water)).InUse, Is.False, "no link");

        await LinkAsync(water, ControlState.Closed);
        Assert.That((await StateAsync(water)).InUse, Is.False, "a closed control does not hold the template");

        var running = await LinkAsync(water, ControlState.Running, generation: 2);
        var state = await StateAsync(water);
        Assert.Multiple(() =>
        {
            Assert.That(state.InUse, Is.True);
            Assert.That(state.Draft, Is.Null, "no draft yet");
        });

        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTaskLinks.Where(x => x.Id == running.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }
        Assert.That((await StateAsync(water)).InUse, Is.False, "a removed link does not hold it either");
    }

    [Test]
    public async Task DraftState_CarriesTheDraft_AsGetDraftReadsIt()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var draftTryk = await WithNewFieldAsync(water, "Tryk");
        var saved = await DraftsAsync(x => x.SaveDraftAsync(water, draftTryk));
        Assert.That(saved.Success, Is.True, saved.Message);

        var state = await StateAsync(water);
        var draft = (await DraftsAsync(x => x.GetDraftAsync(water))).Model;
        Assert.Multiple(() =>
        {
            Assert.That(state.InUse, Is.True);
            Assert.That(state.Draft, Is.Not.Null);
            Assert.That(state.Draft!.Id, Is.EqualTo(water));
            Assert.That(state.Draft.Fields.Select(f => f.Texts.Single(t => t.LanguageId == DanishLanguageId).Label),
                Is.EqualTo(draft!.Fields.Select(f => f.Texts.Single(t => t.LanguageId == DanishLanguageId).Label)));
        });
    }

    [Test]
    public async Task DraftState_MissingTemplate_Answers404()
    {
        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.GetDraftStateAsync(987654))), Is.EqualTo(404));
    }

    [Test]
    public async Task DeleteDraft_RemovesTheDraft_FormUnchanged_ThenANewDraftRevivesTheRow()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var draftTryk = await WithNewFieldAsync(water, "Tryk");
        var saved = await DraftsAsync(x => x.SaveDraftAsync(water, draftTryk));
        Assert.That(saved.Success, Is.True, saved.Message);
        var fieldsBefore = (await TemplatesAsync(x => x.GetAsync(water))).Model.Fields.Count;

        var deleted = await DraftsAsync(x => x.DeleteDraftAsync(water));

        Assert.Multiple(async () =>
        {
            Assert.That(deleted.Success, Is.True, deleted.Message);
            Assert.That(await DraftRowsAsync(water), Is.EqualTo((0, 1)), "soft-deleted");
            Assert.That((await StateAsync(water)).Draft, Is.Null);
            Assert.That((await TemplatesAsync(x => x.GetAsync(water))).Model.Fields.Count, Is.EqualTo(fieldsBefore),
                "nothing is published");
        });
        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.PublishAsync(water))), Is.EqualTo(404),
            "nothing left to publish");

        var draftTemperatur = await WithNewFieldAsync(water, "Temperatur");

        saved = await DraftsAsync(x => x.SaveDraftAsync(water, draftTemperatur));
        Assert.That(saved.Success, Is.True, saved.Message);
        Assert.That(await DraftRowsAsync(water), Is.EqualTo((1, 0)));
    }

    [Test]
    public async Task DeleteDraft_WithoutDraft_IsANoOp()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));

        var deleted = await DraftsAsync(x => x.DeleteDraftAsync(water));

        Assert.That(deleted.Success, Is.True, deleted.Message);
        Assert.That(await DraftRowsAsync(water), Is.EqualTo((0, 0)));
    }

    [Test]
    public async Task DeleteDraft_LockedOrMissingTemplate_IsRefused()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var draftTryk = await WithNewFieldAsync(water, "Tryk");
        var saved = await DraftsAsync(x => x.SaveDraftAsync(water, draftTryk));
        Assert.That(saved.Success, Is.True, saved.Message);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == water)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsLocked, true));
        }

        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.DeleteDraftAsync(water))), Is.EqualTo(409));
        Assert.That(await DraftRowsAsync(water), Is.EqualTo((1, 0)), "the draft stays");
        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.DeleteDraftAsync(987654))), Is.EqualTo(404));
    }

    [Test]
    public void Routes_GetDraftAnswersTheState_DeleteDraftIsGated()
    {
        var get = typeof(ComplianceTemplateDraftsController).GetMethod(nameof(ComplianceTemplateDraftsController.GetDraft))!;
        Assert.That(get.ReturnType, Is.EqualTo(typeof(Task<OperationDataResult<ComplianceTemplateDraftStateModel>>)));

        var controller = typeof(ComplianceTemplateDraftDiscardController);
        var delete = controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Single(m => m.IsDefined(typeof(HttpMethodAttribute), true));
        Assert.Multiple(() =>
        {
            Assert.That(delete.GetCustomAttribute<HttpDeleteAttribute>()?.Template, Is.EqualTo("templates/{id:int}/draft"));
            Assert.That(controller.GetCustomAttribute<RouteAttribute>()?.Template,
                Is.EqualTo("api/backend-configuration-pn/compliance-module"));
            Assert.That(controller.GetCustomAttributes<ServiceFilterAttribute>()
                .Any(f => f.ServiceType == typeof(ComplianceModuleFilter)), Is.True);
        });
    }
}
