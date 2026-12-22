#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.ComplianceReports;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// <see cref="ComplianceExportTable.KeepFirstColumnWordsWhole"/>: the control report's matrices set it, and the Word
/// writer then lays the table out with fixed widths and a first column its longest word fits in. Without the flag the
/// writer's sizing pass changes nothing. No database and no soffice: the docx itself is read.
/// </summary>
[TestFixture]
public class ControlReportFirstColumnTests
{
    /// <summary>The landscape text width, 16834 − 2 × 1440, and the portrait one, 11909 − 2 × 1440.</summary>
    private const int Landscape = 13954, Portrait = 9029;

    private sealed class KeyLocalizer : IBackendConfigurationLocalizationService
    {
        public string GetString(string key) => key;
        public string GetString(string format, params object[] args) => string.Format(format, args);

        public string GetStringWithFormat(string format, params object[] args) =>
            args.Length > 0 ? string.Format(format, args) : format;
    }

    /// <summary>
    /// A "Delkontrol" matrix with <paramref name="dates"/> date columns ("1. jan", or <paramref name="date"/>) and two
    /// rows, as a chunk of the report: 14 dates in landscape, 8 in portrait.
    /// </summary>
    private static ComplianceExportTable Matrix(bool keepWordsWhole, string rowLabel = "Punkt 01", int dates = 14,
        Func<int, string>? date = null) => new()
    {
        Subtitle = "Stald",
        RepeatHeaderRow = true,
        KeepFirstColumnWordsWhole = keepWordsWhole,
        KeepColumnHeadersOnOneLine = keepWordsWhole,
        Columns =
        [
            new ComplianceExportColumn { Header = "Delkontrol" },
            .. Enumerable.Range(1, dates).Select(i => new ComplianceExportColumn { Header = date?.Invoke(i) ?? $"{i}. jan" })
        ],
        Rows =
        [
            new ComplianceExportRow
            {
                Cells = [ComplianceExportCell.FromText(rowLabel), .. Enumerable.Range(1, dates)
                    .Select(i => ComplianceExportCell.FromText(i.ToString()))]
            },
            new ComplianceExportRow
            {
                Cells = [ComplianceExportCell.FromText("Udført af"), .. Enumerable.Range(1, dates)
                    .Select(_ => ComplianceExportCell.FromText("MM"))]
            }
        ]
    };

    private static ComplianceExportDocument Document(ComplianceExportOrientation orientation,
        params ComplianceExportTable[] tables) => new()
    {
        Title = "Kontrolrapport · Miljøtilsyn", Period = "01.01.2025 – 31.12.2025", PropertyLabel = "Gården",
        Orientation = orientation, HeaderLines = ["Kontrolrapport · Miljøtilsyn", "CHR 12345", "Periode: 2025"],
        Tables = tables.ToList()
    };

    private static async Task<byte[]> WriteAsync(ComplianceExportDocument document)
    {
        var writer = new ComplianceExportWordWriter(new KeyLocalizer(), NullLogger.Instance);
        await using var docx = await writer.WriteAsync(document, null!);
        using var copy = new MemoryStream();
        docx.Position = 0;
        await docx.CopyToAsync(copy);
        return copy.ToArray();
    }

    private static List<W.Table> Tables(WordprocessingDocument word) =>
        word.MainDocumentPart!.Document!.Body!.Elements<W.Table>().ToList();

    /// <summary>A cell's run sizes in half-points.</summary>
    private static string[] Sizes(W.TableCell cell) =>
        cell.Descendants<W.FontSize>().Select(x => x.Val!.Value!).Distinct().ToArray();

    private static int[] GridWidths(W.Table table) => table.GetFirstChild<W.TableGrid>()!.Elements<W.GridColumn>()
        .Select(x => int.Parse(x.Width!.Value!)).ToArray();

