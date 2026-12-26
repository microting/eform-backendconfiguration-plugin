#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers.Import;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ComplianceTemplates;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

/// <summary>One worker row of the file: its spreadsheet row number and its trimmed cells by column.</summary>
internal sealed record WorkerImportFileRow(int RowNumber, IReadOnlyDictionary<WorkerImportColumn, string> Cells)
{
    public string this[WorkerImportColumn column] => Cells.GetValueOrDefault(column) ?? "";
}

/// <summary>
/// "Importér medarbejdere" (N6): reads a CSV (UTF-8, ";" or ",") or XLSX file into rows of trimmed cells, matched by
/// the headers of row 1 (order and case do not matter, unknown columns are ignored). Pure; refusals are
/// <see cref="ComplianceRequestException"/> with the import's file keys.
/// </summary>
internal static class WorkerImportParser
{
    public const int MaxRows = 200;
    public const long MaxBytes = 2 * 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static List<WorkerImportFileRow> Parse(string? fileName, byte[] content)
    {
        if (content.Length > MaxBytes)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileTooLarge);
        }

        var extension = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        var table = extension switch
        {
            ".csv" => ReadCsv(content),
            ".xlsx" => ReadXlsx(content),
            _ => throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable)
        };
        return Rows(table);
    }

    /// <summary>Row 1 is the header; empty rows are skipped; the required columns must be there.</summary>
    private static List<WorkerImportFileRow> Rows(List<List<Cell>> table)
    {
        if (table.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
        }

        var columns = new Dictionary<int, WorkerImportColumn>();
        var header = table[0];
        for (var i = 0; i < header.Count; i++)
        {
            if (WorkerImportColumns.FromHeader(header[i].Text) is { } column && !columns.ContainsValue(column))
            {
                columns[i] = column;
            }
        }

        var missing = WorkerImportColumns.Required.Where(x => !columns.ContainsValue(x)).ToList();
        if (missing.Count > 0)
        {
            throw new WorkerImportMissingColumnsException(missing.Select(WorkerImportColumns.Header).ToList());
        }

        var rows = new List<WorkerImportFileRow>();
        for (var r = 1; r < table.Count; r++)
        {
            var cells = new Dictionary<WorkerImportColumn, string>();
            foreach (var (index, column) in columns)
            {
                if (index >= table[r].Count)
                {
                    continue;
                }

                var cell = table[r][index];
                cells[column] = column == WorkerImportColumn.HireDate && cell.DateSerial is { } serial
                    ? DateText(serial)
                    : cell.Text.Trim();
            }

            if (cells.Values.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            if (rows.Count == MaxRows)
            {
                throw ComplianceRequestException.BadRequest(WorkerImportErrors.TooManyRows);
            }

            rows.Add(new WorkerImportFileRow(r + 1, cells));
        }

        return rows;
    }

    /// <summary>An Excel date serial as the file's own text form, dd-mm-yyyy; a serial out of range stays a number.</summary>
    private static string DateText(double serial)
    {
        try
        {
            return DateTime.FromOADate(serial).ToString("dd-MM-yyyy", CultureInfo.InvariantCulture);
        }
        catch (ArgumentException)
        {
            return serial.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>A cell's text, and for a number cell its value (a date cell in Excel is a number).</summary>
    private sealed record Cell(string Text, double? DateSerial = null);

    private static List<List<Cell>> ReadCsv(byte[] content)
    {
        string text;
        try
        {
            text = StrictUtf8.GetString(content);
        }
        catch (DecoderFallbackException)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
        }

        if (text.Length > 0 && text[0] == '﻿')
        {
            text = text[1..];
        }

        var separator = Separator(text);
        var rows = new List<List<Cell>>();
        var row = new List<Cell>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else if (c == '"')
                {
                    quoted = false;
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"' && field.Length == 0)
            {
                quoted = true;
            }
            else if (c == separator)
            {
                row.Add(new Cell(field.ToString()));
                field.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(new Cell(field.ToString()));
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(new Cell(field.ToString()));
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>";" or ",", whichever occurs more often in row 1 outside quotes (";" on a tie: Danish Excel).</summary>
    private static char Separator(string text)
    {
        int semicolons = 0, commas = 0;
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is '\r' or '\n')
            {
                break;
            }
            else if (!quoted && c == ';')
            {
                semicolons++;
            }
            else if (!quoted && c == ',')
            {
                commas++;
            }
        }

        return commas > semicolons ? ',' : ';';
    }

    private static List<List<Cell>> ReadXlsx(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content);
            using var document = SpreadsheetDocument.Open(stream, false);
            var workbook = document.WorkbookPart ?? throw new InvalidDataException();
            var sheet = workbook.Workbook?.Sheets?.Elements<Sheet>().FirstOrDefault() ?? throw new InvalidDataException();
            var worksheet = (WorksheetPart)workbook.GetPartById(sheet.Id?.Value ?? throw new InvalidDataException());
            var shared = workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
                .Select(x => x.InnerText).ToList() ?? [];
            var rows = new List<List<Cell>>();
            var rowIndex = 0;
            foreach (var row in (worksheet.Worksheet ?? throw new InvalidDataException()).Descendants<Row>())
            {
                // Rows the sheet leaves out are empty rows: keep the spreadsheet's row numbers.
                var index = (int)(row.RowIndex?.Value ?? (uint)(rowIndex + 1));
                while (rows.Count < index - 1)
                {
                    rows.Add([]);
                }

                rowIndex = index;
                var cells = new List<Cell>();
                foreach (var cell in row.Elements<DocumentFormat.OpenXml.Spreadsheet.Cell>())
                {
                    var column = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : cells.Count;
                    while (cells.Count < column)
                    {
                        cells.Add(new Cell(""));
                    }

                    cells.Add(ReadCell(cell, shared));
                }

                rows.Add(cells);
            }

            return rows;
        }
        catch (Exception e) when (e is OpenXmlPackageException or InvalidDataException or FileFormatException
                                      or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
        }
    }

    private static Cell ReadCell(DocumentFormat.OpenXml.Spreadsheet.Cell cell, List<string> shared)
    {
        if (cell.DataType?.Value == CellValues.InlineString)
        {
            return new Cell(cell.InlineString?.InnerText ?? "");
        }

        var value = cell.CellValue?.Text ?? "";
        if (cell.DataType?.Value == CellValues.SharedString)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 0
                                                                                                      && i < shared.Count
                ? new Cell(shared[i])
                : new Cell("");
        }

        if (cell.DataType?.Value == CellValues.Boolean)
        {
            return new Cell(value == "1" ? "Ja" : "Nej");
        }

        var isNumber = cell.DataType == null || cell.DataType.Value == CellValues.Number;
        return isNumber && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? new Cell(number.ToString(CultureInfo.InvariantCulture), number)
            : new Cell(value);
    }

    /// <summary>"C7" → 2.</summary>
    private static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var c in reference.TakeWhile(char.IsAsciiLetter))
        {
            index = index * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
        }

        return Math.Max(index - 1, 0);
    }
}

/// <summary>"Filen mangler kolonnen ‹navne› i række 1." carries the names, so it is its own refusal.</summary>
internal sealed class WorkerImportMissingColumnsException(IReadOnlyList<string> headers)
    : Exception(string.Join(", ", headers))
{
    public IReadOnlyList<string> Headers { get; } = headers;
}
