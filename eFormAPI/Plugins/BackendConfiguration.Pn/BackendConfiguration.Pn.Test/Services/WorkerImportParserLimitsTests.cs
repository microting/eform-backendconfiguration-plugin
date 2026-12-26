#nullable enable
using System;
using System.IO;
using System.IO.Compression;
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
/// N6: a crafted file must not exhaust the server's memory. Gaps in row numbers and column references are not padded,
/// numbers past Excel's limits are refused, and a ZIP that unzips past its cap is refused before it is read.
/// </summary>
[TestFixture]
public class WorkerImportParserLimitsTests
{
    private static readonly string[] Header = ["Fornavn", "Efternavn", "Mobilnummer", "Ansættelsesdato", "Ejendomme"];
    private static readonly string[] Data = ["Mette", "Lund", "20112233", "01-03-2026", "Bakkevej 14"];

    private static string Refusal(Action action) =>
        string.Join(",", Assert.Throws<ComplianceRequestException>(action)!.ErrorKeys);

    private static Row InlineRow(uint rowIndex, string[] texts, Func<int, string?>? reference = null)
    {
        var row = new Row { RowIndex = rowIndex };
        for (var c = 0; c < texts.Length; c++)
        {
            row.Append(new Cell
            {
                CellReference = reference?.Invoke(c), DataType = CellValues.InlineString,
                InlineString = new InlineString(new Text(texts[c]))
            });
        }

        return row;
    }

    private static string Column(int c) => ((char)('A' + c)).ToString();

