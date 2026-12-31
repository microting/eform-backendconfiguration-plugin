#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Text.Json;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceLogbooks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceLogbooks;
using BackendConfiguration.Pn.Services.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceStatus;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;
using FieldFrequencyUnit = Microting.eForm.Infrastructure.Constants.FieldFrequencyUnit;
using FieldTypes = Microting.eForm.Infrastructure.Constants.Constants.FieldTypes;

/// <summary>
/// Roadmap L5 (phase 10e): the logbook packs on Status and the logbook report of Rapporter, on the L3 fixture's
/// logbook "Skadedyr" (Fælder above 8 makes a follow-up). The entries are made and submitted through the app's path.
/// </summary>
public partial class ControlFollowUpLogbookTests
{
    private static DateTime Yesterday => DateTime.UtcNow.Date.AddDays(-1);
    private static DateTime Tomorrow => DateTime.UtcNow.Date.AddDays(1);

    private Task<T> StatusReaderAsync<T>(Func<ILogbookStatusReader, Task<T>> call) =>
        RequestAsync((IServiceProvider sp) => call(ActivatorUtilities.CreateInstance<LogbookStatusReader>(sp,
            ActivatorUtilities.CreateInstance<ControlScopeReader>(sp))));

    private static LogbookReportService ReportService(IServiceProvider sp, FakeControlReportPdfConverter pdf) =>
        ActivatorUtilities.CreateInstance<LogbookReportService>(sp,
            ActivatorUtilities.CreateInstance<ControlScopeReader>(sp), pdf, Substitute.For<ITailBitePhotoStorage>());

