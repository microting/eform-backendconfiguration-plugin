#nullable enable
using System;
using System.Collections.Generic;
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

/// <summary>N6 "Importér medarbejdere": the file reader (CSV and XLSX), matched by the headers of row 1.</summary>
[TestFixture]
public class WorkerImportParserTests
{
    private const string Header = "Fornavn;Efternavn;Mobilnummer;Ansættelsesdato;Ejendomme";

    private static byte[] Utf8(string text, bool bom = false) =>
        (bom ? Encoding.UTF8.GetPreamble() : []).Concat(Encoding.UTF8.GetBytes(text)).ToArray();

    private static List<WorkerImportFileRow> Csv(string text, bool bom = false) =>
        WorkerImportParser.Parse("medarbejdere.csv", Utf8(text, bom));

    private static string Refusal(Action action) =>
        string.Join(",", Assert.Throws<ComplianceRequestException>(action)!.ErrorKeys);

    [Test]
    public void Csv_Semicolon_WithBom_ReadsRowsNumberedAsInTheSheet()
    {
        var rows = Csv(Header + "\r\nMette;Lund;20112233;01-03-2026;Bakkevej 14\r\n", bom: true);

        Assert.That(rows, Has.Count.EqualTo(1));
        Assert.Multiple(() =>
        {
            Assert.That(rows[0].RowNumber, Is.EqualTo(2));
            Assert.That(rows[0][WorkerImportColumn.FirstName], Is.EqualTo("Mette"));
            Assert.That(rows[0][WorkerImportColumn.Properties], Is.EqualTo("Bakkevej 14"));
            Assert.That(rows[0][WorkerImportColumn.Email], Is.EqualTo(""), "a column the file does not have is empty");
        });
    }

    [Test]
    public void Csv_Comma_WithQuotes_KeepsSeparatorsAndQuotesInsideAField()
    {
        var rows = Csv("Fornavn,Efternavn,Mobilnummer,Ansættelsesdato,Ejendomme\n" +
                       "\"Ion \"\"Jr\"\"\",Rusu,+40 723 556 677,15-01-2026,\"Skovvej 9, 7200 Grindsted\"\n");

        Assert.That(rows[0][WorkerImportColumn.FirstName], Is.EqualTo("Ion \"Jr\""));
        Assert.That(rows[0][WorkerImportColumn.Properties], Is.EqualTo("Skovvej 9, 7200 Grindsted"));
    }

    [Test]
    public void Csv_HeaderOrderAndCaseDoNotMatter_AndUnknownColumnsAreIgnored()
    {
        var rows = Csv("EJENDOMME;noter;ansættelsesdato;MOBILNUMMER;efternavn;fornavn;48 t periode\n" +
                       "Bakkevej 14;x;01-03-2026;20112233;Lund;Mette;12\n");

        Assert.That(rows[0][WorkerImportColumn.FirstName], Is.EqualTo("Mette"));
        Assert.That(rows[0][WorkerImportColumn.ReferencePeriod], Is.EqualTo("12"));
    }

    [Test]
    public void Csv_EmptyRowsAreSkipped_AndKeepTheirNumbers()
    {
        var rows = Csv(Header + "\n;;;;\n\nMette;Lund;20112233;01-03-2026;Bakkevej 14\n");

        Assert.That(rows.Select(x => x.RowNumber), Is.EqualTo(new[] { 4 }));
    }

    [Test]
    public void Csv_MissingRequiredColumn_NamesIt()
    {
        var e = Assert.Throws<WorkerImportMissingColumnsException>(() => Csv("Fornavn;Efternavn;Mobilnummer\n"));

        Assert.That(e!.Headers, Is.EqualTo(new[] { "Ansættelsesdato", "Ejendomme" }));
    }

    [Test]
    public void Csv_NotUtf8_IsUnreadable() =>
        Assert.That(Refusal(() => WorkerImportParser.Parse("a.csv",
                Encoding.Latin1.GetBytes(Header + "\nSøren;Ø;20112233;01-03-2026;Å\n"))),
            Is.EqualTo(WorkerImportErrors.FileUnreadable));

    [Test]
    public void Csv_MoreThan200Workers_IsRefused()
    {
        var text = Header + "\n" + string.Concat(Enumerable.Range(0, WorkerImportParser.MaxRows + 1)
            .Select(i => $"A;B;{20000000 + i};01-03-2026;P\n"));

        Assert.That(Refusal(() => Csv(text)), Is.EqualTo(WorkerImportErrors.TooManyRows));
        Assert.That(Csv(Header + "\n" + string.Concat(Enumerable.Range(0, WorkerImportParser.MaxRows)
            .Select(i => $"A;B;{20000000 + i};01-03-2026;P\n"))), Has.Count.EqualTo(WorkerImportParser.MaxRows));
    }