    [Test]
    public void Builder_Matrices_KeepFirstColumnWordsWhole_OtherTablesDoNot()
    {
        var keys = new[] { new ControlReportRowKey(1, "Punkt 01") };
        var rounds = Enumerable.Range(0, 20).Select(i => new ControlReportRound(i + 1,
            new DateTime(2025, 1, 1).AddDays(7 * i), new DateTime(2025, 1, 1).AddDays(7 * i), true, "MM",
            new Dictionary<ControlReportRowKey, string>(), new HashSet<int>(), new Dictionary<int, int>(), null, null,
            [])).ToList();
        var data = new ControlReportData("Miljøtilsyn", "Gården", "12345", null, new DateTime(2025, 1, 1),
            new DateTime(2025, 12, 31), new ControlStatusNumbers { Done = 20, Due = 20, Percent = 100 }, [],
            [new ControlReportControl(1, "Gruppe", "", "Stald", keys, rounds)], [], []);

        foreach (var table in new[] { ControlReportTableLayout.DatesInColumns, ControlReportTableLayout.DatesInRows })
        {
            var document = ComplianceExportDocumentBuilder.BuildControlReport(data, new ControlReportLayout(
                ControlReportDateFormat.DayMonthName, table, ControlReportOrientation.Landscape,
                ControlReportContent.KeyFigures | ControlReportContent.SubControls));
            var matrices = document.Tables.Where(t => t.Subtitle.StartsWith("Stald")).ToList();

            Assert.That(matrices, Is.Not.Empty, table.ToString());
            Assert.That(matrices.Select(t => t.KeepFirstColumnWordsWhole), Is.All.True, table.ToString());
            Assert.That(matrices.Select(t => t.KeepColumnHeadersOnOneLine),
                Is.All.EqualTo(table == ControlReportTableLayout.DatesInColumns),
                $"{table}: only date headers are kept on one line");
            Assert.That(document.Tables.Except(matrices)
                    .Select(t => t.KeepFirstColumnWordsWhole || t.KeepColumnHeadersOnOneLine), Is.All.False,
                $"{table}: the key figures keep today's layout");
        }
    }

