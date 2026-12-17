#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Newtonsoft.Json;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// Draft and publish with the module switched on. A template behind a live control is never saved straight to its
/// form: "Gem" writes a draft, workers keep seeing the old fields, and "Udgiv" runs part 2's save path with it.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateDraftTests : ControlSetsServiceTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;

    private async Task<ComplianceTemplateModel> GetAsync(int id) => (await TemplatesAsync(x => x.GetAsync(id))).Model;

    /// <summary>The form as the SDK hands it to a worker's app, without the read time.</summary>
    private async Task<string> WorkerFormAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var checkListId = await db.ControlTemplates.Where(x => x.Id == templateId).Select(x => x.CheckListId).SingleAsync();
        var core = await SdkAsync();
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.Id == DanishLanguageId);
        // The SDK stamps the read time into the form's start and end dates; they are not part of the form.
        return ReadTime.Replace(JsonConvert.SerializeObject(await core.ReadeForm(checkListId, danish)), "");
    }

    private static readonly System.Text.RegularExpressions.Regex ReadTime =
        new("\"(StartDate|EndDate|StartDateString|EndDateString)\":(\"[^\"]*\"|null),?");

    private async Task<int> LiveFieldCountAsync(int templateId) => (await GetAsync(templateId)).Fields.Count;

    private async Task<ComplianceTemplateModel> WithNewFieldAsync(int templateId, string label)
    {
        var model = await GetAsync(templateId);
        model.Fields.Add(NewField(new SeedField(label, FieldFrequencyUnit.Month, 3)));
        return model;
    }

    private async Task<int> DraftRowCountAsync(int templateId, bool live)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplateDrafts.CountAsync(x => x.ControlTemplateId == templateId &&
                                                              (x.WorkflowState != Removed) == live);
    }

    [Test]
    public async Task Update_WithoutLiveLink_SavesStraightToTheForm()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Closed);

        var model = await WithNewFieldAsync(water, "Tryk");
        var saved = await TemplatesAsync(x => x.UpdateAsync(water, model));

        Assert.That(saved.Success, Is.True, saved.Message);
        var fields = (await GetAsync(water)).Fields;
        Assert.That(fields.Select(x => x.Texts.Single(t => t.LanguageId == DanishLanguageId).Label),
            Is.EqualTo(new[] { "Vandmåler aflæst", "Tryk" }));
        Assert.That(await DraftRowCountAsync(water, live: true) + await DraftRowCountAsync(water, live: false), Is.Zero);
    }

    [Test]
    public async Task Update_WithLiveLink_Answers409_FormUnchanged()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var before = await WorkerFormAsync(water);
        var model = await WithNewFieldAsync(water, "Tryk");

        Assert.That(await StatusOfAsync(() => TemplatesAsync(x => x.UpdateAsync(water, model))), Is.EqualTo(409));

        Assert.That(await WorkerFormAsync(water), Is.EqualTo(before));
        Assert.That(await LiveFieldCountAsync(water), Is.EqualTo(1));
        Assert.That(await DraftRowCountAsync(water, live: true), Is.Zero, "writes no draft either");
    }

    [Test]
    public async Task SaveDraft_ThenGet_ReturnsDraft_FormUnchanged_WorkersSeeOldFields()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var before = await WorkerFormAsync(water);
        Assert.That((await DraftsAsync(x => x.GetDraftAsync(water))).Model, Is.Null, "no draft yet");

        var draft = await WithNewFieldAsync(water, "Tryk");
        var saved = await DraftsAsync(x => x.SaveDraftAsync(water, draft));
        Assert.That(saved.Success, Is.True, saved.Message);
        // Saved twice: still one row.
        draft.Fields[1].Texts[0].Label = "Tryk (bar)";
        saved = await DraftsAsync(x => x.SaveDraftAsync(water, draft));
        Assert.That(saved.Success, Is.True, saved.Message);

        var read = (await DraftsAsync(x => x.GetDraftAsync(water))).Model;
        Assert.Multiple(async () =>
        {
            Assert.That(read, Is.Not.Null);
            Assert.That(read!.Id, Is.EqualTo(water));
            Assert.That(read.Fields.Select(x => x.Texts.Single(t => t.LanguageId == DanishLanguageId).Label),
                Is.EqualTo(new[] { "Vandmåler aflæst", "Tryk (bar)" }));
            Assert.That(await DraftRowCountAsync(water, live: true), Is.EqualTo(1));
            Assert.That(await WorkerFormAsync(water), Is.EqualTo(before), "workers see the old fields");
            Assert.That(await LiveFieldCountAsync(water), Is.EqualTo(1), "the editor's saved template is unchanged");
        });
    }

    [Test]
    public async Task Publish_RunsPart2SavePath_WritesFieldVersions_RemovesDraft()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var draft = await WithNewFieldAsync(water, "Tryk");
        draft.Fields[0].Texts[0].Label = "Vandmåler aflæst (m³)";
        var saved = await DraftsAsync(x => x.SaveDraftAsync(water, draft));
        Assert.That(saved.Success, Is.True, saved.Message);
        var before = await WorkerFormAsync(water);
        var firstFieldId = (await GetAsync(water)).Fields[0].FieldId!.Value;
        var labelVersionsBefore = await MicrotingDbContext!.FieldTranslationVersions.AsNoTracking()
            .CountAsync(x => x.FieldId == firstFieldId);

        var published = await DraftsAsync(x => x.PublishAsync(water));

        Assert.That(published.Success, Is.True, published.Message);
        var model = await GetAsync(water);
        Assert.Multiple(async () =>
        {
            Assert.That(model.Fields.Select(x => x.Texts.Single(t => t.LanguageId == DanishLanguageId).Label),
                Is.EqualTo(new[] { "Vandmåler aflæst (m³)", "Tryk" }));
            Assert.That(model.Fields[0].FieldId, Is.EqualTo(firstFieldId), "the field keeps its id");
            Assert.That(model.Fields[1].FieldKey, Is.Not.Null, "the new field got its key from part 2's path");
            Assert.That(model.Fields[1].FrequencyUnit, Is.EqualTo(FieldFrequencyUnit.Month));
            Assert.That(await MicrotingDbContext.FieldTranslationVersions.AsNoTracking()
                .CountAsync(x => x.FieldId == firstFieldId), Is.GreaterThan(labelVersionsBefore),
                "the changed label got a version");
            Assert.That(await MicrotingDbContext.FieldVersions.AsNoTracking()
                .CountAsync(x => x.FieldId == model.Fields[1].FieldId), Is.GreaterThan(0), "the new field got a version");
            Assert.That(await WorkerFormAsync(water), Is.Not.EqualTo(before), "workers get the new form");
            Assert.That(await DraftRowCountAsync(water, live: true), Is.Zero, "the draft is gone");
            Assert.That((await DraftsAsync(x => x.GetDraftAsync(water))).Model, Is.Null);
        });

        // A new draft after a publish reuses the row (the template's draft is unique in any state).
        var next = await WithNewFieldAsync(water, "Temperatur");
        saved = await DraftsAsync(x => x.SaveDraftAsync(water, next));
        Assert.That(saved.Success, Is.True, saved.Message);
        Assert.That(await DraftRowCountAsync(water, live: true), Is.EqualTo(1));
        Assert.That(await DraftRowCountAsync(water, live: false), Is.Zero);
    }

    [Test]
    public async Task Publish_ThatFails_KeepsTheDraft_FormUnchanged()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var draft = await WithNewFieldAsync(water, "Tryk");
        draft.Fields[1].FieldType = "NotAFieldType";
        var saved = await DraftsAsync(x => x.SaveDraftAsync(water, draft));
        Assert.That(saved.Success, Is.True, saved.Message);
        var before = await WorkerFormAsync(water);

        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.PublishAsync(water))), Is.EqualTo(400));

        var kept = (await DraftsAsync(x => x.GetDraftAsync(water))).Model;
        Assert.Multiple(async () =>
        {
            Assert.That(await DraftRowCountAsync(water, live: true), Is.EqualTo(1), "the draft stays");
            Assert.That(kept?.Fields.Select(x => x.FieldType), Is.EqualTo(draft.Fields.Select(x => x.FieldType)),
                "as it was saved");
            Assert.That(await WorkerFormAsync(water), Is.EqualTo(before), "workers keep the old form");
            Assert.That(await LiveFieldCountAsync(water), Is.EqualTo(1));
        });
    }

    [Test]
    public async Task Publish_WithoutDraft_Answers404()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        await LinkAsync(water, ControlState.Running);
        var before = await WorkerFormAsync(water);

        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.PublishAsync(water))), Is.EqualTo(404));
        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.PublishAsync(987654))), Is.EqualTo(404), "no template");
        Assert.That(await WorkerFormAsync(water), Is.EqualTo(before));
    }

    [Test]
    public async Task SaveDraft_Locked_Answers409()
    {
        var water = await TemplateAsync("Vandsystem", new SeedField("Vandmåler aflæst", FieldFrequencyUnit.Month, 1));
        var model = await WithNewFieldAsync(water, "Tryk");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == water)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsLocked, true));
        }

        Assert.That(await StatusOfAsync(() => DraftsAsync(x => x.SaveDraftAsync(water, model))), Is.EqualTo(409));
        Assert.That(await DraftRowCountAsync(water, live: true) + await DraftRowCountAsync(water, live: false), Is.Zero);
    }
}