    private static byte[] Xlsx(params Row[] rows)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var worksheet = workbook.AddNewPart<WorksheetPart>();
            worksheet.Worksheet = new Worksheet(new SheetData(rows.Cast<OpenXmlElement>()));
            workbook.Workbook.AppendChild(new Sheets(new Sheet
            {
                Id = workbook.GetIdOfPart(worksheet), SheetId = 1, Name = "Medarbejdere"
            }));
        }

        return stream.ToArray();
    }

    private static byte[] WithHeader(params Row[] rows) =>
        Xlsx([InlineRow(1, Header, c => $"{Column(c)}1"), .. rows]);

    /// <summary>The file's ZIP with one entry's bytes replaced or added.</summary>
    private static byte[] WithEntry(byte[] xlsx, string name, Action<Stream> write)
    {
        using var stream = new MemoryStream();
        stream.Write(xlsx);
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            zip.GetEntry(name)?.Delete();
            using var entry = zip.CreateEntry(name, CompressionLevel.SmallestSize).Open();
            write(entry);
        }

        return stream.ToArray();
    }

    [Test]
    public void FarRowNumberWithinExcel_IsReadAtItsNumber_WithoutPaddingTheGap()
    {
        var rows = WorkerImportParser.Parse("medarbejdere.xlsx",
            WithHeader(InlineRow(1_000_000, Data, c => $"{Column(c)}1000000")));

        Assert.That(rows.Single().RowNumber, Is.EqualTo(1_000_000));
        Assert.That(rows.Single()[WorkerImportColumn.FirstName], Is.EqualTo("Mette"));
    }

    [TestCase(1_048_577u)]
    [TestCase(4_000_000_000u)]
    public void HugeRowIndex_IsUnreadable(uint rowIndex)
    {
        var file = WithHeader(InlineRow(rowIndex, Data));

        Assert.That(Refusal(() => WorkerImportParser.Parse("medarbejdere.xlsx", file)),
            Is.EqualTo(WorkerImportErrors.FileUnreadable));
    }

    [Test]
    public void FarColumnWithinExcel_IsReadWithoutPadding()
    {
        // XFD is Excel's last column (index 16,383); the cell there is an unknown column and ignored.
        var rows = WorkerImportParser.Parse("medarbejdere.xlsx",
            WithHeader(InlineRow(2, [.. Data, "x"], c => c < Data.Length ? $"{Column(c)}2" : "XFD2")));

        Assert.That(rows.Single()[WorkerImportColumn.Properties], Is.EqualTo("Bakkevej 14"));
    }

    [TestCase("XFE2")]
    [TestCase("ZZZZZZZZZZZZZZZZ2")]
    public void HugeColumnReference_IsUnreadable(string reference)
    {
        var file = WithHeader(InlineRow(2, ["Mette"], _ => reference));

        Assert.That(Refusal(() => WorkerImportParser.Parse("medarbejdere.xlsx", file)),
            Is.EqualTo(WorkerImportErrors.FileUnreadable));
    }

    [Test]
    public void TooManyRows_IsRefusedWhileReading_EvenFarApart()
    {
        var data = Enumerable.Range(0, WorkerImportParser.MaxRows + 1)
            .Select(i => InlineRow((uint)(2 + i * 5000), Data)).ToArray();

        Assert.That(Refusal(() => WorkerImportParser.Parse("medarbejdere.xlsx", WithHeader(data))),
            Is.EqualTo(WorkerImportErrors.TooManyRows));
    }

    [Test]
    public void SheetPartUnderTheCharacterCap_WithTheSameRows_Parses()
    {
        var rows = WorkerImportParser.Parse("medarbejdere.xlsx", WithHeader(InlineRow(2, Data, c => $"{Column(c)}2")));

        Assert.That(rows.Single()[WorkerImportColumn.FirstName], Is.EqualTo("Mette"));
    }

    [Test]
    public void RowsWithTextOnlyInIgnoredColumns_DoNotCountTowardsTheCap()
    {
        var data = Enumerable.Range(0, WorkerImportParser.MaxRows + 10)
            .Select(i => InlineRow((uint)(2 + i), ["note"], _ => $"Z{2 + i}"))
            .Append(InlineRow((uint)(WorkerImportParser.MaxRows + 20), Data, c => $"{Column(c)}{WorkerImportParser.MaxRows + 20}"))
            .ToArray();

        Assert.That(WorkerImportParser.Parse("medarbejdere.xlsx", WithHeader(data)), Has.Count.EqualTo(1));
    }

    [Test]
    public void EntryThatUnzipsPastTheCap_IsTooLarge_BeforeItIsRead()
    {
        var file = WithEntry(WithHeader(InlineRow(2, Data)), "xl/padding.bin", entry =>
        {
            var block = new byte[1024 * 1024];
            for (var i = 0; i <= WorkerImportParser.MaxUncompressedBytes / block.Length; i++)
            {
                entry.Write(block);
            }
        });

        Assert.That(file.Length, Is.LessThan(WorkerImportParser.MaxBytes), "a small upload");
        Assert.That(Refusal(() => WorkerImportParser.Parse("medarbejdere.xlsx", file)),
            Is.EqualTo(WorkerImportErrors.FileTooLarge));
    }

    [Test]
    public void SheetPartPastTheCharacterCap_IsUnreadable()
    {
        var xlsx = WithHeader(InlineRow(2, Data));
        string sheetName;
        using (var zip = new ZipArchive(new MemoryStream(xlsx), ZipArchiveMode.Read))
        {
            sheetName = zip.Entries.Single(x => x.FullName.Contains("worksheets/")).FullName;
        }

        // A valid header and worker row, then whitespace: valid XML, under the unzipped cap, over the character cap of
        // one part. Without the cap the file would parse into one worker.
        string Inline(string column, string text) =>
            $"<x:c r=\"{column}\" t=\"inlineStr\"><x:is><x:t>{text}</x:t></x:is></x:c>";
        string XmlRow(int number, string[] texts) =>
            $"<x:row r=\"{number}\">{string.Concat(texts.Select((t, c) => Inline($"{Column(c)}{number}", t)))}</x:row>";
        var file = WithEntry(xlsx, sheetName, entry =>
        {
            using var writer = new StreamWriter(entry, new UTF8Encoding(false));
            writer.Write("<?xml version=\"1.0\" encoding=\"utf-8\"?><x:worksheet " +
                         "xmlns:x=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><x:sheetData>");
            writer.Write(XmlRow(1, Header) + XmlRow(2, Data));
            var spaces = new string(' ', 1024 * 1024);
            for (var i = 0; i <= WorkerImportParser.MaxCharactersInPart / spaces.Length; i++)
            {
                writer.Write(spaces);
            }

            writer.Write("</x:sheetData></x:worksheet>");
        });

        Assert.That(Refusal(() => WorkerImportParser.Parse("medarbejdere.xlsx", file)),
            Is.EqualTo(WorkerImportErrors.FileUnreadable));
    }
}
