// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Reads back the single-sheet workbooks ChemicalXlsxWriter produces.</summary>
public static class XlsxTestReader
{
    public static (string SheetName, List<List<string>> Rows) Read(byte[] content)
    {
        using var stream = new MemoryStream(content);
        using var document = SpreadsheetDocument.Open(stream, false);
        var (sheet, data) = SheetOf(document);
        return (sheet.Name!.Value!, data.Elements<Row>().Select(r => r.Elements<Cell>().Select(Text).ToList()).ToList());
    }

    /// <summary>"n" for a number cell, "inlineStr" for text.</summary>
    public static string CellType(byte[] content, int row, int column)
    {
        using var stream = new MemoryStream(content);
        using var document = SpreadsheetDocument.Open(stream, false);
        var cell = SheetOf(document).Data.Elements<Row>().ElementAt(row).Elements<Cell>().ElementAt(column);
        return cell.DataType!.InnerText;
    }

    private static (Sheet Sheet, SheetData Data) SheetOf(SpreadsheetDocument document)
    {
        var workbook = document.WorkbookPart!;
        var sheet = workbook.Workbook.Sheets!.Elements<Sheet>().Single();
        var part = (WorksheetPart)workbook.GetPartById(sheet.Id!.Value!);
        return (sheet, part.Worksheet.GetFirstChild<SheetData>()!);
    }

    private static string Text(Cell cell) => cell.InlineString?.InnerText ?? cell.CellValue?.Text ?? string.Empty;
}
