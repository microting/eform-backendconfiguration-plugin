namespace BackendConfiguration.Pn.Integration.Test;

using System.IO;
using System.Text;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;
using BackendConfiguration.Pn.Services.ExcelService;
using DocumentFormat.OpenXml.Packaging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// A round can leave fields out. Every report says "Ikke i denne runde" for such a field, in its own
/// column, and shows everything else as before. Round 1 is completed with only the required field
/// answered and the three others left out; round 2 is completed with every field answered.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyReportTests : FieldFrequencyTestBase
{
    private const string NotInRound = ComplianceReportEformProjector.NotInThisRound;
    private static readonly string[] LeftOut = ["Bemærkning", "Måleraflæsning", "Utæt"];

    private Compliance _round1 = null!;
    private Compliance _round2 = null!;

    private async Task TwoRoundsAsync(bool leaveOut)
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(2));
        Assert.That(await CatchUpAsync(), Is.EqualTo(2));
        _round1 = await RoundAsync(Tue(1));
        _round2 = await RoundAsync(Tue(2));
        if (leaveOut)
        {
            var core = await GetCore();
            await core.CaseExcludeFields(_round1.MicrotingSdkCaseId, LeftOut.Select(x => Fields[x]).ToList());
        }

        await CompleteInAppAsync(_round1, ("Initialer", "MM"));
        await CompleteInAppAsync(_round2, ("Bemærkning", "Alt i orden"), ("Måleraflæsning", "12,5"),
            ("Utæt", "checked"), ("Initialer", "MM"));
    }

    private async Task<Dictionary<string, string>> CellsOfAsync(int caseId)
    {
        var groups = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));
        Assert.That(groups.Success, Is.True, groups.Message);
        var table = groups.Model.SelectMany(x => x.Templates).Single();
        var cells = table.Cases.Single(x => x.SdkCaseId == caseId).Cells;
        return Fields.ToDictionary(x => x.Key,
            x => cells.GetValueOrDefault(ComplianceReportEformProjector.CellKey(x.Value), "<none>"));
    }

    [Test]
    public async Task ComplianceReport_LeftOutField_ShowsIkkeIDenneRunde()
    {
        await TwoRoundsAsync(leaveOut: true);

        var cells = await CellsOfAsync(_round1.MicrotingSdkCaseId);

        // text, number and checkbox columns alike; the answered field is as ever
        Assert.That(cells["Bemærkning"], Is.EqualTo(NotInRound));
        Assert.That(cells["Måleraflæsning"], Is.EqualTo(NotInRound));
        Assert.That(cells["Utæt"], Is.EqualTo(NotInRound));
        Assert.That(cells["Initialer"], Is.EqualTo("MM"));
        // the other round has no field left out
        var other = await CellsOfAsync(_round2.MicrotingSdkCaseId);
        Assert.That(other["Bemærkning"], Is.EqualTo("Alt i orden"));
        // the comma is replaced by invariant string code, whatever the culture
        Assert.That(other["Måleraflæsning"], Is.EqualTo("12.5"));
        Assert.That(other["Utæt"], Is.EqualTo("checked"));
    }

    [Test]
    public async Task ComplianceReport_DueButUnanswered_LooksAsToday()
    {
        await TwoRoundsAsync(leaveOut: false);

        var cells = await CellsOfAsync(_round1.MicrotingSdkCaseId);

        // no entry at all: the screen draws its dash, as it did before
        Assert.That(cells["Bemærkning"], Is.EqualTo("<none>"));
        Assert.That(cells["Måleraflæsning"], Is.EqualTo("<none>"));
        Assert.That(cells["Utæt"], Is.EqualTo("<none>"));
        Assert.That(cells["Initialer"], Is.EqualTo("MM"));
    }

    private GenerateReportModel OldReportRequest() => new()
    {
        DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
    };

    private static void AssertAligned(List<KeyValuePair<int, string>> headers, ReportEformItemModel left,
        ReportEformItemModel full, Dictionary<string, int> fields)
    {
        Assert.That(left.CaseFields, Has.Count.EqualTo(full.CaseFields.Count), "a column was added or lost");
        foreach (var label in LeftOut)
        {
            var at = headers.FindIndex(x => x.Key == fields[label]);
            Assert.That(at, Is.GreaterThanOrEqualTo(0), label);
            Assert.That(left.CaseFields[at].Value, Is.EqualTo(NotInRound), label);
            Assert.That(full.CaseFields[at].Value, Is.Not.EqualTo(NotInRound), label);
        }

        var initials = headers.FindIndex(x => x.Key == fields["Initialer"]);
        Assert.That(left.CaseFields[initials].Value, Is.EqualTo("MM"));
        Assert.That(full.CaseFields[initials].Value, Is.EqualTo("MM"));
    }

    [Test]
    public async Task OldReport_LeftOutField_KeepsColumnsAligned()
    {
        await TwoRoundsAsync(leaveOut: true);

        var v1 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReport(OldReportRequest(), isDocx: false));
        Assert.That(v1.Success, Is.True, v1.Message);
        var v1Table = v1.Model.Single(x => x.Items.Count > 0);
        AssertAligned(v1Table.ItemHeaders,
            v1Table.Items.Single(x => x.MicrotingSdkCaseId == _round1.MicrotingSdkCaseId),
            v1Table.Items.Single(x => x.MicrotingSdkCaseId == _round2.MicrotingSdkCaseId), Fields);

        var v2 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReportV2(OldReportRequest(), isDocx: false));
        Assert.That(v2.Success, Is.True, v2.Message);
        var v2Table = v2.Model.SelectMany(x => x.GroupEform).Single();
        AssertAligned(v2Table.ItemHeaders,
            v2Table.Items.Single(x => x.MicrotingSdkCaseId == _round1.MicrotingSdkCaseId),
            v2Table.Items.Single(x => x.MicrotingSdkCaseId == _round2.MicrotingSdkCaseId), Fields);
    }

    /// <summary>Report v1 has its own branch for a field with no stored answer; it showed "".</summary>
    [Test]
    public async Task OldReport_V1_LeftOutFieldWithoutValueRow_ShowsIkkeIDenneRunde()
    {
        await TwoRoundsAsync(leaveOut: true);
        foreach (var label in LeftOut)
        {
            Assert.That((await AnswersAsync(_round1.MicrotingSdkCaseId)).Any(x => x.StartsWith(label + " =")),
                Is.False, $"{label} has an answer row; the test would not reach the branch");
        }

        var v1 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReport(OldReportRequest(), isDocx: false));

        var table = v1.Model.Single(x => x.Items.Count > 0);
        var item = table.Items.Single(x => x.MicrotingSdkCaseId == _round1.MicrotingSdkCaseId);
        foreach (var label in LeftOut)
        {
            var at = table.ItemHeaders.FindIndex(x => x.Key == Fields[label]);
            Assert.That(item.CaseFields[at].Value, Is.EqualTo(NotInRound), label);
        }
    }

    private async Task<string> CsvAsync(string viewMode)
    {
        var request = ReportRequest("all");
        var file = await RequestAsync((IBackendConfigurationComplianceExportService x) =>
            x.Export(new ComplianceReportExportRequestModel
            {
                PropertyId = PropertyId, Status = request.Status, DateFrom = request.DateFrom,
                DateTo = request.DateTo, ViewMode = viewMode, Format = "csv"
            }));
        Assert.That(file.Success, Is.True, file.Message);
        using var reader = new StreamReader(file.Model.Content, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// The CSV is the real export. PDF is the Word file turned into PDF by LibreOffice, and the compliance
    /// export has no Excel; the Word file is read here, and it is the same document the PDF is made from.
    /// </summary>
    [Test]
    public async Task Exports_LeftOutCheckbox_ShowsIkkeIDenneRunde()
    {
        await TwoRoundsAsync(leaveOut: true);

        var csv = await CsvAsync("report");
        // Bemærkning, Måleraflæsning and Utæt of round 1
        Assert.That(csv.Split(NotInRound).Length - 1, Is.EqualTo(3), csv);

        var groups = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));
        var localizer = await RequestAsync((IBackendConfigurationLocalizationService x) =>
            Task.FromResult(x));
        var document = ComplianceExportDocumentBuilder.BuildReport(groups.Model, "period", false, localizer);
        var checkBoxColumn = document.Tables.Single().Columns.FindIndex(x => x.Key == "f" + Fields["Utæt"]);
        Assert.That(checkBoxColumn, Is.GreaterThanOrEqualTo(0));
        var leftOutRow = document.Tables.Single().Rows.Single(x =>
            x.Cells[document.Tables.Single().Columns.FindIndex(c => c.Key == "CaseId")].Number
            == _round1.MicrotingSdkCaseId);
        Assert.That(leftOutRow.Cells[checkBoxColumn].Text, Is.EqualTo(NotInRound));
        Assert.That(leftOutRow.Cells[checkBoxColumn].Checked, Is.Null);
        await using var docx = await new ComplianceExportWordWriter(localizer,
            NullLogger<ComplianceExportWordWriter>.Instance).WriteAsync(document, null);
        using var word = WordprocessingDocument.Open(docx, false);
        var text = word.MainDocumentPart!.Document!.InnerText;
        Assert.That(text.Split(NotInRound).Length - 1, Is.EqualTo(3), text);
    }

    /// <summary>The old report's Excel file, made from the data of GenerateReportV2.</summary>
    [Test]
    public async Task OldReport_Excel_LeftOutField_ShowsIkkeIDenneRunde()
    {
        await TwoRoundsAsync(leaveOut: true);
        var v2 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReportV2(OldReportRequest(), isDocx: false));
        var localizer = await RequestAsync((IBackendConfigurationLocalizationService x) => Task.FromResult(x));
        await using var context = CreateFreshBackendConfigurationDbContext();

        var excel = await new ExcelService(NullLogger<ExcelService>.Instance, localizer, context)
            .GenerateExcelDashboard(v2.Model);

        Assert.That(excel.Success, Is.True, excel.Message);
        using var workbook = SpreadsheetDocument.Open(excel.Model, false);
        var text = workbook.WorkbookPart!.SharedStringTablePart?.SharedStringTable.InnerText
                   + string.Concat(workbook.WorkbookPart.WorksheetParts.Select(x => x.Worksheet.InnerText));
        Assert.That(text.Split(NotInRound).Length - 1, Is.EqualTo(3), text);
    }

    [Test]
    public async Task Reports_NoFrequencies_AreIdentical()
    {
        // The recorded results of FieldFrequencyReportBaselineTests pin the whole output; this only
        // pins that nothing here says the text when no round leaves a field out.
        await TwoRoundsAsync(leaveOut: false);

        Assert.That(await CsvAsync("report"), Does.Not.Contain(NotInRound));
        Assert.That(await CsvAsync("details"), Does.Not.Contain(NotInRound));
        var v1 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReport(OldReportRequest(), isDocx: false));
        Assert.That(v1.Model.SelectMany(x => x.Items).SelectMany(x => x.CaseFields).Select(x => x.Value),
            Does.Not.Contain(NotInRound));
        var v2 = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReportV2(OldReportRequest(), isDocx: false));
        Assert.That(v2.Model.SelectMany(x => x.GroupEform).SelectMany(x => x.Items)
            .SelectMany(x => x.CaseFields).Select(x => x.Value), Does.Not.Contain(NotInRound));
    }
}