    [Test]
    public async Task Writer_FlagSet_FixedLayout_FirstColumnFitsItsLongestWord()
    {
        // "Delkontrol" is the longest word: 10 × 105 + 300 = 1350 twips, more than an equal share (13954 / 15 = 930).
        var bytes = await WriteAsync(Document(ComplianceExportOrientation.Landscape, Matrix(true), Matrix(false)));

        using var word = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var tables = Tables(word);
        Assert.That(tables, Has.Count.EqualTo(2));
        var sized = tables[0];
        var properties = sized.GetFirstChild<W.TableProperties>()!;
        Assert.Multiple(() =>
        {
            Assert.That(properties.GetFirstChild<W.TableLayout>()?.Type?.Value, Is.EqualTo(W.TableLayoutValues.Fixed));
            Assert.That(properties.GetFirstChild<W.TableWidth>()!.Type!.Value, Is.EqualTo(W.TableWidthUnitValues.Dxa));
            Assert.That(properties.GetFirstChild<W.TableWidth>()!.Width!.Value, Is.EqualTo(Landscape.ToString()));
            Assert.That(GridWidths(sized), Is.EqualTo(new[] { 1350 }.Concat(Enumerable.Repeat(900, 14))),
                "the others share (13954 − 1350) / 14 = 900");
            foreach (var row in sized.Elements<W.TableRow>())
            {
                var widths = row.Elements<W.TableCell>()
                    .Select(c => c.TableCellProperties!.TableCellWidth!).ToList();
                Assert.That(widths.Select(x => x.Type!.Value), Is.All.EqualTo(W.TableWidthUnitValues.Dxa));
                Assert.That(widths.Select(x => int.Parse(x.Width!.Value!)), Is.EqualTo(GridWidths(sized)));
            }

            Assert.That(sized.Elements<W.TableRow>().First().TableRowProperties?.GetFirstChild<W.TableHeader>(),
                Is.Not.Null, "the header row still repeats");

            // The table without the flag, in the same document, is as the converter wrote it.
            var plain = tables[1];
            Assert.That(plain.Descendants<W.TableLayout>(), Is.Empty);
            Assert.That(plain.Descendants<W.TableCellWidth>(), Is.Empty);
            Assert.That(plain.GetFirstChild<W.TableGrid>()!.Elements<W.GridColumn>().Select(x => x.Width),
                Is.All.Null);
        });

        // The sizing writes schema-valid table, grid and cell properties.
        var errors = new OpenXmlValidator().Validate(word)
            .Where(e => e.Node is W.TableProperties or W.TableGrid or W.GridColumn or W.TableCellProperties
                            or W.TableCellWidth or W.TableLayout or W.TableWidth
                        || e.Node?.Parent is W.TableProperties or W.TableCellProperties)
            .Select(e => $"{e.Path?.XPath}: {e.Description}").ToList();
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task Writer_FlagSet_LongWordCappedAtAThird_PortraitTextWidth()
    {
        // A 60-character word would need 6600 twips: it is capped at a third of the portrait text width (8 dates,
        // whose "N. jan" headers need 8 × (6 × 80 + 80) = 8 × 560 = 4480 of the 9029).
        var bytes = await WriteAsync(Document(ComplianceExportOrientation.Portrait,
            Matrix(true, new string('x', 60), dates: 8)));

        using var word = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var widths = GridWidths(Tables(word).Single());
        Assert.That(widths[0], Is.EqualTo(Portrait / 3));
        Assert.That(widths.Skip(1), Is.All.EqualTo((Portrait - Portrait / 3) / 8));
        Assert.That(Tables(word).Single().GetFirstChild<W.TableProperties>()!.GetFirstChild<W.TableWidth>()!.Width!.Value,
            Is.EqualTo(Portrait.ToString()));
    }

    [Test]
    public async Task Writer_FlagSet_DateHeadersOnOneLine_BodyKeepsItsSize()
    {
        var bytes = await WriteAsync(Document(ComplianceExportOrientation.Landscape, Matrix(true)));

        using var word = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var rows = Tables(word).Single().Elements<W.TableRow>().ToList();
        var header = rows[0].Elements<W.TableCell>().ToList();
        Assert.Multiple(() =>
        {
            Assert.That(Sizes(header[0]), Is.EqualTo(new[] { "14" }), "Delkontrol keeps the header's 7 pt");
            Assert.That(header[0].TableCellProperties!.NoWrap, Is.Null);
            Assert.That(header[0].TableCellProperties!.TableCellMargin, Is.Null);
            foreach (var cell in header.Skip(1))
            {
                Assert.That(Sizes(cell), Is.EqualTo(new[] { "12" }), "a date header is 6 pt");
                Assert.That(cell.Descendants<W.FontSizeComplexScript>().Select(x => x.Val!.Value), Is.All.EqualTo("12"));
                Assert.That(cell.TableCellProperties!.NoWrap, Is.Not.Null);
                var margin = cell.TableCellProperties!.TableCellMargin!;
                Assert.That((margin.LeftMargin!.Width!.Value, margin.RightMargin!.Width!.Value), Is.EqualTo(("40", "40")));
                Assert.That((margin.LeftMargin.Type!.Value, margin.RightMargin.Type!.Value),
                    Is.EqualTo((W.TableWidthUnitValues.Dxa, W.TableWidthUnitValues.Dxa)));
            }

            foreach (var cell in rows.Skip(1).SelectMany(r => r.Elements<W.TableCell>()))
            {
                Assert.That(Sizes(cell), Is.EqualTo(new[] { "14" }), "a body cell keeps 7 pt");
                Assert.That(cell.TableCellProperties!.NoWrap, Is.Null);
                Assert.That(cell.TableCellProperties!.TableCellMargin, Is.Null);
            }
        });

        var errors = new OpenXmlValidator().Validate(word)
            .Where(e => e.Node is W.TableCellProperties or W.NoWrap or W.TableCellMargin or W.FontSize
                        || e.Node?.Parent is W.TableCellProperties or W.TableCellMargin or W.RunProperties)
            .Select(e => $"{e.Path?.XPath}: {e.Description}").ToList();
        Assert.That(errors, Is.Empty);
    }

    [Test]
    public async Task Writer_FlagSet_FullDates_FirstColumnGivesWayDownToDelkontrol()
    {
        // 14 dates "03.01.2025" need 14 × (10 × 80 + 80) = 12320 twips. The first column's "Temperaturmåling" would
        // need 16 × 105 + 300 = 1980; it gets the 13954 − 12320 = 1634 left, which is still more than "Delkontrol" needs.
        static string Full(int i) => new DateTime(2025, 1, 1).AddDays(7 * (i - 1)).ToString("dd.MM.yyyy");
        var bytes = await WriteAsync(Document(ComplianceExportOrientation.Landscape,
            Matrix(true, "Temperaturmåling i kølerummet", date: Full)));

        using var word = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        Assert.That(GridWidths(Tables(word).Single()), Is.EqualTo(new[] { 1634 }.Concat(Enumerable.Repeat(880, 14))));

        // With 20 such dates there is no room left: the first column keeps what "Delkontrol" needs, 1350.
        var crowded = await WriteAsync(Document(ComplianceExportOrientation.Landscape,
            Matrix(true, "Temperaturmåling i kølerummet", dates: 20, date: Full)));
        using var crowdedWord = WordprocessingDocument.Open(new MemoryStream(crowded), false);
        Assert.That(GridWidths(Tables(crowdedWord).Single())[0], Is.EqualTo(1350));
    }

    /// <summary>
    /// A matrix whose dates run down the rows, as the builder makes it: "Dato" with full dates in the body, then
    /// sub-control labels and "Udført af" as the headers. Only the first column is sized.
    /// </summary>
    private static ComplianceExportTable DatesInRows(int labels, string label = "Temperatur i kølerummet") => new()
    {
        Subtitle = "Stald",
        RepeatHeaderRow = true,
        KeepFirstColumnWordsWhole = true,
        Columns =
        [
            new ComplianceExportColumn { Header = "Dato" },
            .. Enumerable.Range(1, labels).Select(i => new ComplianceExportColumn { Header = $"{label} {i:D2}" }),
            new ComplianceExportColumn { Header = "Udført af" }
        ],
        Rows = Enumerable.Range(0, 3).Select(r => new ComplianceExportRow
        {
            Cells =
            [
                ComplianceExportCell.FromText(new DateTime(2025, 1, 1).AddDays(7 * r).ToString("dd.MM.yyyy")),
                .. Enumerable.Range(1, labels).Select(i => ComplianceExportCell.FromText(i.ToString())),
                ComplianceExportCell.FromText("MM")
            ]
        }).ToList()
    };

    [Test]
    public async Task Writer_DatesInRows_LabelHeadersKeepTheirSize_FirstColumnFitsTheDate()
    {
        // 9 labels and "Udført af": 11 columns, an equal share of 13954 / 11 = 1268. The body's "01.01.2025" needs
        // 10 × 105 + 300 = 1350, so the first column gets that; the long labels take nothing from it.
        var bytes = await WriteAsync(Document(ComplianceExportOrientation.Landscape, DatesInRows(9)));

        using var word = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var table = Tables(word).Single();
        var widths = GridWidths(table);
        Assert.Multiple(() =>
        {
            Assert.That(widths[0], Is.EqualTo(1350));
            Assert.That(widths[0], Is.GreaterThanOrEqualTo(Landscape / 11), "never narrower than an equal share");
            Assert.That(widths.Skip(1), Is.All.EqualTo((Landscape - 1350) / 10));
            Assert.That(table.Descendants<W.NoWrap>(), Is.Empty, "no header is forced onto one line");
            Assert.That(table.Descendants<W.TableCellMargin>(), Is.Empty);
            Assert.That(table.Descendants<W.FontSize>().Select(x => x.Val!.Value).Distinct(), Is.EqualTo(new[] { "14" }),
                "the label headers and the body keep 7 pt");
            Assert.That(table.GetFirstChild<W.TableProperties>()!.GetFirstChild<W.TableLayout>()?.Type?.Value,
                Is.EqualTo(W.TableLayoutValues.Fixed));
        });

        // Few columns: the equal share (13954 / 3 = 4651) is more than the date needs, and the column keeps it.
        var few = await WriteAsync(Document(ComplianceExportOrientation.Landscape, DatesInRows(1)));
        using var fewWord = WordprocessingDocument.Open(new MemoryStream(few), false);
        Assert.That(GridWidths(Tables(fewWord).Single())[0], Is.EqualTo(Landscape / 3));
    }

    [Test]
    public async Task Writer_FlagUnset_PassReturnsBeforeOpening_NoSizingInOutput()
    {
        var bytes = await WriteAsync(Document(ComplianceExportOrientation.Landscape, Matrix(false), Matrix(false)));

        // Proves the early return only: with no table asked for, the pass does not open the package, so it leaves
        // any bytes as they are. That today's exports did not change is pinned by the 4c baseline recordings.
        using var stream = new MemoryStream();
        stream.Write(bytes);
        stream.Position = 0;
        ComplianceExportWordWriter.KeepWordsWhole(stream,
            new Dictionary<int, ComplianceExportWordWriter.WholeWordsLayout>(), Landscape);
        Assert.That(stream.ToArray(), Is.EqualTo(bytes));

        using var word = WordprocessingDocument.Open(new MemoryStream(bytes), false);
        var body = word.MainDocumentPart!.Document!.Body!;
        Assert.That(body.Descendants<W.TableLayout>(), Is.Empty);
        Assert.That(body.Descendants<W.TableCellWidth>(), Is.Empty);
        Assert.That(body.Descendants<W.GridColumn>().Select(x => x.Width), Is.All.Null);
        Assert.That(body.Descendants<W.NoWrap>(), Is.Empty);
        Assert.That(body.Descendants<W.TableCellMargin>(), Is.Empty);
        Assert.That(body.Elements<W.Table>().SelectMany(t => t.Descendants<W.FontSize>()).Select(x => x.Val!.Value)
                .Distinct(), Is.EqualTo(new[] { "14" }),
            "every cell, the header row included, keeps the converter's 7 pt");
        Assert.That(body.Descendants<W.TableWidth>().Select(x => x.Type?.Value),
            Is.All.EqualTo(W.TableWidthUnitValues.Pct), "today's width=\"100%\" tables");
    }
}
