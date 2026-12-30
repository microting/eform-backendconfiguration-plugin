// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalReporting;

using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

/// <summary>
/// Minimal one-sheet .xlsx for the Kemi exports. Text is written as inline
/// strings, never as formulas, so "=HYPERLINK(...)" in a note stays text. decimal
/// and int become number cells; dates arrive pre-formatted as text.
/// </summary>
public static class ChemicalXlsxWriter
{
    private const string ForbiddenSheetCharacters = "[]:*?/\\";

    public static byte[] Write(string sheetName, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object>> rows)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            var sheetData = new SheetData();
            worksheetPart.Worksheet = new Worksheet(sheetData);
            sheetData.Append(ToRow(headers));
            foreach (var row in rows)
            {
                sheetData.Append(ToRow(row));
            }

            workbookPart.Workbook.AppendChild(new Sheets(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart), SheetId = 1, Name = SheetName(sheetName),
            }));
            workbookPart.Workbook.Save();
        }

        return stream.ToArray();
    }

    /// <summary>Excel sheet names: no []:*?/\, not empty, at most 31 characters.</summary>
    public static string SheetName(string name)
    {
        var clean = new string((name ?? string.Empty).Where(c => !ForbiddenSheetCharacters.Contains(c)).ToArray()).Trim();
        if (clean.Length == 0)
        {
            return "Sheet1";
        }

        return clean.Length > 31 ? clean[..31].TrimEnd() : clean;
    }

    private static Row ToRow(IEnumerable<object> values) => new(values.Select(ToCell));

    private static Cell ToCell(object value) => value switch
    {
        decimal number => new Cell { DataType = CellValues.Number, CellValue = new CellValue(number) },
        int number => new Cell { DataType = CellValues.Number, CellValue = new CellValue(number) },
        _ => new Cell
        {
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(Clean(value?.ToString())) { Space = SpaceProcessingModeValues.Preserve }),
        },
    };

    /// <summary>Drops what XML 1.0 cannot carry: control characters, unpaired surrogates, U+FFFE and U+FFFF.</summary>
    private static string Clean(string text)
    {
        var builder = new StringBuilder();
        text ??= string.Empty;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                builder.Append(c).Append(text[++i]);
            }
            else if (c is '\t' or '\n' or '\r' || (!char.IsControl(c) && !char.IsSurrogate(c) && c is not ('\uFFFE' or '\uFFFF')))
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
