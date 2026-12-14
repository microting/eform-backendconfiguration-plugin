namespace BackendConfiguration.Pn.Integration.Test;

using System.Text.Json.Nodes;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.Report;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationReportService;

/// <summary>
/// Records the reports over three rounds that were completed in the app, with every field answered (w1),
/// only the required one answered (w2), and not completed at all (w3). See
/// <see cref="FieldFrequencyBaselineTests"/> for the rules of these recordings.
/// <para>Single columns and normalisation per field type are pinned in
/// ComplianceReportEformColumnsTests; the CSV writer in ComplianceExportWriterTests. New here is the
/// whole result for rounds made and answered through the real services, and any coverage of
/// GenerateReport and GenerateReportV2.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class FieldFrequencyReportBaselineTests : FieldFrequencyTestBase
{
    [SetUp]
    public async Task ThreeRounds()
    {
        await CreateWeeklyTaskAsync(Tue(1), Tue(3));
        Assert.That(await CatchUpAsync(), Is.EqualTo(3));
        await CompleteInAppAsync(await RoundAsync(Tue(1)), ("Bemærkning", "Alt i orden; \"æøå\""),
            ("Måleraflæsning", "1234,5"), ("Utæt", "checked"), ("Initialer", "MM"));
        await CompleteInAppAsync(await RoundAsync(Tue(2)), ("Initialer", "MM"));
        await NameRoundsAsync();
    }

    [Test]
    public async Task ComplianceReport_AnsweredAndUnansweredFields_IsIdentical()
    {
        var answered = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.EformColumns(ReportRequest("all")));
        var rounds = await RequestAsync((IBackendConfigurationComplianceReportService x) =>
            x.Index(ReportRequest("all")));

        await Recorder.AssertMatchesAsync(new JsonObject
        {
            ["report"] = Recorder.Json(answered), ["details"] = Recorder.Json(rounds)
        }, "ComplianceReport");
    }

    [TestCase("report")]
    [TestCase("details")]
    public async Task ComplianceReport_CsvExport_IsIdentical(string viewMode)
    {
        var request = ReportRequest("all");
        var file = await RequestAsync((IBackendConfigurationComplianceExportService x) =>
            x.Export(new ComplianceReportExportRequestModel
            {
                PropertyId = PropertyId, Status = request.Status, DateFrom = request.DateFrom,
                DateTo = request.DateTo, ViewMode = viewMode, Format = "csv"
            }));

        await Recorder.AssertMatchesAsync(Recorder.Json(file), $"ComplianceReport_Csv_{viewMode}");
    }

    private GenerateReportModel OldReportRequest() => new()
    {
        DateFrom = Day(1, DayOfWeek.Monday), DateTo = Day(4, DayOfWeek.Sunday), TagIds = [HeadlineTagId]
    };

    /// <summary>"Rapporter v1": the report/reports endpoint, and the data of its file export.</summary>
    [Test]
    public async Task OldReport_GenerateReport_IsIdentical()
    {
        var report = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReport(OldReportRequest(), isDocx: false));

        await Recorder.AssertMatchesAsync(Recorder.Json(report), "OldReport_GenerateReport");
    }

    [Test]
    public async Task OldReport_GenerateReportV2_IsIdentical()
    {
        var report = await RequestAsync((IBackendConfigurationReportService x) =>
            x.GenerateReportV2(OldReportRequest(), isDocx: false));

        await Recorder.AssertMatchesAsync(Recorder.Json(report), "OldReport_GenerateReportV2");
    }
}
