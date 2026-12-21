#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceReports;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;

/// <summary>
/// The control report (CHR report): one <see cref="ControlReportData"/> and one layout in, one document out. Pure: no
/// database, no clock, no localization lookup, and no person text beyond the initials the data carries.
/// </summary>
public static partial class ComplianceExportDocumentBuilder
{
    // A year of weekly rounds must stay readable on the page, so wide matrices are split into chunks.
    private const int PortraitDates = 8, LandscapeDates = 14, PortraitRowKeys = 5, LandscapeRowKeys = 9;

    public static ComplianceExportDocument BuildControlReport(ControlReportData data, ControlReportLayout layout)
    {
        // Mapped by name, never by number: the two enums number their members differently.
        var orientation = layout.Orientation switch
        {
            ControlReportOrientation.Portrait => ComplianceExportOrientation.Portrait,
            ControlReportOrientation.Landscape => ComplianceExportOrientation.Landscape,
            _ => throw new ArgumentOutOfRangeException(nameof(layout), layout.Orientation, "Unknown orientation")
        };
        var portrait = orientation == ComplianceExportOrientation.Portrait;

        var period = $"{ControlReportDates.Full(data.From)} – {ControlReportDates.Full(data.To)}";
        var title = ControlReportTexts.Title(data.SetName);
        var who = string.IsNullOrWhiteSpace(data.Chr)
            ? data.PropertyName
            : $"{ControlReportTexts.Chr} {data.Chr}";
        if (!string.IsNullOrWhiteSpace(data.Address)) who += $" · {data.Address}";

        var document = new ComplianceExportDocument
        {
            Title = title,
            Period = period,
            PropertyLabel = data.PropertyName,
            Orientation = orientation,
            HeaderLines = [title, who, $"{ControlReportTexts.Period}: {period}"]
        };

        var content = layout.Content;
        if (content.HasFlag(ControlReportContent.KeyFigures)) document.Tables.Add(KeyFiguresTable(data));
        if (data.NotDone.Count > 0) document.Tables.Add(NotDoneTable(data, layout));

        var useSubControls = content.HasFlag(ControlReportContent.SubControls);
        // Decided before the matrices, so a B marker is printed only for a round whose image block really exists.
        ComplianceExportTable? images = null;
        var imaged = new HashSet<ControlReportRound>(ReferenceEqualityComparer.Instance);
        if (content.HasFlag(ControlReportContent.ImageAppendix)) images = ImagesTable(data, document, imaged);
        var showNotes = content.HasFlag(ControlReportContent.CommentsAndReminders);
        foreach (var group in data.Controls.GroupBy(c => (c.GroupName, c.AreaName)))
        {
            var heading = string.IsNullOrWhiteSpace(group.Key.AreaName)
                ? group.Key.GroupName
                : $"{group.Key.GroupName} · {group.Key.AreaName}";
            var groupTables = group
                .SelectMany(control => ControlTables(control, layout, useSubControls, portrait, imaged, showNotes))
                .ToList();
            if (groupTables.Count > 0) groupTables[0].Title = heading;
            document.Tables.AddRange(groupTables);
        }

        if (content.HasFlag(ControlReportContent.Deviations) && data.Deviations.Count > 0)
            document.Tables.Add(DeviationsTable(data, layout));
        if (content.HasFlag(ControlReportContent.CommentsAndReminders) && data.Notes.Count > 0)
            document.Tables.Add(NotesTable(data, layout));
        if (images != null) document.Tables.Add(images);

        return document;
    }

    private static ComplianceExportColumn Column(string header) => new() { Header = header };

    private static ComplianceExportCell Text(string? value) => ComplianceExportCell.FromText(value ?? string.Empty);

    private static ComplianceExportTable KeyFiguresTable(ControlReportData data)
    {
        var n = data.KeyFigures;
        var table = new ComplianceExportTable
        {
            Title = ControlReportTexts.KeyFigures,
            RepeatHeaderRow = true,
            Columns = [Column(ControlReportTexts.KeyFigure), Column(ControlReportTexts.Value)]
        };
        // Percent is null while nothing has fallen due: the empty glyph, never "0 %".
        var percent = n.Percent.HasValue
            ? Text($"{n.Percent.Value.ToString(CultureInfo.InvariantCulture)} %")
            : new ComplianceExportCell();
        (string Label, ComplianceExportCell Value)[] rows =
        [
            (ControlReportTexts.DoneOfDue,
                Text($"{n.Done.ToString(CultureInfo.InvariantCulture)}/{n.Due.ToString(CultureInfo.InvariantCulture)}")),
            (ControlReportTexts.DonePercent, percent),
            (ControlReportTexts.NotDone, ComplianceExportCell.FromNumber(n.NotDone)),
            (ControlReportTexts.OpenFollowUps, ComplianceExportCell.FromNumber(n.OpenFollowUps)),
            (ControlReportTexts.ControlPoints, ComplianceExportCell.FromNumber(n.ControlPoints))
        ];
        foreach (var (label, value) in rows)
            table.Rows.Add(new ComplianceExportRow { Cells = [Text(label), value] });
        return table;
    }

