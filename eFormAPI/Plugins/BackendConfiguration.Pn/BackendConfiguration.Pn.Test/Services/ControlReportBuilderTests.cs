#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;
using BackendConfiguration.Pn.Services.ComplianceReports;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

[TestFixture]
public class ControlReportBuilderTests
{
    private static readonly ControlReportRowKey Temp = new(10, "Temperatur");
    private static readonly ControlReportRowKey Clean = new(11, "Rengøring");

    private static ControlReportLayout Layout(
        ControlReportTableLayout table = ControlReportTableLayout.DatesInColumns,
        ControlReportOrientation orientation = ControlReportOrientation.Landscape,
        ControlReportContent content = ControlReportContent.KeyFigures | ControlReportContent.SubControls |
                                       ControlReportContent.CommentsAndReminders | ControlReportContent.Deviations |
                                       ControlReportContent.ImageAppendix,
        ControlReportDateFormat dates = ControlReportDateFormat.Date) =>
        new(dates, table, orientation, content);

    private static ControlReportRound Round(DateTime date, bool done = true, string? initials = "AH",
        DateTime? doneDate = null, string? temp = "2,5 °C", int[]? deviations = null,
        Dictionary<int, int>? adhoc = null, int? note = null, int? image = null) =>
        new(1, date, doneDate ?? date, done, initials,
            temp == null
                ? new Dictionary<ControlReportRowKey, string>()
                : new Dictionary<ControlReportRowKey, string> { [Temp] = temp, [Clean] = "Ja" },
            new HashSet<int>(deviations ?? []), adhoc ?? new Dictionary<int, int>(), note, image,
            image == null
                ? []
                : [new ComplianceReportImageModel { FileName = "1_700_x.jpg", GeoLink = "g" }]);

    private static ControlReportControl Control(string name, params ControlReportRound[] rounds) =>
        new(1, "Hygiejne", "Køkken", name, [Temp, Clean], rounds);

    private static ControlReportData Data(string? chr = "12345", string? address = "Vej 1, 8000 Aarhus",
        ControlStatusNumbers? numbers = null, params ControlReportControl[] controls) =>
        new("Miljøtilsyn", "Gården", chr, address, new DateTime(2026, 1, 1), new DateTime(2026, 5, 31),
            numbers ?? new ControlStatusNumbers { Done = 1, Due = 8, Percent = 13 }, [], controls, [], []);

    private static List<ComplianceExportTable> Matrices(ComplianceExportDocument doc) =>
        doc.Tables.Where(t => t.Subtitle.StartsWith("Kontrol")).ToList();

    private static string[] RowText(ComplianceExportRow row) => row.Cells.Select(c => c.Text).ToArray();

    [Test]
    public void Header_TitleChrAddress_AndNameWhenNoChr()
    {
        var doc = ComplianceExportDocumentBuilder.BuildControlReport(Data(), Layout());
        Assert.That(doc.Title, Is.EqualTo("Kontrolrapport · Miljøtilsyn"));
        Assert.That(doc.HeaderLines, Is.EqualTo(new[]
        {
            "Kontrolrapport · Miljøtilsyn", "CHR 12345 · Vej 1, 8000 Aarhus", "Periode: 01.01.2026 – 31.05.2026"
        }));

        var named = ComplianceExportDocumentBuilder.BuildControlReport(Data(chr: null), Layout());
        Assert.That(named.HeaderLines![1], Is.EqualTo("Gården · Vej 1, 8000 Aarhus"));
        var noAddress = ComplianceExportDocumentBuilder.BuildControlReport(Data(address: null), Layout());
        Assert.That(noAddress.HeaderLines![1], Is.EqualTo("CHR 12345"));
    }

    [Test]
    public void Matrix_DatesInColumns_SubControlRows_UdfoertAfLast()
    {
        var data = Data(controls: Control("Kontrol A",
            Round(new DateTime(2026, 1, 5)), Round(new DateTime(2026, 1, 12), initials: "BC")));
        var doc = ComplianceExportDocumentBuilder.BuildControlReport(data, Layout());
        var table = Matrices(doc).Single();

        Assert.That(table.RepeatHeaderRow, Is.True);
        Assert.That(table.Columns.Select(c => c.Header), Is.EqualTo(new[] { "Delkontrol", "05.01.2026", "12.01.2026" }));
        Assert.That(table.Rows.Select(r => r.Cells[0].Text), Is.EqualTo(new[] { "Temperatur", "Rengøring", "Udført af" }));
        Assert.That(RowText(table.Rows[2]), Is.EqualTo(new[] { "Udført af", "AH", "BC" }));
    }

