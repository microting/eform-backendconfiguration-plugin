#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using BackendConfiguration.Pn.Infrastructure.Models.ComplianceControlSets;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceControlSets;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using BackendConfiguration.Pn.Services.ComplianceRollouts;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Roadmap L1 (phase 10a): the template type behind the logbook switch. With the switch on a Logbook can be created,
/// switched to while the template is unused (its frequencies cleared) and copied into ("Kopiér som …"); the type is
/// locked while the template is in a set or behind a live control; a Logbook never sends reminders and is never
/// rolled out. With the switch off every path answers as before. The switch row is seeded in this fixture only.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceTemplateTypeTests : ControlSetsServiceTestBase
{
    [SetUp]
    public async Task LogbooksOn() => await LogbooksAsync(true);

    private async Task LogbooksAsync(bool on)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await AdhocTestKit.SetSettingAsync(db, LogbooksSwitch.SettingName, on ? "true" : null);
    }

    private static async Task<ComplianceRequestException> RefusalAsync(Func<Task> call)
    {
        try
        {
            await call();
        }
        catch (ComplianceRequestException e)
        {
            return e;
        }

        Assert.Fail("expected a refusal");
        return null!;
    }

    private async Task<ControlTemplateType> TypeOfAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.Where(x => x.Id == templateId).Select(x => x.Type).SingleAsync();
    }

    private async Task<int> TemplateCountAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.CountAsync();
    }

    private Task<ComplianceTemplateModel> ReadAsync(int templateId) =>
        TemplatesAsync(async x => (await x.GetAsync(templateId)).Model);

    /// <summary>A monthly number field and a check box that sends a reminder or makes a follow-up when unticked.</summary>
    private async Task<int> RulesTemplateAsync(string name, FieldRuleAction checkBoxAction)
    {
        var id = await TemplateAsync(name, new SeedField("Fælder tjekket", FieldFrequencyUnit.Month, 1));
        var model = await ReadAsync(id);
        model.Fields.Add(new ComplianceFieldModel
        {
            FieldType = FieldTypes.CheckBox,
            Texts = [new ComplianceFieldTextModel { LanguageId = DanishLanguageId, Label = "Spor af skadedyr" }],
            FrequencyUnit = FieldFrequencyUnit.Week,
            FrequencyEvery = 2,
            Rules =
            [
                new ComplianceFieldRuleModel
                {
                    Condition = FieldRuleCondition.Equals, ConditionValue = ComplianceTemplateValidator.CheckBoxChecked,
                    Action = checkBoxAction, ActionValue = "7"
                }
            ]
        });
        var saved = await TemplatesAsync(x => x.UpdateAsync(id, model));
        Assert.That(saved.Success, Is.True, saved.Message);
        return id;
    }

    private async Task<int> InSetAsync(params int[] templateIds)
    {
        var setId = await NewSetAsync($"Sæt {Guid.NewGuid():N}");
        var saved = await SetsAsync(x => x.ReplaceTemplatesAsync(setId, templateIds
            .Select(id => new ControlSetTemplateModel { ControlTemplateId = id, AppliesTo = ControlAppliesTo.Property })
            .ToList()));
        Assert.That(saved.Success, Is.True, saved.Message);
        return setId;
    }

    private async Task<ComplianceTemplateModel> AsLogbookAsync(int templateId)
    {
        var model = await ReadAsync(templateId);
        model.Type = ControlTemplateType.Logbook;
        return model;
    }

    // ------------------------------------------------------------------ switch on

    [Test]
    public async Task Create_Logbook()
    {
        var created = await TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = "Skadedyrslogbog", Type = ControlTemplateType.Logbook
        }));

        Assert.That(created.Success, Is.True, created.Message);
        Assert.That(await TypeOfAsync(created.Model), Is.EqualTo(ControlTemplateType.Logbook));
        Assert.That((await ReadAsync(created.Model)).TypeLocked, Is.False);
    }

    [Test]
    public async Task Create_BoardTask_StillRefused()
    {
        var templates = await TemplateCountAsync();
        var refused = await RefusalAsync(() => TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = "Tavle", Type = ControlTemplateType.BoardTask
        })));

        Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { ComplianceTemplateErrors.TemplateTypeNotCreatable }));
        Assert.That(await TemplateCountAsync(), Is.EqualTo(templates), "nothing written");
    }

    [Test]
    public async Task Switch_ScheduledToLogbook_WhileUnused_FrequenciesCleared()
    {
        var id = await RulesTemplateAsync("Skadedyr", FieldRuleAction.CreateFollowUp);

        var saved = await TemplatesAsync(async x => await x.UpdateAsync(id, await AsLogbookAsync(id)));

        Assert.That(saved.Success, Is.True, saved.Message);
        var read = await ReadAsync(id);
        Assert.Multiple(() =>
        {
            Assert.That(read.Type, Is.EqualTo(ControlTemplateType.Logbook));
            Assert.That(read.Fields, Has.Count.EqualTo(2));
            Assert.That(read.Fields.Select(f => (f.FrequencyUnit, f.FrequencyEvery)),
                Is.All.EqualTo(((FieldFrequencyUnit?)null, (int?)null)), "a Logbook shows every field always");
            Assert.That(read.Fields[1].Rules.Single().Action, Is.EqualTo(FieldRuleAction.CreateFollowUp),
                "the rules are kept");
        });

        var back = await ReadAsync(id);
        back.Type = ControlTemplateType.ScheduledControl;
        var reverted = await TemplatesAsync(x => x.UpdateAsync(id, back));
        Assert.That(reverted.Success, Is.True, "an unused Logbook can go back: " + reverted.Message);
        Assert.That(await TypeOfAsync(id), Is.EqualTo(ControlTemplateType.ScheduledControl));
    }

    [Test]
    public async Task Switch_ToLogbook_WithASendReminderRule_FieldsDoNotFit()
    {
        var id = await RulesTemplateAsync("Påmindelse", FieldRuleAction.SendReminder);

        var refused = await RefusalAsync(() => TemplatesAsync(async x => await x.UpdateAsync(id, await AsLogbookAsync(id))));

        Assert.That((refused.StatusCode, refused.ErrorKeys),
            Is.EqualTo((400, new[] { ComplianceTemplateErrors.FieldsDoNotFit })));
        Assert.That(await TypeOfAsync(id), Is.EqualTo(ControlTemplateType.ScheduledControl));
    }

    [Test]
    public async Task Switch_WhileInASet_TypeLocked_BothWays()
    {
        var id = await TemplateAsync("I et sæt", new SeedField("Felt", FieldFrequencyUnit.Month, 1));
        await InSetAsync(id);
        Assert.That((await ReadAsync(id)).TypeLocked, Is.True);

        var refused = await RefusalAsync(() => TemplatesAsync(async x => await x.UpdateAsync(id, await AsLogbookAsync(id))));

        Assert.That((refused.StatusCode, refused.ErrorKeys),
            Is.EqualTo((409, new[] { ComplianceTemplateErrors.TemplateTypeLocked })));
        Assert.That(await TypeOfAsync(id), Is.EqualTo(ControlTemplateType.ScheduledControl));

        // A Logbook that somehow sits in a set (none can be added) cannot go back either.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Type, ControlTemplateType.Logbook));
        }

        var back = await ReadAsync(id);
        back.Type = ControlTemplateType.ScheduledControl;
        refused = await RefusalAsync(() => TemplatesAsync(x => x.UpdateAsync(id, back)));
        Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { ComplianceTemplateErrors.TemplateTypeLocked }));
    }

    [Test]
    public async Task Switch_WhileALinkIsLive_HasLiveLinkThroughUpdate_TypeLockedThroughDraftPublish()
    {
        var id = await TemplateAsync("Kører", new SeedField("Felt", FieldFrequencyUnit.Month, 1));
        await LinkAsync(id, ControlState.Running);

        var update = await RefusalAsync(() => TemplatesAsync(async x => await x.UpdateAsync(id, await AsLogbookAsync(id))));
        Assert.That((update.StatusCode, update.ErrorKeys),
            Is.EqualTo((409, new[] { ComplianceControlSetErrors.TemplateHasLiveLink })));

        var draft = await DraftsAsync(async x => await x.SaveDraftAsync(id, await AsLogbookAsync(id)));
        Assert.That(draft.Success, Is.True, draft.Message);
        var publish = await RefusalAsync(() => DraftsAsync(x => x.PublishAsync(id)));

        Assert.That((publish.StatusCode, publish.ErrorKeys),
            Is.EqualTo((409, new[] { ComplianceTemplateErrors.TemplateTypeLocked })));
        Assert.That(await TypeOfAsync(id), Is.EqualTo(ControlTemplateType.ScheduledControl));
        Assert.That((await DraftsAsync(x => x.GetDraftAsync(id))).Model, Is.Not.Null, "the draft is kept");
    }

    [Test]
    public async Task Switch_AfterTheLinkIsClosed_Allowed()
    {
        var id = await TemplateAsync("Lukket", new SeedField("Felt", FieldFrequencyUnit.Month, 1));
        await LinkAsync(id, ControlState.Closed);
        Assert.That((await ReadAsync(id)).TypeLocked, Is.False);

        var saved = await TemplatesAsync(async x => await x.UpdateAsync(id, await AsLogbookAsync(id)));

        Assert.That(saved.Success, Is.True, saved.Message);
        Assert.That(await TypeOfAsync(id), Is.EqualTo(ControlTemplateType.Logbook));
    }

    [Test]
    public async Task CopyAsLogbook_FieldsCopiedWithoutFrequency_SourceUntouched()
    {
        var source = await RulesTemplateAsync("Skadedyr kontrol", FieldRuleAction.CreateFollowUp);
        await InSetAsync(source);

        var copied = await TemplatesAsync(x => x.CopyAsync(source,
            new ComplianceTemplateCopyModel { TargetType = ControlTemplateType.Logbook }));

        Assert.That(copied.Success, Is.True, copied.Message);
        var copy = await ReadAsync(copied.Model);
        var original = await ReadAsync(source);
        Assert.Multiple(() =>
        {
            Assert.That(copy.Type, Is.EqualTo(ControlTemplateType.Logbook));
            Assert.That(copy.TypeLocked, Is.False, "the copy is a new, unused template");
            Assert.That(copy.Fields.Select(f => f.Texts.Single(t => t.LanguageId == DanishLanguageId).Label),
                Is.EqualTo(new[] { "Fælder tjekket", "Spor af skadedyr" }));
            Assert.That(copy.Fields.Select(f => f.FrequencyUnit), Is.All.Null);
            Assert.That(copy.Fields[1].Rules.Single().Action, Is.EqualTo(FieldRuleAction.CreateFollowUp));
            Assert.That(original.Type, Is.EqualTo(ControlTemplateType.ScheduledControl));
            Assert.That(original.Fields.Select(f => f.FrequencyUnit),
                Is.EqualTo(new FieldFrequencyUnit?[] { FieldFrequencyUnit.Month, FieldFrequencyUnit.Week }),
                "the original keeps its frequencies");
        });
    }

    [Test]
    public async Task CopyAsLogbook_WithASendReminderRule_Refused_NothingWritten()
    {
        var source = await RulesTemplateAsync("Påmindelse kontrol", FieldRuleAction.SendReminder);
        var templates = await TemplateCountAsync();

        var refused = await RefusalAsync(() => TemplatesAsync(x => x.CopyAsync(source,
            new ComplianceTemplateCopyModel { TargetType = ControlTemplateType.Logbook })));

        Assert.That((refused.StatusCode, refused.ErrorKeys),
            Is.EqualTo((400, new[] { ComplianceTemplateErrors.FieldsDoNotFit })));
        Assert.That(await TemplateCountAsync(), Is.EqualTo(templates));
    }

    [Test]
    public async Task CopyOfALogbook_WithoutTargetType_StaysALogbook()
    {
        var created = await TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = "Logbog", Type = ControlTemplateType.Logbook
        }));

        var copied = await TemplatesAsync(x => x.CopyAsync(created.Model, new ComplianceTemplateCopyModel()));

        Assert.That(copied.Success, Is.True, copied.Message);
        Assert.That(await TypeOfAsync(copied.Model), Is.EqualTo(ControlTemplateType.Logbook));
    }

    [Test]
    public async Task ALogbookInASet_NeverReachesTheDesiredState()
    {
        var kept = await TemplateAsync("Vandsystem", new SeedField("Vandmåler", FieldFrequencyUnit.Month, 1));
        var logbook = await TemplateAsync("Logbog i sæt", new SeedField("Felt", FieldFrequencyUnit.Month, 1));
        var setId = await InSetAsync(kept, logbook);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == logbook)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Type, ControlTemplateType.Logbook));
        }

        var rolloutId = await RolloutAsync(setId);
        await using var read = CreateFreshBackendConfigurationDbContext();
        var rollout = await read.ControlRollouts.SingleAsync(x => x.Id == rolloutId);
        var desired = await RequestAsync((ControlDesiredStateBuilder x) =>
            x.BuildAsync(rollout, PropertyId, CancellationToken.None));

        Assert.That(desired.Select(x => x.ControlTemplateId), Is.EqualTo(new[] { kept }));
    }

    [Test]
    public async Task Status_LogbooksEnabled()
    {
        async Task<bool> LogbooksEnabledAsync()
        {
            await using var db = CreateFreshBackendConfigurationDbContext();
            await using var baseDb = CreateFreshBaseDbContext();
            var status = await new ComplianceModuleSwitchService(db, baseDb, []).GetStatusAsync();
            Assert.That(status.Model.Enabled, Is.True);
            return status.Model.LogbooksEnabled;
        }

        Assert.That(await LogbooksEnabledAsync(), Is.True);
        await LogbooksAsync(false);
        Assert.That(await LogbooksEnabledAsync(), Is.False);
    }

    // ------------------------------------------------------------------ switch off: as before

    [Test]
    public async Task SwitchOff_EveryNewPathAnswersAsBefore()
    {
        await LogbooksAsync(false);
        var id = await TemplateAsync("Uden logbøger", new SeedField("Felt", FieldFrequencyUnit.Month, 1));
        var templates = await TemplateCountAsync();

        var create = await RefusalAsync(() => TemplatesAsync(x => x.CreateAsync(new ComplianceTemplateCreateModel
        {
            Name = "Logbog", Type = ControlTemplateType.Logbook
        })));
        var update = await RefusalAsync(() => TemplatesAsync(async x => await x.UpdateAsync(id, await AsLogbookAsync(id))));
        var copy = await RefusalAsync(() => TemplatesAsync(x => x.CopyAsync(id,
            new ComplianceTemplateCopyModel { TargetType = ControlTemplateType.Logbook })));

        Assert.Multiple(async () =>
        {
            foreach (var (refused, what) in new[] { (create, "create"), (update, "update"), (copy, "copy") })
            {
                Assert.That((refused.StatusCode, refused.ErrorKeys),
                    Is.EqualTo((400, new[] { ComplianceTemplateErrors.TemplateTypeNotCreatable })), what);
            }

            Assert.That(await TemplateCountAsync(), Is.EqualTo(templates), "nothing written");
            Assert.That(await TypeOfAsync(id), Is.EqualTo(ControlTemplateType.ScheduledControl));
            Assert.That((await ReadAsync(id)).TypeLocked, Is.Null, "the read answers as before");
        });

        var plain = await TemplatesAsync(x => x.CopyAsync(id, new ComplianceTemplateCopyModel()));
        Assert.That(plain.Success, Is.True, "a plain copy works as before: " + plain.Message);
        var sameType = await TemplatesAsync(x => x.CopyAsync(id,
            new ComplianceTemplateCopyModel { TargetType = ControlTemplateType.ScheduledControl }));
        Assert.That(sameType.Success, Is.True, sameType.Message);
    }
}
