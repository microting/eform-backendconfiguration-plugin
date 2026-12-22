#nullable enable
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BackendConfiguration.Pn.Controllers;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationFilesService;
using BackendConfiguration.Pn.Services.BackendConfigurationFileTagsService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.FileArchive;
using DocumentFormat.OpenXml.Packaging;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NSubstitute;

/// <summary>
/// Records, before any code of 4c exists, what 4c must leave byte for byte as it is: the Word layout of the three
/// compliance exports (the docx the PDF arm hands to soffice), the rows one <see cref="FileArchiver.ArchiveAsync"/>
/// writes, what the archive download answers for that file, and that the export refuses a "controls" view mode.
/// Every later 4c task reproduces these files. The module switch is never set (its row is deleted before every
/// test), and this fixture is exempt from none of the table guards.
/// <para>The tenant is <see cref="ComplianceStatusThreePropertiesTestBase"/>'s. The period is from
/// <see cref="ComplianceStatusThreePropertiesTestBase.YearStart"/> to today, and both ends are written as
/// [year start] and [today] (no angle brackets, because XML would escape them).</para>
/// <para>A test compares with its file in <c>TestData/ControlReportsBaseline/</c> and fails when it is missing;
/// FIELD_FREQUENCY_REWRITE_RECORDINGS=1 writes the files (see <see cref="ControlSetsRecording"/>), then run again
/// without it. A failure means behaviour moved: do not change an expected file unless the move is intended.</para>
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public partial class ControlReportsBaselineRecordingTests : ComplianceStatusThreePropertiesTestBase
{
    private const string Folder = "ControlReportsBaseline";

    /// <summary>The bytes the archive tests file: fixed, so the MD5 checksum and object name are too.</summary>
    private static readonly byte[] ArchivedBytes = Encoding.ASCII.GetBytes("%PDF-1.7 kontrolrapport baseline\n%%EOF\n");

    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    // ------------------------------------------------------------------ the recordings

    /// <summary>The period line as the export service writes it.</summary>
    private string Period => Format(YearStart) + " – " + Format(Today);

    private static string Format(DateTime day) => day.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private Task<IBackendConfigurationLocalizationService> LocalizerAsync() =>
        RequestAsync((IBackendConfigurationLocalizationService x) => Task.FromResult(x));

    private ControlSetsRecorder NewRecorder() => new(Names, Day(1, DayOfWeek.Monday));

    private static Task AssertRecordedAsync(JsonNode? json, string name) =>
        ControlSetsRecording.AssertAsync(json, Folder, name, RecordingAnchor);

    private Task<T> ReportAsync<T>(Func<IBackendConfigurationComplianceReportService, Task<T>> call) =>
        RequestAsync((IBackendConfigurationComplianceReportService x) => call(x));

    /// <summary>The export's report request (its <c>BuildReportRequest</c>): all properties, status "all", unpaged.</summary>
    private ComplianceReportRequestModel ExportReportRequest(bool includeProjected) => new()
    {
        PropertyId = null, BoardIds = [], TagIds = [], SiteIds = [], Status = "all", DateFrom = YearStart,
        DateTo = Today, PageIndex = 0, PageSize = 0, IncludeProjected = includeProjected
    };

    // ------------------------------------------------------------------ the Word layout

    /// <summary>
    /// The docx the export's PDF arm writes for all properties, status "all" (built the same way: the report
    /// service's answer, the document builder, the Word writer with the "All" labels; soffice is not on the CI
    /// image): document.xml, every header and footer part, and the section properties on their own. Relationship
    /// ids and rsids are written by first-seen order, the case ids, the year-less weekday dates and the period by
    /// name. The page is pinned landscape A4 and the header's filter line is pinned to carry the period.
    /// </summary>
    [TestCase(BackendConfigurationComplianceExportService.ViewModeOverview)]
    [TestCase(BackendConfigurationComplianceExportService.ViewModeDetails)]
    [TestCase(BackendConfigurationComplianceExportService.ViewModeReport)]
    public async Task Record_ExportDocx(string viewMode)
    {
        await using var docx = await ExportDocxAsync(viewMode);
        using var word = WordprocessingDocument.Open(docx, false);
        var main = word.MainDocumentPart!;
        var normaliser = new DocxNormaliser(this, NewRecorder());

        var document = Load(main);
        var sectPr = document.Root!.Element(W + "body")!.Element(W + "sectPr")!;
        var pageSize = sectPr.Element(W + "pgSz")!;
        Assert.That(pageSize.Attribute(W + "orient")?.Value, Is.EqualTo("landscape"));
        Assert.That(pageSize.Attribute(W + "w")?.Value,
            Is.EqualTo(ComplianceExportWordWriter.PageWidthTwips.ToString(CultureInfo.InvariantCulture)));
        Assert.That(pageSize.Attribute(W + "h")?.Value,
            Is.EqualTo(ComplianceExportWordWriter.PageHeightTwips.ToString(CultureInfo.InvariantCulture)));

        var json = new JsonObject { ["document.xml"] = normaliser.Lines(document) };
        foreach (var reference in sectPr.Elements().Where(x => x.Name == W + "headerReference" || x.Name == W + "footerReference"))
        {
            var part = main.GetPartById(reference.Attribute(R + "id")!.Value);
            var kind = reference.Name.LocalName.Replace("Reference", "");
            var xml = Load(part);
            if (kind == "header")
            {
                var text = string.Concat(xml.Descendants(W + "t").Select(x => x.Value));
                Assert.That(text, Does.Contain($": {Period}"), "the header's filter line carries the period");
            }

            json[$"{kind}:{reference.Attribute(W + "type")?.Value}"] = normaliser.Lines(xml);
        }

        var referenced = sectPr.Elements().Select(x => x.Attribute(R + "id")?.Value).OfType<string>().ToHashSet();
        Assert.That(main.HeaderParts.Concat<OpenXmlPart>(main.FooterParts).Select(main.GetIdOfPart)
            .Where(x => !referenced.Contains(x)), Is.Empty, "every header and footer part is referenced");

        // Detached, the copy keeps the w: and r: prefixes only when it declares them itself.
        var sectPrCopy = new XElement(sectPr);
        sectPrCopy.SetAttributeValue(XNamespace.Xmlns + "w", W.NamespaceName);
        sectPrCopy.SetAttributeValue(XNamespace.Xmlns + "r", R.NamespaceName);
        json["sectPr"] = normaliser.Lines(new XDocument(sectPrCopy));
        await AssertRecordedAsync(json, $"Export_{viewMode}_docx");
    }

    private static XDocument Load(OpenXmlPart part)
    {
        using var stream = part.GetStream(FileMode.Open, FileAccess.Read);
        return XDocument.Load(stream);
    }

    /// <summary>As <see cref="BackendConfigurationComplianceExportService.Export"/>'s PDF arm builds its docx.</summary>
    private async Task<Stream> ExportDocxAsync(string viewMode)
    {
        var localizer = await LocalizerAsync();
        var document = viewMode switch
        {
            BackendConfigurationComplianceExportService.ViewModeOverview => ComplianceExportDocumentBuilder
                .BuildOverview((await ReportAsync(x => x.Overview(new ComplianceReportOverviewRequestModel
                {
                    PropertyId = null, BoardIds = [], TagIds = [], SiteIds = [], DateFrom = YearStart, DateTo = Today
                }))).Model, Period, localizer),
            BackendConfigurationComplianceExportService.ViewModeDetails => ComplianceExportDocumentBuilder
                .BuildDetails((await ReportAsync(x => x.Index(ExportReportRequest(true)))).Model?.Entities, Period,
                    localizer),
            _ => ComplianceExportDocumentBuilder.BuildReport(
                (await ReportAsync(x => x.EformColumns(ExportReportRequest(false)))).Model, Period,
                BackendConfigurationComplianceExportService.ShouldIncludeImageAppendix(viewMode,
                    BackendConfigurationComplianceExportService.FormatPdf, false),
                localizer, null, namePropertyInPdfLocations: true)
        };
        document.PropertyLabel = localizer.GetString("All");
        document.BoardLabel = localizer.GetString("All");
        document.WorkerLabel = localizer.GetString("All");

        var writer = new ComplianceExportWordWriter(localizer, NullLogger.Instance);
        return await writer.WriteAsync(document, await SdkAsync());
    }

    /// <summary>
    /// Writes a part's XML indented, one line per array entry, with what differs between runs named: relationship
    /// ids ("rId#1") and rsids ("rsid#1") by first-seen order across the docx, and in every text node the period's
    /// two dates, the case ids, the year-less weekday dates and every other date (through the recorder, which
    /// throws for a date no test named).
    /// </summary>
    private sealed partial class DocxNormaliser(ControlReportsBaselineRecordingTests test, ControlSetsRecorder recorder)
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

            foreach (var text in copy.DescendantNodes().OfType<XText>().ToList())
            {
                text.Value = Name(text.Value);
            }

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

    // ------------------------------------------------------------------ the archive

    /// <summary>
    /// The Files, UploadedDatas and PropertyFiles rows one <see cref="FileArchiver.ArchiveAsync"/> writes for a PDF
    /// of p1 and p2 in an open folder, with a document date. Ids are written by table and first-seen order, dates by
    /// name, the staged temp file's name and path (ticks and a GUID) as &lt;staged name&gt; and &lt;staged path&gt;.
    /// </summary>
    [Test]
    public async Task Record_ArchiveUpload()
    {
        var (fileId, rows) = await ArchiveOneAsync();
        await AssertRecordedAsync(rows, "ArchiveUpload");
        Assert.That(fileId, Is.GreaterThan(0));
    }

    /// <summary>What <c>FilesController</c> get-file/{id} answers for that file, executed as MVC does, and for an unknown id.</summary>
    [Test]
    public async Task Record_ArchiveDownload()
    {
        var (fileId, _) = await ArchiveOneAsync();
        var stagedName = await BackendConfigurationPnDbContext!.UploadedDatas.AsNoTracking()
            .Where(x => x.FileId == fileId).Select(x => x.FileName).SingleAsync();

        var localizer = await LocalizerAsync();
        await using var db = CreateFreshBackendConfigurationDbContext();
        var user = Substitute.For<IUserService>();
        user.UserId.Returns(1);
        var service = new BackendConfigurationFilesService(NullLogger<BackendConfigurationTagsService>.Instance,
            localizer, db, user, new FileArchiver(db, Storage), BaseDbContext,
            new FixedArchiveAccess(ArchiveTestData.Admin, db));
        var controller = new FilesController(service, localizer,
            NullLogger<FilesController>.Instance, Storage);

        var json = new JsonObject
        {
            ["File"] = await ExecuteAsync(await controller.GetLoginPageImage(fileId), stagedName),
            ["Unknown id"] = await ExecuteAsync(await controller.GetLoginPageImage(fileId + 100000), stagedName)
        };
        await AssertRecordedAsync(json, "ArchiveDownload");
    }

    /// <summary>The status, content type, content disposition and bytes an action result writes to a response.</summary>
    private static async Task<JsonObject> ExecuteAsync(IActionResult result, string stagedName)
    {
        var services = new ServiceCollection().AddLogging().AddMvcCore().Services.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var body = new MemoryStream();
        http.Response.Body = body;
        await result.ExecuteResultAsync(new ActionContext(http, new Microsoft.AspNetCore.Routing.RouteData(),
            new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor()));
        var bytes = body.ToArray();
        return new JsonObject
        {
            ["Result"] = result.GetType().Name,
            ["Status"] = http.Response.StatusCode,
            ["ContentType"] = http.Response.ContentType,
            ["ContentDisposition"] = http.Response.Headers.ContentDisposition.ToString()
                .Replace(stagedName, "<staged name>"),
            ["Bytes"] = Convert.ToBase64String(bytes),
            ["BytesAreTheArchivedFile"] = bytes.SequenceEqual(ArchivedBytes)
        };
    }

    /// <summary>Empties the archive, then files <see cref="ArchivedBytes"/> as the recordings describe; the rows it wrote.</summary>
    private async Task<(int FileId, JsonObject Rows)> ArchiveOneAsync()
    {
        await ArchiveTestData.ClearAsync(BackendConfigurationPnDbContext!);
        var folderId = await SeedArchiveFolderAsync("Kontrolrapporter");

        await using var db = CreateFreshBackendConfigurationDbContext();
        var fileId = await new FileArchiver(db, Storage).ArchiveAsync(new MemoryStream(ArchivedBytes),
            "Kontrolrapport Testgården", "pdf", [PropertyIds["p1"], PropertyIds["p2"]], [], folderId, Tue(3),
            DocumentDateState.Approved, 1);

        await using var fresh = CreateFreshBackendConfigurationDbContext();
        var writer = new RowWriter(dates: new DateNamer(Names, Day(1, DayOfWeek.Monday)));
        var uploaded = await fresh.UploadedDatas.AsNoTracking().Where(x => x.FileId == fileId).ToListAsync();
        var uploadedRows = new JsonArray();
        foreach (var row in uploaded)
        {
            Assert.That(row.FileName, Does.Match("^[0-9]+_[0-9a-f]{32}$"), "the staged temp name: ticks and a GUID");
            Assert.That(row.FileLocation, Is.EqualTo(Path.Combine(Path.GetTempPath(), "backend-configuration-files",
                $"{row.FileName}.{row.Extension}")));
            var json = writer.Row(fresh, row);
            json["FileName"] = "<staged name>";
            json["FileLocation"] = "<staged path>";
            uploadedRows.Add(json);
        }

        var rows = new JsonObject
        {
            ["Files"] = Rows(await fresh.Files.AsNoTracking().Where(x => x.Id == fileId).ToListAsync()),
            ["UploadedDatas"] = uploadedRows,
            ["PropertyFiles"] = Rows(await fresh.PropertyFiles.AsNoTracking().Where(x => x.FileId == fileId)
                .OrderBy(x => x.Id).ToListAsync()),
            ["StoredObject"] = await StoredObjectAsync(uploaded.Single())
        };
        return (fileId, rows);

        JsonArray Rows<T>(List<T> entities) where T : class =>
            new(entities.Select(x => (JsonNode)writer.Row(fresh, x)).ToArray());
    }

    /// <summary>The object the archive stored, under its content-derived name.</summary>
    private async Task<JsonObject> StoredObjectAsync(UploadedData uploaded)
    {
        var objectName = FileArchiver.ObjectName(uploaded.Checksum, uploaded.Extension);
        await using var stored = await Storage.GetAsync(objectName);
        Assert.That(stored, Is.Not.Null, objectName);
        using var copy = new MemoryStream();
        await stored!.CopyToAsync(copy);
        return new JsonObject { ["Name"] = objectName, ["BytesAreTheArchivedFile"] = copy.ToArray().SequenceEqual(ArchivedBytes) };
    }

    // ------------------------------------------------------------------ the export's view modes

    /// <summary>The export refuses a "controls" view mode with InvalidExportRequest today, in both formats.</summary>
    [TestCase(BackendConfigurationComplianceExportService.FormatPdf)]
    [TestCase(BackendConfigurationComplianceExportService.FormatCsv)]
    public async Task Export_ControlsViewMode_StillRefused(string format)
    {
        var answer = await RequestAsync((IBackendConfigurationComplianceExportService x) => x.Export(
            new ComplianceReportExportRequestModel
            {
                Status = "all", DateFrom = YearStart, DateTo = Today, ViewMode = "controls", Format = format
            }));
        var localizer = await LocalizerAsync();
        Assert.That(answer.Success, Is.False);
        Assert.That(answer.Message, Is.EqualTo(localizer.GetString("InvalidExportRequest")));
        Assert.That(answer.Model, Is.Null);
        await AssertRecordedAsync(new JsonObject
        {
            ["Success"] = answer.Success, ["Message"] = answer.Message, ["ModelIsNull"] = answer.Model == null
        }, $"Export_controls_{format}");
    }
}