    private static ComplianceExportTable NotDoneTable(ControlReportData data, ControlReportLayout layout)
    {
        var table = new ComplianceExportTable
        {
            Title = ControlReportTexts.NotDone,
            RepeatHeaderRow = true,
            Columns = [Column(ControlReportTexts.Date), Column(ControlReportTexts.Control), Column(ControlReportTexts.Area)]
        };
        foreach (var item in data.NotDone)
            table.Rows.Add(new ComplianceExportRow
            {
                Cells = [Text(ControlReportDates.Format(item.Date, layout.DateFormat)), Text(item.ControlName), Text(item.AreaName)]
            });
        return table;
    }

    private static ComplianceExportTable DeviationsTable(ControlReportData data, ControlReportLayout layout)
    {
        var table = new ComplianceExportTable
        {
            Title = ControlReportTexts.Deviations,
            RepeatHeaderRow = true,
            Columns =
            [
                Column(ControlReportTexts.Date), Column(ControlReportTexts.Control), Column(ControlReportTexts.Field),
                Column(ControlReportTexts.Text), Column(ControlReportTexts.FollowUp), Column(ControlReportTexts.Status)
            ]
        };
        foreach (var d in data.Deviations)
            table.Rows.Add(new ComplianceExportRow
            {
                Cells =
                [
                    Text(ControlReportDates.Format(d.Date, layout.DateFormat)), Text(d.ControlName), Text(d.FieldLabel),
                    Text(d.Text), Text(d.AdhocTaskId.HasValue ? $"A{d.AdhocTaskId.Value}" : null),
                    Text(d.Open ? ControlReportTexts.Open : ControlReportTexts.Closed)
                ]
            });
        return table;
    }

    private static ComplianceExportTable NotesTable(ControlReportData data, ControlReportLayout layout)
    {
        var table = new ComplianceExportTable
        {
            Title = ControlReportTexts.Notes,
            RepeatHeaderRow = true,
            Columns =
            [
                Column(ControlReportTexts.Number), Column(ControlReportTexts.Date), Column(ControlReportTexts.Control),
                Column(ControlReportTexts.Comment), Column(ControlReportTexts.Reminder)
            ]
        };
        foreach (var note in data.Notes)
            table.Rows.Add(new ComplianceExportRow
            {
                Cells =
                [
                    Text($"K{note.No}"), Text(ControlReportDates.Format(note.Date, layout.DateFormat)),
                    Text(note.ControlName), Text(note.Comment),
                    Text(note.RemindOn.HasValue
                        ? $"{ControlReportTexts.ReminderOn} {ControlReportDates.Full(note.RemindOn.Value)}"
                        : null)
                ]
            });
        return table;
    }

    /// <summary>
    /// One captioned block per round with images. Images are reserved against the same document-wide budget the other
    /// reports use, so the appendix can never outgrow what the writers embed.
    /// </summary>
    private static ComplianceExportTable? ImagesTable(ControlReportData data, ComplianceExportDocument document,
        HashSet<ControlReportRound> imaged)
    {
        var table = new ComplianceExportTable { Title = ControlReportTexts.Images, AppendixLabel = ControlReportTexts.Images };
        foreach (var control in data.Controls)
        foreach (var round in control.Rounds)
        {
            if (round.ImageNo is not { } no) continue;
            var usable = round.Images.Where(i => !string.IsNullOrWhiteSpace(i.FileName)).ToList();
            var allowed = ReserveAppendixImages(document, usable.Count);
            if (allowed == 0) continue;

            var block = new ComplianceExportImageBlock
            {
                Caption = $"B{no} · {control.Name} · {ControlReportDates.Full(round.Date)}",
                TotalImages = usable.Count
            };
            foreach (var image in usable.Take(allowed))
            {
                block.ImageNames.Add(image.FileName);
                block.GeoLinks.Add(image.GeoLink);
            }

            table.ImageBlocks.Add(block);
            imaged.Add(round);
        }

        return table.ImageBlocks.Count == 0 ? null : table;
    }

