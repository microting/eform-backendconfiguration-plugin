#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using BackendConfiguration.Pn.Grpc.Events;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.GrpcServices;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// The compliance template service against a real SDK (Core on the test container) and the real plugin tables,
/// with the real form writer and translation filler. The translator is a fake that answers "[target] source", like
/// the CI translator. Active languages: Danish, English and German.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateServiceTests : TestBaseSetup
{
    private static int _nextMicrotingUid = 830000;

    private Core _core = null!;
    private int _danish;
    private int _english;
    private int _german;

    [SetUp]
    public async Task SetupTenant()
    {
        await ComplianceTemplateTestKit.CleanAsync(BackendConfigurationPnDbContext!);
        _core = await GetCore();
        _danish = (await EnsureLanguage("Dansk", "da", true)).Id;
        _english = (await EnsureLanguage("English", "en-US", true)).Id;
        _german = (await EnsureLanguage("Deutsch", "de-DE", true)).Id;
        await MicrotingDbContext!.Languages
            .Where(x => x.Id != _danish && x.Id != _english && x.Id != _german)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
    }

    private async Task<Language> EnsureLanguage(string name, string code, bool active)
    {
        var language = await MicrotingDbContext!.Languages.FirstOrDefaultAsync(x => x.LanguageCode == code);
        if (language == null)
        {
            language = new Language { Name = name, LanguageCode = code, IsActive = active };
            await MicrotingDbContext.Languages.AddAsync(language);
        }
        else
        {
            language.IsActive = active;
        }

        await MicrotingDbContext.SaveChangesAsync();
        return language;
    }

    /// <summary>The service as a request gets it: its own plugin context.</summary>
    private ComplianceTemplateService Sut()
    {
        var coreHelper = Substitute.For<IEFormCoreService>();
        coreHelper.GetCore().Returns(Task.FromResult(_core));
        var filler = new TemplateTranslationFiller(
            (text, target) => Task.FromResult(new OperationDataResult<string>(true, "", $"[{target}] {text}")),
            NullLogger<TemplateTranslationFiller>.Instance);
        return new ComplianceTemplateService(CreateFreshBackendConfigurationDbContext(), coreHelper,
            new ComplianceFormWriter(), filler);
    }

    private static Task<int> StatusOfAsync(Func<Task> call) => ComplianceTemplateTestKit.StatusOfAsync(call);

    // ------------------------------------------------------------------ arrange helpers

    private async Task<int> CreateAsync(string name = "Vandsystem", int? folderId = null) =>
        (await Sut().CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = name, Type = ControlTemplateType.ScheduledControl, FolderId = folderId
        })).Model;

    private async Task<ComplianceTemplateModel> GetAsync(int id) => (await Sut().GetAsync(id)).Model;

    private async Task SaveAsync(ComplianceTemplateModel model)
    {
        var result = await Sut().UpdateAsync(model.Id, model);
        Assert.That(result.Success, Is.True, result.Message);
    }

    private ComplianceFieldModel NewField(string type, string label, params ComplianceFieldRuleModel[] rules) => new()
    {
        FieldType = type,
        Texts = [new ComplianceFieldTextModel { LanguageId = _danish, Label = label, Description = $"{label} beskrivelse" }],
        Rules = rules.ToList()
    };

    private ComplianceOptionModel Option(string key, string text) => new()
    {
        Key = key, Texts = [new ComplianceOptionTextModel { LanguageId = _danish, Text = text }]
    };

    private static ComplianceFieldRuleModel Rule(FieldRuleCondition condition, string? conditionValue,
        FieldRuleAction action, string? actionValue = null) => new()
    {
        Condition = condition, ConditionValue = conditionValue, Action = action, ActionValue = actionValue
    };

    private ComplianceFieldModel WaterMeter()
    {
        var field = NewField(FieldTypes.Number, "Vandmåler aflæst",
            Rule(FieldRuleCondition.AboveMax, null, FieldRuleAction.RequireComment),
            Rule(FieldRuleCondition.AboveMax, null, FieldRuleAction.CreateFollowUp, "3"));
        field.Required = true;
        field.UnitName = "m³";
        field.MinValue = "0";
        field.MaxValue = "300,5";
        field.DecimalCount = 1;
        field.FrequencyUnit = FieldFrequencyUnit.Month;
        field.FrequencyEvery = 1;
        return field;
    }

    private ComplianceFieldModel Condition()
    {
        var field = NewField(FieldTypes.SingleSelect, "Tilstand",
            Rule(FieldRuleCondition.Equals, "2", FieldRuleAction.RequirePhoto));
        field.Options = [Option("1", "God"), Option("2", "Dårlig")];
        return field;
    }

    private ComplianceFieldModel Nipples()
    {
        var field = NewField(FieldTypes.CheckBox, "Drikkenipler virker",
            Rule(FieldRuleCondition.Equals, "unchecked", FieldRuleAction.SendReminder, "7"));
        field.FrequencyUnit = FieldFrequencyUnit.Week;
        field.FrequencyEvery = 2;
        return field;
    }

    /// <summary>A template with a number, a single select and a checkbox, saved once.</summary>
    private async Task<ComplianceTemplateModel> TemplateWithFieldsAsync(string name = "Vandsystem", int? folderId = null)
    {
        var model = await GetAsync(await CreateAsync(name, folderId));
        model.Fields = [WaterMeter(), Condition(), Nipples()];
        await SaveAsync(model);
        return await GetAsync(model.Id);
    }

    private async Task<ControlFolder> FolderAsync(string name, bool locked = false)
    {
        var folder = new ControlFolder { Name = name, SortOrder = 1024, IsLocked = locked };
        await folder.Create(BackendConfigurationPnDbContext!);
        return folder;
    }

    private async Task LockAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTemplates.Where(x => x.Id == templateId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsLocked, true));
    }

    private async Task<ControlTemplate> RowAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.AsNoTracking().SingleAsync(x => x.Id == templateId);
    }

    private async Task<string?> FieldTextAsync(int fieldId, int languageId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return await sdk.FieldTranslations.AsNoTracking()
            .Where(x => x.FieldId == fieldId && x.LanguageId == languageId && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => x.Text).SingleAsync();
    }

    // ------------------------------------------------------------------ create

    [Test]
    public async Task Create_MakesHiddenParentAndOneChild_AndOneControlTemplateRow()
    {
        var folder = await FolderAsync("Egne");
        var id = await CreateAsync("Ugetjek stald", folder.Id);

        var row = await RowAsync(id);
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var parent = await sdk.CheckLists.AsNoTracking().SingleAsync(x => x.Id == row.CheckListId);
        var pages = await sdk.CheckLists.AsNoTracking().Where(x => x.ParentId == parent.Id).ToListAsync();
        var names = await sdk.CheckListTranslations.AsNoTracking().Where(x => x.CheckListId == parent.Id)
            .ToDictionaryAsync(x => x.LanguageId, x => x.Text);

        Assert.Multiple(async () =>
        {
            Assert.That(await BackendConfigurationPnDbContext!.ControlTemplates.CountAsync(), Is.EqualTo(1));
            Assert.That(row.Type, Is.EqualTo(ControlTemplateType.ScheduledControl));
            Assert.That(row.ControlFolderId, Is.EqualTo(folder.Id));
            Assert.That(row.IsLocked, Is.False);
            Assert.That(row.CheckListId, Is.Not.EqualTo(0));
            Assert.That((parent.IsHidden, parent.IsLocked, parent.IsEditable, parent.ParentId), Is.EqualTo((true, false, true, (int?)null)));
            Assert.That(pages, Has.Count.EqualTo(1));
            Assert.That(pages[0].IsHidden, Is.True);
            Assert.That(names[_danish], Is.EqualTo("Ugetjek stald"));
            Assert.That(names[_english], Is.EqualTo("[en-US] Ugetjek stald"), "translated on create");
            Assert.That(names[_german], Is.EqualTo("[de-DE] Ugetjek stald"));
            Assert.That(await sdk.CheckListTranslations.CountAsync(x => x.CheckListId == pages[0].Id), Is.EqualTo(3),
                "the page has a row per language too");
        });
    }

    [TestCase(ControlTemplateType.Logbook)]
    [TestCase(ControlTemplateType.BoardTask)]
    public async Task Create_TypeOtherThanScheduledControl_Refused(ControlTemplateType type)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var forms = await sdk.CheckLists.CountAsync();

        Assert.That(await StatusOfAsync(() => Sut().CreateAsync(new ComplianceTemplateCreateModel { Name = "Logbog", Type = type })),
            Is.EqualTo(400));
        Assert.That(await BackendConfigurationPnDbContext!.ControlTemplates.CountAsync(), Is.EqualTo(0));
        Assert.That(await sdk.CheckLists.CountAsync(), Is.EqualTo(forms), "no form created");
    }

    [Test]
    public async Task Create_IntoLockedFolder_Refused()
    {
        var locked = await FolderAsync("Miljøtilsyn", locked: true);

        Assert.That(await StatusOfAsync(() => CreateAsync("Egen", locked.Id)), Is.EqualTo(409));
        Assert.That(await BackendConfigurationPnDbContext!.ControlTemplates.CountAsync(), Is.EqualTo(0));
    }

    // ------------------------------------------------------------------ get and update

    [Test]
    public async Task Get_ReturnsTextsPerLanguage_FieldsWithFrequencyUnitLimitsOptionsAndRules()
    {
        var model = await TemplateWithFieldsAsync();

        Assert.That(model.Texts.Select(x => (x.LanguageId, x.Name)), Is.EquivalentTo(new[]
        {
            (_danish, "Vandsystem"), (_english, "[en-US] Vandsystem"), (_german, "[de-DE] Vandsystem")
        }));
        Assert.That(model.Fields.Select(x => x.FieldType),
            Is.EqualTo(new[] { FieldTypes.Number, FieldTypes.SingleSelect, FieldTypes.CheckBox }));
        Assert.That(model.Fields.Select(x => x.DisplayIndex), Is.EqualTo(new[] { 0, 1, 2 }));

        var meter = model.Fields[0];
        Assert.Multiple(() =>
        {
            Assert.That(meter.FieldId, Is.Not.Null);
            Assert.That(meter.FieldKey, Has.Length.EqualTo(32), "a GUID in N format");
            Assert.That(meter.Required, Is.True);
            Assert.That((meter.UnitName, meter.MinValue, meter.MaxValue, meter.DecimalCount),
                Is.EqualTo(("m³", "0", "300.5", (int?)1)), "the comma is stored as a point");
            Assert.That((meter.FrequencyUnit, meter.FrequencyEvery), Is.EqualTo(((FieldFrequencyUnit?)FieldFrequencyUnit.Month, (int?)1)));
            Assert.That(meter.Texts.Single(x => x.LanguageId == _danish).Label, Is.EqualTo("Vandmåler aflæst"));
            Assert.That(meter.Texts.Single(x => x.LanguageId == _english).Label, Is.EqualTo("[en-US] Vandmåler aflæst"));
            Assert.That(meter.Texts.Single(x => x.LanguageId == _german).Description,
                Is.EqualTo("[de-DE] Vandmåler aflæst beskrivelse"));
            Assert.That(meter.Rules.Select(x => (x.Condition, x.Action, x.ActionValue)), Is.EqualTo(new[]
            {
                (FieldRuleCondition.AboveMax, FieldRuleAction.RequireComment, (string?)null),
                (FieldRuleCondition.AboveMax, FieldRuleAction.CreateFollowUp, "3")
            }));
            Assert.That(meter.Retired, Is.False);
        });

        var condition = model.Fields[1];
        Assert.Multiple(() =>
        {
            Assert.That(condition.Options.Select(x => x.Key), Is.EqualTo(new[] { "1", "2" }));
            Assert.That(condition.Options[1].Texts.Single(x => x.LanguageId == _english).Text, Is.EqualTo("[en-US] Dårlig"));
            Assert.That(condition.Options.All(x => x.FieldOptionId != null), Is.True);
            Assert.That(condition.Rules.Single().ConditionValue, Is.EqualTo("2"));
            Assert.That((condition.UnitName, condition.MinValue), Is.EqualTo(((string?)null, (string?)null)), "Number only");
            Assert.That(condition.FrequencyUnit, Is.Null, "Altid");
        });
        Assert.That((model.Fields[2].FrequencyUnit, model.Fields[2].FrequencyEvery),
            Is.EqualTo(((FieldFrequencyUnit?)FieldFrequencyUnit.Week, (int?)2)));
    }

    [Test]
    public async Task Update_WritesFieldVersions_AndRules()
    {
        var model = await TemplateWithFieldsAsync();
        var meterId = model.Fields[0].FieldId!.Value;
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var versionsAfterCreate = await sdk.FieldVersions.CountAsync(x => x.FieldId == meterId);

        await SaveAsync(model);
        Assert.That(await sdk.FieldVersions.CountAsync(x => x.FieldId == meterId), Is.EqualTo(versionsAfterCreate),
            "a save without changes writes no version");

        model.Fields[0].FrequencyEvery = 3;
        model.Fields[0].Rules = [Rule(FieldRuleCondition.BelowMin, null, FieldRuleAction.RequirePhoto)];
        await SaveAsync(model);

        var last = await sdk.FieldVersions.AsNoTracking().Where(x => x.FieldId == meterId).OrderByDescending(x => x.Id)
            .FirstAsync();
        Assert.That((last.FrequencyUnit, last.FrequencyEvery), Is.EqualTo(((FieldFrequencyUnit?)FieldFrequencyUnit.Month, (int?)3)));
        Assert.That((last.UnitName, last.MaxValue), Is.EqualTo(("m³", "300.5")));

        await using var db = CreateFreshBackendConfigurationDbContext();
        var rules = await db.FieldRules.AsNoTracking().Where(x => x.FieldId == meterId).OrderBy(x => x.Id).ToListAsync();
        Assert.That(rules.Where(x => x.WorkflowState != Constants.WorkflowStates.Removed)
                .Select(x => (x.Condition, x.Action, x.ActionValue, x.DisplayIndex)),
            Is.EqualTo(new[] { (FieldRuleCondition.BelowMin, FieldRuleAction.RequirePhoto, (string?)null, 0) }));
        Assert.That(rules.Count(x => x.WorkflowState == Constants.WorkflowStates.Removed), Is.EqualTo(1),
            "the surplus rule is soft-deleted");
        var ruleIds = rules.Select(x => x.Id).ToList();
        Assert.That(await db.FieldRuleVersions.Where(x => ruleIds.Contains(x.FieldRuleId))
            .Select(x => x.Condition).ToListAsync(), Does.Contain(FieldRuleCondition.BelowMin), "rules are versioned");
    }

    [Test]
    public async Task Update_RefusesInvalidInput_WithNothingWritten()
    {
        var model = await TemplateWithFieldsAsync();
        model.Fields[0].MinValue = "400";
        model.Texts.Single(x => x.LanguageId == _danish).Name = "Nyt navn";

        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(model.Id, model)), Is.EqualTo(400));
        Assert.That((await GetAsync(model.Id)).Texts.Single(x => x.LanguageId == _danish).Name, Is.EqualTo("Vandsystem"));

        var signature = await GetAsync(model.Id);
        signature.Fields.Add(NewField(FieldTypes.FieldGroup, "Underskrift"));
        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(signature.Id, signature)), Is.EqualTo(400));
        Assert.That((await GetAsync(model.Id)).Fields, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task Update_FieldTypeChangeUnderTheSameKey_Answers400_NothingWritten()
    {
        var model = await TemplateWithFieldsAsync();
        var nipplesId = model.Fields[2].FieldId!.Value;
        var key = model.Fields[2].FieldKey;
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var fieldVersions = await sdk.FieldVersions.CountAsync(x => x.FieldId == nipplesId);
        var typeId = await sdk.Fields.Where(x => x.Id == nipplesId).Select(x => x.FieldTypeId).SingleAsync();

        model.Fields[2].FieldType = FieldTypes.Text;
        model.Fields[2].Rules = [];
        model.Texts.Single(x => x.LanguageId == _danish).Name = "Omdøbt";

        var refusal = await Assert.ThrowsAsync<ComplianceRequestException>(() => Sut().UpdateAsync(model.Id, model));
        Assert.That(refusal!.StatusCode, Is.EqualTo(400));
        Assert.That(refusal.ErrorKeys, Is.EqualTo(new[] { ComplianceTemplateErrors.FieldTypeChanged }));

        Assert.That(await sdk.Fields.Where(x => x.Id == nipplesId).Select(x => x.FieldTypeId).SingleAsync(), Is.EqualTo(typeId));
        Assert.That(await sdk.FieldVersions.CountAsync(x => x.FieldId == nipplesId), Is.EqualTo(fieldVersions));
        var stored = await GetAsync(model.Id);
        Assert.That(stored.Texts.Single(x => x.LanguageId == _danish).Name, Is.EqualTo("Vandsystem"), "nothing written");
        Assert.That((stored.Fields[2].FieldType, stored.Fields[2].FieldKey), Is.EqualTo((FieldTypes.CheckBox, key)));

        // The way to change a type: remove the field and add a new one, which gets a fresh key.
        stored.Fields.RemoveAt(2);
        stored.Fields.Add(NewField(FieldTypes.Text, "Drikkenipler virker"));
        await SaveAsync(stored);
        var saved = await GetAsync(model.Id);
        Assert.That(saved.Fields[2].FieldType, Is.EqualTo(FieldTypes.Text));
        Assert.That(saved.Fields[2].FieldKey, Is.Not.EqualTo(key));
        Assert.That(saved.Fields[2].FieldId, Is.Not.EqualTo(nipplesId));
    }

    [Test]
    public async Task Update_NonDanishText_WritesMarker_AndFillerSkipsIt()
    {
        var model = await TemplateWithFieldsAsync();
        var meter = model.Fields[0];
        var meterId = meter.FieldId!.Value;
        meter.Texts.Single(x => x.LanguageId == _english).Label = "Water meter read";
        meter.Texts.Single(x => x.LanguageId == _danish).Label = "Vandmåler aflæst kl. 8";
        await SaveAsync(model);

        await using var db = CreateFreshBackendConfigurationDbContext();
        var markers = await db.ControlTranslationEdits.AsNoTracking()
            .Where(x => x.ControlTemplateId == model.Id && x.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(x => new { x.LanguageId, x.TextKind, x.SubjectId }).ToListAsync();
        Assert.That(markers, Is.EquivalentTo(new[] { new { LanguageId = _english, TextKind = ControlTextKind.FieldLabel, SubjectId = meterId } }),
            "only the hand-edited English label is marked");
        Assert.That(await FieldTextAsync(meterId, _english), Is.EqualTo("Water meter read"), "the filler skipped it");
        Assert.That(await FieldTextAsync(meterId, _german), Is.EqualTo("[de-DE] Vandmåler aflæst kl. 8"),
            "the changed Danish label is translated where not marked");

        // A later Danish change does not overwrite the marked text either.
        model = await GetAsync(model.Id);
        model.Fields[0].Texts.Single(x => x.LanguageId == _danish).Label = "Vandmåler";
        await SaveAsync(model);
        Assert.That(await FieldTextAsync(meterId, _english), Is.EqualTo("Water meter read"));
        Assert.That(await FieldTextAsync(meterId, _german), Is.EqualTo("[de-DE] Vandmåler"));
    }

    [Test]
    public async Task Update_NewFieldAndOption_GetFreshKeys_AndEveryLanguage()
    {
        var model = await TemplateWithFieldsAsync();
        model.Fields[1].Options.Add(new ComplianceOptionModel
        {
            Texts = [new ComplianceOptionTextModel { LanguageId = _danish, Text = "Middel" }]
        });
        model.Fields.Add(NewField(FieldTypes.Comment, "Bemærkninger"));
        await SaveAsync(model);

        var saved = await GetAsync(model.Id);
        Assert.That(saved.Fields[1].Options.Select(x => x.Key), Is.EqualTo(new[] { "1", "2", "3" }));
        Assert.That(saved.Fields[3].FieldKey, Has.Length.EqualTo(32));
        Assert.That(saved.Fields.Select(x => x.FieldKey).Distinct().Count(), Is.EqualTo(4));
        Assert.That(saved.Fields[3].Texts.Select(x => x.LanguageId), Is.EquivalentTo(new[] { _danish, _english, _german }));
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.That(await db.ControlTemplateFields.CountAsync(x => x.ControlTemplateId == model.Id), Is.EqualTo(4));
    }

    [Test]
    public async Task Update_RemovedField_IsSoftDeleted()
    {
        var model = await TemplateWithFieldsAsync();
        var removedId = model.Fields[1].FieldId!.Value;
        model.Fields.RemoveAt(1);
        await SaveAsync(model);

        await using var sdk = _core.DbContextHelper.GetDbContext();
        var field = await sdk.Fields.AsNoTracking().SingleAsync(x => x.Id == removedId);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var key = await db.ControlTemplateFields.AsNoTracking().SingleAsync(x => x.FieldId == removedId);
        Assert.Multiple(async () =>
        {
            Assert.That(field.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed), "soft: the row stays");
            Assert.That(await sdk.FieldTranslations.Where(x => x.FieldId == removedId)
                .AllAsync(x => x.WorkflowState == Constants.WorkflowStates.Removed), Is.True);
            Assert.That(await sdk.FieldOptions.Where(x => x.FieldId == removedId)
                .AllAsync(x => x.WorkflowState == Constants.WorkflowStates.Removed), Is.True);
            Assert.That(key.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
            Assert.That(await db.FieldRules.AnyAsync(x => x.FieldId == removedId && x.WorkflowState != Constants.WorkflowStates.Removed),
                Is.False);
            Assert.That((await GetAsync(model.Id)).Fields.Select(x => x.FieldId), Does.Not.Contain(removedId));
        });
    }

    [Test]
    public async Task Update_Locked_Answers409_NothingWritten()
    {
        var model = await TemplateWithFieldsAsync();
        await LockAsync(model.Id);
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var textVersions = await sdk.CheckListTranslationVersions.CountAsync();
        var fieldVersions = await sdk.FieldVersions.CountAsync();
        var rowVersion = (await RowAsync(model.Id)).Version;

        model.Texts.Single(x => x.LanguageId == _danish).Name = "Omdøbt";
        model.Fields[0].FrequencyEvery = 6;

        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(model.Id, model)), Is.EqualTo(409));
        Assert.That(await sdk.CheckListTranslationVersions.CountAsync(), Is.EqualTo(textVersions));
        Assert.That(await sdk.FieldVersions.CountAsync(), Is.EqualTo(fieldVersions));
        Assert.That((await RowAsync(model.Id)).Version, Is.EqualTo(rowVersion));
        Assert.That((await GetAsync(model.Id)).Texts.Single(x => x.LanguageId == _danish).Name, Is.EqualTo("Vandsystem"));
    }

    [Test]
    public async Task Update_MovingLocked_Answers409()
    {
        var folder = await FolderAsync("Egne");
        var model = await TemplateWithFieldsAsync();
        await LockAsync(model.Id);
        model.FolderId = folder.Id;

        Assert.That(await StatusOfAsync(() => Sut().UpdateAsync(model.Id, model)), Is.EqualTo(409));
        Assert.That((await RowAsync(model.Id)).ControlFolderId, Is.Null);
    }

    // ------------------------------------------------------------------ copy and delete

    [Test]
    public async Task Copy_HasFreshKeys_SourceFieldKey_SourceTemplateId_AndIsEditable()
    {
        var source = await TemplateWithFieldsAsync();
        source.Fields[0].Texts.Single(x => x.LanguageId == _english).Label = "Water meter read";
        await SaveAsync(source);
        source = await GetAsync(source.Id);
        await LockAsync(source.Id);
        var own = await FolderAsync("Egne");

        var copyId = (await Sut().CopyAsync(source.Id, new ComplianceTemplateCopyModel { FolderId = own.Id })).Model;

        var copyRow = await RowAsync(copyId);
        var copy = await GetAsync(copyId);
        var sourceRow = await RowAsync(source.Id);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var keys = await db.ControlTemplateFields.AsNoTracking().Where(x => x.ControlTemplateId == copyId).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(copyRow.CheckListId, Is.Not.EqualTo(sourceRow.CheckListId), "a new form");
            Assert.That(copyRow.SourceTemplateId, Is.EqualTo(source.Id));
            Assert.That(copyRow.IsLocked, Is.False);
            Assert.That(copyRow.ControlFolderId, Is.EqualTo(own.Id));
            Assert.That(copy.Fields.Select(x => x.FieldKey), Is.All.Not.AnyOf(source.Fields.Select(x => x.FieldKey).ToArray()));
            Assert.That(keys.OrderBy(x => x.Id).Select(x => x.SourceFieldKey), Is.EqualTo(source.Fields.Select(x => x.FieldKey)));
            Assert.That(copy.Fields.Select(x => x.FieldId), Is.All.Not.AnyOf(source.Fields.Select(x => (object?)x.FieldId).ToArray()));
            Assert.That(copy.Texts.Select(x => (x.LanguageId, x.Name)), Is.EquivalentTo(source.Texts.Select(x => (x.LanguageId, x.Name))));
            Assert.That(copy.Fields[0].Texts.Single(x => x.LanguageId == _english).Label, Is.EqualTo("Water meter read"));
            Assert.That(copy.Fields[0].Rules.Select(x => (x.Condition, x.Action, x.ActionValue)),
                Is.EqualTo(source.Fields[0].Rules.Select(x => (x.Condition, x.Action, x.ActionValue))));
            Assert.That(copy.Fields[1].Options.Select(x => x.Key), Is.EqualTo(new[] { "1", "2" }));
            Assert.That((copy.Fields[0].UnitName, copy.Fields[0].MaxValue, copy.Fields[0].FrequencyUnit),
                Is.EqualTo(("m³", "300.5", (FieldFrequencyUnit?)FieldFrequencyUnit.Month)));
        });
        Assert.That(await db.ControlTranslationEdits.CountAsync(x => x.ControlTemplateId == copyId &&
                x.TextKind == ControlTextKind.FieldLabel && x.LanguageId == _english && x.SubjectId == copy.Fields[0].FieldId),
            Is.EqualTo(1), "the hand-edited text stays marked in the copy");

        // The copy is editable.
        copy.Texts.Single(x => x.LanguageId == _danish).Name = "Vandsystem (egen)";
        await SaveAsync(copy);
        Assert.That((await GetAsync(copyId)).Texts.Single(x => x.LanguageId == _danish).Name, Is.EqualTo("Vandsystem (egen)"));
    }

    [Test]
    public async Task Copy_IntoLockedFolder_Refused()
    {
        var source = await TemplateWithFieldsAsync();
        var locked = await FolderAsync("Kontrolplan", locked: true);

        Assert.That(await StatusOfAsync(() => Sut().CopyAsync(source.Id, new ComplianceTemplateCopyModel { FolderId = locked.Id })),
            Is.EqualTo(409));
        Assert.That(await BackendConfigurationPnDbContext!.ControlTemplates.CountAsync(), Is.EqualTo(1));
    }

    [Test]
    public async Task Delete_IsSoft_ForRowAndForm()
    {
        var model = await TemplateWithFieldsAsync();
        var row = await RowAsync(model.Id);

        Assert.That((await Sut().DeleteAsync(model.Id)).Success, Is.True);

        await using var sdk = _core.DbContextHelper.GetDbContext();
        Assert.That((await RowAsync(model.Id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Removed));
        Assert.That(await sdk.CheckLists.Where(x => x.Id == row.CheckListId || x.ParentId == row.CheckListId)
            .Select(x => x.WorkflowState).ToListAsync(), Is.EqualTo(new[] { Constants.WorkflowStates.Removed, Constants.WorkflowStates.Removed }));
        Assert.That(await StatusOfAsync(() => Sut().GetAsync(model.Id)), Is.EqualTo(404));
        Assert.That((await Sut().ListAsync(new ComplianceTemplateListRequest())).Model, Is.Empty);
    }

    [Test]
    public async Task Delete_Locked_Answers409()
    {
        var model = await TemplateWithFieldsAsync();
        await LockAsync(model.Id);

        Assert.That(await StatusOfAsync(() => Sut().DeleteAsync(model.Id)), Is.EqualTo(409));
        Assert.That((await RowAsync(model.Id)).WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
    }

    // ------------------------------------------------------------------ list

    [Test]
    public async Task List_FiltersByFolderTypeAndSearch_AndLeavesOutCheckListIdZero()
    {
        var miljo = await FolderAsync("Miljøtilsyn");
        var kontrolplan = new ControlFolder { Name = "Kontrolplan", ParentId = miljo.Id, SortOrder = 1024 };
        await kontrolplan.Create(BackendConfigurationPnDbContext!);
        var water = await TemplateWithFieldsAsync("Vandsystem", kontrolplan.Id);
        var feed = await CreateAsync("Fodersystem", miljo.Id);
        var own = await CreateAsync("Ugetjek stald");
        var removed = await CreateAsync("Slettet");
        await Sut().DeleteAsync(removed);
        await new ControlTemplate { CheckListId = 0, Type = ControlTemplateType.ScheduledControl, ControlFolderId = miljo.Id }
            .Create(BackendConfigurationPnDbContext!);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == own).ExecuteUpdateAsync(s => s.SetProperty(x => x.Type, ControlTemplateType.Logbook));
        }

        async Task<List<ComplianceTemplateListItemModel>> List(int? folderId = null, ControlTemplateType? type = null,
            string? search = null) =>
            (await Sut().ListAsync(new ComplianceTemplateListRequest { FolderId = folderId, Type = type, Search = search })).Model;

        var all = await List();
        Assert.That(all.Select(x => x.Name), Is.EqualTo(new[] { "Fodersystem", "Ugetjek stald", "Vandsystem" }),
            "removed and CheckListId 0 are left out; ordered by name");
        var item = all.Single(x => x.Id == water.Id);
        Assert.Multiple(() =>
        {
            Assert.That(item.FirstFieldLabels, Is.EqualTo(new[] { "Vandmåler aflæst", "Tilstand" }));
            Assert.That(item.FieldCount, Is.EqualTo(3));
            Assert.That((item.FolderId, item.FolderName), Is.EqualTo(((int?)kontrolplan.Id, "Kontrolplan")));
            Assert.That(item.Type, Is.EqualTo(ControlTemplateType.ScheduledControl));
            Assert.That(item.IsLocked, Is.False);
        });
        Assert.That(all.Single(x => x.Id == feed).FieldCount, Is.EqualTo(0));

        Assert.That((await List(folderId: miljo.Id)).Select(x => x.Id), Is.EquivalentTo(new[] { feed, water.Id }),
            "a folder lists its subfolders' templates too");
        Assert.That((await List(folderId: kontrolplan.Id)).Select(x => x.Id), Is.EqualTo(new[] { water.Id }));
        Assert.That((await List(type: ControlTemplateType.Logbook)).Select(x => x.Id), Is.EqualTo(new[] { own }));
        Assert.That((await List(search: "SYSTEM")).Select(x => x.Name), Is.EqualTo(new[] { "Fodersystem", "Vandsystem" }));
        Assert.That(await List(search: "system", type: ControlTemplateType.Logbook), Is.Empty);
    }

    [Test]
    public async Task List_SearchFindsATemplateByADanishFieldLabel_NotByAnotherLanguage()
    {
        var water = await TemplateWithFieldsAsync("Vandsystem");
        await CreateAsync("Fodersystem");

        async Task<List<string>> Search(string search) =>
            (await Sut().ListAsync(new ComplianceTemplateListRequest { Search = search })).Model.Select(x => x.Name).ToList();

        Assert.Multiple(async () =>
        {
            Assert.That(await Search("drikkenipler"), Is.EqualTo(new[] { "Vandsystem" }), "the third field's label");
            Assert.That(await Search("TILSTAND"), Is.EqualTo(new[] { "Vandsystem" }), "case ignored");
            Assert.That(await Search("[en-US]"), Is.Empty, "the translated labels are not searched");
            Assert.That(await Search("system"), Is.EqualTo(new[] { "Fodersystem", "Vandsystem" }), "names still match");
        });
        Assert.That(water.Fields, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task List_WithoutFolder_ListsTemplatesWithNoLiveFolder()
    {
        var egne = await FolderAsync("Egne");
        var gone = await FolderAsync("Slettet");
        var inFolder = await CreateAsync("I mappe", egne.Id);
        var none = await CreateAsync("Uden mappe");
        var orphan = await CreateAsync("Forældreløs", gone.Id);
        await gone.Delete(BackendConfigurationPnDbContext!);

        var list = (await Sut().ListAsync(new ComplianceTemplateListRequest { WithoutFolder = true })).Model;
        Assert.That(list.Select(x => x.Id), Is.EquivalentTo(new[] { none, orphan }));
        Assert.That(list.Single(x => x.Id == orphan).FolderName, Is.Null);
        Assert.That((await Sut().ListAsync(new ComplianceTemplateListRequest { FolderId = egne.Id, WithoutFolder = true }))
            .Model.Select(x => x.Id), Is.EqualTo(new[] { inFolder }), "a folder wins over Uden mappe");
    }

    // ------------------------------------------------------------------ move many

    [Test]
    public async Task Move_PutsEveryTemplateInTheFolder_OrOutOfEveryFolder()
    {
        var egne = await FolderAsync("Egne");
        var first = await CreateAsync("Første");
        var second = await CreateAsync("Anden");
        var already = await CreateAsync("Allerede", egne.Id);

        Assert.That((await Sut().MoveAsync(new ComplianceTemplateMoveModel
        {
            TemplateIds = [first, second, already, first], FolderId = egne.Id
        })).Success, Is.True);
        Assert.Multiple(async () =>
        {
            Assert.That((await RowAsync(first)).ControlFolderId, Is.EqualTo(egne.Id));
            Assert.That((await RowAsync(second)).ControlFolderId, Is.EqualTo(egne.Id));
            Assert.That((await RowAsync(already)).Version, Is.EqualTo(2), "already there: no new version");
        });

        await Sut().MoveAsync(new ComplianceTemplateMoveModel { TemplateIds = [first], FolderId = null });
        Assert.That((await RowAsync(first)).ControlFolderId, Is.Null);
    }

    [Test]
    public async Task Move_ALockedTemplateOrTarget_AMissingTemplate_OrNone_IsRefused_NothingWritten()
    {
        var egne = await FolderAsync("Egne");
        var lockedFolder = await FolderAsync("Miljøtilsyn", locked: true);
        var own = await CreateAsync("Egen");
        var locked = await CreateAsync("Låst");
        await LockAsync(locked);
        var before = (await RowAsync(own)).Version;

        Assert.Multiple(async () =>
        {
            Assert.That(await StatusOfAsync(() => Sut().MoveAsync(new ComplianceTemplateMoveModel
                { TemplateIds = [own, locked], FolderId = egne.Id })), Is.EqualTo(409), "a locked template");
            Assert.That(await StatusOfAsync(() => Sut().MoveAsync(new ComplianceTemplateMoveModel
                { TemplateIds = [own], FolderId = lockedFolder.Id })), Is.EqualTo(409), "a locked folder");
            Assert.That(await StatusOfAsync(() => Sut().MoveAsync(new ComplianceTemplateMoveModel
                { TemplateIds = [own, 987654], FolderId = egne.Id })), Is.EqualTo(404), "a missing template");
            Assert.That(await StatusOfAsync(() => Sut().MoveAsync(new ComplianceTemplateMoveModel
                { TemplateIds = [own], FolderId = 987654 })), Is.EqualTo(404), "a missing folder");
            Assert.That(await StatusOfAsync(() => Sut().MoveAsync(new ComplianceTemplateMoveModel
                { TemplateIds = [], FolderId = egne.Id })), Is.EqualTo(400), "nothing chosen");
        });

        var stored = await RowAsync(own);
        Assert.That((stored.ControlFolderId, stored.Version), Is.EqualTo(((int?)null, before)), "nothing written");
    }

    // ------------------------------------------------------------------ preview

    [Test]
    public async Task Preview_EqualsEventsGrpcFields_ForACaseOfTheSameSavedForm()
    {
        var model = await GetAsync(await CreateAsync("Alle felttyper"));
        var multi = NewField(FieldTypes.MultiSelect, "Fejl fundet");
        multi.Options = [Option("1", "Lækage"), Option("2", "Tilstopning")];
        model.Fields =
        [
            NewField(FieldTypes.Text, "Note"), WaterMeter(), Nipples(), Condition(), multi,
            NewField(FieldTypes.Date, "Dato"), NewField(FieldTypes.Comment, "Kommentar"), NewField(FieldTypes.Picture, "Foto")
        ];
        await SaveAsync(model);

        var danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.Id == _danish);
        var preview = (await Sut().PreviewAsync(model.Id, _danish)).Model;

        var site = new Site { Name = "Mads", MicrotingUid = Interlocked.Increment(ref _nextMicrotingUid), LanguageId = _danish };
        await site.Create(MicrotingDbContext);
        var formId = (await RowAsync(model.Id)).CheckListId;
        var main = await _core.ReadeForm(formId, danish);
        var caseId = await _core.CaseCreateLocalOnly(main, "", site.MicrotingUid!.Value, null);
        Assert.That(caseId, Is.Not.Null, "arrange: a case of the saved form");
        var read = await _core.CaseRead(caseId!.Value, danish);
        var app = new List<FormField>();
        foreach (var element in read.ElementList)
        {
            EventsGrpcService.CollectFieldsFromElement(element, app);
        }

        Assert.That(preview, Has.Count.EqualTo(8));
        Assert.That(preview.Select(x => x.Id), Is.EqualTo(app.Select(x => x.Id)), "same fields, same order");
        for (var i = 0; i < app.Count; i++)
        {
            var field = preview[i];
            var expected = app[i];
            Assert.Multiple(() =>
            {
                Assert.That(field.Label, Is.EqualTo(expected.Label), expected.Label);
                Assert.That(field.Description, Is.EqualTo(expected.Description), expected.Label);
                Assert.That(field.FieldType, Is.EqualTo(expected.FieldType), expected.Label);
                Assert.That(field.Required, Is.EqualTo(expected.Required), expected.Label);
                Assert.That(field.Options, Is.EqualTo(expected.Options), expected.Label);
            });
        }

        var meter = preview.Single(x => x.FieldType == FieldTypes.Number);
        Assert.That(meter.DisplayLabel, Is.EqualTo("Vandmåler aflæst (m³)"));
        Assert.That((meter.MinValue, meter.MaxValue), Is.EqualTo(("0", "300.5")));
        Assert.That(preview.Select(x => x.FieldType), Is.EqualTo(new[]
        {
            FieldTypes.Text, FieldTypes.Number, FieldTypes.CheckBox, FieldTypes.SingleSelect, FieldTypes.MultiSelect,
            FieldTypes.Date, FieldTypes.Comment, FieldTypes.Picture
        }));
    }

    [Test]
    public async Task Preview_ShowsOnlySavedState()
    {
        var model = await TemplateWithFieldsAsync();
        var before = (await Sut().PreviewAsync(model.Id, _english)).Model;
        Assert.That(before.Select(x => x.Label), Is.EqualTo(new[]
            { "[en-US] Vandmåler aflæst", "[en-US] Tilstand", "[en-US] Drikkenipler virker" }), "in the language asked for");

        // An edit that is not saved is not shown.
        model.Fields.RemoveAt(2);
        model.Fields[0].Texts.Single(x => x.LanguageId == _danish).Label = "Ikke gemt";
        Assert.That((await Sut().PreviewAsync(model.Id, _english)).Model.Select(x => x.Label),
            Is.EqualTo(before.Select(x => x.Label)));

        await SaveAsync(model);
        Assert.That((await Sut().PreviewAsync(model.Id, _danish)).Model.Select(x => x.Label),
            Is.EqualTo(new[] { "Ikke gemt", "Tilstand" }));
        Assert.That(await StatusOfAsync(() => Sut().PreviewAsync(model.Id, 987654)), Is.EqualTo(404));
    }
}
