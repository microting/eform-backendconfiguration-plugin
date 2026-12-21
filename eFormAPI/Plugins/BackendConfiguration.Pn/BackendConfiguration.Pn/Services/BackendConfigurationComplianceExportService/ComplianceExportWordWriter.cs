using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.TailBite;
using BackendConfiguration.Pn.Services.WordService;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using eFormCore;
using ImageMagick;
using Microsoft.Extensions.Logging;
using Microting.eForm.Dto;
using Sentry;
// Aliased, not imported: the Wordprocessing namespace defines Settings, Text,
// Header and Footer, which collide with Microting.eForm.Dto.Settings (used below
// for the SDK picture settings) and read ambiguously next to the HTML body.
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;

/// <summary>
/// The <c>.docx</c> renderer, and therefore the PDF renderer too — PDF is this
/// document put through <c>soffice</c> (#1160 decision 4, #1169 §1).
///
/// <para>
/// The MECHANISM is <c>WordService.GenerateWordDashboard</c>'s, reused verbatim:
/// the same two embedded resources
/// (<c>BackendConfiguration.Pn.Resources.Templates.WordExport.page.html</c> as the
/// HTML shell with its <c>{%Content%}</c> placeholder, and <c>file.docx</c> as the
/// styled shell), the same <see cref="WordProcessor"/> wrapper over HtmlToOpenXml,
/// and the same image embedding. What is NOT reused is that method's body, which
/// emits a fixed six-column preamble no compliance view has — see
/// <see cref="ComplianceExportDocument"/> for the full reasoning.
/// </para>
///
/// <para>
/// <b>Pagination is Word's and LibreOffice's job.</b> Nothing here carries a row
/// budget, a page-height budget or a pixels-per-figure constant. The prototype's
/// client-side A4 paginator (<c>compliance.js:800-1143</c>, <c>PDF_ROWS_PER_PAGE</c>,
/// <c>PDF_BILAG_BUDGET_PX</c> and the rest) exists only because a browser was
/// rendering A4 sheets into the DOM, and it is a dual budget hand-synced with the
/// CSS. None of it is ported, and none of it should be reimplemented server-side.
/// </para>
///
/// <para>
/// <b>The page shell — A4 landscape, a repeated filter header and a branded
/// footer (#1189)</b> — is applied to the IN-MEMORY copy of <c>file.docx</c>
/// before the HTML is converted, by <see cref="ApplyPageShell"/>. The embedded
/// template itself is untouched: it is shared by five <c>WordService</c>
/// generators behind <c>GET report/reports/file</c>, whose output must not
/// change. Doing it before <c>AddHtml</c> is what makes <c>width="100%"</c>
/// tables and the appendix images compute against the landscape width —
/// HtmlToOpenXml reads the orientation from the document it is handed.
/// </para>
///
/// <para>
/// <b>Images never travel over HTTP.</b> <see cref="InsertImage"/> takes a
/// <c>Stream</c> from either S3 (<c>Core.GetFileFromS3Storage</c>) or the local
/// picture directory (the <c>fileLocationPicture</c> SDK setting) and base64-encodes
/// it through ImageMagick into a <c>data:</c> URI. There is no
/// <c>HttpClient</c> here and no request to
/// <c>api/template-files/get-image/…</c>, which is exactly why server-side
/// generation sidesteps the bearer-only image endpoint. A Halebid photo (#1517)
/// is opened through <see cref="ITailBitePhotoStorage"/> instead and goes through
/// the same resize and encode; without a storage (the existing test
/// constructions) its grid cell stays blank, like a missing eForm image.
/// </para>
/// </summary>
public class ComplianceExportWordWriter(
    IBackendConfigurationLocalizationService localizationService,
    ILogger logger,
    ITailBitePhotoStorage tailBitePhotoStorage = null)
{
    private const string PageResource = "BackendConfiguration.Pn.Resources.Templates.WordExport.page.html";
    /// <summary>
    /// The styled shell. <c>internal</c> so the image tests can convert an HTML
    /// fragment through the SAME template the writer uses, rather than restating
    /// the resource name (#1219).
    /// </summary>
    internal const string DocxResource = "BackendConfiguration.Pn.Resources.Templates.WordExport.file.docx";

    /// <summary>A4 landscape, in twips — the template's own A4 portrait values swapped.</summary>
    public const uint PageWidthTwips = 16834;

    public const uint PageHeightTwips = 11909;

    /// <summary>
    /// The template's left and right margins (<c>w:pgMar w:left="1440" w:right="1440"</c>),
    /// kept; they are what the footer's right tab stop is computed from.
    /// </summary>
    private const uint SideMarginTwips = 1440;

    /// <summary>
    /// Distance from the paper edge to the header. The template ships with
    /// <c>w:header="0"</c> because it has no header part; left at 0, the header
    /// line would sit on the paper's top edge.
    /// </summary>
    public const uint HeaderDistanceTwips = 720;

    /// <summary>Right tab stop for the footer's <c>p. n/N</c>: the text width, 16834 − 2 × 1440.</summary>
    public const int FooterRightTabTwips = (int)(PageWidthTwips - 2 * SideMarginTwips);

    /// <summary>A4 portrait, in twips: the template's own page (an opt-in, see <see cref="ComplianceExportOrientation"/>).</summary>
    public const uint PortraitPageWidthTwips = 11909;

    /// <summary>A4 portrait height in twips: the template's own page height, which landscape swaps with the width.</summary>
    public const uint PortraitPageHeightTwips = 16834;

    /// <summary>The footer's right tab for a portrait page: 11909 − 2 × 1440.</summary>
    public const int PortraitFooterRightTabTwips = (int)(PortraitPageWidthTwips - 2 * SideMarginTwips);

    /// <summary>The text width between the side margins, in twips: the footer's right tab, and a sized table's width.</summary>
    private static int TextWidthTwips(bool portrait) => portrait ? PortraitFooterRightTabTwips : FooterRightTabTwips;

    /// <summary>Header and footer run size in half-points (9 pt).</summary>
    private const string ShellFontSizeHalfPoints = "18";

    /// <summary>The footer's left-hand brand. A literal, not a localisation key (#1189).</summary>
    private const string FooterBrand = "Microting";

    /// <summary>The footer's page-number prefix, <c>p. n/N</c>. A literal, not a key (#1189).</summary>
    private const string FooterPagePrefix = "p. ";

    /// <summary>
    /// The pale, print-safe green a completed Detaljer row is tinted with (#1191).
    /// Deliberately NOT the theme's <c>--status-aktiv-bg</c> (<c>#1b5e20</c> /
    /// <c>#2e7d32</c>), which is a dark fill behind white text on screen and would
    /// swallow 7 pt black text on paper.
    ///
    /// <para>
    /// Emitted on the <c>&lt;tr&gt;</c> only. HtmlToOpenXml 3.5.0 turns a row's
    /// <c>background-color</c> into a <c>w:shd</c> on EVERY cell of that row
    /// (<c>TableCellProperties/Shading</c>, fill <c>E8F5E9</c>) — the same
    /// mechanism the header row above already relies on — and leaves an untinted
    /// row with no shading element at all, which is what the writer tests pin.
    /// </para>
    /// </summary>
    public const string DoneRowFill = "#e8f5e9";

    /// <summary>
    /// Rapport's tags caption above a section title (#1192, PDF page 9): small
    /// and grey. The colour is a literal in the emitted HTML — there is no theme
    /// on paper — and HtmlToOpenXml turns it into a <c>w:color 666666</c> run
    /// property, which the writer tests pin.
    /// </summary>
    public const string CaptionStyle = "font-size:9pt;color:#666666;text-align:left;";

    /// <summary>
    /// A table's lead paragraph under the section headline (#1517): the Halebid
    /// totals sentence, or its "no outbreaks" line.
    /// </summary>
    public const string LeadStyle = "font-size:9pt;text-align:left;";

    /// <summary>The bold section headline under the caption (#1192).</summary>
    public const string SectionTitleStyle = "font-size:14px;font-weight:700;text-align:left;";

    /// <summary>
    /// A table's own heading — Rapport's eForm name (#1276) — directly above the
    /// table and under the section headline: bold like the headline, one step
    /// smaller, so a headline with three eForms reads as one heading over three
    /// titled tables rather than four equal headings.
    /// </summary>
    public const string TableSubtitleStyle = "font-size:12px;font-weight:700;text-align:left;";

    /// <summary>
    /// The appendix page heading, <c>Bilag – {section}</c>: the section title's
    /// weight, on a new page. <c>page-break-before</c> is a paragraph-level break
    /// HtmlToOpenXml honours on a <c>&lt;p&gt;</c>; the #1189 page shell repeats
    /// its header and footer across it because they are section properties, and
    /// the #1191 row tint is a table-cell shading that the break never touches.
    /// </summary>
    public const string AppendixHeadingStyle =
        "font-size:14px;font-weight:700;text-align:left;" + PageBreakBefore;

    /// <summary>
    /// Starts a paragraph on a new page: the appendix heading always, and the
    /// first heading of a Rapport section that follows an appendix (#1328).
    /// </summary>
    private const string PageBreakBefore = "page-break-before:always;";

    /// <summary>
    /// The per-case caption on an appendix page, <c>Sag … · … · …</c>.
    ///
    /// <para>
    /// <c>page-break-after:avoid</c> is the INTENT — the caption must never end a
    /// page while its image grid starts the next one, which leaves photographs
    /// with no case identity. HtmlToOpenXml 3.5.0 does NOT honour it (it maps
    /// only the <c>always</c> value of <c>page-break-before</c>/<c>-after</c>),
    /// so the declaration is documentation and <see cref="KeepCaptionsWithTheirGrid"/>
    /// sets the <c>w:keepNext</c> it should have produced. Kept in the style so
    /// the two cannot drift apart silently.
    /// </para>
    /// </summary>
    public const string AppendixCaseStyle =
        "font-size:9pt;font-weight:700;text-align:left;page-break-after:avoid;";

    /// <summary>Appendix grid: two images side by side (#1192, PDF page 9).</summary>
    public const int AppendixImagesPerRow = 2;

    /// <summary>
    /// Each appendix image is resized to and laid out at ~300 px, so two fit the
    /// landscape text width with a margin. Down from the 600/650 stack of #1169.
    /// </summary>
    public const int AppendixImageWidthPx = 300;

    /// <summary>
    /// Renders the document. <paramref name="core"/> is used only to resolve image
    /// bytes; when the document carries no image blocks it is never touched. With
    /// a null <paramref name="core"/> the appendix STRUCTURE — section headings,
    /// case captions and the image grid's cells — is still written, with every
    /// cell empty: that is what lets the docx-level tests pin the layout without
    /// an SDK, and it is not a production path (the export service always passes
    /// a <c>Core</c>).
    /// </summary>
    public async Task<Stream> WriteAsync(ComplianceExportDocument document, Core core)
    {
        var assembly = Assembly.GetExecutingAssembly();

        await using var htmlResourceStream = assembly.GetManifestResourceStream(PageResource)
                                             ?? throw new InvalidOperationException(
                                                 $"Embedded resource {PageResource} is missing");
        string shell;
        using (var reader = new StreamReader(htmlResourceStream))
        {
            shell = await reader.ReadToEndAsync();
        }

        await using var docxResourceStream = assembly.GetManifestResourceStream(DocxResource)
                                             ?? throw new InvalidOperationException(
                                                 $"Embedded resource {DocxResource} is missing");

        // Not disposed here: it is the return value, and WordProcessor.Dispose
        // saves the package into it without closing it.
        var docxStream = new MemoryStream();
        await docxResourceStream.CopyToAsync(docxStream);

        // Landscape, header, footer — on the in-memory copy, before any HTML goes in.
        ApplyPageShell(docxStream, document);

        var s3Enabled = false;
        var basePicturePath = string.Empty;
        var needsImages = DocumentHasImages(document);
        if (needsImages && core != null)
        {
            s3Enabled = (await core.GetSdkSetting(Settings.s3Enabled) ?? string.Empty)
                .ToLowerInvariant() == "true";
            basePicturePath = await core.GetSdkSetting(Settings.fileLocationPicture);
        }

        var body = new StringBuilder();
        body.Append("<body>");
        // The period, property and board are in the page header on every page
        // (#1189), so the body opens with the document title alone — left-aligned,
        // and only when there is one (the format issues set it; Rapport has none).
        if (!string.IsNullOrEmpty(document.Title))
        {
            body.Append(
                $@"<p style='font-size:16px;text-align:left;font-weight:700;'>{Esc(document.Title)}</p>");
        }

        // The exact texts of the paragraphs the post-pass pins to what follows
        // them (see KeepCaptionsWithTheirGrid): every table's headings (#1276)
        // and, further down, the appendix case captions.
        var keepWithNext = new HashSet<string>(StringComparer.Ordinal);
        // The body-level ordinals (0-based, in emission order) of the tables that repeat their header row
        // (see RepeatHeaderRows).
        var repeatHeaderRows = new HashSet<int>();
        // Body-table ordinal -> how a table that keeps its first column's words whole is laid out.
        var wholeWordTables = new Dictionary<int, WholeWordsLayout>();
        var textWidth = TextWidthTwips(document.Orientation == ComplianceExportOrientation.Portrait);
        var bodyTables = new BodyTableCounter();

        // A Rapport SECTION starts at a table carrying a headline (Title) and
        // runs to the next such table, or to the end (#1276: one table per eForm,
        // the headline on the first). Its image appendix (#1192) follows the
        // section's LAST table directly (#1328), not after every table: headline
        // 1 + tables, "Bilag – 1" on a new page, headline 2 on a new page, and so
        // on. The new page for the next headline is forced only when an appendix
        // was emitted — headlines without images keep flowing on one page.
        var section = new List<ComplianceExportTable>();

        // Whether anything precedes the next table: a StartsOnNewPage table that
        // opens the document must not begin with an empty page.
        var bodyHasContent = !string.IsNullOrEmpty(document.Title);

        foreach (var table in document.Tables)
        {
            // Put on the section's FIRST heading paragraph — the caption when
            // there is one, else the headline — so the two stay together.
            var pageBreak = string.Empty;
            if (!string.IsNullOrEmpty(table.Title) && section.Count > 0)
            {
                var appendixEmitted = await AppendAppendixBlocks(
                    body, section, keepWithNext, core, basePicturePath, s3Enabled, bodyTables);
                if (appendixEmitted) pageBreak = PageBreakBefore;
                section.Clear();
            }

            // #1517: the Halebid section starts on a page of its own.
            if (table.StartsOnNewPage && bodyHasContent) pageBreak = PageBreakBefore;

            section.Add(table);
            bodyHasContent = true;

            keepWithNext.UnionWith(new[] { table.Caption, table.Title, table.Lead, table.Subtitle }
                .Where(heading => !string.IsNullOrEmpty(heading)));

            // Rapport's tags caption sits ABOVE the bold headline (#1188, PDF page
            // 5): a small grey line, 9 pt #666666 (#1192). Only emitted when there
            // is one — Oversigt and Detaljer carry none, and a Rapport group whose
            // cases have no tags gets no empty line ahead of its heading. Both
            // sit on a headline's FIRST table only (#1276), so a section with
            // several eForm tables prints them once.
            if (!string.IsNullOrEmpty(table.Caption))
            {
                body.Append(
                    $@"<p style='{CaptionStyle}{pageBreak}'>{Esc(table.Caption)}</p>");
                pageBreak = string.Empty;
            }

            if (!string.IsNullOrEmpty(table.Title))
            {
                body.Append(
                    $@"<p style='{SectionTitleStyle}{pageBreak}'>{Esc(table.Title)}</p>");
                pageBreak = string.Empty;
            }

            // The Halebid totals sentence or "no outbreaks" line (#1517), under
            // the headline.
            if (!string.IsNullOrEmpty(table.Lead))
            {
                body.Append(
                    $@"<p style='{LeadStyle}{pageBreak}'>{Esc(table.Lead)}</p>");
                pageBreak = string.Empty;
            }

            // The eForm's name over its own table (#1276) — on EVERY Rapport
            // table, the first included.
            if (!string.IsNullOrEmpty(table.Subtitle))
            {
                body.Append(
                    $@"<p style='{TableSubtitleStyle}{pageBreak}'>{Esc(table.Subtitle)}</p>");
            }

            // A table with no column to print (the Halebid empty state, #1517)
            // is its headings alone.
            if (!table.Columns.Any(column => !column.CsvOnly)) continue;

            // A CsvOnly column (Rapport's Delrapport, #1192) is skipped by INDEX
            // for both the header and the cells, so the two cannot drift apart.
            // Every body table must go through the counter (the appendix grids too).
            var tableOrdinal = bodyTables.Count++;
            body.Append(@"<table width=""100%"" border=""1"">");
            body.Append(@"<tr style='background-color:#f5f5f5;font-weight:bold;font-size:7pt;'>");
            foreach (var column in table.Columns)
            {
                if (column.CsvOnly) continue;
                body.Append($@"<td>{Esc(column.Header)}</td>");
            }

            body.Append(@"</tr>");
            // HtmlToOpenXml 3.5.0 has no <thead> to w:tblHeader mapping: set after the conversion, by ordinal.
            if (table.RepeatHeaderRow) repeatHeaderRows.Add(tableOrdinal);
            if (table.KeepFirstColumnWordsWhole)
                wholeWordTables[tableOrdinal] =
                    new WholeWordsLayout(FirstColumnTwips(table, textWidth), table.KeepColumnHeadersOnOneLine);

            foreach (var row in table.Rows)
            {
                // The totals row is bold, so a reader can tell it from the data
                // rows it is appended to; a completed Detaljer row is tinted
                // (#1191) so open work stands out. The two never coincide.
                body.Append(row.IsTotal
                    ? @"<tr style='font-size:7pt;font-weight:bold;'>"
                    : row.IsDone
                        ? $@"<tr style='font-size:7pt;background-color:{DoneRowFill};'>"
                        : @"<tr style='font-size:7pt;'>");
                for (var i = 0; i < row.Cells.Count; i++)
                {
                    var column = i < table.Columns.Count ? table.Columns[i] : null;
                    if (column is { CsvOnly: true }) continue;
                    var type = column?.Type ?? ComplianceExportCellType.Text;
                    var text = Render(row.Cells[i], type);
                    // An empty cell (an unticked checkbox, #1276) gets a no-break
                    // space: a paragraph with no run takes the document's default
                    // font size, not the row's 7pt, and would make the row taller.
                    body.Append(string.IsNullOrEmpty(text) ? "<td>&nbsp;</td>" : $"<td>{Esc(text)}</td>");
                }

                body.Append(@"</tr>");
            }

            body.Append(@"</table>");
            body.Append(@"<br/>");
        }

        await AppendAppendixBlocks(body, section, keepWithNext, core, basePicturePath, s3Enabled, bodyTables);

        // The document-wide image ceiling, stated in the same (embedded/requested)
        // idiom a block caption uses for the per-case cap — a report that quietly
        // stops carrying photographs part way through is worse than one that says
        // so. Written once, at the end, rather than as an empty captioned block per
        // dropped case.
        if (document.AppendixImagesRequested > document.AppendixImagesEmbedded)
        {
            var note = $"{localizationService.GetString("Appendix")}: " +
                       $"{localizationService.GetString("ImageAppendixDocumentLimit")} " +
                       $"({document.AppendixImagesEmbedded}/{document.AppendixImagesRequested})";
            body.Append($@"<p style='font-size:7pt;'>{Esc(note)}</p>");
        }

        body.Append("</body>");

        var word = new WordProcessor(docxStream);
        word.AddHtml(shell.Replace("{%Content%}", body.ToString()));
        word.Dispose();

        // AFTER the conversion, because the thing being fixed is what the
        // converter produced.
        KeepCaptionsWithTheirGrid(docxStream, keepWithNext);
        RepeatHeaderRows(docxStream, repeatHeaderRows);
        KeepWordsWhole(docxStream, wholeWordTables, textWidth);

        docxStream.Position = 0;
        return docxStream;
    }

    /// <summary>
    /// Pins every appendix case caption to the image grid under it, by setting
    /// <c>w:keepNext</c> on the caption paragraph.
    ///
    /// <para>
    /// WHY A POST-PASS. <see cref="AppendixCaseStyle"/> declares
    /// <c>page-break-after:avoid</c>, which is the correct CSS for this, and
    /// HtmlToOpenXml 3.5.0 SILENTLY DROPS it: the converter recognises
    /// <c>page-break-before</c>/<c>page-break-after</c> only with the value
    /// <c>always</c> (which is what the appendix heading's own break relies on)
    /// and emits nothing at all for <c>avoid</c> — verified on the rendered
    /// package, where every <c>Sag …</c> paragraph came out with a
    /// <c>w:pPr</c> holding <c>w:pStyle</c> and <c>w:jc</c> and no
    /// <c>w:keepNext</c>. Left unfixed, a caption can be the last line of a page
    /// while its photographs open the next one, and those photographs then
    /// carry no case identity at all.
    /// </para>
    ///
    /// <para>
    /// The paragraphs are found by their own text, and only where the NEXT
    /// sibling is the grid table — the pairing that has to survive, not a
    /// substring search — reusing the same open-the-saved-package pattern as
    /// <see cref="ApplyPageShell"/>. <c>w:keepNext</c> keeps a paragraph with
    /// what follows it, table included; both Word and LibreOffice honour it,
    /// and the appendix grid's first row is what it binds to.
    /// </para>
    ///
    /// <para>
    /// The same holds for a table's headings (#1276): the eForm sub-heading is
    /// pinned to its table, and the caption and headline above it to the next
    /// pinned heading, so no heading is stranded at the foot of a page.
    /// </para>
    /// </summary>
    private static void KeepCaptionsWithTheirGrid(MemoryStream docxStream, ICollection<string> captions)
    {
        if (captions.Count == 0) return;

        using (var word = WordprocessingDocument.Open(docxStream, true))
        {
            var mainPart = word.MainDocumentPart;
            var docBody = mainPart?.Document?.Body;
            if (docBody == null) return;

            foreach (var paragraph in docBody.Elements<W.Paragraph>())
            {
                if (!captions.Contains(paragraph.InnerText.Trim())) continue;
                var next = paragraph.NextSibling();
                if (next is not W.Table
                    && !(next is W.Paragraph nextHeading && captions.Contains(nextHeading.InnerText.Trim())))
                {
                    continue;
                }

                var properties = paragraph.ParagraphProperties;
                if (properties == null)
                {
                    properties = new W.ParagraphProperties();
                    paragraph.InsertAt(properties, 0);
                }

                if (properties.KeepNext != null) continue;

                // w:pPr is an ORDERED sequence: only w:pStyle may precede
                // w:keepNext, so this is an insert, never an append.
                var styleId = properties.GetFirstChild<W.ParagraphStyleId>();
                if (styleId != null) properties.InsertAfter(new W.KeepNext(), styleId);
                else properties.InsertAt(new W.KeepNext(), 0);
            }

            mainPart.Document.Save();
        }

        docxStream.Position = 0;
    }

    /// <summary>
    /// Counts the tables written into the HTML body, in emission order: HtmlToOpenXml writes them into the
    /// document in that order, so the count before a table is its body-level ordinal.
    /// </summary>
    private sealed class BodyTableCounter
    {
        public int Count;
    }

    /// <summary>
    /// Sets <c>w:tblHeader</c> on the first row of the body-level tables at the given ordinals (0-based, in
    /// body order), so Word and LibreOffice repeat it on each page the table spans. Runs only when a table
    /// asked for it.
    /// </summary>
    private static void RepeatHeaderRows(MemoryStream docxStream, ISet<int> ordinals)
    {
        if (ordinals.Count == 0) return;

        using (var word = WordprocessingDocument.Open(docxStream, true))
        {
            var mainPart = word.MainDocumentPart;
            var docBody = mainPart?.Document?.Body;
            if (docBody == null) return;

            var ordinal = -1;
            foreach (var table in docBody.Elements<W.Table>())
            {
                ordinal++;
                if (!ordinals.Contains(ordinal)) continue;
                var firstRow = table.Elements<W.TableRow>().FirstOrDefault();
                if (firstRow == null) continue;

                var properties = firstRow.GetFirstChild<W.TableRowProperties>();
                if (properties == null)
                {
                    properties = new W.TableRowProperties();
                    // w:tr holds an optional w:tblPrEx first, then w:trPr, then the cells.
                    var exceptions = firstRow.GetFirstChild<W.TablePropertyExceptions>();
                    if (exceptions != null) firstRow.InsertAfter(properties, exceptions);
                    else firstRow.InsertAt(properties, 0);
                }

                if (properties.GetFirstChild<W.TableHeader>() == null) properties.Append(new W.TableHeader());
            }

            mainPart.Document.Save();
        }

        docxStream.Position = 0;
    }

    /// <summary>
    /// What a 7 pt character takes at most, bold, in twips (DejaVu Sans Bold's widest common letters are about
    /// 0.75 em: 7 pt × 0.75 × 20 ≈ 105), and the cell's own left and right margins (2 × 108) plus slack.
    /// </summary>
    private const int FirstColumnCharTwips = 105, FirstColumnPaddingTwips = 300;

    /// <summary>
    /// How <see cref="KeepWordsWhole"/> lays out one table: its first column's width, and whether its other header
    /// cells are kept on one line (<see cref="ComplianceExportTable.KeepColumnHeadersOnOneLine"/>).
    /// </summary>
    internal readonly record struct WholeWordsLayout(int FirstColumnTwips, bool OneLineHeaders);

    /// <summary>
    /// The other header cells of a <see cref="ComplianceExportTable.KeepColumnHeadersOnOneLine"/> table (the
    /// matrix's dates) are kept on one line: 6 pt bold (half-points),
    /// 40-twip left and right cell margins instead of the default 108, and <c>w:noWrap</c>. A character then takes
    /// at most 80 twips (DejaVu Sans Bold's digits are 0.70 em: 6 pt × 0.70 × 20 ≈ 84; its dots far less), so
    /// "03.01.2026" needs 10 × 80 + 2 × 40 = 880. Measured with LibreOffice on DejaVu-only and on Noto fonts: at 7 pt,
    /// or with the default margins, a 14-date landscape chunk breaks the date.
    /// </summary>
    private const string OtherHeaderHalfPoints = "12";

    private const int OtherHeaderMarginTwips = 40, OtherHeaderCharTwips = 80;

    /// <summary>
    /// The first printed column's width for <see cref="ComplianceExportTable.KeepFirstColumnWordsWhole"/>: what its
    /// longest word (header or cell) needs, at most a third of <paramref name="textWidth"/>, and never less than an
    /// equal share (what the converter's equal columns gave it). With
    /// <see cref="ComplianceExportTable.KeepColumnHeadersOnOneLine"/> the other columns' headers come first: the first
    /// column gives up what they need to stay on one line, down to what its own header's longest word ("Delkontrol")
    /// needs.
    /// </summary>
    private static int FirstColumnTwips(ComplianceExportTable table, int textWidth)
    {
        var printed = table.Columns.Select((column, index) => (column, index)).Where(x => !x.column.CsvOnly).ToList();
        var first = printed[0];
        var texts = table.Rows.Where(row => first.index < row.Cells.Count)
            .Select(row => Render(row.Cells[first.index], first.column.Type))
            .Prepend(first.column.Header);
        var longestWord = texts.Select(LongestWord).Max();
        var needed = longestWord * FirstColumnCharTwips + FirstColumnPaddingTwips;
        var equalShare = textWidth / printed.Count;
        if (!table.KeepColumnHeadersOnOneLine) return Math.Max(equalShare, Math.Min(needed, textWidth / 3));

        var headerNeeded = LongestWord(first.column.Header) * FirstColumnCharTwips + FirstColumnPaddingTwips;
        var others = printed.Skip(1).Select(x => (x.column.Header ?? string.Empty).Length).DefaultIfEmpty(0).Max()
                     * OtherHeaderCharTwips + 2 * OtherHeaderMarginTwips;
        var cap = Math.Max(headerNeeded, Math.Min(textWidth / 3, textWidth - (printed.Count - 1) * others));
        return Math.Min(Math.Max(needed, equalShare), cap);
    }

    private static int LongestWord(string text) => (text ?? string.Empty)
        .Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Select(word => word.Length).DefaultIfEmpty(0).Max();

    /// <summary>
    /// Lays out the body-level tables at the given ordinals with fixed widths: the first column as given, the
    /// others sharing the rest of <paramref name="textWidth"/> equally (<c>w:tblLayout fixed</c>, the grid and every
    /// cell's <c>w:tcW</c>, so Word and LibreOffice agree). When the layout says so, the header row's other cells are
    /// kept on one line (<see cref="KeepOnOneLine"/>); the body cells keep their size. Runs only when a table asked
    /// for it.
    /// </summary>
    internal static void KeepWordsWhole(MemoryStream docxStream, IReadOnlyDictionary<int, WholeWordsLayout> tables,
        int textWidth)
    {
        if (tables.Count == 0) return;

        using (var word = WordprocessingDocument.Open(docxStream, true))
        {
            var mainPart = word.MainDocumentPart;
            var docBody = mainPart?.Document?.Body;
            if (docBody == null) return;

            var ordinal = -1;
            foreach (var table in docBody.Elements<W.Table>())
            {
                ordinal++;
                if (!tables.TryGetValue(ordinal, out var layout)) continue;
                var first = layout.FirstColumnTwips;
                var grid = table.GetFirstChild<W.TableGrid>();
                var columns = grid?.Elements<W.GridColumn>().ToList() ?? [];
                if (columns.Count == 0) continue;

                var columnWidths = columns.Count == 1
                    ? new[] { textWidth }
                    : columns.Select((_, i) => i == 0 ? first : (textWidth - first) / (columns.Count - 1)).ToArray();
                for (var i = 0; i < columns.Count; i++)
                    columns[i].Width = columnWidths[i].ToString(CultureInfo.InvariantCulture);

                var properties = table.GetFirstChild<W.TableProperties>();
                if (properties == null)
                {
                    properties = new W.TableProperties();
                    table.InsertAt(properties, 0);
                }

                // w:tblPr is an ordered sequence: tblLayout goes after tblW, jc, tblCellSpacing, tblInd, tblBorders
                // and shd, and before the cell margins and tblLook.
                var tableWidth = properties.GetFirstChild<W.TableWidth>();
                if (tableWidth == null)
                {
                    tableWidth = new W.TableWidth();
                    properties.Append(tableWidth);
                }

                tableWidth.Width = textWidth.ToString(CultureInfo.InvariantCulture);
                tableWidth.Type = W.TableWidthUnitValues.Dxa;
                properties.GetFirstChild<W.TableLayout>()?.Remove();
                var before = new OpenXmlElement[]
                {
                    properties.GetFirstChild<W.Shading>(), properties.GetFirstChild<W.TableBorders>(),
                    properties.GetFirstChild<W.TableIndentation>(), properties.GetFirstChild<W.TableCellSpacing>(),
                    properties.GetFirstChild<W.TableJustification>()
                }.FirstOrDefault(x => x != null) ?? tableWidth;
                before.InsertAfterSelf(new W.TableLayout { Type = W.TableLayoutValues.Fixed });

                foreach (var row in table.Elements<W.TableRow>())
                {
                    var index = 0;
                    foreach (var cell in row.Elements<W.TableCell>())
                    {
                        var cellProperties = cell.GetFirstChild<W.TableCellProperties>();
                        if (cellProperties == null)
                        {
                            cellProperties = new W.TableCellProperties();
                            cell.InsertAt(cellProperties, 0);
                        }

                        // w:tcW is the first child of w:tcPr but for w:cnfStyle.
                        cellProperties.GetFirstChild<W.TableCellWidth>()?.Remove();
                        var cellWidth = new W.TableCellWidth
                        {
                            Width = columnWidths[Math.Min(index, columnWidths.Length - 1)]
                                .ToString(CultureInfo.InvariantCulture),
                            Type = W.TableWidthUnitValues.Dxa
                        };
                        var conditional = cellProperties.GetFirstChild<W.ConditionalFormatStyle>();
                        if (conditional != null) conditional.InsertAfterSelf(cellWidth);
                        else cellProperties.InsertAt(cellWidth, 0);
                        index++;
                    }
                }

                if (!layout.OneLineHeaders) continue;
                foreach (var cell in table.Elements<W.TableRow>().First().Elements<W.TableCell>().Skip(1))
                    KeepOnOneLine(cell);
            }

            mainPart.Document.Save();
        }

        docxStream.Position = 0;
    }

    /// <summary>
    /// A header cell other than the first: <c>w:noWrap</c> and narrow left and right margins in its <c>w:tcPr</c>
    /// (at their schema place: after the width, borders and shading, before the vertical alignment), and
    /// <see cref="OtherHeaderHalfPoints"/> on every run that carries a size (the converter writes one on each).
    /// </summary>
    private static void KeepOnOneLine(W.TableCell cell)
    {
        var properties = cell.TableCellProperties!;
        properties.GetFirstChild<W.NoWrap>()?.Remove();
        properties.GetFirstChild<W.TableCellMargin>()?.Remove();
        var anchor = new OpenXmlElement[]
        {
            properties.GetFirstChild<W.Shading>(), properties.GetFirstChild<W.TableCellBorders>(),
            properties.GetFirstChild<W.VerticalMerge>(), properties.GetFirstChild<W.HorizontalMerge>(),
            properties.GetFirstChild<W.GridSpan>(), properties.GetFirstChild<W.TableCellWidth>()
        }.FirstOrDefault(x => x != null);
        var margin = OtherHeaderMarginTwips.ToString(CultureInfo.InvariantCulture);
        var noWrap = new W.NoWrap();
        if (anchor != null) anchor.InsertAfterSelf(noWrap);
        else properties.InsertAt(noWrap, 0);
        noWrap.InsertAfterSelf(new W.TableCellMargin(
            new W.LeftMargin { Width = margin, Type = W.TableWidthUnitValues.Dxa },
            new W.RightMargin { Width = margin, Type = W.TableWidthUnitValues.Dxa }));

        foreach (var size in cell.Descendants<W.FontSize>()) size.Val = OtherHeaderHalfPoints;
        foreach (var size in cell.Descendants<W.FontSizeComplexScript>()) size.Val = OtherHeaderHalfPoints;
    }

    /// <summary>
    /// Turns the template's A4-portrait, footer-only shell into the mock-ups' A4
    /// landscape page with a repeated filter header and a <c>Microting … p. n/N</c>
    /// footer (#1189). Opens and saves the package on <paramref name="docxStream"/>
    /// without closing it, and rewinds it, so <see cref="WordProcessor"/> can open
    /// it again afterwards.
    ///
    /// <para>
    /// The order inside <c>sectPr</c> matters: <c>headerReference</c> and
    /// <c>footerReference</c> must precede <c>pgSz</c>/<c>pgMar</c>, so the new
    /// header reference goes in at index 0 rather than being appended.
    /// </para>
    /// </summary>
    private void ApplyPageShell(MemoryStream docxStream, ComplianceExportDocument document)
    {
        var portrait = document.Orientation == ComplianceExportOrientation.Portrait;
        using (var word = WordprocessingDocument.Open(docxStream, true))
        {
            var mainPart = word.MainDocumentPart
                           ?? throw new InvalidOperationException($"{DocxResource} has no main document part");
            var docBody = mainPart.Document?.Body
                          ?? throw new InvalidOperationException($"{DocxResource} has no body");

            var sectPr = docBody.GetFirstChild<W.SectionProperties>();
            if (sectPr == null)
            {
                sectPr = new W.SectionProperties();
                docBody.Append(sectPr);
            }

            // --- A4 landscape ---
            var pageSize = sectPr.GetFirstChild<W.PageSize>();
            if (pageSize == null)
            {
                pageSize = new W.PageSize();
                sectPr.Append(pageSize);
            }

            if (portrait)
            {
                pageSize.Width = PortraitPageWidthTwips;
                pageSize.Height = PortraitPageHeightTwips;
                pageSize.Orient = null;
            }
            else
            {
                pageSize.Width = PageWidthTwips;
                pageSize.Height = PageHeightTwips;
                pageSize.Orient = W.PageOrientationValues.Landscape;
            }

            // --- header: Ejendom / Kalender / Periode on every page ---
            var headerPart = mainPart.AddNewPart<HeaderPart>();
            headerPart.Header = BuildHeader(document);
            headerPart.Header.Save();
            sectPr.InsertAt(new W.HeaderReference
            {
                Type = W.HeaderFooterValues.Default,
                Id = mainPart.GetIdOfPart(headerPart)
            }, 0);

            var pageMargin = sectPr.GetFirstChild<W.PageMargin>();
            if (pageMargin == null)
            {
                pageMargin = new W.PageMargin
                {
                    Left = SideMarginTwips, Right = SideMarginTwips, Top = 1440, Bottom = 1440,
                    Footer = 720U, Gutter = 0U
                };
                sectPr.Append(pageMargin);
            }

            pageMargin.Header = HeaderDistanceTwips;

            // --- footer: Microting … p. n/N ---
            // The template already carries one default footer part (PAGE / NUMPAGES,
            // no brand); its content is replaced wholesale rather than edited.
            var footerPart = mainPart.FooterParts.FirstOrDefault();
            if (footerPart == null)
            {
                footerPart = mainPart.AddNewPart<FooterPart>();
                sectPr.InsertAt(new W.FooterReference
                {
                    Type = W.HeaderFooterValues.Default,
                    Id = mainPart.GetIdOfPart(footerPart)
                }, 1);
            }

            footerPart.Footer = BuildFooter(TextWidthTwips(portrait));
            footerPart.Footer.Save();

            mainPart.Document.Save();
        }

        docxStream.Position = 0;
    }

    /// <summary>
    /// Two paragraphs (#1329):
    /// <c>**Ejendom:** {property} - **Kalender:** {board} - **Periode:** {period}</c>,
    /// then <c>**Medarbejdere:** {employees}</c>. Labels are the existing
    /// <c>Property</c>, <c>CalendarBoard</c>, <c>Period</c> keys and the
    /// <c>Employees</c> one; a missing property/board/employee label falls back
    /// to <c>All</c>, the same word the file name uses. The header is shared by
    /// all three views and the employee filter applies to each, so every view
    /// gets both lines.
    /// </summary>
    private W.Header BuildHeader(ComplianceExportDocument document)
    {
        // Custom lines replace both of today's lines: one paragraph each, the first bold.
        if (document.HeaderLines is { Count: > 0 })
        {
            var custom = new W.Header();
            for (var i = 0; i < document.HeaderLines.Count; i++)
            {
                var line = HeaderParagraph();
                line.Append(ShellRun(document.HeaderLines[i], bold: i == 0));
                custom.Append(line);
            }

            return custom;
        }

        var allLabel = localizationService.GetString("All");
        string OrAll(string label) => string.IsNullOrWhiteSpace(label) ? allLabel : label;

        var filterLine = HeaderParagraph();
        filterLine.Append(ShellRun($"{localizationService.GetString("Property")}:", bold: true));
        filterLine.Append(ShellRun($" {OrAll(document.PropertyLabel)}{HeaderSeparator}"));
        filterLine.Append(ShellRun($"{localizationService.GetString("CalendarBoard")}:", bold: true));
        filterLine.Append(ShellRun($" {OrAll(document.BoardLabel)}{HeaderSeparator}"));
        filterLine.Append(ShellRun($"{localizationService.GetString("Period")}:", bold: true));
        filterLine.Append(ShellRun($" {document.Period ?? string.Empty}"));

        var employeeLine = HeaderParagraph();
        employeeLine.Append(ShellRun($"{localizationService.GetString("Employees")}:", bold: true));
        employeeLine.Append(ShellRun($" {OrAll(document.WorkerLabel)}"));

        return new W.Header(filterLine, employeeLine);
    }

    /// <summary>Between the header's filter items on line 1 (#1329): " - ", as on screen.</summary>
    private const string HeaderSeparator = " - ";

    private static W.Paragraph HeaderParagraph() =>
        new(new W.ParagraphProperties(new W.SpacingBetweenLines { After = "0" }));

    /// <summary>
    /// One paragraph: <c>Microting</c> at the left margin, then a right tab stop at
    /// the text width carrying <c>p. </c> + <c>PAGE</c> + <c>/</c> + <c>NUMPAGES</c>.
    /// The page numbers are <c>fldSimple</c> fields — HtmlToOpenXml has no HTML
    /// syntax for a field, so this part is SDK objects regardless of how the header
    /// is built. The cached results (<c>1</c>) are placeholders the renderer
    /// recomputes.
    /// </summary>
    private static W.Footer BuildFooter(int rightTabTwips)
    {
        var paragraph = new W.Paragraph(new W.ParagraphProperties(
            new W.Tabs(new W.TabStop { Val = W.TabStopValues.Right, Position = rightTabTwips }),
            new W.SpacingBetweenLines { Before = "0", After = "0" }));

        paragraph.Append(ShellRun(FooterBrand));
        paragraph.Append(new W.Run(ShellRunProperties(bold: false), new W.TabChar()));
        paragraph.Append(ShellRun(FooterPagePrefix));
        paragraph.Append(PageField("PAGE"));
        paragraph.Append(ShellRun("/"));
        paragraph.Append(PageField("NUMPAGES"));

        return new W.Footer(paragraph);
    }

    private static W.SimpleField PageField(string instruction) =>
        new(new W.Run(ShellRunProperties(bold: false), new W.Text("1")))
        {
            Instruction = $" {instruction} "
        };

    private static W.Run ShellRun(string text, bool bold = false) =>
        new(ShellRunProperties(bold), new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });

    private static W.RunProperties ShellRunProperties(bool bold)
    {
        var properties = new W.RunProperties();
        if (bold) properties.Append(new W.Bold());
        properties.Append(new W.FontSize { Val = ShellFontSizeHalfPoints });
        properties.Append(new W.FontSizeComplexScript { Val = ShellFontSizeHalfPoints });
        return properties;
    }

    /// <summary>
    /// Whether any appendix block carries an image to embed — an eForm image name
    /// or a Halebid photo id (#1517).
    /// </summary>
    private static bool DocumentHasImages(ComplianceExportDocument document) =>
        document.Tables.Any(table => table.ImageBlocks.Any(
            block => block.ImageNames.Count + block.TailBitePhotos.Count > 0));

    /// <summary>
    /// The image appendix of one Rapport section (#1192, PDF page 9; placed per
    /// section by #1328): per table with blocks, "Bilag – {section}" on a page
    /// break, then per case its "Sag … · … · …" caption and the images in a
    /// two-column grid. The page header and footer repeat on these pages by
    /// themselves: they are section properties (#1189), not body content.
    /// Returns whether anything was emitted, i.e. whether the next headline has
    /// to start a new page of its own.
    /// </summary>
    private async Task<bool> AppendAppendixBlocks(StringBuilder body, IEnumerable<ComplianceExportTable> tables,
        ISet<string> keepWithNext, Core core, string basePicturePath, bool s3Enabled,
        BodyTableCounter bodyTables)
    {
        var emitted = false;
        foreach (var table in tables)
        {
            if (table.ImageBlocks.Count == 0) continue;

            AppendAppendixSection(body, table);
            emitted = true;

            foreach (var block in table.ImageBlocks)
            {
                // A block holds eForm image names OR Halebid photo ids (#1517),
                // never both, so the sum is whichever list is in use.
                var imageCount = block.ImageNames.Count + block.TailBitePhotos.Count;
                var caption = block.TotalImages > imageCount
                    ? $"{block.Caption} ({imageCount}/{block.TotalImages})"
                    : block.Caption;

                keepWithNext.Add(caption);
                body.Append($@"<p style='{AppendixCaseStyle}'>{Esc(caption)}</p>");

                // Two images per row (~300 px each, side by side on the landscape
                // page) instead of a vertical stack. Every cell is opened, given
                // content and closed regardless of whether InsertImage managed to
                // embed anything — a cell left literally empty is at the
                // converter's mercy — so a missing photograph leaves a blank cell
                // rather than a broken grid; an odd count ends on a blank cell.
                //
                // Borderless through CSS on the table AND every cell: HtmlToOpenXml
                // 3.5.0 ignores border="0" (every table gets the TableGrid style's
                // borders), whereas style="border:none" emits w:tblBorders /
                // w:tcBorders with val="none" — and the table-level ones carry no
                // insideH/insideV, so the cells need their own.
                bodyTables.Count++; // Every body table must go through the counter.
                body.Append(@"<table width=""100%"" style=""border:none;"">");
                for (var i = 0; i < imageCount; i += AppendixImagesPerRow)
                {
                    body.Append(@"<tr>");
                    for (var j = 0; j < AppendixImagesPerRow; j++)
                    {
                        body.Append(@"<td style='vertical-align:top;border:none;'>");
                        var index = i + j;
                        var cellStart = body.Length;
                        if (index < block.TailBitePhotos.Count)
                        {
                            await InsertTailBitePhoto(block.TailBitePhotos[index], body,
                                AppendixImageWidthPx, AppendixImageWidthPx);
                        }
                        else if (index < block.ImageNames.Count)
                        {
                            // Its own marker rather than cellStart: the two are
                            // equal today, and the guard below must go on meaning
                            // "the image went in" if anything is ever emitted
                            // between the <td> and InsertImage.
                            var imageStart = body.Length;
                            await InsertImage(block.ImageNames[index], body,
                                AppendixImageWidthPx, AppendixImageWidthPx, core, basePicturePath, s3Enabled);

                            // The geo link CAPTIONS a photograph; it is not a
                            // datum of its own. InsertImage appends nothing when
                            // the bytes could not be resolved (S3 miss, unreadable
                            // file, an ImageMagick throw), and a cell holding a
                            // bare Google Maps URL and no picture reads as a
                            // defect rather than as a missing image — so the link
                            // is emitted only if the image actually went in.
                            var geoLink = body.Length > imageStart && index < block.GeoLinks.Count
                                ? block.GeoLinks[index]
                                : null;
                            if (!string.IsNullOrEmpty(geoLink))
                            {
                                body.Append(
                                    $@"<p style='font-size:7pt;'><a href=""{Esc(geoLink)}"">{Esc(geoLink)}</a></p>");
                            }
                        }

                        if (body.Length == cellStart) body.Append(@"<p>&nbsp;</p>");
                        body.Append(@"</td>");
                    }

                    body.Append(@"</tr>");
                }

                body.Append(@"</table>");
            }
        }

        return emitted;
    }

    /// <summary>
    /// The one page break per section with images (#1192): a bold
    /// <c>Bilag – {AppendixLabel}</c> heading — en dash, the mock-up's separator
    /// — falling back to the table's caption and then its title should the
    /// builder have left the label empty, so the page is never headed by a bare
    /// "Bilag".
    /// </summary>
    private void AppendAppendixSection(StringBuilder body, ComplianceExportTable table)
    {
        var label = !string.IsNullOrWhiteSpace(table.AppendixLabel) ? table.AppendixLabel
            : !string.IsNullOrWhiteSpace(table.Caption) ? table.Caption
            : table.Title ?? string.Empty;

        var heading = string.IsNullOrWhiteSpace(label)
            ? localizationService.GetString("Appendix")
            : $"{localizationService.GetString("Appendix")} – {label}";

        body.Append($@"<p style='{AppendixHeadingStyle}'>{Esc(heading)}</p>");
    }

    /// <summary>
    /// <c>WordService.InsertImage</c>'s logic (<c>WordService.cs:956-1007</c>),
    /// with two behavioural differences and no third: the S3/local decision is
    /// passed in rather than read from a mutable field, and a failure is LOGGED
    /// rather than written to <c>Console</c>. A missing or unreadable image is
    /// skipped — one broken photograph must not fail a 200-page report. With no
    /// <paramref name="core"/> and no picture directory there is nowhere to read
    /// from, and the method returns without touching the file system: a relative
    /// <c>File.Exists</c> against the process's working directory is not a
    /// picture store.
    /// </summary>
    ///
    /// <remarks>
    /// <c>internal</c> rather than <c>private</c> so
    /// <c>ComplianceExportImageEmbeddingTests</c> can call it with a resize width
    /// and a layout width that DIFFER. Every production caller passes the same
    /// value for both (<see cref="AppendixImageWidthPx"/>), which is precisely
    /// why the layout width could go unhonoured for so long without anything
    /// looking wrong (#1219); a test that cannot separate the two parameters
    /// cannot prove the layout width takes effect.
    /// </remarks>
    internal async Task InsertImage(
        string imageName, StringBuilder html, int imageSize, int imageWidth,
        Core core, string basePicturePath, bool s3Enabled)
    {
        Stream stream = null;
        try
        {
            if (s3Enabled)
            {
                if (core == null) return;
                var storageResult = await core.GetFileFromS3Storage(imageName);
                stream = storageResult?.ResponseStream;
            }
            else
            {
                if (string.IsNullOrWhiteSpace(basePicturePath)) return;
                var filePath = Path.Combine(basePicturePath, imageName);
                if (!File.Exists(filePath)) return;
                stream = new FileStream(filePath, FileMode.Open, FileAccess.Read);
            }

            if (stream == null) return;

            AppendResizedImage(stream, html, imageSize, imageWidth);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogWarning(e,
                "ComplianceExportWordWriter.InsertImage: could not embed {ImageName}; skipped.", imageName);
        }
        finally
        {
            if (stream != null) await stream.DisposeAsync();
        }
    }

    /// <summary>
    /// The same embedding for image bytes the caller already holds (#1517: a
    /// Halebid photo from <see cref="ITailBitePhotoStorage"/>): resized and
    /// encoded by the code the name-based overload uses, and a failure is logged
    /// and skipped the same way. The caller owns <paramref name="stream"/>.
    /// <c>internal</c> for <c>ComplianceExportImageEmbeddingTests</c>, like the
    /// name-based overload.
    /// </summary>
    internal Task InsertImage(Stream stream, StringBuilder html, int imageSize, int imageWidth)
    {
        try
        {
            AppendResizedImage(stream, html, imageSize, imageWidth);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogWarning(e, "ComplianceExportWordWriter.InsertImage: could not embed an image stream; skipped.");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// A Halebid photo into an appendix grid cell (#1517): opened through the
    /// tail-bite photo storage and embedded by the stream overload. With no
    /// storage there is nowhere to read from and the cell stays blank; a photo
    /// that cannot be opened is logged and skipped, exactly like a missing eForm
    /// image — one broken photograph must not fail the report.
    /// </summary>
    private async Task InsertTailBitePhoto(int uploadedDataId, StringBuilder html, int imageSize, int imageWidth)
    {
        if (tailBitePhotoStorage == null) return;

        Stream content;
        try
        {
            (content, _) = await tailBitePhotoStorage.OpenAsync(uploadedDataId);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            logger.LogWarning(e,
                "ComplianceExportWordWriter.InsertTailBitePhoto: could not open tail-bite photo {UploadedDataId}; skipped.",
                uploadedDataId);
            return;
        }

        if (content == null) return;

        await using (content)
        {
            await InsertImage(content, html, imageSize, imageWidth);
        }
    }

    /// <summary>
    /// Decodes <paramref name="stream"/>, resizes it to <paramref name="imageSize"/>
    /// px wide and appends it as a <c>data:</c> URI laid out at
    /// <paramref name="imageWidth"/> px — the part both <c>InsertImage</c>
    /// overloads share. Throws on undecodable bytes; the callers log and skip.
    /// </summary>
    private static void AppendResizedImage(Stream stream, StringBuilder html, int imageSize, int imageWidth)
    {
        using var image = new MagickImage(stream);
        var ratio = image.Height / (decimal)image.Width;
        var newWidth = imageSize;
        var newHeight = (int)Math.Round(ratio * newWidth);
        image.Resize((uint)newWidth, (uint)newHeight);
        image.Crop((uint)newWidth, (uint)newHeight);

        // #1219, two defects on the line this replaces.
        //
        // (1) The mime is DECLARED, not sniffed. HtmlToOpenXml's
        // ImagePrefetcher.ReadDataUri maps the data URI's mime straight to an
        // ImagePartType (its byte-sniffing path is only reached by the HTTP
        // arm), so the old hardcoded "image/png" wrote JPEG bytes into a
        // /word/media/imageN.png part with content type image/png. Word and
        // LibreOffice sniff and render it; a strict OOXML validator need not.
        // The format is now chosen first and passed to BOTH the declaration
        // and the encoder, so the two cannot diverge.
        //
        // (2) The HTML width ATTRIBUTE must be a bare integer. AngleSharp's
        // IHtmlImageElement.DisplayWidth — which is what HtmlToOpenXml's
        // ImageExpression reads — parses it with Int32.TryParse, so "300px"
        // failed and fell back to OriginalWidth (0, no resource loader),
        // leaving the layout width to come from the decoded bytes instead.
        var (embedFormat, embedMimeType) = WordImageEmbedding.ResolveEmbedFormat(image.Format);

        html.Append(
            $@"<p><img src=""data:{embedMimeType};base64,{image.ToBase64(embedFormat)}"" width=""{imageWidth}"" alt="""" /></p>");
    }

    /// <summary>
    /// The cell's Word/PDF text: an explicit
    /// <see cref="ComplianceExportCell.DisplayText"/> wins (Detaljer's weekday
    /// date, #1191), then a typed date renders <c>dd.MM.yyyy</c> — Rapport's eForm
    /// <c>Date</c> answers included (#1276) — and a checkbox answer (#1276) the
    /// check mark when ticked and NOTHING when unticked (the legacy
    /// <c>WordService</c>'s <c>&lt;td&gt;&lt;/td&gt;</c>), otherwise the display
    /// text — which is the en dash for an empty cell, an unanswered checkbox
    /// included. Word/PDF keep the glyph; only CSV blanks it.
    /// </summary>
    private static string Render(ComplianceExportCell cell, ComplianceExportCellType type)
    {
        if (cell == null) return ComplianceExportCell.EmptyGlyph;
        if (!string.IsNullOrEmpty(cell.DisplayText)) return cell.DisplayText;

        return type switch
        {
            ComplianceExportCellType.Date when cell.Date.HasValue =>
                cell.Date.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            ComplianceExportCellType.CheckBox when cell.Checked.HasValue =>
                cell.Checked.Value ? ComplianceExportCell.CheckMarkGlyph : string.Empty,
            _ => cell.Text ?? ComplianceExportCell.EmptyGlyph
        };
    }

    /// <summary>
    /// Minimal HTML escaping. Every string in the document originates in the
    /// database — property names, task titles, tag names, worker names and eForm
    /// ANSWERS typed by a worker on a phone — and is interpolated into markup that
    /// HtmlToOpenXml parses. Without this, a <c>&lt;</c> in an answer silently
    /// swallows the rest of the row, and the existing report generators (which do
    /// not escape) are the reason to do it here rather than to match them.
    /// </summary>
    private static string Esc(string value) =>
        (value ?? string.Empty)
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;")
        .Replace("\"", "&quot;");
}
