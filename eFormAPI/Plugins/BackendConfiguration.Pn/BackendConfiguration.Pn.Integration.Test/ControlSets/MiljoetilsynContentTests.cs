#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Diagnostics;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceControlSets.LockedSets;
using BackendConfiguration.Pn.Services.ComplianceMiljoetilsyn;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using BackendConfiguration.Pn.Services.SharedAreas;
using BackendConfiguration.Pn.Services.TailBite;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>The real publishers over the shipped files, with a fake translator ("[target] source").</summary>
internal static class MiljoetilsynContent
{
    internal sealed class FixedCore(Core core) : IEFormCoreService
    {
        public Task<Core> GetCore() => Task.FromResult(core);

        public void LogEvent(string appendText) { }

        public void LogException(string appendText) { }
    }

    internal sealed class Shipped(params LockedTemplateDefinition[] definitions) : ILockedTemplateSource
    {
        public IReadOnlyList<LockedTemplateDefinition> Load() => definitions;
    }

    internal sealed class ShippedSets(params LockedSetDefinition[] definitions) : ILockedSetSource
    {
        public IReadOnlyList<LockedSetDefinition> Load() => definitions;
    }

    internal static LockedTemplatePublisher TemplatePublisher(BackendConfigurationPnDbContext db, Core core,
        ILockedTemplateSource? source = null) =>
        new(db, new FixedCore(core), new ComplianceFormWriter(),
            new TemplateTranslationFiller(
                (text, target) => Task.FromResult(new OperationDataResult<string>(true, "", $"[{target}] {text}")),
                NullLogger<TemplateTranslationFiller>.Instance),
            source ?? new EmbeddedLockedTemplateSource());

    internal static LockedSetPublisher SetPublisher(BackendConfigurationPnDbContext db, ILockedSetSource? source = null) =>
        new(db, source ?? new EmbeddedLockedSetSource());
}

