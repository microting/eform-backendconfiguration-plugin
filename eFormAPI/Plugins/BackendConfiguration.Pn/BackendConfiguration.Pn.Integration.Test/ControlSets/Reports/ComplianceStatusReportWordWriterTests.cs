#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.Extensions.Logging.Abstractions;

/// <summary>
/// The three opt-in settings 4c's report builder needs from the Word writer: a portrait page, custom header lines
/// and a repeated header row on one table. No database, as <see cref="ComplianceExportWriterTests"/>; the SDK core
/// is null, which the writer allows for a document without images.
/// </summary>
[Parallelizable(ParallelScope.All)]
[TestFixture]
public class ComplianceStatusReportWordWriterTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static ComplianceExportTable Table(string header, params string[] rows) => new()
    {
        Columns = [new ComplianceExportColumn { Header = header }, new ComplianceExportColumn { Header = header + "2" }],
        Rows = rows.Select(x => new ComplianceExportRow
        {
            Cells = [ComplianceExportCell.FromText(x), ComplianceExportCell.FromText(x + "b")]
        }).ToList()
    };

    private static ComplianceExportDocument Document() => new()
    {
        Title = "Rapport", Period = "01.01.2026 – 31.03.2026", PropertyLabel = "Gården", BoardLabel = "Tavle",
        WorkerLabel = "Alle", Tables = [Table("Alpha", "r1", "r2")]
    };

    private static async Task<XDocument> WriteAsync(ComplianceExportDocument document)
    {
        var writer = new ComplianceExportWordWriter(new KeyLocalizer(), NullLogger.Instance);
        await using var docx = await writer.WriteAsync(document, null!);
        using var word = WordprocessingDocument.Open(docx, false);
        return Load(word.MainDocumentPart!);
    }

    private static async Task<(XDocument Main, List<XDocument> Headers, List<XDocument> Footers)> WriteAllAsync(
        ComplianceExportDocument document)
    {
        var writer = new ComplianceExportWordWriter(new KeyLocalizer(), NullLogger.Instance);
        await using var docx = await writer.WriteAsync(document, null!);
        using var word = WordprocessingDocument.Open(docx, false);
        var main = word.MainDocumentPart!;
        return (Load(main), main.HeaderParts.Select(Load).ToList(), main.FooterParts.Select(Load).ToList());
    }

    private static XDocument Load(OpenXmlPart part)
    {
        using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        return XDocument.Load(stream);
    }

    private static XElement PageSize(XDocument main) =>
        main.Root!.Element(W + "body")!.Element(W + "sectPr")!.Element(W + "pgSz")!;

    [Test]
    public async Task Writer_Portrait_PageSizeSwapped_FooterTabFits()
    {
        var document = Document();
        document.Orientation = ComplianceExportOrientation.Portrait;
        var (main, _, footers) = await WriteAllAsync(document);

        var size = PageSize(main);
        Assert.That(size.Attribute(W + "w")?.Value, Is.EqualTo("11909"));
        Assert.That(size.Attribute(W + "h")?.Value, Is.EqualTo("16834"));
        Assert.That(size.Attribute(W + "orient"), Is.Null);
        var tab = footers.Single().Descendants(W + "tab").Single(x => x.Attribute(W + "val")?.Value == "right");
        Assert.That(tab.Attribute(W + "pos")?.Value, Is.EqualTo("9029"));
        Assert.That(ComplianceExportWordWriter.PortraitFooterRightTabTwips, Is.EqualTo(9029));

        var landscape = await WriteAllAsync(Document());
        var landscapeSize = PageSize(landscape.Main);
        Assert.That(landscapeSize.Attribute(W + "orient")?.Value, Is.EqualTo("landscape"));
        Assert.That(landscapeSize.Attribute(W + "w")?.Value, Is.EqualTo("16834"));
        Assert.That(landscapeSize.Attribute(W + "h")?.Value, Is.EqualTo("11909"));
        Assert.That(landscape.Footers.Single().Descendants(W + "tab")
                .Single(x => x.Attribute(W + "val")?.Value == "right").Attribute(W + "pos")?.Value,
            Is.EqualTo(ComplianceExportWordWriter.FooterRightTabTwips.ToString(CultureInfo.InvariantCulture)));
    }

    [Test]
    public async Task Writer_HeaderLines_ReplaceFilterHeader_FirstBold()
    {
        var document = Document();
        document.HeaderLines = ["CHR 12345 – Gården", "Periode 2026", "Udarbejdet af Microting"];
        var (_, headers, _) = await WriteAllAsync(document);

        var paragraphs = headers.Single().Descendants(W + "p").ToList();
        Assert.That(paragraphs.Select(x => string.Concat(x.Descendants(W + "t").Select(t => t.Value))),
            Is.EqualTo(new[] { "CHR 12345 – Gården", "Periode 2026", "Udarbejdet af Microting" }));
        Assert.That(paragraphs.Select(x => x.Descendants(W + "b").Any()), Is.EqualTo(new[] { true, false, false }));

        var today = await WriteAllAsync(Document());
        var todayText = string.Concat(today.Headers.Single().Descendants(W + "t").Select(x => x.Value));
        Assert.That(todayText, Does.Contain("Property:").And.Contain("Employees:"));
    }

    [Test]
    public async Task Writer_RepeatHeaderRow_SetsTblHeaderOnThatTableOnly()
    {
        var document = Document();
        document.Tables = [Table("Alpha", "a1", "a2"), Table("Beta", "b1"), Table("Gamma", "c1", "c2")];
        document.Tables[1].RepeatHeaderRow = true;
        var (main, _, _) = await WriteAllAsync(document);

        var tables = main.Descendants(W + "tbl").ToList();
        Assert.That(tables, Has.Count.EqualTo(3));
        var flagged = tables.Select(t => t.Descendants(W + "tblHeader").Count()).ToList();
        Assert.That(flagged, Is.EqualTo(new[] { 0, 1, 0 }));
        var firstRow = tables[1].Elements(W + "tr").First();
        Assert.That(firstRow.Element(W + "trPr")!.Element(W + "tblHeader"), Is.Not.Null);
        Assert.That(string.Concat(firstRow.Descendants(W + "t").Select(x => x.Value)), Is.EqualTo("BetaBeta2"));
        Assert.That(tables[1].Elements(W + "tr").Skip(1).SelectMany(r => r.Descendants(W + "tblHeader")), Is.Empty);
    }

    [Test]
    public async Task Writer_RepeatHeaderRow_IdenticalHeaders_OnlyTheFlaggedOrdinal()
    {
        var document = Document();
        document.Tables = [Table("Same", "a1"), Table("Same", "b1"), Table("Same", "c1")];
        document.Tables[1].RepeatHeaderRow = true;
        var (main, _, _) = await WriteAllAsync(document);

        var flagged = main.Descendants(W + "tbl").Select(t => t.Descendants(W + "tblHeader").Count()).ToList();
        Assert.That(flagged, Is.EqualTo(new[] { 0, 1, 0 }));
    }

    [Test]
    public async Task Writer_RepeatHeaderRow_AfterAnAppendixImageGrid_FlagsOnlyTheLaterTable()
    {
        var first = Table("Same", "a1");
        first.Title = "Afsnit 1";
        first.AppendixLabel = "Afsnit 1";
        first.ImageBlocks = [new ComplianceExportImageBlock { Caption = "Sag 1", ImageNames = ["a.jpg", "b.jpg"], TotalImages = 2 }];
        var second = Table("Same", "b1");
        second.Title = "Afsnit 2";
        second.RepeatHeaderRow = true;
        var document = Document();
        document.Tables = [first, second];
        var (main, _, _) = await WriteAllAsync(document);

        var tables = main.Descendants(W + "tbl").ToList();
        Assert.That(tables, Has.Count.EqualTo(3), "data table, appendix grid, data table");
        Assert.That(tables.Select(t => t.Descendants(W + "tblHeader").Count()), Is.EqualTo(new[] { 0, 0, 1 }));
    }

    [Test]
    public async Task Writer_EmptyHeaderLines_KeepsTodaysHeader()
    {
        var document = Document();
        document.HeaderLines = [];
        var (_, headers, _) = await WriteAllAsync(document);
        var text = string.Concat(headers.Single().Descendants(W + "t").Select(x => x.Value));
        Assert.That(text, Does.Contain("Property:").And.Contain("Employees:"));
    }

    [Test]
    public async Task Writer_NoRepeatHeaderRow_EmitsNoTblHeader()
    {
        var main = await WriteAsync(Document());
        Assert.That(main.Descendants(W + "tblHeader"), Is.Empty);
    }

    private sealed class KeyLocalizer : IBackendConfigurationLocalizationService
    {
        public string GetString(string key) => key;
        public string GetString(string format, params object[] args) => string.Format(format, args);
        public string GetStringWithFormat(string format, params object[] args) =>
            args.Length > 0 ? string.Format(format, args) : format;
    }
}

