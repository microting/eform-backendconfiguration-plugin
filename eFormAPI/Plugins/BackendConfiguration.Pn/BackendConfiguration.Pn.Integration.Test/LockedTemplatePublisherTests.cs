#nullable enable
namespace BackendConfiguration.Pn.Integration.Test;

using System.Collections.Concurrent;
using System.Data.Common;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceTemplates.LockedTemplates;
using BackendConfiguration.Pn.Services.GrpcServices;
using eFormCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;
using ReplyField = Microting.eForm.Infrastructure.Models.Field;

/// <summary>
/// The locked-template publisher with the compliance module on, against a real SDK (Core on the test container),
/// the real form writer and the real translation filler (its translator a fake that answers "[target] source").
/// The shipped templates come from an in-memory source holding version 1 or version 2 of a test "vandsystem".
/// Active languages: Danish, English and German.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class LockedTemplatePublisherTests : ComplianceModuleTestBase
{
    private const string Removed = Constants.WorkflowStates.Removed;
    private static int _nextMicrotingUid = 840000;

    private Core _core = null!;
    private int _danish;
    private int _english;
    private int _german;
    private ConcurrentQueue<(string Text, string Target)> _translated = new();

    [SetUp]
    public async Task SwitchOnTenant()
    {
        await ComplianceTemplateTestKit.CleanAsync(BackendConfigurationPnDbContext!);
        _core = await GetCore();
        _danish = (await EnsureLanguage("Dansk", "da")).Id;
        _english = (await EnsureLanguage("English", "en-US")).Id;
        _german = (await EnsureLanguage("Deutsch", "de-DE")).Id;
        await MicrotingDbContext!.Languages
            .Where(x => x.Id != _danish && x.Id != _english && x.Id != _german)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
        _translated = new ConcurrentQueue<(string, string)>();

        var on = await CreateService().SetAsync(true);
        Assert.That(on.Success, Is.True, $"arrange: the module is on ({on.Message})");
    }

    private async Task<Language> EnsureLanguage(string name, string code)
    {
        var language = await MicrotingDbContext!.Languages.FirstOrDefaultAsync(x => x.LanguageCode == code);
        if (language == null)
        {
            language = new Language { Name = name, LanguageCode = code, IsActive = true };
            await MicrotingDbContext.Languages.AddAsync(language);
        }
        else
        {
            language.IsActive = true;
        }

        await MicrotingDbContext.SaveChangesAsync();
        return language;
    }

    // ------------------------------------------------------------------ the shipped versions

    private static LockedFieldDefinition Field(string key, string type, string label, LockedFieldTexts? en = null) =>
        new(key, type, false, new LockedFieldTexts(label, null), en, [], null, null, null, null, null, null, []);

    private static ComplianceFieldRuleModel Rule(FieldRuleCondition condition, FieldRuleAction action,
        string? actionValue = null) => new() { Condition = condition, Action = action, ActionValue = actionValue };

    /// <summary>Version 1: two checkboxes, a water meter and a condition with three answers.</summary>
    private static LockedTemplateDefinition V1() => new("vandsystem", 1,
        [new LockedFolderRef("miljoetilsyn", "Miljøtilsyn"), new LockedFolderRef("kontrolplan", "Kontrolplan")],
        ControlTemplateType.ScheduledControl, new LockedTexts("Vandsystem", null), new LockedTexts("Water system", null),
        [
            Field("drikkenipler", FieldTypes.CheckBox, "Drikkenipler virker", new LockedFieldTexts("Drinking nipples work", null)),
            Field("vandmaaler", FieldTypes.Number, "Vandmåler aflæst") with
            {
                Required = true, UnitName = "m³", MinValue = "0", MaxValue = "300",
                FrequencyUnit = FieldFrequencyUnit.Month, FrequencyEvery = 1,
                Rules = [Rule(FieldRuleCondition.AboveMax, FieldRuleAction.RequireComment),
                    Rule(FieldRuleCondition.AboveMax, FieldRuleAction.CreateFollowUp, "3")]
            },
            Field("utaetheder", FieldTypes.CheckBox, "Ingen utætheder") with
            {
                FrequencyUnit = FieldFrequencyUnit.Week, FrequencyEvery = 2
            },
            Field("tilstand", FieldTypes.SingleSelect, "Tilstand") with
            {
                Options = [new LockedOption("1", "God", null), new LockedOption("2", "Dårlig", null),
                    new LockedOption("3", "Ukendt", null)]
            }
        ]);

    /// <summary>
    /// Version 2: a renamed folder and checkbox, the meter's limit and frequency changed and one rule left, the
    /// "utaetheder" field and option "3" dropped, option "2" renamed, and a new "temperatur" field.
    /// </summary>
    private static LockedTemplateDefinition V2()
    {
        var v1 = V1();
        return v1 with
        {
            Version = 2,
            FolderPath = [v1.FolderPath[0], new LockedFolderRef("kontrolplan", "Kontrolplan (revideret)")],
            Fields =
            [
                v1.Fields[0] with { Da = new LockedFieldTexts("Alle drikkenipler virker", null) },
                v1.Fields[1] with
                {
                    MaxValue = "400", FrequencyEvery = 3,
                    Rules = [Rule(FieldRuleCondition.AboveMax, FieldRuleAction.RequirePhoto)]
                },
                v1.Fields[3] with
                {
                    Options = [new LockedOption("1", "God", null), new LockedOption("2", "Dårlig, skal udbedres", null)]
                },
                Field("temperatur", FieldTypes.Number, "Vandtemperatur") with { UnitName = "°C" }
            ]
        };
    }

    private sealed class Shipped(params LockedTemplateDefinition[] definitions) : ILockedTemplateSource
    {
        public IReadOnlyList<LockedTemplateDefinition> Load() => definitions;
    }

    // ------------------------------------------------------------------ the publisher as a pod gets it

    private sealed class CountingCore(Core core) : IEFormCoreService
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<Core> GetCore()
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(core);
        }

        public void LogEvent(string appendText) { }

        public void LogException(string appendText) { }
    }

    /// <summary>Counts every command sent through the context it is added to.</summary>
    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        private InterceptionResult<T> Count1<T>(InterceptionResult<T> result)
        {
            Interlocked.Increment(ref _count);
            return result;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result) => Count1(result);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default) =>
            ValueTask.FromResult(Count1(result));

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default) =>
            ValueTask.FromResult(Count1(result));

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<object> result, CancellationToken ct = default) =>
            ValueTask.FromResult(Count1(result));
    }

    private TemplateTranslationFiller Filler() => new((text, target) =>
    {
        _translated.Enqueue((text, target));
        return Task.FromResult(new OperationDataResult<string>(true, "", $"[{target}] {text}"));
    }, NullLogger<TemplateTranslationFiller>.Instance);

    private LockedTemplatePublisher Publisher(ILockedTemplateSource source, IInterceptor? interceptor = null,
        IEFormCoreService? core = null, IComplianceFormWriter? writer = null, ITemplateTranslationFiller? filler = null) =>
        new(CreatePluginContext(interceptor), core ?? new CountingCore(_core), writer ?? new ComplianceFormWriter(),
            filler ?? Filler(), source);

    private async Task<LockedPublishResult> PublishAsync(LockedTemplateDefinition definition) =>
        await Publisher(new Shipped(definition)).PublishAsync();

    private ComplianceTemplateService TemplateService() =>
        new(CreateFreshBackendConfigurationDbContext(), new CountingCore(_core), new ComplianceFormWriter(), Filler());

    // ------------------------------------------------------------------ reading what was published

    private async Task<ControlTemplate> RowAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplates.AsNoTracking().SingleAsync(x => x.SourceKey == "vandsystem");
    }

    private async Task<Dictionary<string, ControlTemplateField>> KeysAsync(int templateId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlTemplateFields.AsNoTracking()
            .Where(x => x.ControlTemplateId == templateId && x.WorkflowState != Removed)
            .ToDictionaryAsync(x => x.FieldKey);
    }

    private async Task<Dictionary<string, int>> FieldIdsAsync() =>
        (await KeysAsync((await RowAsync()).Id)).ToDictionary(x => x.Key, x => x.Value.FieldId);

    private async Task<string?> FieldTextAsync(int fieldId, int languageId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return await sdk.FieldTranslations.AsNoTracking()
            .Where(x => x.FieldId == fieldId && x.LanguageId == languageId && x.WorkflowState != Removed)
            .Select(x => x.Text).SingleAsync();
    }

    private async Task<string?> FormTextAsync(int formId, int languageId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return await sdk.CheckListTranslations.AsNoTracking()
            .Where(x => x.CheckListId == formId && x.LanguageId == languageId && x.WorkflowState != Removed)
            .Select(x => x.Text).SingleAsync();
    }

    private async Task<int> ParentFormCountAsync()
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return await sdk.CheckLists.CountAsync(x => x.ParentId == null);
    }

    /// <summary>A case of the published form, completed with the given answers (field key -> value).</summary>
    private async Task<int> CompletedCaseAsync(params (string Key, string Value)[] answers)
    {
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.Id == _danish);
        var site = new Site { Name = "Mads", MicrotingUid = Interlocked.Increment(ref _nextMicrotingUid), LanguageId = _danish };
        await site.Create(MicrotingDbContext);
        var main = await _core.ReadeForm((await RowAsync()).CheckListId, danish);
        var caseId = (await _core.CaseCreateLocalOnly(main, "", site.MicrotingUid!.Value, null))!.Value;
        Assert.That(await _core.CaseRead(caseId, danish), Is.Not.Null, "arrange: the case reads (its answer rows exist)");

        var fieldIds = await FieldIdsAsync();
        await using var sdk = _core.DbContextHelper.GetDbContext();
        foreach (var (key, value) in answers)
        {
            var fieldId = fieldIds[key];
            await sdk.FieldValues.Where(x => x.CaseId == caseId && x.FieldId == fieldId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, value));
        }

        await sdk.Cases.Where(x => x.Id == caseId).ExecuteUpdateAsync(s => s
            .SetProperty(x => x.Status, 100).SetProperty(x => x.DoneAt, DateTime.UtcNow));
        return caseId;
    }

    private async Task<List<ReplyField>> ReadCaseAsync(int caseId)
    {
        var danish = await MicrotingDbContext!.Languages.AsNoTracking().SingleAsync(x => x.Id == _danish);
        var reply = await _core.CaseRead(caseId, danish);
        var items = new List<Microting.eForm.Infrastructure.Models.DataItem>();
        foreach (var element in reply.ElementList)
        {
            EventsGrpcService.CollectDataItems(element, items);
        }

        return items.OfType<ReplyField>().ToList();
    }

    private async Task<string[]> AnswerRowsAsync(int caseId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        return await sdk.FieldValues.AsNoTracking().Where(x => x.CaseId == caseId).OrderBy(x => x.Id)
            .Select(x => $"{x.Id}:{x.FieldId}:{x.Value}:{x.WorkflowState}:{x.Version}").ToArrayAsync();
    }

    // ------------------------------------------------------------------ create

    [Test]
    public async Task Publish_CreatesFolderPathTemplateAndLockedHiddenForm()
    {
        var result = await Publisher(new EmbeddedLockedTemplateSource()).PublishAsync();

        Assert.That(result, Is.EqualTo(new LockedPublishResult(16, 0, 0, 0)));
        await using var db = CreateFreshBackendConfigurationDbContext();
        var folders = await db.ControlFolders.AsNoTracking().ToListAsync();
        var root = folders.Single(x => x.SourceKey == "miljoetilsyn");
        var plan = folders.Single(x => x.SourceKey == "kontrolplan");
        var feedAndWater = folders.Single(x => x.SourceKey == "kp-foder-og-vand");
        var row = await RowAsync();
        Assert.Multiple(() =>
        {
            Assert.That(folders, Has.Count.EqualTo(10));
            Assert.That((root.Name, root.ParentId, root.IsLocked), Is.EqualTo(("Miljøtilsyn", (int?)null, true)));
            Assert.That((plan.Name, plan.ParentId, plan.IsLocked), Is.EqualTo(("Kontrolplan", (int?)root.Id, true)));
            Assert.That((feedAndWater.Name, feedAndWater.ParentId), Is.EqualTo(("Foder og vand", (int?)plan.Id)));
            Assert.That(row.ControlFolderId, Is.EqualTo(feedAndWater.Id));
            Assert.That(row.IsLocked, Is.True);
            Assert.That(row.Type, Is.EqualTo(ControlTemplateType.ScheduledControl));
            Assert.That(row.SourceVersion, Is.EqualTo(2));
            Assert.That(row.PublishClaimedAt, Is.Null, "the claim is cleared");
            Assert.That(row.CheckListId, Is.Not.Zero);
            Assert.That(row.SourceTemplateId, Is.Null);
        });

        await using var sdk = _core.DbContextHelper.GetDbContext();
        var forms = await sdk.CheckLists.AsNoTracking()
            .Where(x => x.Id == row.CheckListId || x.ParentId == row.CheckListId).ToListAsync();
        Assert.That(forms, Has.Count.EqualTo(2), "a parent and one page");
        Assert.That(forms.Select(x => (x.IsHidden, x.IsLocked, x.IsEditable)), Is.All.EqualTo((true, true, false)));
        Assert.That(await FormTextAsync(row.CheckListId, _danish), Is.EqualTo("Vandsystem"));
        Assert.That(await FormTextAsync(row.CheckListId, _german), Is.EqualTo("[de-DE] Vandsystem"), "translated");

        var keys = await KeysAsync(row.Id);
        Assert.That(keys.Keys, Is.EquivalentTo(new[] { "drikkenipler", "vandmaaler", "utaetheder" }));
        var meter = await sdk.Fields.AsNoTracking().SingleAsync(x => x.Id == keys["vandmaaler"].FieldId);
        Assert.Multiple(async () =>
        {
            Assert.That(await FieldTextAsync(keys["drikkenipler"].FieldId, _danish), Is.EqualTo("Drikkenipler virker"));
            Assert.That(await FieldTextAsync(keys["vandmaaler"].FieldId, _danish), Is.EqualTo("Vandmåler aflæst"));
            Assert.That(await FieldTextAsync(keys["utaetheder"].FieldId, _danish), Is.EqualTo("Ingen utætheder"));
            Assert.That((meter.UnitName, meter.MinValue, meter.MaxValue), Is.EqualTo(("m³", "0", "300")));
            Assert.That((meter.FrequencyUnit, meter.FrequencyEvery),
                Is.EqualTo(((FieldFrequencyUnit?)FieldFrequencyUnit.Month, (int?)1)));
            Assert.That(await db.FieldRules.Where(x => x.FieldId == meter.Id).OrderBy(x => x.DisplayIndex)
                    .Select(x => new { x.Condition, x.Action, x.ActionValue }).ToListAsync(),
                Is.EqualTo(new[]
                {
                    new { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.RequireComment, ActionValue = (string?)null },
                    new { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.CreateFollowUp, ActionValue = (string?)"3" }
                }));
        });

        var model = (await TemplateService().GetAsync(row.Id)).Model;
        Assert.That(model.IsLocked, Is.True);
        Assert.That(await StatusOfAsync(() => TemplateService().UpdateAsync(row.Id, model)), Is.EqualTo(409),
            "locked: the editor refuses to save it");
    }

    private static Task<int> StatusOfAsync(Func<Task> call) => ComplianceTemplateTestKit.StatusOfAsync(call);

    [Test]
    public async Task Publish_Twice_IsANoOp()
    {
        Assert.That(await PublishAsync(V1()), Is.EqualTo(new LockedPublishResult(1, 0, 0, 0)), "arrange");
        var forms = await ParentFormCountAsync();

        var counter = new CommandCounter();
        var core = new CountingCore(_core);
        var result = await Publisher(new Shipped(V1()), counter, core).PublishAsync();

        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 0, 0, 1)));
            Assert.That(counter.Count, Is.EqualTo(2), "the flag read and one version query");
            Assert.That(core.Calls, Is.Zero, "the SDK is not asked for");
            Assert.That(await ParentFormCountAsync(), Is.EqualTo(forms));
        });
    }

    [Test]
    public async Task Publish_TwoConcurrentRuns_CreateOnce()
    {
        var forms = await ParentFormCountAsync();

        var results = await Task.WhenAll(
            Publisher(new Shipped(V1())).PublishAsync(), Publisher(new Shipped(V1())).PublishAsync());

        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(results.Sum(x => x.Created), Is.EqualTo(1), "one pod created it");
            Assert.That(results.Sum(x => x.Skipped), Is.EqualTo(1), "the other skipped it");
            Assert.That(await db.ControlTemplates.CountAsync(), Is.EqualTo(1));
            Assert.That(await db.ControlFolders.CountAsync(), Is.EqualTo(2));
            Assert.That(await db.ControlTemplateFields.CountAsync(), Is.EqualTo(4));
            Assert.That(await ParentFormCountAsync(), Is.EqualTo(forms + 1), "one form");
        });
    }

    [Test]
    public async Task Publish_MatchesLockedFoldersBySourceKey()
    {
        await PublishAsync(V1());
        await using var before = CreateFreshBackendConfigurationDbContext();
        var folderIds = await before.ControlFolders.AsNoTracking().ToDictionaryAsync(x => x.SourceKey, x => x.Id);

        await PublishAsync(V2());

        await using var db = CreateFreshBackendConfigurationDbContext();
        var folders = await db.ControlFolders.AsNoTracking().ToListAsync();
        Assert.That(folders.ToDictionary(x => x.SourceKey, x => x.Id), Is.EqualTo(folderIds), "the same rows");
        Assert.That(folders.Single(x => x.SourceKey == "kontrolplan").Name, Is.EqualTo("Kontrolplan (revideret)"));
        Assert.That((await RowAsync()).ControlFolderId, Is.EqualTo(folderIds["kontrolplan"]));
    }

    [Test]
    public async Task Publish_RevivesSoftDeletedLockedTemplate()
    {
        await PublishAsync(V1());
        var row = await RowAsync();
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.ControlTemplates.Where(x => x.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        await using (var sdk = _core.DbContextHelper.GetDbContext())
        {
            await sdk.CheckLists.Where(x => x.Id == row.CheckListId || x.ParentId == row.CheckListId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.WorkflowState, Removed));
        }

        var forms = await ParentFormCountAsync();
        var result = await PublishAsync(V1());

        var revived = await RowAsync();
        await using var check = _core.DbContextHelper.GetDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 0, 1, 0)));
            Assert.That(revived.Id, Is.EqualTo(row.Id), "the same row");
            Assert.That(revived.CheckListId, Is.EqualTo(row.CheckListId), "the same form");
            Assert.That(revived.WorkflowState, Is.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(await check.CheckLists.Where(x => x.Id == row.CheckListId || x.ParentId == row.CheckListId)
                .Select(x => x.WorkflowState).ToListAsync(), Is.All.EqualTo(Constants.WorkflowStates.Created));
            Assert.That(await ParentFormCountAsync(), Is.EqualTo(forms), "no new form");
            Assert.That((await TemplateService().ListAsync(new ComplianceTemplateListRequest())).Model
                .Select(x => x.Id), Is.EqualTo(new[] { row.Id }));
        });
    }

    [Test]
    public async Task Publish_RowLeftAtZero_IsFinishedOnNextRun()
    {
        // A pod stopped right after inserting (and claiming) the row; its claim has run out.
        int rowId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var leftover = new ControlTemplate
            {
                SourceKey = "vandsystem", CheckListId = 0, Type = ControlTemplateType.ScheduledControl,
                IsLocked = true, PublishClaimedAt = DateTime.UtcNow.AddMinutes(-11)
            };
            await leftover.Create(db);
            rowId = leftover.Id;
        }

        Assert.That((await TemplateService().ListAsync(new ComplianceTemplateListRequest())).Model, Is.Empty,
            "the half-made row is in no list");

        var result = await PublishAsync(V1());

        var row = await RowAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(1, 0, 0, 0)));
            Assert.That(row.Id, Is.EqualTo(rowId), "the same row, finished");
            Assert.That(row.CheckListId, Is.Not.Zero);
            Assert.That(row.SourceVersion, Is.EqualTo(1));
            Assert.That(row.PublishClaimedAt, Is.Null);
            Assert.That((await KeysAsync(row.Id)).Keys, Has.Count.EqualTo(4));
            Assert.That((await TemplateService().ListAsync(new ComplianceTemplateListRequest())).Model
                .Select(x => x.Id), Is.EqualTo(new[] { rowId }));
        });
    }

    // ------------------------------------------------------------------ version 2

    [Test]
    public async Task Publish_V2_NewChangedDroppedField_KeepsFieldValuesFormIdAndFieldIds()
    {
        await PublishAsync(V1());
        var before = await RowAsync();
        var idsBefore = await FieldIdsAsync();
        var caseId = await CompletedCaseAsync(("drikkenipler", "1"), ("vandmaaler", "250"), ("utaetheder", "1"),
            ("tilstand", "3"));
        var answers = await AnswerRowsAsync(caseId);
        await using var sdkBefore = _core.DbContextHelper.GetDbContext();
        var caseBefore = await sdkBefore.Cases.AsNoTracking().SingleAsync(x => x.Id == caseId);

        var result = await PublishAsync(V2());

        var after = await RowAsync();
        var idsAfter = await FieldIdsAsync();
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var caseAfter = await sdk.Cases.AsNoTracking().SingleAsync(x => x.Id == caseId);
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 1, 0, 0)));
            Assert.That(after.CheckListId, Is.EqualTo(before.CheckListId), "the form's id");
            Assert.That(after.SourceVersion, Is.EqualTo(2));
            foreach (var key in idsBefore.Keys)
            {
                Assert.That(idsAfter[key], Is.EqualTo(idsBefore[key]), $"{key} keeps its field");
            }

            Assert.That(idsAfter.Keys.Except(idsBefore.Keys), Is.EqualTo(new[] { "temperatur" }));
            Assert.That(await AnswerRowsAsync(caseId), Is.EqualTo(answers), "the answers are not touched");
            Assert.That((caseAfter.CheckListId, caseAfter.Status, caseAfter.Version, caseAfter.WorkflowState),
                Is.EqualTo((caseBefore.CheckListId, caseBefore.Status, caseBefore.Version, caseBefore.WorkflowState)),
                "the case is not touched");
            Assert.That(await FieldTextAsync(idsAfter["drikkenipler"], _danish), Is.EqualTo("Alle drikkenipler virker"));
            Assert.That(await FieldTextAsync(idsAfter["temperatur"], _danish), Is.EqualTo("Vandtemperatur"));
        });
    }

    [Test]
    public async Task Publish_V2_WritesFieldVersions()
    {
        await PublishAsync(V1());
        var meterId = (await FieldIdsAsync())["vandmaaler"];
        await using var sdkBefore = _core.DbContextHelper.GetDbContext();
        var versionsBefore = await sdkBefore.FieldVersions.CountAsync(x => x.FieldId == meterId);

        await PublishAsync(V2());

        await using var sdk = _core.DbContextHelper.GetDbContext();
        var last = await sdk.FieldVersions.AsNoTracking().Where(x => x.FieldId == meterId).OrderByDescending(x => x.Id)
            .FirstAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(await sdk.FieldVersions.CountAsync(x => x.FieldId == meterId), Is.EqualTo(versionsBefore + 1));
            Assert.That((last.MaxValue, last.FrequencyUnit, last.FrequencyEvery),
                Is.EqualTo(("400", (FieldFrequencyUnit?)FieldFrequencyUnit.Month, (int?)3)));
            Assert.That(await db.FieldRules.Where(x => x.FieldId == meterId && x.WorkflowState != Removed)
                    .Select(x => new { x.Condition, x.Action }).ToListAsync(),
                Is.EqualTo(new[] { new { Condition = FieldRuleCondition.AboveMax, Action = FieldRuleAction.RequirePhoto } }),
                "the rules are replaced");
        });

        // Publishing version 2 again writes no version.
        await using (var reset = CreateFreshBackendConfigurationDbContext())
        {
            await reset.ControlTemplates.ExecuteUpdateAsync(s => s.SetProperty(x => x.SourceVersion, (int?)1));
        }

        Assert.That(await PublishAsync(V2()), Is.EqualTo(new LockedPublishResult(0, 1, 0, 0)));
        Assert.That(await sdk.FieldVersions.CountAsync(x => x.FieldId == meterId), Is.EqualTo(versionsBefore + 1),
            "each step writes only what differs");
    }

    [Test]
    public async Task Publish_V2_DroppedField_StaysOnNewRoundsWithOldFrequency_MarkedRetired()
    {
        await PublishAsync(V1());
        var fieldId = (await FieldIdsAsync())["utaetheder"];
        await using var sdkBefore = _core.DbContextHelper.GetDbContext();
        var field = await sdkBefore.Fields.AsNoTracking().SingleAsync(x => x.Id == fieldId);
        var versions = await sdkBefore.FieldVersions.CountAsync(x => x.FieldId == fieldId);

        await PublishAsync(V2());

        var row = await RowAsync();
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var after = await sdk.Fields.AsNoTracking().SingleAsync(x => x.Id == fieldId);
        var model = (await TemplateService().GetAsync(row.Id)).Model;
        Assert.Multiple(async () =>
        {
            Assert.That((await KeysAsync(row.Id))["utaetheder"].RetiredInVersion, Is.EqualTo(2));
            Assert.That((after.WorkflowState, after.FrequencyUnit, after.FrequencyEvery, after.Version, after.DisplayIndex),
                Is.EqualTo((field.WorkflowState, field.FrequencyUnit, field.FrequencyEvery, field.Version, field.DisplayIndex)),
                "the field itself is unchanged: still every 2nd week");
            Assert.That(await sdk.FieldVersions.CountAsync(x => x.FieldId == fieldId), Is.EqualTo(versions));
            Assert.That(model.Fields.Single(x => x.FieldKey == "utaetheder").Retired, Is.True, "the editor marks it");
            Assert.That(model.Fields.Where(x => x.FieldKey != "utaetheder").Select(x => x.Retired), Is.All.False);
        });

        var newRound = await CompletedCaseAsync();
        Assert.That((await ReadCaseAsync(newRound)).Select(x => x.Id), Does.Contain(fieldId), "still on new rounds");
    }

    [Test]
    public async Task Publish_V2_DroppedOption_IsKept_AnswersReadable()
    {
        await PublishAsync(V1());
        var conditionId = (await FieldIdsAsync())["tilstand"];
        var caseId = await CompletedCaseAsync(("tilstand", "3"));

        await PublishAsync(V2());

        await using var sdk = _core.DbContextHelper.GetDbContext();
        var options = await sdk.FieldOptions.AsNoTracking()
            .Where(x => x.FieldId == conditionId && x.WorkflowState != Removed).Select(x => x.Key).ToListAsync();
        var answer = (await ReadCaseAsync(caseId)).Single(x => x.Id == conditionId).FieldValues.Single();
        Assert.Multiple(() =>
        {
            Assert.That(options, Is.EquivalentTo(new[] { "1", "2", "3" }), "the dropped option is kept");
            Assert.That(answer.ValueReadable, Is.EqualTo("Ukendt"), "the old answer still reads");
        });
    }

    [Test]
    public async Task Publish_V2_DoesNotTouchACopy()
    {
        await PublishAsync(V1());
        var copyId = (await TemplateService().CopyAsync((await RowAsync()).Id, new ComplianceTemplateCopyModel())).Model;
        var copyBefore = await TemplateService().GetAsync(copyId);
        await using var dbBefore = CreateFreshBackendConfigurationDbContext();
        var rowBefore = await dbBefore.ControlTemplates.AsNoTracking().SingleAsync(x => x.Id == copyId);
        await using var sdkBefore = _core.DbContextHelper.GetDbContext();
        var copyFieldIds = copyBefore.Model.Fields.Select(x => x.FieldId!.Value).ToList();
        var fieldVersions = await sdkBefore.FieldVersions.CountAsync(x => x.FieldId != null && copyFieldIds.Contains(x.FieldId.Value));

        Assert.That(await PublishAsync(V2()), Is.EqualTo(new LockedPublishResult(0, 1, 0, 0)));

        var copyAfter = await TemplateService().GetAsync(copyId);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var rowAfter = await db.ControlTemplates.AsNoTracking().SingleAsync(x => x.Id == copyId);
        await using var sdk = _core.DbContextHelper.GetDbContext();
        Assert.Multiple(async () =>
        {
            Assert.That(System.Text.Json.JsonSerializer.Serialize(copyAfter.Model),
                Is.EqualTo(System.Text.Json.JsonSerializer.Serialize(copyBefore.Model)), "the copy reads the same");
            Assert.That((rowAfter.Version, rowAfter.UpdatedAt, rowAfter.SourceKey),
                Is.EqualTo((rowBefore.Version, rowBefore.UpdatedAt, (string?)null)));
            Assert.That(await sdk.FieldVersions.CountAsync(x => x.FieldId != null && copyFieldIds.Contains(x.FieldId.Value)), Is.EqualTo(fieldVersions));
        });
    }

    // ------------------------------------------------------------------ the claim

    private async Task SetClaimAsync(DateTime? claimedAt)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await db.ControlTemplates.ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishClaimedAt, claimedAt));
    }

    [Test]
    public async Task Publish_ClaimHeldByAnotherPod_Skips()
    {
        await PublishAsync(V1());
        var claimedAt = DateTime.UtcNow.AddMinutes(-1);
        await SetClaimAsync(claimedAt);

        var result = await PublishAsync(V2());

        var row = await RowAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 0, 0, 1)));
            Assert.That(row.SourceVersion, Is.EqualTo(1));
            Assert.That(row.PublishClaimedAt, Is.EqualTo(claimedAt).Within(TimeSpan.FromSeconds(1)), "the claim stays");
            Assert.That(await FieldTextAsync((await FieldIdsAsync())["drikkenipler"], _danish),
                Is.EqualTo("Drikkenipler virker"), "nothing written");
        });
    }

    [Test]
    public async Task Publish_StaleClaim_IsTakenOver()
    {
        await PublishAsync(V1());
        await SetClaimAsync(DateTime.UtcNow.AddMinutes(-11));

        var result = await PublishAsync(V2());

        var row = await RowAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 1, 0, 0)));
            Assert.That(row.SourceVersion, Is.EqualTo(2));
            Assert.That(row.PublishClaimedAt, Is.Null);
            Assert.That(await FieldTextAsync((await FieldIdsAsync())["drikkenipler"], _danish),
                Is.EqualTo("Alle drikkenipler virker"));
        });
    }

    // ------------------------------------------------------------------ translation and switch-on

    /// <summary>
    /// Moves every text of the form an hour back, as if version 1 had been published well before version 2 (the SDK
    /// stores whole seconds, so a text written in the second of a completion counts as changed).
    /// </summary>
    private async Task AgePublishedTextsAsync(int formId)
    {
        var hourAgo = DateTime.UtcNow.AddHours(-1);
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var formIds = await sdk.CheckLists.Where(x => x.Id == formId || x.ParentId == formId).Select(x => x.Id).ToListAsync();
        var fieldIds = await sdk.Fields.Where(x => x.CheckListId != null && formIds.Contains(x.CheckListId.Value))
            .Select(x => x.Id).ToListAsync();
        var optionIds = await sdk.FieldOptions.Where(x => fieldIds.Contains(x.FieldId)).Select(x => x.Id).ToListAsync();
        await sdk.CheckListTranslations.Where(x => formIds.Contains(x.CheckListId))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, hourAgo));
        await sdk.FieldTranslations.Where(x => fieldIds.Contains(x.FieldId))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, hourAgo));
        await sdk.FieldOptionTranslations.Where(x => optionIds.Contains(x.FieldOptionId))
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.UpdatedAt, hourAgo));
    }

    [Test]
    public async Task Publish_TranslatesNewTexts_AndKeepsMarkedOnes()
    {
        await PublishAsync(V1());
        var row = await RowAsync();
        var ids = await FieldIdsAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var markers = await db.ControlTranslationEdits.AsNoTracking()
            .Where(x => x.ControlTemplateId == row.Id && x.WorkflowState != Removed)
            .Select(x => new { x.TextKind, x.SubjectId, x.LanguageId }).ToListAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(await FormTextAsync(row.CheckListId, _english), Is.EqualTo("Water system"), "from the file");
            Assert.That(await FormTextAsync(row.CheckListId, _german), Is.EqualTo("[de-DE] Vandsystem"));
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _english), Is.EqualTo("Drinking nipples work"));
            Assert.That(await FieldTextAsync(ids["vandmaaler"], _english), Is.EqualTo("[en-US] Vandmåler aflæst"));
            Assert.That(markers, Does.Contain(new { TextKind = ControlTextKind.TemplateName, SubjectId = row.CheckListId, LanguageId = _english }));
            Assert.That(markers, Does.Contain(new { TextKind = ControlTextKind.FieldLabel, SubjectId = ids["drikkenipler"], LanguageId = _english }));
            Assert.That(markers.Select(x => x.LanguageId), Is.All.EqualTo(_english), "only the file's texts are marked");
        });

        await AgePublishedTextsAsync(row.CheckListId);
        _translated.Clear();
        await PublishAsync(V2());

        Assert.Multiple(async () =>
        {
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _german), Is.EqualTo("[de-DE] Alle drikkenipler virker"),
                "a changed Danish text is translated again");
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _english), Is.EqualTo("Drinking nipples work"),
                "the marked English text is kept");
            Assert.That(await FieldTextAsync(ids["vandmaaler"], _german), Is.EqualTo("[de-DE] Vandmåler aflæst"));
            Assert.That(_translated.Select(x => x.Text), Has.None.EqualTo("Vandmåler aflæst"),
                "an unchanged Danish text is not sent again");
            Assert.That(_translated.Select(x => x.Text), Does.Contain("Vandtemperatur"), "a new field is translated");
        });
    }

    [Test]
    public async Task TurningOn_RunsThePublisher_InTheSameRequest()
    {
        Assert.That((await CreateService().SetAsync(false)).Success, Is.True, "arrange: off");
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            Assert.That(await db.ControlTemplates.CountAsync(), Is.Zero, "arrange: nothing published");
        }

        var step = new LockedTemplateActivationStep(Publisher(new EmbeddedLockedTemplateSource()));
        var result = await CreateService([step]).SetAsync(true);

        Assert.That(result.Success, Is.True, result.Message);
        var row = await RowAsync();
        Assert.That((row.SourceVersion, row.CheckListId != 0), Is.EqualTo(((int?)2, true)));
        Assert.That(step.Order, Is.EqualTo(20));
    }

    // ------------------------------------------------------------------ fix round 1: reruns after a stop

    /// <summary>The real writer, stopping the process at the creation of one field: before it, or right after it.</summary>
    private sealed class CrashingWriter(string fieldKey, bool afterCreatingTheField) : IComplianceFormWriter
    {
        private readonly ComplianceFormWriter _inner = new();

        public Task<int> CreateFormAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdkDb, ComplianceFormSpec spec,
            bool locked, CancellationToken ct) => _inner.CreateFormAsync(sdkDb, spec, locked, ct);

        public async Task<IReadOnlyDictionary<string, int>> UpsertFieldsAsync(
            Microting.eForm.Infrastructure.MicrotingDbContext sdkDb, int checkListId,
            IReadOnlyList<ComplianceFieldSpec> fields, CancellationToken ct)
        {
            if (fields.Any(x => x.FieldKey == fieldKey && x.FieldId == null))
            {
                if (afterCreatingTheField)
                {
                    await _inner.UpsertFieldsAsync(sdkDb, checkListId, fields, ct);
                }

                throw new InvalidOperationException($"the pod stopped at field {fieldKey}");
            }

            return await _inner.UpsertFieldsAsync(sdkDb, checkListId, fields, ct);
        }

        public Task ReplaceRulesAsync(Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext pnDb,
            int fieldId, IReadOnlyList<ComplianceFieldRuleModel> rules, CancellationToken ct) =>
            _inner.ReplaceRulesAsync(pnDb, fieldId, rules, ct);
    }

    /// <summary>A filler whose process stops before it writes anything.</summary>
    private sealed class CrashingFiller : ITemplateTranslationFiller
    {
        public Task<TemplateTranslationResult> FillAsync(Microting.eForm.Infrastructure.MicrotingDbContext sdkDb,
            Microting.EformBackendConfigurationBase.Infrastructure.Data.BackendConfigurationPnDbContext pnDb,
            int controlTemplateId, IReadOnlySet<(ControlTextKind Kind, int SubjectId)>? changedDanishSubjects,
            CancellationToken ct = default) =>
            throw new InvalidOperationException("the pod stopped before translating");
    }

    private async Task<List<Field>> PageFieldsAsync(int formId)
    {
        await using var sdk = _core.DbContextHelper.GetDbContext();
        var pageId = await sdk.CheckLists.AsNoTracking().Where(x => x.ParentId == formId).Select(x => x.Id).SingleAsync();
        return await sdk.Fields.AsNoTracking()
            .Where(x => x.CheckListId == pageId && x.WorkflowState != Removed).OrderBy(x => x.Id).ToListAsync();
    }

    [TestCase(true, TestName = "Rerun_AfterCrashBetweenKeyRowAndField_NoDuplicateField(field created)")]
    [TestCase(false, TestName = "Rerun_AfterCrashBetweenKeyRowAndField_NoDuplicateField(field not created)")]
    public async Task Rerun_AfterCrashBetweenKeyRowAndField_NoDuplicateField(bool fieldCreated)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Publisher(new Shipped(V1()), writer: new CrashingWriter("vandmaaler", fieldCreated)).PublishAsync());

        var stopped = await RowAsync();
        var pending = (await KeysAsync(stopped.Id))["vandmaaler"];
        var orphans = (await PageFieldsAsync(stopped.CheckListId)).Select(x => x.Id)
            .Except((await KeysAsync(stopped.Id)).Values.Select(x => x.FieldId)).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(pending.FieldId, Is.Zero, "arrange: the key row was written first, pending");
            Assert.That(stopped.SourceVersion, Is.Null, "arrange: not completed");
            Assert.That(stopped.PublishClaimedAt, Is.Null, "arrange: the claim was released");
            Assert.That(orphans, Has.Count.EqualTo(fieldCreated ? 1 : 0), "arrange: the stopped run's field");
        });

        var result = await PublishAsync(V1());

        var row = await RowAsync();
        var keys = await KeysAsync(row.Id);
        var fields = await PageFieldsAsync(row.CheckListId);
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(1, 0, 0, 0)));
            Assert.That(row.SourceVersion, Is.EqualTo(1));
            Assert.That(fields, Has.Count.EqualTo(4), "one field per key, no second question");
            Assert.That(keys.Values.Select(x => x.FieldId), Is.EquivalentTo(fields.Select(x => x.Id)));
            if (fieldCreated)
            {
                Assert.That(keys["vandmaaler"].FieldId, Is.EqualTo(orphans.Single()), "the stopped run's field is adopted");
            }

            Assert.That(await FieldTextAsync(keys["vandmaaler"].FieldId, _german), Is.EqualTo("[de-DE] Vandmåler aflæst"));
        });

        Assert.That(await PublishAsync(V1()), Is.EqualTo(new LockedPublishResult(0, 0, 0, 1)), "then current");
    }

    [TestCase(false, TestName = "Rerun_AfterTranslatorFailure_RetriesAndAdvancesVersionOnlyWhenDone(translator fails)")]
    [TestCase(true, TestName = "Rerun_AfterTranslatorFailure_RetriesAndAdvancesVersionOnlyWhenDone(stop before translating)")]
    public async Task Rerun_AfterTranslatorFailure_RetriesAndAdvancesVersionOnlyWhenDone(bool stopBeforeTranslating)
    {
        await PublishAsync(V1());
        var ids = await FieldIdsAsync();

        if (stopBeforeTranslating)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Publisher(new Shipped(V2()), filler: new CrashingFiller()).PublishAsync());
        }
        else
        {
            var failingToGerman = new TemplateTranslationFiller((text, target) => Task.FromResult(
                    target == "de-DE" && text == "Alle drikkenipler virker"
                        ? new OperationDataResult<string>(false, "rate limited")
                        : new OperationDataResult<string>(true, "", $"[{target}] {text}")),
                NullLogger<TemplateTranslationFiller>.Instance);
            Assert.That(await Publisher(new Shipped(V2()), filler: failingToGerman).PublishAsync(),
                Is.EqualTo(new LockedPublishResult(0, 0, 0, 1)), "left pending");
        }

        var pending = await RowAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _danish), Is.EqualTo("Alle drikkenipler virker"),
                "arrange: the Danish text was written");
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _german), Is.EqualTo("[de-DE] Drikkenipler virker"),
                "arrange: German still has the old text");
            Assert.That(pending.SourceVersion, Is.EqualTo(1), "the version does not advance");
            Assert.That(pending.PublishClaimedAt, Is.Null, "the claim is released, so the next run retries at once");
        });

        var result = await PublishAsync(V2());

        var done = await RowAsync();
        var temperature = (await FieldIdsAsync())["temperatur"];
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 1, 0, 0)));
            Assert.That(done.SourceVersion, Is.EqualTo(2), "advanced once every language is written");
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _german), Is.EqualTo("[de-DE] Alle drikkenipler virker"));
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _english), Is.EqualTo("Drinking nipples work"),
                "the marked English text is kept");
            Assert.That(await FieldTextAsync(temperature, _german), Is.EqualTo("[de-DE] Vandtemperatur"));
            Assert.That(await FieldTextAsync(ids["vandmaaler"], _german), Is.EqualTo("[de-DE] Vandmåler aflæst"));
        });

        Assert.That(await PublishAsync(V2()), Is.EqualTo(new LockedPublishResult(0, 0, 0, 1)), "then current");
    }

    [Test]
    public async Task Publish_ChangedShippedType_KeepsStoredTypeAndAppliesOtherChanges()
    {
        await PublishAsync(V1());
        var ids = await FieldIdsAsync();

        var result = await PublishAsync(V2() with { Type = ControlTemplateType.Logbook });

        var done = await RowAsync();
        Assert.Multiple(async () =>
        {
            Assert.That(result, Is.EqualTo(new LockedPublishResult(0, 1, 0, 0)));
            Assert.That(done.Type, Is.EqualTo(ControlTemplateType.ScheduledControl), "the stored type is kept");
            Assert.That(done.SourceVersion, Is.EqualTo(2));
            Assert.That(await FieldTextAsync(ids["drikkenipler"], _danish), Is.EqualTo("Alle drikkenipler virker"));
            Assert.That((await FieldIdsAsync()).ContainsKey("temperatur"), Is.True, "new field created");
        });
    }
}