/// <summary>
/// S3: publishing Microting's 16 Miljøtilsyn checklists and the set v2 (plan
/// 2026-12-29-compliance-s3-miljoetilsyn-content.md, section 7): idempotent, the Vandsystem pilot upgraded in place, a
/// later version updated in place, the locked folders, and nothing at all while the module is off.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class MiljoetilsynContentTests : ComplianceModuleTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private static int _nextMicrotingUid = 870000;

    private Core _core = null!;
    private Language _danish = null!;

    [SetUp]
    public async Task CleanTenantSwitchedOn()
    {
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlSetTemplates.ExecuteDeleteAsync();
            await db.ControlSets.ExecuteDeleteAsync();
            await ComplianceTemplateTestKit.CleanAsync(db);
        }

        _core = await GetCore();
        _danish = await EnsureLanguageAsync("Dansk", "da");
        await EnsureLanguageAsync("English", "en-US");
        var on = await CreateService().SetAsync(true);
        Assert.That(on.Success, Is.True, $"arrange: the module is on ({on.Message})");
    }

    private async Task<Language> EnsureLanguageAsync(string name, string code)
    {
        var language = await MicrotingDbContext!.Languages.FirstOrDefaultAsync(x => x.LanguageCode == code);
        if (language == null)
        {
            language = new Language { Name = name, LanguageCode = code, IsActive = true };
            await MicrotingDbContext.Languages.AddAsync(language);
            await MicrotingDbContext.SaveChangesAsync();
        }

        return language;
    }

    private Task<LockedPublishResult> PublishTemplatesAsync(ILockedTemplateSource? source = null) =>
        MiljoetilsynContent.TemplatePublisher(CreatePluginContext(), _core, source).PublishAsync();

    private Task<LockedSetPublishResult> PublishSetsAsync(ILockedSetSource? source = null) =>
        MiljoetilsynContent.SetPublisher(CreatePluginContext(), source).PublishAsync();

    private async Task<int> ParentFormCountAsync()
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return await sdk.CheckLists.CountAsync(x => x.ParentId == null);
    }

    private async Task<(int Templates, int Folders, int SetRows, int Forms)> CountsAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return (await db.ControlTemplates.CountAsync(x => x.WorkflowState != Removed),
            await db.ControlFolders.CountAsync(x => x.WorkflowState != Removed),
            await db.ControlSetTemplates.CountAsync(x => x.WorkflowState != Removed),
            await db.ControlTemplates.Where(x => x.CheckListId > 0).Select(x => x.CheckListId).Distinct().CountAsync());
    }

    private async Task<ControlTemplate> TemplateAsync(string key)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.AsNoTracking().SingleAsync(x => x.SourceKey == key);
    }

    private async Task<Dictionary<string, ControlTemplateField>> KeysAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplateFields.AsNoTracking().Where(x => x.ControlTemplateId == templateId)
            .ToDictionaryAsync(x => x.FieldKey);
    }

    [Test]
    public async Task Publish_Twice_MakesTheContentOnce_AndTheSecondRunWritesNothing()
    {
        var formsBefore = await ParentFormCountAsync();
        var stopwatch = Stopwatch.StartNew();
        var first = await PublishTemplatesAsync();
        TestContext.Out.WriteLine("S3 first publish of the 16 templates: "
                                  + $"{stopwatch.ElapsedMilliseconds} ms (fake translator)");
        var firstSets = await PublishSetsAsync();
        var afterFirst = await CountsAsync();

        var second = await PublishTemplatesAsync();
        var secondSets = await PublishSetsAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(first, Is.EqualTo(new LockedPublishResult(16, 0, 0, 0)));
            Assert.That((firstSets.Created, firstSets.MissingTemplateKeys.Count), Is.EqualTo((1, 0)));
            Assert.That(afterFirst, Is.EqualTo((16, 10, 16, 16)), "templates, folders, set rows, one form each");
            Assert.That(await ParentFormCountAsync(), Is.EqualTo(formsBefore + 16));
            Assert.That(second, Is.EqualTo(new LockedPublishResult(0, 0, 0, 16)), "nothing written");
            Assert.That((secondSets.Created, secondSets.Updated, secondSets.Skipped), Is.EqualTo((0, 0, 1)));
            Assert.That(await CountsAsync(), Is.EqualTo(afterFirst));
        });
    }

    [Test]
    public async Task Publish_TwoConcurrentRuns_MakeEachTemplateOnce()
    {
        var formsBefore = await ParentFormCountAsync();

        await Task.WhenAll(PublishTemplatesAsync(), PublishTemplatesAsync());
        await PublishTemplatesAsync(); // finishes whatever a lost claim left behind
        await Task.WhenAll(PublishSetsAsync(), PublishSetsAsync());

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(await CountsAsync(), Is.EqualTo((16, 10, 16, 16)));
            Assert.That(await db.ControlSets.CountAsync(), Is.EqualTo(1));
            Assert.That(await ParentFormCountAsync(), Is.EqualTo(formsBefore + 16), "one form per template");
            Assert.That(await db.ControlTemplates.Select(x => x.SourceVersion).ToListAsync(), Is.All.Not.Null);
        });
    }

    [Test]
    public async Task TheTenFolders_AreLocked_WithTheParentsAndSortOrdersOfThePlan()
    {
        await PublishTemplatesAsync();

        await using var db = CreateFreshBackendConfigurationDbContext();
        var folders = await db.ControlFolders.AsNoTracking().ToListAsync();
        var keyOf = folders.ToDictionary(x => x.Id, x => x.SourceKey);
        Assert.That(folders.Select(x => (x.SourceKey, x.Name, x.ParentId is { } p ? keyOf[p] : null, x.SortOrder, x.IsLocked)),
            Is.EquivalentTo(new (string?, string, string?, int, bool)[]
            {
                ("miljoetilsyn", "Miljøtilsyn", null, 0, true), ("kontrolplan", "Kontrolplan", "miljoetilsyn", 0, true),
                ("kp-foder-og-vand", "Foder og vand", "kontrolplan", 1, true),
                ("kp-stald-og-inventar", "Stald og inventar", "kontrolplan", 2, true),
                ("gyllebeholdere", "Gyllebeholdere", "miljoetilsyn", 2, true),
                ("miljoeteknologi", "Miljøteknologi", "miljoetilsyn", 3, true),
                ("mt-gylleudslusning", "Gylleudslusning", "miljoeteknologi", 1, true),
                ("mt-gyllekoeling", "Gyllekøling", "miljoeteknologi", 2, true),
                ("mt-forsuring", "Forsuring", "miljoeteknologi", 3, true),
                ("mt-luftrensning", "Luftrensning", "miljoeteknologi", 4, true)
            }));
    }

    [Test]
    public async Task PilotV1_UpgradesInPlace_KeepingFormFieldsAnswersAndSetRow()
    {
        // The pilot as stable shipped it: Vandsystem v1 in Kontrolplan, the set v1 with Vandsystem only.
        var shipped = new EmbeddedLockedTemplateSource().Load().Single(x => x.Key == "vandsystem");
        var v1 = shipped with
        {
            Version = 1,
            FolderPath = [new LockedFolderRef("miljoetilsyn", "Miljøtilsyn"), new LockedFolderRef("kontrolplan", "Kontrolplan")],
            Fields = shipped.Fields.Select(x => x with { En = null }).ToList()
        };
        var setV2 = new EmbeddedLockedSetSource().Load().Single(x => x.Key == "miljoetilsyn");
        var setV1 = setV2 with
        {
            Version = 1, Templates = [new LockedSetEntry("vandsystem", ControlAppliesTo.Property, 1, null, null)]
        };
        await PublishTemplatesAsync(new MiljoetilsynContent.Shipped(v1));
        await PublishSetsAsync(new MiljoetilsynContent.ShippedSets(setV1));
        var before = await TemplateAsync("vandsystem");
        var fieldsBefore = (await KeysAsync(before.Id)).ToDictionary(x => x.Key, x => x.Value.FieldId);
        var caseId = await CompletedCaseAsync(before.CheckListId, fieldsBefore["vandmaaler"], "250");
        var answers = await AnswerRowsAsync(caseId);
        await using var dbBefore = CreateFreshBackendConfigurationDbContext();
        var rowBefore = await dbBefore.ControlSetTemplates.AsNoTracking().SingleAsync();

        var templates = await PublishTemplatesAsync();
        var sets = await PublishSetsAsync();

        var after = await TemplateAsync("vandsystem");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var feedAndWater = await db.ControlFolders.AsNoTracking().SingleAsync(x => x.SourceKey == "kp-foder-og-vand");
        var rows = await db.ControlSetTemplates.AsNoTracking().Where(x => x.WorkflowState != Removed).ToListAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(templates, Is.EqualTo(new LockedPublishResult(15, 1, 0, 0)));
            Assert.That((sets.Updated, sets.MissingTemplateKeys.Count), Is.EqualTo((1, 0)));
            Assert.That((after.Id, after.CheckListId, after.SourceVersion), Is.EqualTo((before.Id, before.CheckListId, (int?)2)));
            Assert.That(after.ControlFolderId, Is.EqualTo(feedAndWater.Id), "moved into Foder og vand");
            Assert.That((await KeysAsync(after.Id)).ToDictionary(x => x.Key, x => x.Value.FieldId), Is.EqualTo(fieldsBefore));
            Assert.That(await AnswerRowsAsync(caseId), Is.EqualTo(answers), "the answers are not touched");
            var kept = rows.Single(x => x.Id == rowBefore.Id);
            Assert.That((kept.ControlTemplateId, kept.SortOrder, kept.AddedInVersion),
                Is.EqualTo((before.Id, 4, rowBefore.AddedInVersion)), "Vandsystem's set row keeps its id, moves to 4");
            Assert.That(rows.Where(x => x.Id != rowBefore.Id).Select(x => x.AddedInVersion).ToList(),
                Has.Count.EqualTo(15).And.All.EqualTo(2), "the 15 new rows are new in v2");
        });
    }

    [Test]
    public async Task ALaterVersionOfATank_UpdatesTheSameFormInPlace()
    {
        await PublishTemplatesAsync();
        var shipped = new EmbeddedLockedTemplateSource().Load();
        var tank = shipped.Single(x => x.Key == "gyllebeholder-aaben");
        var before = await TemplateAsync(tank.Key);
        var keysBefore = await KeysAsync(before.Id);
        await using var sdkBefore = _core.DbContextHelper.GetDbContext();
        var cableVersions = await sdkBefore.FieldVersions.CountAsync(x => x.FieldId == keysBefore["kabler"].FieldId);
        var v2 = tank with
        {
            Version = 2,
            Fields = tank.Fields.Where(x => x.Key != "flydelag-daekning")
                .Select(x => x.Key == "kabler"
                    ? x with { Da = new LockedFieldTexts("Kabler og stik", null), FrequencyEvery = 24 }
                    : x)
                .Append(tank.Fields[0] with { Key = "alarm", Da = new LockedFieldTexts("Alarm testet", null) })
                .ToList()
        };

        var result = await PublishTemplatesAsync(
            new MiljoetilsynContent.Shipped(shipped.Select(x => x.Key == tank.Key ? v2 : x).ToArray()));

        var after = await TemplateAsync(tank.Key);
        var keysAfter = await KeysAsync(after.Id);
        await using var sdk = _core.DbContextHelper.GetDbContext();
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 1, 0, 15)));
            Assert.That((after.Id, after.CheckListId, after.SourceVersion), Is.EqualTo((before.Id, before.CheckListId, (int?)2)));
            Assert.That(keysBefore.Keys.Select(k => keysAfter[k].FieldId), Is.EqualTo(keysBefore.Values.Select(x => x.FieldId)),
                "every key keeps its field");
            Assert.That(keysAfter["flydelag-daekning"].RetiredInVersion, Is.EqualTo(2), "the dropped key is retired");
            Assert.That(keysAfter["alarm"].FieldId, Is.Not.Zero, "the new key has a field");
            Assert.That(await sdk.FieldVersions.CountAsync(x => x.FieldId == keysAfter["kabler"].FieldId),
                Is.GreaterThan(cableVersions), "the changed frequency writes a FieldVersion");
            Assert.That(await sdk.FieldTranslations.Where(x => x.FieldId == keysAfter["kabler"].FieldId &&
                        x.LanguageId == _danish.Id && x.WorkflowState != Removed).Select(x => x.Text).SingleAsync(),
                Is.EqualTo("Kabler og stik"), "the changed label");
            Assert.That(await db.ControlTemplates.CountAsync(x => x.SourceKey == tank.Key), Is.EqualTo(1), "no duplicate");
        });
    }

    [Test]
    public async Task SwitchOff_PublishesNothing()
    {
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True, "arrange: off");
        var formsBefore = await ParentFormCountAsync();

        var templates = await PublishTemplatesAsync();
        var sets = await PublishSetsAsync();

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(templates, Is.EqualTo(new LockedPublishResult(0, 0, 0, 0)));
            Assert.That((sets.Created, sets.Updated, sets.Skipped), Is.EqualTo((0, 0, 0)));
            Assert.That(await db.ControlFolders.CountAsync(), Is.Zero);
            Assert.That(await db.ControlTemplates.CountAsync(), Is.Zero);
            Assert.That(await db.ControlSets.CountAsync(), Is.Zero);
            Assert.That(await ParentFormCountAsync(), Is.EqualTo(formsBefore), "no new CheckLists");
        });
    }

    /// <summary>A completed case of the form with one answer.</summary>
    private async Task<int> CompletedCaseAsync(int formId, int fieldId, string value)
    {
        var site = new Site { Name = "Mads", MicrotingUid = Interlocked.Increment(ref _nextMicrotingUid), LanguageId = _danish.Id };
        await site.Create(MicrotingDbContext!);
        var main = await _core.ReadeForm(formId, _danish);
        var caseId = (await _core.CaseCreateLocalOnly(main, "", site.MicrotingUid!.Value, null))!.Value;
        await using var sdk = _core.DbContextHelper.GetDbContext();
        await sdk.FieldValues.Where(x => x.CaseId == caseId && x.FieldId == fieldId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, value));
        await sdk.Cases.Where(x => x.Id == caseId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, 100).SetProperty(x => x.DoneAt, DateTime.UtcNow));
        return caseId;
    }

    private async Task<string[]> AnswerRowsAsync(int caseId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return await sdk.FieldValues.AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.Id)
            .Select(x => $"{x.Id}:{x.FieldId}:{x.Value}:{x.WorkflowState}:{x.Version}").ToArrayAsync();
    }
}