    /// <summary>A submitted entry with Fælder = <paramref name="number"/>; above 8 it has a follow-up.</summary>
    private async Task<LogbookEntryResponseSummary> SubmittedEntryAsync(Logbook logbook, int propertyId, string number,
        string comment = "")
    {
        var key = Key();
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(key, propertyId, logbook, number, comment)));
        await SubmitAsync(SiteId, key);
        var entry = await EntryAsync(key);
        return new LogbookEntryResponseSummary(key, entry.Id, entry.MicrotingSdkCaseId);
    }

    private sealed record LogbookEntryResponseSummary(string Key, int Id, int CaseId);

    private async Task<int?> FollowUpOfAsync(int entryId)
    {
        await using var db = CreateFreshBackendConfigurationDbContext();
        return await db.ControlRuleHits.AsNoTracking()
            .Where(x => x.LogbookEntryId == entryId && x.Action == FieldRuleAction.CreateFollowUp)
            .Select(x => x.AdhocTaskId).SingleAsync();
    }

    // ------------------------------------------------------------------ Status

    [Test]
    public async Task Status_Pack_CountsTheSubmittedEntriesOfThePeriod()
    {
        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        var unused = await LogbookAsync("Uden placering");
        await SubmittedEntryAsync(logbook, _propertyId, "3");
        await SubmittedEntryAsync(logbook, _propertyId, "9");
        // An Open entry (created, never submitted) is never counted.
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(Key(), _propertyId, logbook, "9")));

        var rows = (await StatusReaderAsync(x => x.ListAsync(Yesterday, Tomorrow))).Model;
        var row = rows.Single(x => x.TemplateId == logbook.TemplateId);
        Assert.Multiple(() =>
        {
            Assert.That(rows.Select(x => x.TemplateId), Does.Not.Contain(unused.TemplateId),
                "a logbook with no placement and no entry has no pack");
            Assert.That(row.Name, Is.EqualTo("Skadedyr"));
            Assert.That(row.PropertyCount, Is.EqualTo(1));
            Assert.That(row.EntryCount, Is.EqualTo(2));
            Assert.That(row.DeviationCount, Is.EqualTo(1));
            Assert.That(row.OpenFollowUps, Is.EqualTo(1));
        });

        var before = (await StatusReaderAsync(x => x.ListAsync(Yesterday.AddDays(-30), Yesterday.AddDays(-1)))).Model
            .Single(x => x.TemplateId == logbook.TemplateId);
        Assert.That((before.EntryCount, before.DeviationCount, before.OpenFollowUps), Is.EqualTo((0, 0, 0)),
            "a period before the entries: the pack stays (it is placed), with no entries");
        var invalid = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            StatusReaderAsync(x => x.ListAsync(Tomorrow, Yesterday)))!;
        Assert.That(invalid.ErrorKeys, Is.EqualTo(new[] { ComplianceStatusErrors.InvalidPeriod }));
    }

    [Test]
    public async Task Status_Entries_RowsWithAnswers_AndTheStatusOfTheirFollowUp()
    {
        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        var calm = await SubmittedEntryAsync(logbook, _propertyId, "3", "Alt roligt");
        var deviating = await SubmittedEntryAsync(logbook, _propertyId, "9");
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(Key(), _propertyId, logbook, "9")));
        var taskId = await FollowUpOfAsync(deviating.Id);
        Assert.That(taskId, Is.Not.Null);

        var rows = (await StatusReaderAsync(x => x.EntriesAsync(logbook.TemplateId, Yesterday, Tomorrow, null))).Model;
        Assert.That(rows.Select(x => x.EntryId), Is.EqualTo(new[] { deviating.Id, calm.Id }),
            "the submitted entries only, newest first");
        var open = rows[0];
        var registered = rows[1];
        Assert.Multiple(() =>
        {
            Assert.That(open.Status, Is.EqualTo(LogbookEntryStatus.FollowUpOpen));
            Assert.That(open.FollowUpTaskIds, Is.EqualTo(new[] { taskId!.Value }));
            Assert.That(open.OpenFollowUpTaskIds, Is.EqualTo(new[] { taskId.Value }));
            Assert.That(open.Answers.Single(a => a.FieldId == logbook.FieldIds[NumberField]),
                Has.Property(nameof(LogbookEntryAnswerModel.Value)).EqualTo("9")
                    .And.Property(nameof(LogbookEntryAnswerModel.Label)).EqualTo("Fælder")
                    .And.Property(nameof(LogbookEntryAnswerModel.Deviation)).True);
            Assert.That(open.Answers.Single(a => a.FieldId == logbook.FieldIds[CheckBoxField]).Value, Is.EqualTo("✔"));
            Assert.That(open.PropertyId, Is.EqualTo(_propertyId));
            Assert.That(open.WorkerInitials, Is.Not.Empty);
            Assert.That(registered.Status, Is.EqualTo(LogbookEntryStatus.Registered));
            Assert.That(registered.FollowUpTaskIds, Is.Empty);
            Assert.That(registered.Comment, Is.EqualTo("Alt roligt"));
            Assert.That(registered.Answers.Any(a => a.Deviation), Is.False);
        });

        // The follow-up is closed: the entry is "Registreret", and the pack counts no open follow-up.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await db.AdhocTasks.Where(x => x.Id == taskId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, AdhocTaskStatus.Done)
                    .SetProperty(x => x.Completed, true));
        }

        var closed = (await StatusReaderAsync(x => x.EntriesAsync(logbook.TemplateId, Yesterday, Tomorrow, null)))
            .Model.Single(x => x.EntryId == deviating.Id);
        Assert.Multiple(async () =>
        {
            Assert.That(closed.Status, Is.EqualTo(LogbookEntryStatus.Registered));
            Assert.That(closed.FollowUpTaskIds, Is.EqualTo(new[] { taskId!.Value }));
            Assert.That(closed.OpenFollowUpTaskIds, Is.Empty);
            Assert.That((await StatusReaderAsync(x => x.ListAsync(Yesterday, Tomorrow))).Model
                .Single(x => x.TemplateId == logbook.TemplateId).OpenFollowUps, Is.EqualTo(0));
        });

        var other = await SeedPropertyAsync("Uden registreringer");
        Assert.That((await StatusReaderAsync(x => x.EntriesAsync(logbook.TemplateId, Yesterday, Tomorrow, other)))
            .Model, Is.Empty, "the property filter");
        var notLogbook = await Assert.ThrowsAsync<ComplianceRequestException>(() =>
            StatusReaderAsync(x => x.EntriesAsync(99_999_999, Yesterday, Tomorrow, null)))!;
        Assert.That(notLogbook.ErrorKeys, Is.EqualTo(new[] { LogbookErrors.LogbookNotFound }));
    }

    [Test]
    public async Task Status_ControlPacks_AreUnchangedByALogbookEntryOnTheSameProperty()
    {
        var (day, _) = await SeedControlRoundAsync(_propertyId, $"Gruppe {Guid.NewGuid():N}"[..20],
            new TemplateFieldSeed(FieldTypes.CheckBox, "Rent", FrequencyUnit: FieldFrequencyUnit.Week, FrequencyEvery: 1));
        var from = day.AddDays(-14);
        var to = day.AddDays(14);
        async Task<string> ControlStatusAsync() => JsonSerializer.Serialize(
            (await RequestAsync((IComplianceStatusService x) =>
            {
                ((ComplianceStatusService)x).UtcNow = () => day.AddHours(10);
                return x.ListAsync(from, to);
            })).Model);
        var before = await ControlStatusAsync();

        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        await SubmittedEntryAsync(logbook, _propertyId, "9");

        Assert.That(await ControlStatusAsync(), Is.EqualTo(before));
    }

    // ------------------------------------------------------------------ Rapporter

    [Test]
    public async Task Report_Form_ListsTheLogbookWithItsProperties_OnlyWhileTheSwitchIsOn()
    {
        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        var unplacedWithEntry = await SeedPropertyAsync("Tidligere placeret");
        await PlaceAsync(logbook.TemplateId, _propertyId, unplacedWithEntry);
        await SubmittedEntryAsync(logbook, unplacedWithEntry, "3");
        await PlaceAsync(logbook.TemplateId, _propertyId);
        var pdf = new FakeControlReportPdfConverter();

        var options = await RequestAsync((IServiceProvider sp) => ReportService(sp, pdf).OptionsAsync(default));
        var option = options.Single(x => x.Id == logbook.TemplateId);
        Assert.That(option.Name, Is.EqualTo("Skadedyr"));
        Assert.That(option.Properties.Select(x => x.Id), Is.EquivalentTo(new[] { _propertyId, unplacedWithEntry }),
            "placed, or with a submitted entry");

        var on = await RequestAsync((IServiceProvider sp) => ControlReportServiceWith(sp, pdf).GetFormAsync(null));
        Assert.That(on.Model.Logbooks?.Select(x => x.Id), Does.Contain(logbook.TemplateId));
        await LogbooksAsync(false);
        try
        {
            var off = await RequestAsync((IServiceProvider sp) => ControlReportServiceWith(sp, pdf).GetFormAsync(null));
            Assert.That(off.Model.Logbooks, Is.Null);
            Assert.That(Newtonsoft.Json.JsonConvert.SerializeObject(off.Model), Does.Not.Contain("logbooks")
                .IgnoreCase, "the answer is as before");

            // With the switch off the field is not read: the spec goes to the set renderer, as before.
            var renderer = new SetRenderer();
            var spec = new ControlReportSpecModel { LogbookTemplateId = logbook.TemplateId };
            var refused = await Assert.ThrowsAsync<ComplianceRequestException>(() => RequestAsync((IServiceProvider sp) =>
                ControlReportServiceWith(sp, pdf, renderer).RenderAsync(spec)))!;
            Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { ControlReportErrors.SetNotFound }));
            Assert.That(renderer.Resolved, Is.EqualTo(new[] { spec }));
            Assert.That(pdf.Converted, Is.Empty);
        }
        finally
        {
            await LogbooksAsync(true);
        }
    }

    [Test]
    public async Task Report_Render_HoldsTheEntryRows_TheDeviation_AndTheKeyFigures()
    {
        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        var calm = await SubmittedEntryAsync(logbook, _propertyId, "3", "Alt roligt");
        var deviating = await SubmittedEntryAsync(logbook, _propertyId, "9");
        var taskId = await FollowUpOfAsync(deviating.Id);
        var pdf = new FakeControlReportPdfConverter();

        var rendered = await RequestAsync((IServiceProvider sp) => ControlReportServiceWith(sp, pdf).RenderAsync(
            new ControlReportSpecModel
            {
                LogbookTemplateId = logbook.TemplateId, PropertyIds = [_propertyId],
                PeriodKind = ControlReportPeriodKind.Free, PeriodFrom = Yesterday, PeriodTo = Tomorrow
            }));

        Assert.That(rendered.Success, Is.True, rendered.Message);
        Assert.That(rendered.Model.MimeType, Is.EqualTo("application/pdf"));
        Assert.That(rendered.Model.FileName, Does.StartWith("Logbog Skadedyr – "));
        var text = pdf.Converted.Single();
        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("Logbog · Skadedyr · udfyldes ved behov"));
            Assert.That(text, Does.Contain("Registreringer"));
            Assert.That(text, Does.Contain("Med afvigelse"));
            Assert.That(text, Does.Contain("Fælder"));
            Assert.That(text, Does.Contain($"9 (!) A{taskId}"), "the deviation and its follow-up on the row");
            Assert.That(text, Does.Contain(calm.Id.ToString()));
            Assert.That(text, Does.Contain(deviating.Id.ToString()));
            Assert.That(text, Does.Contain("Afvigelser og opfølgninger"));
            Assert.That(text, Does.Contain("Alt roligt"));
        });

        var notPlaced = await SeedPropertyAsync("Ikke placeret");
        var refused = await Assert.ThrowsAsync<ComplianceRequestException>(() => RequestAsync((IServiceProvider sp) =>
            ControlReportServiceWith(sp, pdf).RenderAsync(new ControlReportSpecModel
            {
                LogbookTemplateId = logbook.TemplateId, PropertyIds = [notPlaced]
            })))!;
        Assert.That(refused.ErrorKeys, Is.EqualTo(new[] { LogbookReportErrors.PropertyNotInLogbook }));
    }

    [Test]
    public async Task Report_Read_CountsTheEntriesOfTheProperty()
    {
        var logbook = await LogbookAsync("Skadedyr", _propertyId);
        await SubmittedEntryAsync(logbook, _propertyId, "3");
        await SubmittedEntryAsync(logbook, _propertyId, "9");
        await EntriesAsync(x => x.CreateAsync(SiteId, Create(Key(), _propertyId, logbook, "9")));
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var danish = await sdk.Languages.AsNoTracking().SingleAsync(x => x.LanguageCode == "da");
        int checkListId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            checkListId = await db.ControlTemplates.Where(x => x.Id == logbook.TemplateId).Select(x => x.CheckListId)
                .SingleAsync();
        }

        var data = await RequestAsync((IServiceProvider sp) => ReportService(sp, new FakeControlReportPdfConverter())
            .ReadAsync(logbook.TemplateId, checkListId, "Skadedyr", _propertyId, danish, Yesterday, Tomorrow, default));

        Assert.Multiple(() =>
        {
            Assert.That(data.KeyFigures, Is.EqualTo(new LogbookReportKeyFigures(2, 1, 1)));
            Assert.That(data.Entries, Has.Count.EqualTo(2), "Open entries are not in the report");
            Assert.That(data.Entries[0].SubmittedAt, Is.LessThanOrEqualTo(data.Entries[1].SubmittedAt), "oldest first");
            Assert.That(data.Deviations, Has.Count.EqualTo(1));
            Assert.That(data.Fields.Select(x => x.Label), Does.Contain("Fælder").And.Contain("Spor"));
        });
    }

    /// <summary>The tab's report service with the logbook service of <paramref name="pdf"/> and a set renderer that refuses.</summary>
    private static IControlReportService ControlReportServiceWith(IServiceProvider sp, FakeControlReportPdfConverter pdf,
        SetRenderer? renderer = null)
    {
        var scope = ActivatorUtilities.CreateInstance<ControlScopeReader>(sp);
        return ActivatorUtilities.CreateInstance<ControlReportService>(sp,
            renderer ?? new SetRenderer(), scope, (ILogbookReportService)ReportService(sp, pdf));
    }

    /// <summary>The set renderer of a tenant with no set: every spec is refused as the real one refuses set 0.</summary>
    private sealed class SetRenderer : IControlReportRenderer
    {
        public List<ControlReportSpecModel> Resolved { get; } = [];

        public Task<IReadOnlyList<int>> ResolvePropertiesAsync(ControlReportSpecModel spec, CancellationToken ct)
        {
            Resolved.Add(spec);
            throw ComplianceRequestException.NotFound(ControlReportErrors.SetNotFound);
        }

        public Task<RenderedControlReport> RenderPropertyAsync(ControlReportSpecModel spec, int propertyId,
            DateTime from, DateTime to, Language language, CancellationToken ct) =>
            throw new InvalidOperationException("a logbook spec never reaches the set renderer");

        public Task<ControlReportData> ReadDataAsync(ControlReportSpecModel spec, int propertyId, DateTime from,
            DateTime to, Language language, CancellationToken ct) =>
            throw new InvalidOperationException("a logbook spec never reaches the set renderer");
    }
}