/// <summary>
/// Proves the three settings' defaults leave today's exports as they were: the writer, with a document that sets none
/// of them, writes what Task 0 recorded (<c>ControlReportsBaseline/Export_*_docx.json</c>). Built the way
/// <see cref="ControlReportsBaselineRecordingTests.Record_ExportDocx"/> builds its docx and normalised the same way
/// (that normaliser is private to its fixture, which is not edited, so the rules are restated here). Needs the
/// database, like the recording. Never records: a missing or different file fails.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public partial class ComplianceStatusReportWordWriterDefaultsTests : ComplianceStatusThreePropertiesTestBase
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private string Period => Format(YearStart) + " – " + Format(Today);

    private static string Format(DateTime day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    [TestCase(BackendConfigurationComplianceExportService.ViewModeOverview)]
    [TestCase(BackendConfigurationComplianceExportService.ViewModeDetails)]
    [TestCase(BackendConfigurationComplianceExportService.ViewModeReport)]
    public async Task Writer_Defaults_EqualRecordedDocx(string viewMode)
    {
        Assert.That(Environment.GetEnvironmentVariable(ControlSetsRecording.RewriteVariable), Is.Not.EqualTo("1"),
            "this test compares with Task 0's recordings and never writes them");
        var localizer = await RequestAsync((IBackendConfigurationLocalizationService x) => Task.FromResult(x));
        var document = viewMode switch
        {
            BackendConfigurationComplianceExportService.ViewModeOverview => ComplianceExportDocumentBuilder
                .BuildOverview((await RequestAsync((IBackendConfigurationComplianceReportService x) => x.Overview(
                    new ComplianceReportOverviewRequestModel
                    {
                        PropertyId = null, BoardIds = [], TagIds = [], SiteIds = [], DateFrom = YearStart,
                        DateTo = Today
                    }))).Model, Period, localizer),
            BackendConfigurationComplianceExportService.ViewModeDetails => ComplianceExportDocumentBuilder
                .BuildDetails((await RequestAsync((IBackendConfigurationComplianceReportService x) =>
                    x.Index(ReportRequest(true)))).Model?.Entities, Period, localizer),
            _ => ComplianceExportDocumentBuilder.BuildReport(
                (await RequestAsync((IBackendConfigurationComplianceReportService x) =>
                    x.EformColumns(ReportRequest(false)))).Model, Period,
                BackendConfigurationComplianceExportService.ShouldIncludeImageAppendix(viewMode,
                    BackendConfigurationComplianceExportService.FormatPdf, false),
                localizer, null, namePropertyInPdfLocations: true)
        };
        document.PropertyLabel = localizer.GetString("All");
        document.BoardLabel = localizer.GetString("All");
        document.WorkerLabel = localizer.GetString("All");
        Assert.That(document.Orientation, Is.EqualTo(ComplianceExportOrientation.Landscape));
        Assert.That(document.HeaderLines, Is.Null);
        Assert.That(document.Tables.Any(x => x.RepeatHeaderRow), Is.False);

        var writer = new ComplianceExportWordWriter(localizer, NullLogger.Instance);
        await using var docx = await writer.WriteAsync(document, await SdkAsync());
        using var word = WordprocessingDocument.Open(docx, false);
        var main = word.MainDocumentPart!;
        var recorder = new ControlSetsRecorder(Names, Day(1, DayOfWeek.Monday));
        var normaliser = new Normaliser(this, recorder);

        var body = Load(main);
        var sectPr = body.Root!.Element(W + "body")!.Element(W + "sectPr")!;
        var json = new JsonObject { ["document.xml"] = normaliser.Lines(body) };
        foreach (var reference in sectPr.Elements().Where(x =>
                     x.Name == W + "headerReference" || x.Name == W + "footerReference"))
        {
            var part = main.GetPartById(reference.Attribute(R + "id")!.Value);
            var kind = reference.Name.LocalName.Replace("Reference", "");
            json[$"{kind}:{reference.Attribute(W + "type")?.Value}"] = normaliser.Lines(Load(part));
        }

        var sectPrCopy = new XElement(sectPr);
        sectPrCopy.SetAttributeValue(XNamespace.Xmlns + "w", W.NamespaceName);
        sectPrCopy.SetAttributeValue(XNamespace.Xmlns + "r", R.NamespaceName);
        json["sectPr"] = normaliser.Lines(new XDocument(sectPrCopy));
        await ControlSetsRecording.AssertAsync(json, "ControlReportsBaseline", $"Export_{viewMode}_docx",
            RecordingAnchor);
    }

    private ComplianceReportRequestModel ReportRequest(bool includeProjected) => new()
    {
        PropertyId = null, BoardIds = [], TagIds = [], SiteIds = [], Status = "all", DateFrom = YearStart,
        DateTo = Today, PageIndex = 0, PageSize = 0, IncludeProjected = includeProjected
    };

    private static XDocument Load(OpenXmlPart part)
    {
        using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        return XDocument.Load(stream);
    }

    /// <summary>The recording's normaliser: ids and rsids by first-seen order, dates and case ids by name.</summary>
    private sealed partial class Normaliser(ComplianceStatusReportWordWriterDefaultsTests test, ControlSetsRecorder recorder)
    {
        private readonly Dictionary<string, string> _tokens = new();
        private readonly Dictionary<string, int> _counts = new();

        private string Token(string kind, string value)
        {
            if (_tokens.TryGetValue($"{kind}:{value}", out var token)) return token;
            _counts[kind] = _counts.GetValueOrDefault(kind) + 1;
            return _tokens[$"{kind}:{value}"] = $"{kind}#{_counts[kind]}";
        }

        public JsonArray Lines(XDocument xml)
        {
            var copy = new XDocument(xml);
            foreach (var attribute in copy.Descendants().SelectMany(x => x.Attributes()).ToList())
            {
                var local = attribute.Name.LocalName;
                var isRsid = local.StartsWith("rsid", StringComparison.Ordinal);
                if (attribute.Name.Namespace == R) attribute.Value = Token("rId", attribute.Value);
                else if (isRsid || local is "paraId" or "textId")
                    attribute.Value = Token(isRsid ? "rsid" : local, attribute.Value);
            }

            foreach (var text in copy.DescendantNodes().OfType<XText>().ToList()) text.Value = Name(text.Value);

            return new JsonArray(copy.Root!.ToString(SaveOptions.None).ReplaceLineEndings("\n").Split('\n')
                .Select(x => (JsonNode)x).ToArray());
        }

        private string Name(string text)
        {
            if (test.CaseNames.TryGetValue(text, out var caseName)) return caseName;
            if (test.WeekdayDates.TryGetValue(text, out var weekday)) return weekday;
            text = text.Replace(test.Period, "[year start] – [today]");
            return CaseId().Replace(recorder.Json(text)!.GetValue<string>(),
                m => test.CaseNames.GetValueOrDefault(m.Value, m.Value));
        }

        [GeneratedRegex(@"\b\d{5}\b")]
        private static partial Regex CaseId();
    }
}