    [Test]
    public void Matrix_DatesInColumns_WithoutSubControls_SingleUdfoertRow()
    {
        var data = Data(controls: Control("Kontrol A", Round(new DateTime(2026, 1, 5))));
        var doc = ComplianceExportDocumentBuilder.BuildControlReport(data,
            Layout(content: ControlReportContent.None));
        var table = Matrices(doc).Single();
        Assert.That(table.Rows.Select(r => r.Cells[0].Text), Is.EqualTo(new[] { "Udført", "Udført af" }));
        Assert.That(table.Rows[0].Cells[1].Text, Is.EqualTo(ComplianceExportCell.CheckMarkGlyph));
    }

    [Test]
    public void Matrix_DatesInRows_IsTheTranspose()
    {
        var data = Data(controls: Control("Kontrol A",
            Round(new DateTime(2026, 1, 12), initials: "BC"), Round(new DateTime(2026, 1, 5))));
        var doc = ComplianceExportDocumentBuilder.BuildControlReport(data,
            Layout(ControlReportTableLayout.DatesInRows));
        var table = Matrices(doc).Single();

        Assert.That(table.Columns.Select(c => c.Header),
            Is.EqualTo(new[] { "Dato", "Temperatur", "Rengøring", "Udført af" }));
        Assert.That(RowText(table.Rows[0]), Is.EqualTo(new[] { "05.01.2026", "2,5 °C", "Ja", "AH" }));
        Assert.That(RowText(table.Rows[1]), Is.EqualTo(new[] { "12.01.2026", "2,5 °C", "Ja", "BC" }));
    }

    [Test]
    public void Matrix_DatesInRows_ManyRowKeys_SplitInChunks()
    {
        var keys = Enumerable.Range(1, 12).Select(i => new ControlReportRowKey(i, $"F{i}")).ToList();
        var round = new ControlReportRound(1, new DateTime(2026, 1, 5), null, true, "AH",
            keys.ToDictionary(k => k, k => "x"), new HashSet<int>(), new Dictionary<int, int>(), null, null, []);
        var control = new ControlReportControl(1, "G", null, "Kontrol A", keys, [round]);
        var portrait = ComplianceExportDocumentBuilder.BuildControlReport(Data(controls: control),
            Layout(ControlReportTableLayout.DatesInRows, ControlReportOrientation.Portrait));
        Assert.That(Matrices(portrait).Select(t => t.Columns.Count(c => c.Header.StartsWith("F"))),
            Is.EqualTo(new[] { 5, 5, 2 }));
        var landscape = ComplianceExportDocumentBuilder.BuildControlReport(Data(controls: control),
            Layout(ControlReportTableLayout.DatesInRows));
        Assert.That(Matrices(landscape).Select(t => t.Columns.Count(c => c.Header.StartsWith("F"))),
            Is.EqualTo(new[] { 9, 3 }));
    }

    [Test]
    public void Matrix_ManyDates_SplitIntoChunks()
    {
        var rounds = Enumerable.Range(0, 53).Select(i => Round(new DateTime(2026, 1, 5).AddDays(7 * i))).ToArray();
        var data = Data(controls: Control("Kontrol A", rounds));

        var landscape = Matrices(ComplianceExportDocumentBuilder.BuildControlReport(data, Layout()));
        Assert.That(landscape.Select(t => t.Columns.Count - 1), Is.EqualTo(new[] { 14, 14, 14, 11 }));
        Assert.That(landscape.Select(t => t.Subtitle), Is.EqualTo(new[]
        {
            "Kontrol A", "Kontrol A (fortsat)", "Kontrol A (fortsat)", "Kontrol A (fortsat)"
        }));
        Assert.That(landscape.All(t => t.RepeatHeaderRow), Is.True);

        var portrait = Matrices(ComplianceExportDocumentBuilder.BuildControlReport(data,
            Layout(orientation: ControlReportOrientation.Portrait)));
        Assert.That(portrait.Select(t => t.Columns.Count - 1), Is.EqualTo(new[] { 8, 8, 8, 8, 8, 8, 5 }));
    }

