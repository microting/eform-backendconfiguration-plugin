#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Collections.Concurrent;
using System.Data.Common;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microting.eForm.Infrastructure.Constants;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.ItemsPlanningBase.Infrastructure.Data.Entities;
using Constants = Microting.eForm.Infrastructure.Constants.Constants;

/// <summary>
/// The control report reader (4c): a property's control rounds with the labels they were answered under. "Today" is
/// pinned and every round is dated relative to it, so no test depends on the day it runs. The module switch is on.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportReaderTests : ComplianceStatusReportTestBase
{
    private static readonly DateTime Today = new(2025, 6, 2, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime From = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime To = new(2025, 5, 31, 0, 0, 0, DateTimeKind.Utc);

    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private sealed record Control(int SetId, int LinkId, int PlanningId, int TemplateId, int FieldId, int? PhotoFieldId = null);

    // ------------------------------------------------------------------ helpers

    /// <summary>A running control with one number field, labelled <paramref name="label"/>, in a set of its own.</summary>
    private async Task<Control> ControlAsync(string name, string label = "Aflæst", bool withPhoto = false)
    {
        var group = await SeedWorkerTagAsync($"Hold {name}", PropertyId, SiteId);
        var fields = withPhoto
            ? new[] { new SeedField(label, FieldFrequencyUnit.Week, 1), new SeedField("Foto", FieldFrequencyUnit.Week, 1) }
            : [new SeedField(label, FieldFrequencyUnit.Week, 1)];
        var template = await TemplateAsync(name, fields);
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, template, group);
        await using var db = CreateFreshBackendConfigurationDbContext();
        var setId = await (from link in db.ControlTaskLinks
                           join rollout in db.ControlRollouts on link.ControlRolloutId equals rollout.Id
                           where link.Id == linkId
                           select rollout.ControlSetId).SingleAsync();
        var checkListId = await CheckListOfAsync(template);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        async Task<int> FieldNamed(string text) =>
            await (from field in sdk.Fields
                   join page in sdk.CheckLists on field.CheckListId equals page.Id
                   join translation in sdk.FieldTranslations on field.Id equals translation.FieldId
                   where page.ParentId == checkListId && translation.Text == text
                   select field.Id).FirstAsync();
        return new Control(setId, linkId, planningId, template, await FieldNamed(label),
            withPhoto ? await FieldNamed("Foto") : null);
    }

    private static ControlReportScope ScopeOf(Control control, int? folderId = null,
        params int[] excludedTemplateIds) =>
        new(control.SetId, null, folderId, excludedTemplateIds.ToHashSet());

    private async Task<Language> LanguageAsync(string codePrefix)
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.Languages.AsNoTracking().FirstAsync(x => x.LanguageCode!.StartsWith(codePrefix));
    }

    private async Task<ControlReportData> ReadAsync(Control control, string languageCode = "da",
        ControlReportScope? scope = null)
    {
        var language = await LanguageAsync(languageCode);
        return await RequestAsync((IControlReportReader x) => x.ReadAsync(scope ?? ScopeOf(control), PropertyId,
            language, From, To, Today, CancellationToken.None));
    }

    /// <summary>A done round with the field answered (a number as the app stores it).</summary>
    private Task<(int ComplianceId, int CaseId)> AnsweredAsync(Control control, DateTime deadline, DateTime doneAt,
        string? value, string? comment = null) =>
        SeedAnsweredRoundAsync(control.PlanningId, PropertyId, deadline, doneAt, SiteId,
            value == null ? new Dictionary<int, string>() : new Dictionary<int, string> { [control.FieldId] = value },
            comment);

    /// <summary>The field's label is renamed: its current text and one more version row.</summary>
    private async Task RenameAsync(Control control, string from, string to, DateTime renamedAt)
    {
        var danish = (await LanguageAsync("da")).Id;
        await SeedLabelVersionAsync(control.FieldId, danish, from, 1, D(2025, 1, 1));
        await SeedLabelVersionAsync(control.FieldId, danish, to, 2, renamedAt);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        await sdk.FieldTranslations.Where(x => x.FieldId == control.FieldId && x.LanguageId == danish)
            .ExecuteUpdateAsync(x => x.SetProperty(t => t.Text, to));
    }

    /// <summary>The field becomes a single select with the option "1" labelled <paramref name="text"/>; returns the option id.</summary>
    private async Task<int> MakeSelectAsync(Control control, string text)
    {
        var danish = (await LanguageAsync("da")).Id;
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var typeId = await sdk.FieldTypes.Where(x => x.Type == Constants.FieldTypes.SingleSelect)
            .Select(x => x.Id).FirstAsync();
        await sdk.Fields.Where(x => x.Id == control.FieldId)
            .ExecuteUpdateAsync(x => x.SetProperty(f => f.FieldTypeId, typeId));
        var option = new FieldOption
        {
            FieldId = control.FieldId, Key = "1", Selected = false, DisplayOrder = "0",
            WorkflowState = Constants.WorkflowStates.Created
        };
        await sdk.FieldOptions.AddAsync(option);
        await sdk.SaveChangesAsync();
        await sdk.FieldOptionTranslations.AddAsync(new FieldOptionTranslation
        {
            FieldOptionId = option.Id, LanguageId = danish, Text = text,
            WorkflowState = Constants.WorkflowStates.Created
        });
        await sdk.SaveChangesAsync();
        return option.Id;
    }

    private async Task HitAsync(Control control, (int ComplianceId, int CaseId) round, int? adhocTaskId,
        ControlHitSource source = ControlHitSource.App, DateTime? remindOn = null)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        await new ControlRuleHit
        {
            ControlTaskLinkId = control.LinkId, PropertyId = PropertyId, ComplianceId = round.ComplianceId,
            MicrotingSdkCaseId = round.CaseId, FieldId = control.FieldId, FieldRuleId = 0,
            Action = FieldRuleAction.CreateFollowUp, Source = source, AdhocTaskId = adhocTaskId, RemindOn = remindOn,
            Text = "Afvigelse", CreatedByUserId = 1, UpdatedByUserId = 1
        }.Create(db);
    }

    private async Task<int> OpenAdhocTaskAsync()
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        var task = new AdhocTaskEntity
        {
            Title = "Opfølgning", PropertyId = PropertyId, Status = AdhocTaskStatus.New, CreatedByUserId = 1,
            UpdatedByUserId = 1
        };
        await task.Create(db);
        return task.Id;
    }

    private static ControlReportRowKey[] RowsOf(ControlReportData data) => data.Controls.Single().Rows.ToArray();

    // ------------------------------------------------------------------ controls

    [Test]
    public async Task Reader_ControlsOnly_OrdinaryTaskOnSamePropertyAbsent()
    {
        var control = await ControlAsync("Vandsystem");
        await AnsweredAsync(control, D(2025, 1, 8), D(2025, 1, 8).AddHours(9), "4.5");
        // An ordinary task on the same property, with a round in the same period.
        await CreateWeeklyTaskAsync(D(2024, 11, 5), D(2025, 6, 24));
        await SeedRoundAsync(PlanningId, PropertyId, D(2025, 1, 14), done: true);

        var data = await ReadAsync(control);

        Assert.That(data.Controls.Select(x => x.LinkId), Is.EqualTo(new[] { control.LinkId }));
        Assert.That(data.Controls.Single().Rounds.Select(x => x.Date), Is.EqualTo(new[] { D(2025, 1, 8) }));
        Assert.That(data.KeyFigures.ControlPoints, Is.EqualTo(1));
        Assert.That(data.PropertyName, Is.Not.Empty);
    }

    [Test]
    public async Task Reader_FolderAndExcludedTemplates_Respected()
    {
        var control = await ControlAsync("Gyllebeholder");
        await AnsweredAsync(control, D(2025, 1, 8), D(2025, 1, 8).AddHours(9), "1");
        int parent, child, other;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            var top = new ControlFolder { Name = "Tilsyn", SortOrder = 1, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await top.Create(db);
            var below = new ControlFolder
            {
                Name = "Vand", ParentId = top.Id, SortOrder = 1, CreatedByUserId = 1, UpdatedByUserId = 1
            };
            await below.Create(db);
            var elsewhere = new ControlFolder { Name = "Andet", SortOrder = 2, CreatedByUserId = 1, UpdatedByUserId = 1 };
            await elsewhere.Create(db);
            (parent, child, other) = (top.Id, below.Id, elsewhere.Id);
            await db.ControlTemplates.Where(x => x.Id == control.TemplateId)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.ControlFolderId, child));
        }

        Assert.That((await ReadAsync(control, scope: ScopeOf(control, parent))).Controls, Has.Count.EqualTo(1),
            "a template below the chosen folder is in");
        Assert.That((await ReadAsync(control, scope: ScopeOf(control, child))).Controls, Has.Count.EqualTo(1));
        Assert.That((await ReadAsync(control, scope: ScopeOf(control, other))).Controls, Is.Empty);
        Assert.That((await ReadAsync(control, scope: ScopeOf(control, null, control.TemplateId))).Controls, Is.Empty,
            "an excluded template is out");
        var all = await ReadAsync(control);
        Assert.That(all.Controls.Single().GroupName, Is.EqualTo("Tilsyn"), "the group is the top-level folder");
    }

    // ------------------------------------------------------------------ labels at the done date

    [Test]
    public async Task Reader_LabelAtDoneDate_BackdatedRoundPinned()
    {
        var control = await ControlAsync("Kølerum", "Temperatur");
        await RenameAsync(control, "Temperatur", "Temperatur i kølerum", D(2025, 3, 1).AddHours(8));
        // Done 10 March, but the editable done date says 20 February: the old label.
        var backdated = await AnsweredAsync(control, D(2025, 2, 18), D(2025, 3, 10).AddHours(9), "4");
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            await sdk.Cases.Where(x => x.Id == backdated.CaseId).ExecuteUpdateAsync(x =>
                x.SetProperty(c => c.DoneAtUserModifiable, Utc(D(2025, 2, 20).AddHours(9))));
        }

        var data = await ReadAsync(control);

        var round = data.Controls.Single().Rounds.Single();
        Assert.That(round.DoneDate, Is.EqualTo(D(2025, 2, 20)));
        Assert.That(round.Cells.Keys.Single().Label, Is.EqualTo("Temperatur"));
        Assert.That(round.Cells.Values.Single(), Is.EqualTo("4"));
    }

    [Test]
    public async Task Reader_OptionTextAtDoneDate()
    {
        var control = await ControlAsync("Kontrol", "Status");
        var optionId = await MakeSelectAsync(control, "I orden");
        var danish = (await LanguageAsync("da")).Id;
        await SeedOptionLabelVersionAsync(optionId, danish, "OK", 1, D(2025, 1, 1));
        await SeedOptionLabelVersionAsync(optionId, danish, "I orden", 2, D(2025, 3, 1));
        await AnsweredAsync(control, D(2025, 2, 11), D(2025, 2, 11).AddHours(9), "1");
        await AnsweredAsync(control, D(2025, 4, 8), D(2025, 4, 8).AddHours(9), "1");

        var data = await ReadAsync(control);

        var rounds = data.Controls.Single().Rounds.OrderBy(x => x.Date).ToList();
        Assert.That(rounds[0].Cells.Values.Single(), Is.EqualTo("OK"));
        Assert.That(rounds[1].Cells.Values.Single(), Is.EqualTo("I orden"));
    }

    [Test]
    public async Task Reader_VersionRowsWithNullVersionOrUpdatedAt_Ignored()
    {
        var control = await ControlAsync("Skrald", "Mængde");
        var danish = (await LanguageAsync("da")).Id;
        await SeedLabelVersionAsync(control.FieldId, danish, "Mængde", 1, D(2025, 1, 1));
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var translationId = await sdk.FieldTranslations
                .Where(x => x.FieldId == control.FieldId && x.LanguageId == danish).Select(x => x.Id).FirstAsync();
            sdk.FieldTranslationVersions.AddRange(
                new FieldTranslationVersion
                {
                    FieldId = control.FieldId, LanguageId = danish, Text = "Uden version", FieldTranslationId = translationId,
                    Version = null, UpdatedAt = Utc(D(2025, 1, 15)), WorkflowState = Constants.WorkflowStates.Created
                },
                new FieldTranslationVersion
                {
                    FieldId = control.FieldId, LanguageId = danish, Text = "Uden tid", FieldTranslationId = translationId,
                    Version = 9, UpdatedAt = null, WorkflowState = Constants.WorkflowStates.Created
                });
            await sdk.SaveChangesAsync();
        }

        await AnsweredAsync(control, D(2025, 2, 11), D(2025, 2, 11).AddHours(9), "3");

        var data = await ReadAsync(control);

        Assert.That(data.Controls.Single().Rounds.Single().Cells.Keys.Single().Label, Is.EqualTo("Mængde"));
    }

    [Test]
    public async Task Reader_RenamedField_TwoRows_OldAnswersUnderOldName()
    {
        var control = await ControlAsync("Foder", "Aflæst");
        await RenameAsync(control, "Aflæst", "Aflæst forbrug", D(2025, 3, 1).AddHours(8));
        await AnsweredAsync(control, D(2025, 2, 11), D(2025, 2, 11).AddHours(9), "10");
        await AnsweredAsync(control, D(2025, 4, 8), D(2025, 4, 8).AddHours(9), "12,5");

        var data = await ReadAsync(control);

        Assert.That(RowsOf(data).Select(x => (x.FieldId, x.Label)),
            Is.EqualTo(new[] { (control.FieldId, "Aflæst"), (control.FieldId, "Aflæst forbrug") }));
        var rounds = data.Controls.Single().Rounds.OrderBy(x => x.Date).ToList();
        Assert.That(rounds[0].Cells.Single().Key.Label, Is.EqualTo("Aflæst"));
        Assert.That(rounds[0].Cells.Single().Value, Is.EqualTo("10"));
        Assert.That(rounds[1].Cells.Single().Key.Label, Is.EqualTo("Aflæst forbrug"));
        Assert.That(rounds[1].Cells.Single().Value, Is.EqualTo("12,5"), "a Danish decimal comma");
    }

    [Test]
    public async Task Reader_ReportLanguage_UsedForLabelsAndProjector()
    {
        var control = await ControlAsync("Vask", "Aflæst");
        var english = await LanguageAsync("en");
        await SeedLabelVersionAsync(control.FieldId, english.Id, "Reading", 1, D(2025, 1, 1));
        await AnsweredAsync(control, D(2025, 2, 11), D(2025, 2, 11).AddHours(9), "7");

        var danishData = await ReadAsync(control);
        var englishData = await ReadAsync(control, english.LanguageCode!);

        Assert.That(RowsOf(danishData).Single().Label, Is.EqualTo("Aflæst"));
        Assert.That(RowsOf(englishData).Single().Label, Is.EqualTo("Reading"));
        Assert.That(englishData.Controls.Single().Rounds.Single().Cells.Single().Key.Label, Is.EqualTo("Reading"));
    }

    // ------------------------------------------------------------------ office rounds, key figures

    [Test]
    public async Task Reader_OfficeRound_ValuesAndDeviation_NoRegistrarAnywhere()
    {
        var control = await ControlAsync("Brandslukker");
        var round = await AnsweredAsync(control, D(2025, 2, 11), D(2025, 2, 11).AddHours(9), "2");
        var task = await OpenAdhocTaskAsync();
        await HitAsync(control, round, task, ControlHitSource.Office);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new ControlOfficeRegistration
            {
                MicrotingSdkCaseId = round.CaseId, RegisteredByUserId = 1, RegisteredByName = "Kontor Kirsten",
                RegisteredAt = DateTime.UtcNow, Note = "Meldt af kontoret", CreatedByUserId = 1, UpdatedByUserId = 1
            }.Create(db);
        }

        var statements = new ConcurrentQueue<string>();
        var data = await RequestAsync((IControlRoundReader rounds) => SpiedReadAsync(statements, rounds, control));

        var json = EverythingIn(data);
        Assert.That(json, Does.Not.Contain("Kontor Kirsten"));
        Assert.That(json, Does.Not.Contain("Meldt af kontoret"));
        Assert.That(data.Deviations.Select(x => (x.AdhocTaskId, x.Open)), Is.EqualTo(new[] { ((int?)task, true) }));
        Assert.That(data.Controls.Single().Rounds.Single().Cells.Values.Single(), Is.EqualTo("2"));
        Assert.That(statements.Where(x => x.Contains("ControlOfficeRegistrations", StringComparison.OrdinalIgnoreCase)),
            Is.Empty, "no statement of the reader names ControlOfficeRegistrations");
        Assert.That(statements, Is.Not.Empty);
    }

    /// <summary>Every text of the data, flattened (a cell dictionary has a record for a key, which JSON refuses).</summary>
    private static string EverythingIn(ControlReportData data) => string.Join("|",
        new[] { data.SetName, data.PropertyName, data.Chr, data.Address }
            .Concat(data.NotDone.Select(x => $"{x.ControlName} {x.AreaName}"))
            .Concat(data.Deviations.Select(x => $"{x.ControlName} {x.FieldLabel} {x.Text}"))
            .Concat(data.Notes.Select(x => $"{x.ControlName} {x.Comment}"))
            .Concat(data.Controls.SelectMany(c => new[] { c.GroupName, c.AreaName, c.Name }
                .Concat(c.Rows.Select(r => r.Label))
                .Concat(c.Rounds.SelectMany(r => r.Cells.Select(x => $"{x.Key.Label} {x.Value}")
                    .Append(r.Initials)))))
            .Select(x => x ?? ""));

    private async Task<ControlReportData> SpiedReadAsync(ConcurrentQueue<string> statements,
        IControlRoundReader rounds, Control control)
    {
        var core = AdhocTestKit.CoreHelperFor(await SdkAsync());
        await using var spied = new BackendConfigurationPnDbContext(
            new DbContextOptionsBuilder<BackendConfigurationPnDbContext>()
                .UseMySql(ConnectionStringFor("420_eform-backend-configuration-plugin"),
                    new MariaDbServerVersion(new Version(11, 2)), x => x.EnableRetryOnFailure())
                .AddInterceptors(new StatementSpy(statements)).Options);
        var scopeReader = new ControlScopeReader(spied, core);
        var reader = new ControlReportReader(spied, core, scopeReader, rounds);
        return await reader.ReadAsync(ScopeOf(control), PropertyId, await LanguageAsync("da"), From, To, Today,
            CancellationToken.None);
    }

    private sealed class StatementSpy(ConcurrentQueue<string> statements) : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            statements.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            statements.Enqueue(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    [Test]
    public async Task Reader_KeyFigures_EqualStatusForTheSameProperty()
    {
        var control = await ControlAsync("Gødning");
        var done = await AnsweredAsync(control, D(2025, 1, 8), D(2025, 1, 8).AddHours(9), "1");
        await AnsweredAsync(control, D(2025, 1, 15), D(2025, 1, 17).AddHours(9), "2");
        await SeedRoundAsync(control.PlanningId, PropertyId, D(2025, 1, 22));
        await HitAsync(control, done, await OpenAdhocTaskAsync());

        var data = await ReadAsync(control);
        var status = await RequestAsync((IComplianceStatusService x) =>
        {
            ((ComplianceStatusService)x).UtcNow = () => Today.AddHours(10);
            return x.GetSetAsync(control.SetId, From, To, CancellationToken.None);
        });
        Assert.That(status.Success, Is.True, status.Message);
        var expected = status.Model.Properties.Single(x => x.Id == PropertyId).Numbers;

        var actual = data.KeyFigures;
        Assert.That((actual.Done, actual.Due, actual.NotDone, actual.Percent, actual.OpenFollowUps, actual.ControlPoints),
            Is.EqualTo((expected.Done, expected.Due, expected.NotDone, expected.Percent, expected.OpenFollowUps,
                expected.ControlPoints)));
        Assert.That(actual.OpenFollowUps, Is.EqualTo(1));
        Assert.That(actual.NotDone, Is.EqualTo(1));
        Assert.That(data.NotDone.Select(x => x.Date), Is.EqualTo(new[] { D(2025, 1, 22) }));
    }

    [Test]
    public async Task Reader_Images_NumberedInRoundOrder_InTheReportLanguage()
    {
        var control = await ControlAsync("Foto", withPhoto: true);
        int uploadedId;
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var pictureType = await sdk.FieldTypes.Where(x => x.Type == Constants.FieldTypes.Picture)
                .Select(x => x.Id).FirstAsync();
            await sdk.Fields.Where(x => x.Id == control.PhotoFieldId)
                .ExecuteUpdateAsync(x => x.SetProperty(f => f.FieldTypeId, pictureType));
            var upload = new Microting.eForm.Infrastructure.Data.Entities.UploadedData
            {
                FileName = "foto.jpg", Checksum = "abc123", Extension = ".jpg", FileLocation = "/tmp/",
                WorkflowState = Constants.WorkflowStates.Created
            };
            await sdk.UploadedDatas.AddAsync(upload);
            await sdk.SaveChangesAsync();
            uploadedId = upload.Id;
        }

        await AnsweredAsync(control, D(2025, 1, 8), D(2025, 1, 8).AddHours(9), "1");
        var photoRound = await AnsweredAsync(control, D(2025, 1, 15), D(2025, 1, 15).AddHours(9), "2");
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            var checkListId = await sdk.Fields.Where(x => x.Id == control.PhotoFieldId).Select(x => x.CheckListId)
                .SingleAsync();
            await new FieldValue
            {
                CaseId = photoRound.CaseId, FieldId = control.PhotoFieldId, CheckListId = checkListId,
                UploadedDataId = uploadedId, Value = "", WorkflowState = Constants.WorkflowStates.Created
            }.Create(sdk);
        }

        foreach (var languageCode in new[] { "da", (await LanguageAsync("en")).LanguageCode! })
        {
            var rounds = (await ReadAsync(control, languageCode)).Controls.Single().Rounds
                .OrderBy(x => x.Date).ToList();

            Assert.That(rounds.Select(x => x.ImageNo), Is.EqualTo(new int?[] { null, 1 }), languageCode);
            Assert.That(rounds[1].Images.Select(x => x.UploadedDataId), Is.EqualTo(new[] { uploadedId }), languageCode);
            Assert.That(rounds[1].Images.Single().FileName, Is.EqualTo($"{uploadedId}_700_abc123.jpg"));
            Assert.That(rounds[0].Images, Is.Empty);
        }
    }

    [Test]
    public async Task Reader_NotesAndImages_NumberedInRoundOrder()
    {
        var control = await ControlAsync("Stald");
        await AnsweredAsync(control, D(2025, 1, 8), D(2025, 1, 8).AddHours(9), "1");
        await AnsweredAsync(control, D(2025, 1, 15), D(2025, 1, 15).AddHours(9), "2", comment: "Pumpen larmer");
        var third = await AnsweredAsync(control, D(2025, 1, 22), D(2025, 1, 22).AddHours(9), "3");
        await HitAsync(control, third, null, remindOn: D(2025, 2, 1));

        var data = await ReadAsync(control);

        var rounds = data.Controls.Single().Rounds.OrderBy(x => x.Date).ToList();
        Assert.That(rounds.Select(x => x.NoteNo), Is.EqualTo(new int?[] { null, 1, 2 }));
        Assert.That(data.Notes.Select(x => (x.No, x.Comment, x.RemindOn)),
            Is.EqualTo(new[] { (1, (string?)"Pumpen larmer", (DateTime?)null), (2, null, (DateTime?)D(2025, 2, 1)) }));
        Assert.That(rounds.Select(x => x.ImageNo), Is.EqualTo(new int?[] { null, null, null }));
    }

    [Test]
    public async Task Reader_RuleHitsOtherThanFollowUp_AreNoDeviationNorMark_ButKeepTheReminder()
    {
        var control = await ControlAsync("Kontrol", withPhoto: true);
        var round = await AnsweredAsync(control, D(2025, 1, 8), D(2025, 1, 8).AddHours(9), "1");
        var task = await OpenAdhocTaskAsync();
        await HitAsync(control, round, task);
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            foreach (var (action, remindOn) in new[]
                     {
                         (FieldRuleAction.RequirePhoto, (DateTime?)null),
                         (FieldRuleAction.SendReminder, (DateTime?)D(2025, 2, 1))
                     })
            {
                await new ControlRuleHit
                {
                    ControlTaskLinkId = control.LinkId, PropertyId = PropertyId, ComplianceId = round.ComplianceId,
                    MicrotingSdkCaseId = round.CaseId, FieldId = control.PhotoFieldId!.Value, FieldRuleId = (int)action + 1,
                    Action = action, Source = ControlHitSource.App, RemindOn = remindOn, Text = "Regel",
                    CreatedByUserId = 1, UpdatedByUserId = 1
                }.Create(db);
            }
        }

        var data = await ReadAsync(control);

        var reportRound = data.Controls.Single().Rounds.Single();
        Assert.That(data.Deviations.Select(x => x.AdhocTaskId), Is.EqualTo(new[] { (int?)task }));
        Assert.That(reportRound.DeviationFieldIds, Is.EqualTo(new[] { control.FieldId }));
        Assert.That(reportRound.AdhocTaskIdByFieldId, Is.EqualTo(new Dictionary<int, int> { [control.FieldId] = task }));
        Assert.That(data.Notes.Select(x => x.RemindOn), Is.EqualTo(new[] { (DateTime?)D(2025, 2, 1) }));
    }
}
