#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text;
using BackendConfiguration.Pn.Services.ComplianceTemplates;
using BackendConfiguration.Pn.Services.ComplianceWorkers.Import;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services;

/// <summary>
/// N6: one cell is capped, and all kept cells together are capped, so a shared string used by every cell of a sheet
/// cannot multiply into gigabytes. Pure parser tests, no database.
/// </summary>
[TestFixture]
public class WorkerImportParserCellCapTests
{
    private static readonly string[] Header = ["Fornavn", "Efternavn", "Mobilnummer", "Ansættelsesdato", "Ejendomme"];

    private static string Refusal(Action action) =>
        string.Join(",", Assert.Throws<ComplianceRequestException>(action)!.ErrorKeys);

    private static string ColumnName(int c) => c < 26 ? ((char)('A' + c)).ToString() : ColumnName(c / 26 - 1) + (char)('A' + c % 26);

    private static Cell Text(string reference, string text) => new()
    {
        CellReference = reference, DataType = CellValues.InlineString, InlineString = new InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(text))
    };

    private static Cell Shared(string reference, int index) => new()
    {
        CellReference = reference, DataType = CellValues.SharedString, CellValue = new CellValue(index.ToString())
    };

    /// <summary>A header row, then the given rows; each data row has a name, a mobile number and cells from column F on.</summary>
    private static byte[] Xlsx(string[] sharedStrings, int dataRows, int extraColumns, Func<int, int, Cell> extra)
    {
        var rows = new SheetData();
        var header = new Row { RowIndex = 1 };
        for (var c = 0; c < Header.Length; c++)
        {
            header.Append(Text($"{ColumnName(c)}1", Header[c]));
        }

        rows.Append(header);
        for (var r = 2; r < 2 + dataRows; r++)
        {
            var row = new Row { RowIndex = (uint)r };
            row.Append(Text($"A{r}", "Mette"), Text($"B{r}", "Lund"), Text($"C{r}", "20112233"));
            for (var c = 0; c < extraColumns; c++)
            {
                row.Append(extra(r, 5 + c));
            }

            rows.Append(row);
        }

        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var worksheet = workbook.AddNewPart<WorksheetPart>();
            worksheet.Worksheet = new Worksheet(rows);
            if (sharedStrings.Length > 0)
            {
                var table = workbook.AddNewPart<SharedStringTablePart>();
                table.SharedStringTable = new SharedStringTable(sharedStrings
                    .Select(x => (OpenXmlElement)new SharedStringItem(new DocumentFormat.OpenXml.Spreadsheet.Text(x) { Space = SpaceProcessingModeValues.Preserve })));
            }

            workbook.Workbook.AppendChild(new Sheets(new Sheet
            {
                Id = workbook.GetIdOfPart(worksheet), SheetId = 1, Name = "Medarbejdere"
            }));
        }

        return stream.ToArray();
    }

    [Test]
    public void SharedStringOverTheCapReferencedByManyCellsIsRefused()
    {
        var xlsx = Xlsx([new string('x', 1_000_000)], 200, 300, (r, c) => Shared($"{ColumnName(c)}{r}", 0));

        Assert.That(Refusal(() => WorkerImportParser.Parse("w.xlsx", xlsx)), Is.EqualTo(WorkerImportErrors.FileUnreadable));
    }

    [Test]
    public void SharedStringUnderTheCapButUsedByTooManyCellsHitsTheTotalCap()
    {
        var xlsx = Xlsx([new string('x', WorkerImportParser.MaxCellCharacters)], 200, 3,
            (r, c) => Shared($"{ColumnName(c)}{r}", 0));

        Assert.That(Refusal(() => WorkerImportParser.Parse("w.xlsx", xlsx)), Is.EqualTo(WorkerImportErrors.FileUnreadable));
    }

    [Test]
    public void OversizedSharedStringNoCellReadsIsAccepted()
    {
        var xlsx = Xlsx([new string('x', WorkerImportParser.MaxCellCharacters + 1)], 1, 0, (r, c) => Shared("F2", 0));

        Assert.That(WorkerImportParser.Parse("w.xlsx", xlsx), Has.Count.EqualTo(1));
    }

    [Test]
    public void InlineCellOverTheCapIsRefused()
    {
        var xlsx = Xlsx([], 1, 1, (r, c) => Text($"{ColumnName(c)}{r}", new string('x', WorkerImportParser.MaxCellCharacters + 1)));

        Assert.That(Refusal(() => WorkerImportParser.Parse("w.xlsx", xlsx)), Is.EqualTo(WorkerImportErrors.FileUnreadable));
    }

    [Test]
    public void CellExactlyAtTheCapIsAccepted()
    {
        var text = new string('x', WorkerImportParser.MaxCellCharacters);
        var xlsx = Xlsx([text], 1, 1, (r, c) => Shared($"{ColumnName(c)}{r}", 0));

        var rows = WorkerImportParser.Parse("w.xlsx", xlsx);

        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0][WorkerImportColumn.FirstName], Is.EqualTo("Mette"));
    }

    [Test]
    public void CsvFieldOverTheCapIsRefused()
    {
        var csv = Encoding.UTF8.GetBytes("Fornavn;Efternavn;Mobilnummer;Ansættelsesdato;Ejendomme\r\nMette;" + new string('x', WorkerImportParser.MaxCellCharacters + 1) + ";20112233;01-03-2026;Bakkevej 14\r\n");

        Assert.That(Refusal(() => WorkerImportParser.Parse("w.csv", csv)), Is.EqualTo(WorkerImportErrors.FileUnreadable));
    }

    [Test]
    public void CsvFieldExactlyAtTheCapIsAccepted()
    {
        var csv = Encoding.UTF8.GetBytes("Fornavn;Efternavn;Mobilnummer;Ansættelsesdato;Ejendomme\r\nMette;" + new string('x', WorkerImportParser.MaxCellCharacters) + ";20112233;01-03-2026;Bakkevej 14\r\n");

        var rows = WorkerImportParser.Parse("w.csv", csv);

        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.That(rows[0][WorkerImportColumn.LastName], Has.Length.EqualTo(WorkerImportParser.MaxCellCharacters));
    }
}