    [Test]
    public void Markers_FlagsOff_NoDanglingBOrK()
    {
        var data = Data(controls: Control("Kontrol A", Round(new DateTime(2026, 1, 5), image: 3, note: 1)));
        string DoneBy(ControlReportContent content) =>
            Matrices(ComplianceExportDocumentBuilder.BuildControlReport(data, Layout(content: content)))
                .Single().Rows.Last().Cells[1].Text;

        Assert.That(DoneBy(ControlReportContent.ImageAppendix | ControlReportContent.CommentsAndReminders),
            Is.EqualTo("AH B3 K1"));
        Assert.That(DoneBy(ControlReportContent.CommentsAndReminders), Is.EqualTo("AH K1"));
        Assert.That(DoneBy(ControlReportContent.ImageAppendix), Is.EqualTo("AH B3"));
        Assert.That(DoneBy(ControlReportContent.None), Is.EqualTo("AH"));
    }

    [Test]
    public void Markers_ImageBudgetSpent_NoDanglingB()
    {
        // 51 rounds of 4 images against the 200 image ceiling: the 51st round gets no block, so no B marker either.
        var images = Enumerable.Range(0, 4).Select(i => new ComplianceReportImageModel { FileName = $"{i}_700_x.jpg" }).ToList();
        var rounds = Enumerable.Range(0, 51).Select(i =>
            Round(new DateTime(2026, 1, 5).AddDays(7 * i), image: i + 1) with { Images = images }).ToArray();
        var doc = ComplianceExportDocumentBuilder.BuildControlReport(Data(controls: Control("Kontrol A", rounds)),
            Layout(ControlReportTableLayout.DatesInRows));
        var lastCells = Matrices(doc).Single().Rows.Select(r => r.Cells.Last().Text).ToList();
        Assert.That(doc.Tables.Single(t => t.Title == "Billeder").ImageBlocks, Has.Count.EqualTo(50));
        Assert.That(lastCells[49], Is.EqualTo("AH B50"));
        Assert.That(lastCells[50], Is.EqualTo("AH"));
    }

    [Test]
    public void Matrix_DatesInRows_UdfoertAfOnlyInLastChunk()
    {
        var keys = Enumerable.Range(1, 12).Select(i => new ControlReportRowKey(i, $"F{i}")).ToList();
        var round = new ControlReportRound(1, new DateTime(2026, 1, 5), null, true, "AH",
            keys.ToDictionary(k => k, k => "x"), new HashSet<int>(), new Dictionary<int, int>(), null, null, []);
        var control = new ControlReportControl(1, "G", null, "Kontrol A", keys, [round]);
        var tables = Matrices(ComplianceExportDocumentBuilder.BuildControlReport(Data(controls: control),
            Layout(ControlReportTableLayout.DatesInRows)));
        Assert.That(tables, Has.Count.EqualTo(2));
        Assert.That(tables[0].Columns.Select(c => c.Header), Does.Not.Contain("Udført af"));
        Assert.That(tables[1].Columns.Last().Header, Is.EqualTo("Udført af"));
    }

    [Test]
    public void Dates_DayMonthName_WeekdayDate_Date()
    {
        var d = new DateTime(2027, 1, 1);
        Assert.That(ControlReportDates.Format(d, ControlReportDateFormat.DayMonthName), Is.EqualTo("1. jan"));
        Assert.That(ControlReportDates.Format(d, ControlReportDateFormat.WeekdayDate), Is.EqualTo("fr 01.01"));
        Assert.That(ControlReportDates.Format(d, ControlReportDateFormat.Date), Is.EqualTo("01.01.2027"));
        Assert.That(ControlReportDates.Format(new DateTime(2026, 5, 3), ControlReportDateFormat.DayMonthName),
            Is.EqualTo("3. maj"));
        Assert.That(ControlReportDates.Format(new DateTime(2026, 5, 3), ControlReportDateFormat.WeekdayDate),
            Is.EqualTo("sø 03.05"));
    }