    [TestCase("medarbejdere.xls")]
    [TestCase("medarbejdere.txt")]
    [TestCase(null)]
    public void OtherFileTypes_AreUnreadable(string? name) =>
        Assert.That(Refusal(() => WorkerImportParser.Parse(name, Utf8(Header))), Is.EqualTo(WorkerImportErrors.FileUnreadable));

    [Test]
    public void TooLarge_IsRefused() =>
        Assert.That(Refusal(() => WorkerImportParser.Parse("a.csv", new byte[WorkerImportParser.MaxBytes + 1])),
            Is.EqualTo(WorkerImportErrors.FileTooLarge));

    [Test]
    public void Xlsx_BrokenFile_IsUnreadable() =>
        Assert.That(Refusal(() => WorkerImportParser.Parse("a.xlsx", Utf8("not a zip"))),
            Is.EqualTo(WorkerImportErrors.FileUnreadable));

    [Test]
    public void Xlsx_SharedStrings_InlineStrings_ANumberAndADateCell()
    {
        var content = Xlsx(
            ["Fornavn", "Efternavn", "Mobilnummer", "Ansættelsesdato", "Ejendomme"],
            [S("Mette"), I("Lund"), N(20112233), N(new DateTime(2026, 3, 1).ToOADate()), S("Bakkevej 14; Søvej 2")],
            [S("Ion"), S("Rusu"), S("+40 723 556 677"), S("15-01-2026"), S("Bakkevej 14")]);

        var rows = WorkerImportParser.Parse("medarbejdere.xlsx", content);

        Assert.That(rows, Has.Count.EqualTo(2));
        Assert.Multiple(() =>
        {
            Assert.That(rows[0][WorkerImportColumn.LastName], Is.EqualTo("Lund"));
            Assert.That(rows[0][WorkerImportColumn.Phone], Is.EqualTo("20112233"));
            Assert.That(rows[0][WorkerImportColumn.HireDate], Is.EqualTo("01-03-2026"), "an Excel date cell");
            Assert.That(rows[0][WorkerImportColumn.Properties], Is.EqualTo("Bakkevej 14; Søvej 2"));
            Assert.That(rows[1][WorkerImportColumn.HireDate], Is.EqualTo("15-01-2026"), "a text date stays as typed");
            Assert.That(rows[1].RowNumber, Is.EqualTo(3));
        });
    }

    [Test]
    public void Template_Csv_And_Xlsx_ReadBackWithAllTwelveColumns()
    {
        foreach (var format in new[] { "csv", "xlsx" })
        {
            var (content, _, fileName) = ComplianceWorkerImportService.Template(format);
            var rows = WorkerImportParser.Parse(fileName, content);

            Assert.That(rows, Has.Count.EqualTo(2), format);
            Assert.That(rows[0].Cells.Keys, Is.EquivalentTo(Enum.GetValues<WorkerImportColumn>()), format);
            Assert.That(rows[1][WorkerImportColumn.Properties], Does.Contain(";"), format);
        }
    }

    private static (string Kind, string Text) S(string text) => ("s", text);
    private static (string Kind, string Text) I(string text) => ("i", text);
    private static (string Kind, string Text) N(double number) => ("n", number.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>A one-sheet workbook: the header as shared strings, then the rows' cells of the given kinds.</summary>
    private static byte[] Xlsx(string[] header, params (string Kind, string Text)[][] rows)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var sharedPart = workbook.AddNewPart<SharedStringTablePart>();
            var shared = new List<string>();
            int Shared(string text)
            {
                shared.Add(text);
                return shared.Count - 1;
            }

            var sheetData = new SheetData();
            var all = new[] { header.Select(S).ToArray() }.Concat(rows).ToList();
            for (var r = 0; r < all.Count; r++)
            {
                var row = new Row { RowIndex = (uint)(r + 1) };
                for (var c = 0; c < all[r].Length; c++)
                {
                    var (kind, text) = all[r][c];
                    var reference = $"{(char)('A' + c)}{r + 1}";
                    row.Append(kind switch
                    {
                        "s" => new Cell
                        {
                            CellReference = reference, DataType = CellValues.SharedString,
                            CellValue = new CellValue(Shared(text))
                        },
                        "i" => new Cell
                        {
                            CellReference = reference, DataType = CellValues.InlineString,
                            InlineString = new InlineString(new Text(text))
                        },
                        _ => new Cell { CellReference = reference, CellValue = new CellValue(text) }
                    });
                }

                sheetData.Append(row);
            }

            sharedPart.SharedStringTable = new SharedStringTable(shared.Select(x => new SharedStringItem(new Text(x))));
            var sheetPart = workbook.AddNewPart<WorksheetPart>();
            sheetPart.Worksheet = new Worksheet(sheetData);
            workbook.Workbook.AppendChild(new Sheets(new Sheet
            {
                Id = workbook.GetIdOfPart(sheetPart), SheetId = 1, Name = "Medarbejdere"
            }));
            workbook.Workbook.Save();
        }

        return stream.ToArray();
    }
}
