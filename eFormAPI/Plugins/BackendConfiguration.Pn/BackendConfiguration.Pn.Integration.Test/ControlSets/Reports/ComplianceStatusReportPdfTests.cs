#nullable enable
// The folder is Reports/, the namespace is part 3's (see ComplianceStatusReportTestBase).
namespace BackendConfiguration.Pn.Integration.Test.ControlSets;

using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceReports;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using NUnit.Framework.Interfaces;
using NUnit.Framework.Internal;

/// <summary>
/// The control report as a real PDF: the real renderer, the real <see cref="ControlReportPdfConverter"/> (soffice),
/// and the text read back with <c>pdftotext -layout</c> and the page boxes with <c>pdfinfo</c>. Every other fixture
/// fakes the PDF; this one proves it. It needs LibreOffice and poppler, so it runs only in CI's
/// <c>control-report-pdf</c> job (<c>CONTROL_REPORT_PDF=1</c>) and is ignored in the integration shards, where
/// <see cref="OnlyWithControlReportPdfAttribute"/> ignores it before any setup of the base runs. Every PDF
/// and its text are written to <c>$CONTROL_REPORT_PDF_OUT</c>, which the job uploads with the page PNGs.
/// The period is all of 2025, in the past, so no test depends on the day it runs.
/// </summary>
[Category("ControlReportPdf")]
[OnlyWithControlReportPdf]
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class ComplianceStatusReportPdfTests : ComplianceStatusReportTestBase
{
    private const string SetName = "Miljøtilsyn";
    private const string Chr = "12345";
    private const string Address = "Testvej 1, 8000 Aarhus C";
    private const string Period = "01.01.2025 – 31.12.2025";

    /// <summary>The tenant's worker (<see cref="FieldFrequencyTestBase"/>): the report shows "MM" only.</summary>
    private const string WorkerName = "Mads Medarbejder";

    private const string RegistrarName = "Kontor Kirsten";

    private static readonly TimeSpan ToolTimeout = TimeSpan.FromMinutes(2);

    private static DateTime D(int year, int month, int day) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The Wednesdays of 2025 (1 January to 31 December): 53 weekly rounds.</summary>
    private static IEnumerable<DateTime> Wednesdays2025(int count) =>
        Enumerable.Range(0, count).Select(i => D(2025, 1, 1).AddDays(7 * i));

    private static string OutDir
    {
        get
        {
            var dir = Environment.GetEnvironmentVariable("CONTROL_REPORT_PDF_OUT");
            if (string.IsNullOrWhiteSpace(dir))
                dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "control-report-pdfs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>The 4c services with the real soffice converter in place of the base's fake.</summary>
    protected override void AddServices(IServiceCollection services)
    {
        base.AddServices(services);
        services.Replace(ServiceDescriptor.Singleton<IControlReportPdfConverter, ControlReportPdfConverter>());
    }

    // ------------------------------------------------------------------ seeding

    private sealed record Control(int SetId, int LinkId, int PlanningId, int[] FieldIds);

    /// <summary>
    /// A running control of a template with <paramref name="labels"/> as its number fields, in a set renamed to
    /// <see cref="SetName"/>, on the tenant's property with CHR <see cref="Chr"/> and <see cref="Address"/>.
    /// </summary>
    private async Task<Control> ControlAsync(string name, params string[] labels)
    {
        var group = await SeedWorkerTagAsync($"Hold {name}", PropertyId, SiteId);
        var template = await TemplateAsync(name,
            labels.Select(x => new SeedField(x, FieldFrequencyUnit.Week, 1)).ToArray());
        var (linkId, planningId, _) = await SeedRunningControlAsync(PropertyId, template, group);

        int setId;
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            setId = await (from link in db.ControlTaskLinks
                           join rollout in db.ControlRollouts on link.ControlRolloutId equals rollout.Id
                           where link.Id == linkId
                           select rollout.ControlSetId).SingleAsync();
            await db.ControlSets.Where(x => x.Id == setId)
                .ExecuteUpdateAsync(x => x.SetProperty(s => s.Name, SetName));
            await db.Properties.Where(x => x.Id == PropertyId).ExecuteUpdateAsync(x => x
                .SetProperty(p => p.CHR, Chr).SetProperty(p => p.Address, Address));
        }

        var checkListId = await CheckListOfAsync(template);
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        var fieldIds = new List<int>();
        foreach (var label in labels)
        {
            fieldIds.Add(await (from field in sdk.Fields
                                join page in sdk.CheckLists on field.CheckListId equals page.Id
                                join translation in sdk.FieldTranslations on field.Id equals translation.FieldId
                                where page.ParentId == checkListId && translation.Text == label
                                select field.Id).FirstAsync());
        }

        return new Control(setId, linkId, planningId, fieldIds.ToArray());
    }

    /// <summary>A done round on <paramref name="deadline"/> at 09:00, its first field answered with <paramref name="value"/>.</summary>
    private Task<(int ComplianceId, int CaseId)> AnsweredAsync(Control control, DateTime deadline, string value) =>
        SeedAnsweredRoundAsync(control.PlanningId, PropertyId, deadline, deadline.AddHours(9), SiteId,
            new Dictionary<int, string> { [control.FieldIds[0]] = value });

    /// <summary>A control of <paramref name="fieldCount"/> sub-controls with <paramref name="rounds"/> weekly done rounds.</summary>
    private async Task<Control> LongControlAsync(string name, int fieldCount, int rounds)
    {
        var control = await ControlAsync(name,
            Enumerable.Range(1, fieldCount).Select(i => $"Punkt {i:D2}").ToArray());
        var n = 0;
        foreach (var deadline in Wednesdays2025(rounds))
            await AnsweredAsync(control, deadline, (++n).ToString(CultureInfo.InvariantCulture));
        return control;
    }

    private static ControlReportSpecModel SpecOf(Control control,
        ControlReportOrientation orientation = ControlReportOrientation.Landscape,
        ControlReportDateFormat dateFormat = ControlReportDateFormat.DayMonthName) => new()
    {
        SetId = control.SetId, PeriodKind = ControlReportPeriodKind.Free, PeriodFrom = D(2025, 1, 1),
        PeriodTo = D(2025, 12, 31), Orientation = orientation, DateFormat = dateFormat
    };

    // ------------------------------------------------------------------ the PDF and its text

    private sealed record Pdf(string Path, string[] Pages, string AllText);

    /// <summary>
    /// The spec's one PDF, written to <see cref="OutDir"/> as <c>&lt;test&gt;[-variant].pdf</c> with its
    /// <c>pdftotext -layout</c> text next to it. Pages are split on the form feed pdftotext ends each page with;
    /// runs of spaces are collapsed, so a check does not depend on the layout's column padding.
    /// </summary>
    private async Task<Pdf> RenderAsync(ControlReportSpecModel spec, string? variant = null)
    {
        var rendered = await RequestAsync((IControlReportService x) => x.RenderAsync(spec, CancellationToken.None));
        Assert.That(rendered.Success, Is.True, rendered.Message);
        Assert.That(rendered.Model.MimeType, Is.EqualTo("application/pdf"));
        var bytes = ((MemoryStream)rendered.Model.Content).ToArray();
        Assert.That(Encoding.ASCII.GetString(bytes, 0, 5), Is.EqualTo("%PDF-"), "soffice's PDF, not the fake's");

        var stem = TestContext.CurrentContext.Test.MethodName + (variant == null ? "" : $"-{variant}");
        var pdfPath = Path.Combine(OutDir, stem + ".pdf");
        var textPath = Path.Combine(OutDir, stem + ".txt");
        await System.IO.File.WriteAllBytesAsync(pdfPath, bytes);
        await RunAsync("pdftotext", "-layout", pdfPath, textPath);
        var raw = await System.IO.File.ReadAllTextAsync(textPath, Encoding.UTF8);

        var pages = raw.Split('\f');
        if (pages.Length > 0 && string.IsNullOrWhiteSpace(pages[^1])) pages = pages[..^1];
        pages = pages.Select(Collapse).ToArray();
        Assert.That(pages.Length, Is.EqualTo(await PageCountAsync(pdfPath)), "one text page per PDF page");
        return new Pdf(pdfPath, pages, Regex.Replace(raw, @"\s+", " "));
    }

    /// <summary>Each line with its runs of white space collapsed to one space.</summary>
    private static string Collapse(string page) =>
        string.Join("\n", page.Split('\n').Select(l => Regex.Replace(l, @"[ \t]+", " ").Trim()));

    private static async Task<int> PageCountAsync(string pdfPath)
    {
        var info = await RunAsync("pdfinfo", pdfPath);
        return int.Parse(Regex.Match(info, @"^Pages:\s+(\d+)", RegexOptions.Multiline).Groups[1].Value,
            CultureInfo.InvariantCulture);
    }

    /// <summary>Every page's box in points, rounded (A4 is 595.28 × 841.89).</summary>
    private static async Task<(int Width, int Height)[]> PageBoxesAsync(Pdf pdf)
    {
        var info = await RunAsync("pdfinfo", "-f", "1", "-l",
            pdf.Pages.Length.ToString(CultureInfo.InvariantCulture), pdf.Path);
        return Regex.Matches(info, @"^Page\s+\d+\s+size:\s+([\d.]+) x ([\d.]+) pts", RegexOptions.Multiline)
            .Select(m => ((int)Math.Round(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)),
                (int)Math.Round(double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture))))
            .ToArray();
    }

    /// <summary>Runs a poppler tool and returns its stdout; a non-zero exit or a hang fails the test.</summary>
    private static async Task<string> RunAsync(string tool, params string[] arguments)
    {
        using var process = new Process();
        process.StartInfo.FileName = tool;
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        process.StartInfo.RedirectStandardOutput = true;
        process.StartInfo.RedirectStandardError = true;
        process.StartInfo.StandardOutputEncoding = Encoding.UTF8;
        process.Start();
        using var timeout = new CancellationTokenSource(ToolTimeout);
        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{tool} did not finish within {ToolTimeout}");
        }

        Assert.That(process.ExitCode, Is.EqualTo(0), $"{tool} {string.Join(' ', arguments)}: {await stderr}");
        return await stdout;
    }

    // ------------------------------------------------------------------ the tests

    [Test]
    public async Task Pdf_HeaderChrPeriodAndFooter_OnEveryPage()
    {
        // Two matrix chunks of 30 rows each: more than one landscape page. The widest date format ("03.01.2025"),
        // 14 dates beside the first column: each date header must stay on one line.
        var control = await LongControlAsync("Gyllebeholder", fieldCount: 30, rounds: 20);

        var pdf = await RenderAsync(SpecOf(control, dateFormat: ControlReportDateFormat.Date));

        Assert.That(pdf.Pages.Length, Is.GreaterThan(1), "the header is checked on more than one page");
        Assert.Multiple(() =>
        {
            for (var i = 0; i < pdf.Pages.Length; i++)
            {
                var page = pdf.Pages[i];
                var n = i + 1;
                Assert.That(page, Does.Contain($"Kontrolrapport · {SetName}"), $"page {n}: the title");
                Assert.That(page, Does.Contain($"CHR {Chr} · {Address}"), $"page {n}: the CHR and the address");
                Assert.That(page, Does.Contain($"Periode: {Period}"), $"page {n}: the period");
                Assert.That(page, Does.Match($@"(^|\s)p\. {n}/{pdf.Pages.Length}(\s|$)"), $"page {n}: the footer");
            }

            // A header split over two lines reads "01.01.202" / "5" (or "01.01." / "2025") in pdftotext. 1 January
            // also opens the period line of every page, so its header is the one occurrence more than that.
            foreach (var date in Wednesdays2025(20).Select(d => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)))
            {
                var inPeriod = Period.StartsWith(date, StringComparison.Ordinal) ? pdf.Pages.Length : 0;
                Assert.That(Regex.Matches(pdf.AllText, $@"(?<=^|\s){Regex.Escape(date)}(?=\s|$)").Count,
                    Is.GreaterThan(inPeriod), $"the date header {date} is whole");
            }
        });
    }

    [Test]
    public async Task Pdf_KeyFiguresAndInitials_NoFullNames()
    {
        var control = await ControlAsync("Vandsystem", "Aflæst");
        var rounds = Wednesdays2025(25).ToList();
        (int ComplianceId, int CaseId) first = default;
        for (var i = 0; i < 24; i++)
        {
            var round = await AnsweredAsync(control, rounds[i], (i + 1).ToString(CultureInfo.InvariantCulture));
            if (i == 0) first = round;
        }

        // The 25th round fell due and was not done: 24 of 25, 96 %.
        await SeedRoundAsync(control.PlanningId, PropertyId, rounds[24]);
        // The office registered the first round: its registrar is never printed.
        await using (var db = CreateFreshBackendConfigurationDbContext())
        {
            await new ControlOfficeRegistration
            {
                MicrotingSdkCaseId = first.CaseId, RegisteredByUserId = 1, RegisteredByName = RegistrarName,
                RegisteredAt = Utc(rounds[0].AddHours(12)), Note = "Registreret af kontoret", CreatedByUserId = 1,
                UpdatedByUserId = 1
            }.Create(db);
        }

        var pdf = await RenderAsync(SpecOf(control));

        Assert.Multiple(() =>
        {
            Assert.That(pdf.AllText, Does.Contain("Nøgletal"));
            Assert.That(pdf.AllText, Does.Match(@"Udført 24/25(\s|$)"), "done of due");
            Assert.That(pdf.AllText, Does.Match(@"Udført % 96 %(\s|$)"), "the percent");
            Assert.That(pdf.AllText, Does.Match(@"(^|\s)MM(\s|$)"), "the worker's initials");
            Assert.That(pdf.AllText, Does.Not.Contain(WorkerName), "the worker's full name");
            Assert.That(pdf.AllText, Does.Not.Contain("Medarbejder"), "nor part of it");
            Assert.That(pdf.AllText, Does.Not.Contain(RegistrarName), "the registrar's full name");
            Assert.That(pdf.AllText, Does.Not.Contain("Kirsten"), "nor part of it");
            Assert.That(pdf.AllText, Does.Not.Contain("Registreret af kontoret"), "nor the registration's note");
        });
    }

    [Test]
    public async Task Pdf_PortraitAndLandscape_PageBox()
    {
        var control = await ControlAsync("Foder", "Aflæst");
        await AnsweredAsync(control, D(2025, 1, 8), "4");

        var portrait = await RenderAsync(SpecOf(control, ControlReportOrientation.Portrait), "portrait");
        var landscape = await RenderAsync(SpecOf(control, ControlReportOrientation.Landscape), "landscape");

        Assert.That(await PageBoxesAsync(portrait), Is.Not.Empty.And.All.EqualTo((595, 842)), "portrait A4");
        Assert.That(await PageBoxesAsync(landscape), Is.Not.Empty.And.All.EqualTo((842, 595)), "landscape A4");
    }

    [Test]
    public async Task Pdf_LongMatrix_HeaderRowRepeats()
    {
        // A year of weekly rounds is 4 landscape tables of up to 14 dates. 40 sub-control rows make each of them
        // taller than a page, so a table breaks across pages and only the repeated header row puts "Delkontrol" there.
        const int tables = 4;
        var control = await LongControlAsync("Stald", fieldCount: 40, rounds: 53);

        var pdf = await RenderAsync(SpecOf(control));

        var matrixPages = pdf.Pages.Select((text, i) => (Text: text, No: i + 1))
            .Where(p => Regex.IsMatch(p.Text, @"^Punkt \d\d", RegexOptions.Multiline)).ToList();
        Assert.That(matrixPages, Has.Count.GreaterThan(tables), "at least one table of the matrix breaks across a page");
        // Two checks per page, so a red run says which one: the header row is there at all (its first cell starts a
        // line), and its word is whole (a narrow first column wraps it as "Delkontr" / "ol").
        Assert.Multiple(() =>
        {
            foreach (var page in matrixPages)
            {
                Assert.That(page.Text, Does.Match(@"(^|\n)Delkontr"), $"page {page.No}: the repeated header row");
                Assert.That(page.Text, Does.Match(@"(^|\s)Delkontrol(\s|$)"), $"page {page.No}: the header word is whole");
            }
        });
        Assert.That(pdf.AllText, Does.Contain("31. dec"), "the last of the 53 rounds is in the matrix");
    }

    [Test]
    public async Task Pdf_RenamedLabel_OldOnOldPages()
    {
        var control = await ControlAsync("Vand", "Vandur");
        var danish = await DanishIdAsync();
        await SeedLabelVersionAsync(control.FieldIds[0], danish, "Vandur", 1, D(2025, 1, 1));
        await SeedLabelVersionAsync(control.FieldIds[0], danish, "Vandmåler", 2, D(2025, 3, 1).AddHours(8));
        await using (var sdk = (await SdkAsync()).DbContextHelper.GetDbContext())
        {
            await sdk.FieldTranslations.Where(x => x.FieldId == control.FieldIds[0] && x.LanguageId == danish)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.Text, "Vandmåler"));
        }

        await AnsweredAsync(control, D(2025, 1, 15), "111");
        await AnsweredAsync(control, D(2025, 4, 9), "222");

        var pdf = await RenderAsync(SpecOf(control));

        var january = pdf.Pages.Where(p => p.Contains("15. jan")).ToList();
        var april = pdf.Pages.Where(p => p.Contains("9. apr")).ToList();
        Assert.That(january, Is.Not.Empty, "the January round is in the report");
        Assert.That(april, Is.Not.Empty, "the April round is in the report");
        // Dates are columns, so both labels are rows of the same matrix: the old row carries January's answer,
        // the new row April's.
        var oldRow = RowOf(january, "Vandur");
        var newRow = RowOf(april, "Vandmåler");
        Assert.Multiple(() =>
        {
            Assert.That(oldRow, Does.Match(@"(^|\s)111(\s|$)").And.Not.Contain("222"), "the old label, January's answer");
            Assert.That(newRow, Does.Match(@"(^|\s)222(\s|$)").And.Not.Contain("111"), "the new label, April's answer");
        });
    }

    /// <summary>The single line of <paramref name="pages"/> that starts with the row label <paramref name="label"/>.</summary>
    private static string RowOf(IEnumerable<string> pages, string label)
    {
        var rows = pages.SelectMany(p => p.Split('\n'))
            .Where(l => l.StartsWith(label + " ", StringComparison.Ordinal) || l == label).Distinct().ToList();
        Assert.That(rows, Has.Count.EqualTo(1), $"one row labelled {label}: {string.Join(" | ", rows)}");
        return rows.Single();
    }

    private async Task<int> DanishIdAsync()
    {
        await using var sdk = (await SdkAsync()).DbContextHelper.GetDbContext();
        return await sdk.Languages.Where(x => x.LanguageCode == "da").Select(x => x.Id).FirstAsync();
    }
}

/// <summary>
/// Ignores the fixture while <c>CONTROL_REPORT_PDF</c> is not <c>1</c>. Applied when the tests are built, so an
/// ignored fixture runs none of its base's setup (no database container, no tenant seeding); an
/// <c>Assert.Ignore</c> in a <c>[SetUp]</c> or <c>[OneTimeSetUp]</c> would come after the base's.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class OnlyWithControlReportPdfAttribute : NUnitAttribute, IApplyToTest
{
    public void ApplyToTest(Test test)
    {
        if (test.RunState == RunState.NotRunnable
            || Environment.GetEnvironmentVariable("CONTROL_REPORT_PDF") == "1") return;
        test.RunState = RunState.Ignored;
        test.Properties.Set(PropertyNames.SkipReason,
            "Needs soffice and poppler: runs in CI's control-report-pdf job (CONTROL_REPORT_PDF=1).");
    }
}