    [Test]
    public void Cells_ValueDeviationFollowUpImageAndNoteRefs()
    {
        var data = Data(controls: Control("Kontrol A",
            Round(new DateTime(2026, 1, 5), deviations: [10], adhoc: new() { [10] = 812 }),
            Round(new DateTime(2026, 1, 12), note: 1, image: 3),
            Round(new DateTime(2026, 1, 19), doneDate: new DateTime(2026, 1, 21)),
            Round(new DateTime(2026, 1, 26), done: false, temp: null)));
        var table = Matrices(ComplianceExportDocumentBuilder.BuildControlReport(data, Layout())).Single();

        Assert.That(table.Rows[0].Cells[1].Text, Is.EqualTo("2,5 °C (!) A812"));
        Assert.That(table.Rows[1].Cells[1].Text, Is.EqualTo("Ja"));
        Assert.That(table.Rows[2].Cells[2].Text, Is.EqualTo("AH B3 K1"));
        Assert.That(table.Rows[2].Cells[3].Text, Is.EqualTo("AH 21.01"));
        Assert.That(table.Rows[2].Cells[4].Text, Is.EqualTo("Ikke udført"));
        Assert.That(table.Rows[0].Cells[4].Text, Is.EqualTo(ComplianceExportCell.EmptyGlyph));
        Assert.That(table.Rows[0].Cells[4].IsEmpty, Is.True);
    }

    [Test]
    public void Content_FlagsOff_SectionsOmitted()
    {
        var data = Data(controls: Control("Kontrol A", Round(new DateTime(2026, 1, 5))))
            with
            {
                NotDone = [new ControlReportNotDone("Kontrol A", "Køkken", new DateTime(2026, 1, 12))],
                Deviations = [new ControlReportDeviation(new DateTime(2026, 1, 5), "Kontrol A", "Temperatur", "t", 1, true)],
                Notes = [new ControlReportNote(1, new DateTime(2026, 1, 5), "Kontrol A", "c", null)]
            };
        var none = ComplianceExportDocumentBuilder.BuildControlReport(data, Layout(content: ControlReportContent.None));
        Assert.That(none.Tables.Select(t => t.Title), Does.Not.Contain("Nøgletal"));
        Assert.That(none.Tables.Select(t => t.Title), Does.Contain("Ikke udført"));
        Assert.That(none.Tables.Select(t => t.Title), Does.Not.Contain("Afvigelser og opfølgninger"));
        Assert.That(none.Tables.Select(t => t.Title), Does.Not.Contain("Kommentarer og påmindelser"));
        Assert.That(Matrices(none).Single().Rows.Select(r => r.Cells[0].Text), Is.EqualTo(new[] { "Udført", "Udført af" }));

        var all = ComplianceExportDocumentBuilder.BuildControlReport(data, Layout());
        var titles = all.Tables.Select(t => t.Title).Where(t => t != "").ToList();
        Assert.That(titles.IndexOf("Nøgletal"), Is.LessThan(titles.IndexOf("Ikke udført")));
        Assert.That(titles.IndexOf("Ikke udført"), Is.LessThan(titles.IndexOf("Hygiejne · Køkken")));
        Assert.That(titles.IndexOf("Hygiejne · Køkken"), Is.LessThan(titles.IndexOf("Afvigelser og opfølgninger")));
        Assert.That(titles.IndexOf("Afvigelser og opfølgninger"),
            Is.LessThan(titles.IndexOf("Kommentarer og påmindelser")));
        var deviation = all.Tables.Single(t => t.Title == "Afvigelser og opfølgninger").Rows.Single();
        Assert.That(RowText(deviation), Is.EqualTo(new[] { "05.01.2026", "Kontrol A", "Temperatur", "t", "A1", "Åben" }));
    }

    [Test]
    public void Notes_And_Images_AreCaptioned()
    {
        var data = Data(controls: Control("Kontrol A", Round(new DateTime(2026, 1, 5), image: 3, note: 1))) with
        {
            Notes = [new ControlReportNote(1, new DateTime(2026, 1, 5), "Kontrol A", "c", new DateTime(2026, 2, 1))]
        };
        var doc = ComplianceExportDocumentBuilder.BuildControlReport(data, Layout());
        var note = doc.Tables.Single(t => t.Title == "Kommentarer og påmindelser").Rows.Single();
        Assert.That(RowText(note), Is.EqualTo(new[] { "K1", "05.01.2026", "Kontrol A", "c", "påmindelse 01.02.2026" }));
        var block = doc.Tables.Single(t => t.Title == "Billeder").ImageBlocks.Single();
        Assert.That(block.Caption, Is.EqualTo("B3 · Kontrol A · 05.01.2026"));
        Assert.That(block.ImageNames, Is.EqualTo(new[] { "1_700_x.jpg" }));
    }