/// <summary>
/// S3 through E3/E4: with the shipped content published, Miljøtilsyn step 1 shows 8 Kontrolplan and 4 Miljøteknologi
/// elements, and a property with one tank of each type gets each tank's own checklist, all four on the slot of
/// gyllebeholder-aaben.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class MiljoetilsynContentRunTests : ComplianceRolloutRerunTestBase
{
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.AddTransient<ITailBiteAreaGuard, TailBiteAreaGuard>();
        services.AddTransient<ITailBitePropertyLock, TailBitePropertyLock>();
        services.AddTransient<SharedLocationService>();
        MiljoetilsynRegistrations.Add(services);
    }

    /// <summary>
    /// Every set-up publishes: after the first test the template publish writes nothing, and the set is published again
    /// because the base set-up deletes it.
    /// </summary>
    [SetUp]
    public async Task PublishTheContent()
    {
        await SwitchOnAsync();
        var core = await GetCore();
        await MiljoetilsynContent.TemplatePublisher(CreateFreshBackendConfigurationDbContext(), core).PublishAsync();
        var sets = await MiljoetilsynContent.SetPublisher(CreateFreshBackendConfigurationDbContext()).PublishAsync();
        Assert.That(sets.MissingTemplateKeys, Is.Empty, "arrange: every template is published");
    }

    [TearDown]
    public async Task ForgetTheSetup()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlSetupElements.ExecuteDeleteAsync();
    }

    private Task<T> StepsAsync<T>(Func<MiljoetilsynSetupService, Task<T>> call) => RequestAsync(call);

    private async Task<int> PropertyAsync() =>
        await SeedPropertyAsync($"Miljø S3 {Guid.NewGuid():N}"[..24]);

    private async Task<int> TemplateIdAsync(string key)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.Where(x => x.SourceKey == key).Select(x => x.Id).SingleAsync();
    }

    [Test]
    public async Task StepOne_ShowsSevenKontrolplanAndFourMiljoeteknologiElements_WithoutTheGeneralFodersystem()
    {
        var propertyId = await PropertyAsync();

        var setup = await StepsAsync(x => x.GetSetupAsync([propertyId]));

        Assert.That(setup.Success, Is.True, setup.Message);
        Assert.That(setup.Model.Groups.Select(g => (g.Name, g.Elements.Count)),
            Is.EqualTo(new[] { ("Kontrolplan", 7), ("Miljøteknologi", 4) }));
    }

    [Test]
    public async Task Run_EachTankGetsTheChecklistOfItsType_OnTheSlotOfTheOpenTank()
    {
        var propertyId = await PropertyAsync();
        var saved = await StepsAsync(x => x.SaveSetupAsync(new MiljoetilsynSetupSaveModel
        {
            Properties = [new MiljoetilsynPropertySave { PropertyId = propertyId, ElementIds = [] }]
        }));
        Assert.That(saved.Success, Is.True, saved.Message);
        var tanks = new Dictionary<int, string>
        {
            [await TankAsync(propertyId, "Nord", isOpen: true, hasAlarm: false)] = "gyllebeholder-aaben",
            [await TankAsync(propertyId, "Syd", isOpen: true, hasAlarm: true)] = "gyllebeholder-aaben-alarm",
            [await TankAsync(propertyId, "Øst", isOpen: false, hasAlarm: false)] = "gyllebeholder-lukket",
            [await TankAsync(propertyId, "Vest", isOpen: false, hasAlarm: true)] = "gyllebeholder-lukket-alarm"
        };
        var templates = await StepsAsync(x => x.SaveTemplatesAsync(new MiljoetilsynTemplatesSaveModel
        {
            PropertyIds = [propertyId]
        }));
        Assert.That(templates.Success, Is.True, templates.Message);

        var result = await RunAgainAsync(templates.Model, propertyId);

        var slot = await TemplateIdAsync("gyllebeholder-aaben");
        await using var db = CreateFreshBackendConfigurationDbContext();
        var links = await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed).ToListAsync();
        var expected = new List<(int, int, int)>();
        foreach (var (tankId, key) in tanks)
        {
            expected.Add((slot, tankId, await CheckListOfAsync(await TemplateIdAsync(key))));
        }

        Assert.Multiple(() =>
        {
            Assert.That((result.New, result.Failed), Is.EqualTo((4, 0)), string.Join("; ", result.Messages));
            Assert.That(links.Select(x => (x.ControlTemplateId, x.LocationKey, x.WrittenCheckListId)),
                Is.EquivalentTo(expected));
        });
    }

    private async Task<int> MiljoetilsynSetIdAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlSets.Where(x => x.SourceKey == MiljoetilsynVersionService.SetKey
                                               && x.WorkflowState != Removed)
            .Select(x => x.Id).SingleAsync();
    }

    private async Task<int> SetRowIdAsync(string key)
    {
        var setId = await MiljoetilsynSetIdAsync();
        var templateId = await TemplateIdAsync(key);
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlSetTemplates.Where(x => x.ControlSetId == setId && x.ControlTemplateId == templateId
                                                       && x.WorkflowState != Removed)
            .Select(x => x.Id).SingleAsync();
    }

    private async Task<List<int>> LiveLinkTemplatesAsync(int propertyId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTaskLinks.AsNoTracking()
            .Where(x => x.PropertyId == propertyId && x.WorkflowState != Removed)
            .Select(x => x.ControlTemplateId).ToListAsync();
    }

    /// <summary>A plain rollout of Miljøtilsyn ("Udrul til ejendomme", not the steps) on a property with a group.</summary>
    private async Task<(int Rollout, int Property)> PlainRolloutAsync()
    {
        var (propertyId, group) = await PropertyWithGroupAsync($"Miljø S3 {Guid.NewGuid():N}"[..24]);
        var rolloutId = await CreateRolloutAsync(NewRollout(await MiljoetilsynSetIdAsync(), group, propertyId));
        return (rolloutId, propertyId);
    }

    [Test]
    public async Task Publish_MarksVandsystemAsTheFirstVersionsRow_AndTheOthersAsVersionTwo()
    {
        var setId = await MiljoetilsynSetIdAsync();
        var vandsystem = await TemplateIdAsync("vandsystem");

        await using var db = CreateFreshBackendConfigurationDbContext();
        var rows = await db.ControlSetTemplates.AsNoTracking()
            .Where(x => x.ControlSetId == setId && x.WorkflowState != Removed)
            .Select(x => new { x.ControlTemplateId, x.AddedInVersion }).ToListAsync();
        Assert.Multiple(() =>
        {
            Assert.That(rows, Has.Count.EqualTo(16));
            Assert.That(rows.Where(x => x.AddedInVersion == 1).Select(x => x.ControlTemplateId),
                Is.EqualTo(new[] { vandsystem }));
            Assert.That(rows.Count(x => x.AddedInVersion == 2), Is.EqualTo(15));
        });
    }

    [Test]
    public async Task FirstPlainRun_OnAPropertyNotSetUpInTheSteps_BuildsOnlyTheFirstVersionsRows()
    {
        var (rolloutId, propertyId) = await PlainRolloutAsync();

        var result = await RunAgainAsync(rolloutId, propertyId);

        var links = await LiveLinkTemplatesAsync(propertyId);
        var vandsystem = await TemplateIdAsync("vandsystem");
        Assert.Multiple(() =>
        {
            Assert.That((result.New, result.Failed), Is.EqualTo((1, 0)), string.Join("; ", result.Messages));
            Assert.That(links, Is.EqualTo(new[] { vandsystem }));
        });
    }

    [Test]
    public async Task PlainRerun_AddsNothing()
    {
        var (rolloutId, propertyId) = await PlainRolloutAsync();
        var first = await RunAgainAsync(rolloutId, propertyId);
        Assert.That((first.New, first.Failed), Is.EqualTo((1, 0)), string.Join("; ", first.Messages));

        var again = await RunAgainAsync(rolloutId, propertyId);

        var links = await LiveLinkTemplatesAsync(propertyId);
        var vandsystem = await TemplateIdAsync("vandsystem");
        Assert.Multiple(() =>
        {
            Assert.That((again.New, again.Unchanged, again.Failed), Is.EqualTo((0, 1, 0)),
                string.Join("; ", again.Messages));
            Assert.That(links, Is.EqualTo(new[] { vandsystem }));
        });
    }

    [Test]
    public async Task PropertySetUpInTheSteps_GetsWhatItTicked_NewRowsIncluded()
    {
        var propertyId = await PropertyAsync();
        var ticked = new[] { "vandsystem", "gyllekoeling" };
        var elementIds = new List<int>();
        foreach (var key in ticked)
        {
            elementIds.Add(await SetRowIdAsync(key));
        }

        var saved = await StepsAsync(x => x.SaveSetupAsync(new MiljoetilsynSetupSaveModel
        {
            Properties = [new MiljoetilsynPropertySave { PropertyId = propertyId, ElementIds = elementIds }]
        }));
        Assert.That(saved.Success, Is.True, saved.Message);
        var templates = await StepsAsync(x => x.SaveTemplatesAsync(new MiljoetilsynTemplatesSaveModel
        {
            PropertyIds = [propertyId]
        }));
        Assert.That(templates.Success, Is.True, templates.Message);

        var result = await RunAgainAsync(templates.Model, propertyId);

        var expected = new List<int>();
        foreach (var key in ticked)
        {
            expected.Add(await TemplateIdAsync(key));
        }

        var links = await LiveLinkTemplatesAsync(propertyId);
        Assert.Multiple(() =>
        {
            Assert.That((result.New, result.Failed), Is.EqualTo((2, 0)), string.Join("; ", result.Messages));
            Assert.That(links, Is.EquivalentTo(expected));
        });
    }

    private async Task<int> TankAsync(int propertyId, string name, bool isOpen, bool hasAlarm)
    {
        var created = await StepsAsync(x => x.CreateTankAsync(propertyId,
            new MiljoetilsynTankCreateModel { Name = name, IsOpen = isOpen, HasAlarm = hasAlarm }));
        Assert.That(created.Success, Is.True, created.Message);
        return created.Model;
    }
}