    private static List<ComplianceExportTable> ControlTables(
        ControlReportControl control, ControlReportLayout layout, bool useSubControls, bool portrait,
        HashSet<ControlReportRound> imaged, bool showNotes)
    {
        if (control.Rounds.Count == 0)
            return
            [
                new ComplianceExportTable { Subtitle = control.Name, Lead = ControlReportTexts.NoRounds }
            ];

        var rounds = control.Rounds.OrderBy(r => r.Date).ToList();
        var keys = useSubControls && control.Rows.Count > 0
            ? control.Rows.ToList()
            : [new ControlReportRowKey(0, ControlReportTexts.Done)];
        var wholeRow = !(useSubControls && control.Rows.Count > 0);

        var tables = new List<ComplianceExportTable>();
        if (layout.TableLayout == ControlReportTableLayout.DatesInColumns)
        {
            foreach (var chunk in rounds.Chunk(portrait ? PortraitDates : LandscapeDates))
            {
                var table = NewMatrix(control, tables.Count, datesAreColumns: true);
                table.Columns.Add(Column(ControlReportTexts.SubControl));
                foreach (var round in chunk)
                    table.Columns.Add(Column(ControlReportDates.Format(round.Date, layout.DateFormat)));
                foreach (var key in keys)
                    table.Rows.Add(new ComplianceExportRow
                    {
                        Cells = [Text(key.Label), .. chunk.Select(r => ValueCell(r, key, wholeRow))]
                    });
                table.Rows.Add(new ComplianceExportRow
                {
                    Cells = [Text(ControlReportTexts.DoneBy), .. chunk.Select(rd => DoneByCell(rd, imaged.Contains(rd), showNotes))]
                });
                tables.Add(table);
            }
        }
        else
        {
            var keyChunks = keys.Chunk(portrait ? PortraitRowKeys : LandscapeRowKeys).ToList();
            for (var i = 0; i < keyChunks.Count; i++)
            {
                var chunk = keyChunks[i];
                var last = i == keyChunks.Count - 1;
                var table = NewMatrix(control, tables.Count, datesAreColumns: false);
                table.Columns.Add(Column(ControlReportTexts.Date));
                foreach (var key in chunk) table.Columns.Add(Column(key.Label));
                if (last) table.Columns.Add(Column(ControlReportTexts.DoneBy));
                foreach (var round in rounds)
                {
                    var cells = new List<ComplianceExportCell>
                    {
                        Text(ControlReportDates.Format(round.Date, layout.DateFormat))
                    };
                    cells.AddRange(chunk.Select(key => ValueCell(round, key, wholeRow)));
                    if (last) cells.Add(DoneByCell(round, imaged.Contains(round), showNotes));
                    table.Rows.Add(new ComplianceExportRow { Cells = cells });
                }

                tables.Add(table);
            }
        }

        return tables;
    }

    private static ComplianceExportTable NewMatrix(ControlReportControl control, int index, bool datesAreColumns) => new()
    {
        Subtitle = index == 0 ? control.Name : $"{control.Name} ({ControlReportTexts.Continued})",
        // Every chunk is its own table, so each one repeats its header on a page break.
        RepeatHeaderRow = true,
        // With 14 dates beside it an equal share is too narrow for "Delkontrol" and the sub-control labels; with the
        // dates down the rows, the first column holds "03.01.2026".
        KeepFirstColumnWordsWhole = true,
        // Only dates are shrunk onto one line; the label headers of a dates-in-rows matrix keep their size.
        KeepColumnHeadersOnOneLine = datesAreColumns
    };

    /// <summary>
    /// The value with its markers, in order: " (!)" deviation, " A&lt;id&gt;" follow-up. A round not done, or a row
    /// the round has no value for, is the empty glyph. With no sub-controls the single "Udført" row carries a check
    /// mark, and the markers of every deviating field of the round.
    /// </summary>
    private static ComplianceExportCell ValueCell(ControlReportRound round, ControlReportRowKey key, bool wholeRow)
    {
        if (!round.Done) return new ComplianceExportCell();

        if (wholeRow)
        {
            var marks = string.Concat(round.DeviationFieldIds.OrderBy(id => id).Select(id =>
                $" {ControlReportTexts.DeviationMark}" +
                (round.AdhocTaskIdByFieldId.TryGetValue(id, out var task) ? $" A{task}" : string.Empty)));
            return Text(ComplianceExportCell.CheckMarkGlyph + marks);
        }

        if (!round.Cells.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
            return new ComplianceExportCell();

        var text = value;
        if (round.DeviationFieldIds.Contains(key.FieldId)) text += $" {ControlReportTexts.DeviationMark}";
        if (round.AdhocTaskIdByFieldId.TryGetValue(key.FieldId, out var adhoc)) text += $" A{adhoc}";
        return Text(text);
    }

    private static ComplianceExportCell DoneByCell(ControlReportRound round, bool showImage, bool showNote)
    {
        if (!round.Done) return Text(ControlReportTexts.NotDone);

        var text = round.Initials?.Trim() ?? string.Empty;
        if (round.DoneDate is { } done && done.Date != round.Date.Date)
            text += $" {ControlReportDates.Short(done)}";
        if (showImage && round.ImageNo is { } image) text += $" B{image}";
        if (showNote && round.NoteNo is { } note) text += $" K{note}";
        return Text(text.Trim());
    }
}