    [Test]
    public void KeyFigures_NothingDue_PercentIsDash()
    {
        var none = ComplianceExportDocumentBuilder.BuildControlReport(
            Data(numbers: new ControlStatusNumbers { Due = 0, Percent = null }), Layout());
        var rows = none.Tables.Single(t => t.Title == "Nøgletal").Rows;
        Assert.That(rows.Select(r => r.Cells[0].Text),
            Is.EqualTo(new[] { "Udført", "Udført %", "Ikke udført", "Åbne opfølgninger", "Kontrolpunkter" }));
        Assert.That(rows[1].Cells[1].Text, Is.EqualTo("–"));

        var some = ComplianceExportDocumentBuilder.BuildControlReport(
            Data(numbers: new ControlStatusNumbers { Done = 1, Due = 8, Percent = 13 }), Layout());
        var someRows = some.Tables.Single(t => t.Title == "Nøgletal").Rows;
        Assert.That(someRows[0].Cells[1].Text, Is.EqualTo("1/8"));
        Assert.That(someRows[1].Cells[1].Text, Is.EqualTo("13 %"));
    }

    [Test]
    public void Orientation_MappedExplicitly()
    {
        ComplianceExportOrientation Map(ControlReportOrientation o) =>
            ComplianceExportDocumentBuilder.BuildControlReport(Data(), Layout(orientation: o)).Orientation;
        Assert.That(Map(ControlReportOrientation.Portrait), Is.EqualTo(ComplianceExportOrientation.Portrait));
        Assert.That(Map(ControlReportOrientation.Landscape), Is.EqualTo(ComplianceExportOrientation.Landscape));
        Assert.Throws<ArgumentOutOfRangeException>(() => Map((ControlReportOrientation)0));
    }

    [Test]
    public void Build_PropertyWithoutRounds_SaysIngenRunder()
    {
        var data = Data(numbers: new ControlStatusNumbers(), controls: Control("Kontrol A"));
        var doc = ComplianceExportDocumentBuilder.BuildControlReport(data, Layout());
        var table = Matrices(doc).Single();
        Assert.That(table.Lead, Is.EqualTo("Ingen runder i perioden"));
        Assert.That(table.Columns, Is.Empty);
        Assert.That(doc.Tables.Single(t => t.Title == "Nøgletal").Rows[1].Cells[1].Text, Is.EqualTo("–"));
    }

    [Test]
    public void FileNames_ChrOrName_Sanitised()
    {
        Assert.That(ControlReportFileNames.PdfName("Miljøtilsyn", "Gården", "12345", "2026"),
            Is.EqualTo("Kontrolrapport Miljøtilsyn – CHR 12345 – 2026.pdf"));
        Assert.That(ControlReportFileNames.PdfName("Set", "Gården", null, "2026"),
            Is.EqualTo("Kontrolrapport Set – Gården – 2026.pdf"));
        var name = ControlReportFileNames.PdfName("A/B", "Gården", null, "2026");
        Assert.That(name, Does.Not.Contain("/"));
        Assert.That(ControlReportFileNames.ZipName("Miljøtilsyn", "2026"),
            Is.EqualTo("Kontrolrapporter Miljøtilsyn – 2026.zip"));
        Assert.That(ControlReportFileNames.ArchiveName("Miljøtilsyn", "Gården", "12345", 2026),
            Is.EqualTo("Kontrolrapport Miljøtilsyn – CHR 12345 – 2026"));
        Assert.That(ControlReportFileNames.PeriodText(ControlReportPeriodKind.YearToDate,
            new DateTime(2026, 1, 1), new DateTime(2026, 5, 31)), Is.EqualTo("2026"));
        Assert.That(ControlReportFileNames.PeriodText(ControlReportPeriodKind.CalendarYear,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31)), Is.EqualTo("2026"));
        Assert.That(ControlReportFileNames.PeriodText(ControlReportPeriodKind.Free,
            new DateTime(2026, 3, 1), new DateTime(2026, 5, 31)), Is.EqualTo("01.03.2026-31.05.2026"));
    }

    [Test]
    public void Model_HasNoRegistrarField()
    {
        var types = typeof(ControlReportData).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(ControlReportData).Namespace && t.Name.StartsWith("ControlReport"))
            .ToList();
        Assert.That(types, Is.Not.Empty);
        var offending = types.SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(p => p.Name.StartsWith("Registered") || p.Name.EndsWith("ByName"))
            .Select(p => p.Name).ToList();
        Assert.That(offending, Is.Empty);
    }
}
