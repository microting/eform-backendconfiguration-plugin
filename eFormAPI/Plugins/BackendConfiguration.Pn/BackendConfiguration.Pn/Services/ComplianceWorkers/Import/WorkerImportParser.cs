#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers.Import;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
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

    /// <summary>The XLSX file unzipped, all parts together: a 2 MB upload must not grow into gigabytes.</summary>
    internal const long MaxUncompressedBytes = 50L * 1024 * 1024;

    /// <summary>One XML part (sheet, shared strings) at most this many characters.</summary>
    internal const long MaxCharactersInPart = 20_000_000;

    /// <summary>Excel's own limits: 1,048,576 rows and 16,384 columns (index 16,383).</summary>
    internal const int MaxRowNumber = 1_048_576;
    internal const int MaxColumnIndex = 16_383;

    /// <summary>One cell at most this many characters (names, emails, phones and dates are far shorter).</summary>
    internal const int MaxCellCharacters = 4000;

    /// <summary>All kept cells together at most this many characters: a shared string used by many cells must not multiply.</summary>
    internal const int MaxTotalCellCharacters = 2_000_000;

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

    /// <summary>
    /// The file as read: rows by their spreadsheet row number, cells by column index. Gaps are not padded, so a far row
    /// number or column reference costs nothing. Rows after the header with text in a column the import reads are
    /// counted while reading, and reading stops with TooManyRows once there are more than <see cref="MaxRows"/>.
    /// </summary>
    private sealed class Table
    {
        public SortedDictionary<int, Dictionary<int, Cell>> Rows { get; } = new();
        private int dataRows;
        private int totalCharacters;

        /// <summary>The columns of row 1 the import reads; null until row 1 is read (then any column counts).</summary>
        private HashSet<int>? known;

        /// <summary>A row after the header with no text where it would be read is not kept (it would be skipped).</summary>
        public void Add(int rowNumber, Dictionary<int, Cell> cells)
        {
            if (rowNumber < 1 || rowNumber > MaxRowNumber)
            {
                throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
            }

            if (rowNumber == 1)
            {
                known = cells.Where(x => WorkerImportColumns.FromHeader(x.Value.Text) != null).Select(x => x.Key)
                    .ToHashSet();
            }
            else if (!cells.Any(x => (known == null || known.Contains(x.Key))
                                     && !string.IsNullOrWhiteSpace(x.Value.Text)))
            {
                return;
            }

            totalCharacters += cells.Values.Sum(x => x.Text.Length);
            if (totalCharacters > MaxTotalCellCharacters)
            {
                throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
            }

            if (Rows.TryGetValue(rowNumber, out var existing))
            {
                foreach (var (column, cell) in cells)
                {
                    existing[column] = cell;
                }
            }
            else
            {
                Rows[rowNumber] = cells;
                if (rowNumber > 1 && ++dataRows > MaxRows)
                {
                    throw ComplianceRequestException.BadRequest(WorkerImportErrors.TooManyRows);
                }
            }
        }
    }

    /// <summary>Row 1 is the header; empty rows are skipped; the required columns must be there.</summary>
    private static List<WorkerImportFileRow> Rows(Table table)
    {
        if (table.Rows.Count == 0)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
        }

        var columns = new Dictionary<int, WorkerImportColumn>();
        var header = table.Rows.GetValueOrDefault(1) ?? [];
        foreach (var (i, cell) in header.OrderBy(x => x.Key))
        {
            if (WorkerImportColumns.FromHeader(cell.Text) is { } column && !columns.ContainsValue(column))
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
        foreach (var (rowNumber, fileCells) in table.Rows.Where(x => x.Key > 1))
        {
            var cells = new Dictionary<WorkerImportColumn, string>();
            foreach (var (index, column) in columns)
            {
                if (!fileCells.TryGetValue(index, out var cell))
                {
                    continue;
                }

                cells[column] = column == WorkerImportColumn.HireDate && cell.DateSerial is { } serial
                    ? DateText(serial)
                    : cell.Text.Trim();
            }

            if (cells.Values.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            rows.Add(new WorkerImportFileRow(rowNumber, cells));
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

    /// <summary>The text of one cell, refused when longer than <see cref="MaxCellCharacters"/>.</summary>
    private static string Checked(string text) => text.Length > MaxCellCharacters
        ? throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable)
        : text;

    private static Table ReadCsv(byte[] content)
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
        var rows = new Table();
        var line = 0;
        var row = new Dictionary<int, Cell>();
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
                if (row.Count > MaxColumnIndex)
                {
                    throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
                }

                row[row.Count] = new Cell(Checked(field.ToString()));
                field.Clear();
            }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row[row.Count] = new Cell(Checked(field.ToString()));
                field.Clear();
                rows.Add(++line, row);
                row = [];
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row[row.Count] = new Cell(Checked(field.ToString()));
            rows.Add(++line, row);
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

    private static Table ReadXlsx(byte[] content)
    {
        try
        {
            ThrowIfUnzipsTooLarge(content);
            using var stream = new MemoryStream(content);
            using var document = SpreadsheetDocument.Open(stream, false,
                new OpenSettings { MaxCharactersInPart = MaxCharactersInPart });
            var workbook = document.WorkbookPart ?? throw new InvalidDataException();
            var sheet = workbook.Workbook?.Sheets?.Elements<Sheet>().FirstOrDefault() ?? throw new InvalidDataException();
            var worksheet = (WorksheetPart)workbook.GetPartById(sheet.Id?.Value ?? throw new InvalidDataException());
            // Trimmed once here, not per referencing cell.
            var shared = workbook.SharedStringTablePart?.SharedStringTable?.Elements<SharedStringItem>()
                .Select(x => x.InnerText.Trim()).ToList() ?? [];
            var rows = new Table();
            var previous = 0;
            // Streamed: reading stops at the first refusal (a far row, too many rows) without loading the sheet.
            using var reader = new OpenXmlPartReader(worksheet,
                new OpenXmlPartReaderOptions { MaxCharactersInPart = MaxCharactersInPart });
            while (reader.Read())
            {
                if (reader.ElementType != typeof(Row) || !reader.IsStartElement)
                {
                    continue;
                }

                var row = (Row)reader.LoadCurrentElement()!;
                var rowNumber = previous + 1;
                if (row.RowIndex?.Value is { } index)
                {
                    // Compared as uint, before the cast: a RowIndex past int.MaxValue must not wrap.
                    if (index > MaxRowNumber)
                    {
                        throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
                    }

                    rowNumber = (int)index;
                }

                previous = rowNumber;
                var cells = new Dictionary<int, Cell>();
                foreach (var cell in row.Elements<DocumentFormat.OpenXml.Spreadsheet.Cell>())
                {
                    var column = cell.CellReference?.Value is { } reference ? ColumnIndex(reference) : cells.Count;
                    if (column > MaxColumnIndex)
                    {
                        throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
                    }

                    cells[column] = ReadCell(cell, shared);
                }

                rows.Add(rowNumber, cells);
            }

            return rows;
        }
        catch (Exception e) when (e is OpenXmlPackageException or InvalidDataException or FileFormatException
                                      or InvalidOperationException or ArgumentException or KeyNotFoundException
                                      or XmlException or IOException)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
        }
    }

    /// <summary>The ZIP's declared sizes, before anything is unzipped; a part over its size is caught while reading.</summary>
    private static void ThrowIfUnzipsTooLarge(byte[] content)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            total += entry.Length;
            if (total > MaxUncompressedBytes)
            {
                throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileTooLarge);
            }
        }
    }

    private static Cell ReadCell(DocumentFormat.OpenXml.Spreadsheet.Cell cell, List<string> shared)
    {
        if (cell.DataType?.Value == CellValues.InlineString)
        {
            return new Cell(Checked(cell.InlineString?.InnerText ?? ""));
        }

        var value = cell.CellValue?.Text ?? "";
        if (cell.DataType?.Value == CellValues.SharedString)
        {
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) && i >= 0
                                                                                                      && i < shared.Count
                ? new Cell(Checked(shared[i]))
                : new Cell("");
        }

        if (cell.DataType?.Value == CellValues.Boolean)
        {
            return new Cell(value == "1" ? "Ja" : "Nej");
        }

        var isNumber = cell.DataType == null || cell.DataType.Value == CellValues.Number;
        return isNumber && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? new Cell(number.ToString(CultureInfo.InvariantCulture), number)
            : new Cell(Checked(value));
    }

    /// <summary>"C7" → 2. A column past Excel's last (XFD, index 16,383) makes the file unreadable.</summary>
    private static int ColumnIndex(string reference)
    {
        var index = 0;
        foreach (var c in reference.TakeWhile(char.IsAsciiLetter))
        {
            index = index * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
            if (index - 1 > MaxColumnIndex)
            {
                throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
            }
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
