#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;
using BackendConfiguration.Pn.Services.ComplianceReports;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;

/// <summary>
/// The logbook report (L5): "Logbog · navn · udfyldes ved behov" for one property (CHR). Its key figures are entries,
/// entries with a deviation and open follow-ups (a logbook has no due rounds, so no "Udført %"). Then one row per entry
/// with its answers, the deviations and follow-ups, the comments and the photo appendix, as the control report has them.
/// Pure, as <see cref="BuildControlReport"/>.
/// </summary>
public static partial class ComplianceExportDocumentBuilder
{
    public static ComplianceExportDocument BuildLogbookReport(LogbookReportData data, ControlReportLayout layout)
    {
        var orientation = layout.Orientation switch
        {
            ControlReportOrientation.Portrait => ComplianceExportOrientation.Portrait,
            ControlReportOrientation.Landscape => ComplianceExportOrientation.Landscape,
            _ => throw new ArgumentOutOfRangeException(nameof(layout), layout.Orientation, "Unknown orientation")
        };

        var period = $"{ControlReportDates.Full(data.From)} – {ControlReportDates.Full(data.To)}";
        var title = LogbookReportTexts.Title(data.LogbookName);
        var who = string.IsNullOrWhiteSpace(data.Chr) ? data.PropertyName : $"{ControlReportTexts.Chr} {data.Chr}";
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
        if (content.HasFlag(ControlReportContent.KeyFigures)) document.Tables.Add(LogbookKeyFiguresTable(data));

        var imaged = new HashSet<int>();
        var images = content.HasFlag(ControlReportContent.ImageAppendix)
            ? LogbookImagesTable(data, document, imaged)
            : null;
        document.Tables.AddRange(LogbookEntryTables(data, layout, orientation == ComplianceExportOrientation.Portrait,
            imaged, content.HasFlag(ControlReportContent.CommentsAndReminders)));

        if (content.HasFlag(ControlReportContent.Deviations) && data.Deviations.Count > 0)
            document.Tables.Add(LogbookDeviationsTable(data, layout));
        if (content.HasFlag(ControlReportContent.CommentsAndReminders) && data.Notes.Count > 0)
            document.Tables.Add(LogbookNotesTable(data, layout));
        if (images != null) document.Tables.Add(images);

        return document;
    }

    private static ComplianceExportTable LogbookKeyFiguresTable(LogbookReportData data)
    {
        var table = new ComplianceExportTable
        {
            Title = ControlReportTexts.KeyFigures,
            RepeatHeaderRow = true,
            Columns = [Column(ControlReportTexts.KeyFigure), Column(ControlReportTexts.Value)]
        };
        (string Label, int Value)[] rows =
        [
            (LogbookReportTexts.Entries, data.KeyFigures.Entries),
            (LogbookReportTexts.WithDeviation, data.KeyFigures.WithDeviation),
            (ControlReportTexts.OpenFollowUps, data.KeyFigures.OpenFollowUps)
        ];
        foreach (var (label, value) in rows)
            table.Rows.Add(new ComplianceExportRow { Cells = [Text(label), ComplianceExportCell.FromNumber(value)] });
        return table;
    }

    /// <summary>
    /// One row per entry: Nr., Dato kl., the answers and Oprettet af (with its B and K markers). The answer columns
    /// are split into chunks as a dates-in-rows control matrix is; without "Delkontroller" there are none.
    /// </summary>
    private static List<ComplianceExportTable> LogbookEntryTables(LogbookReportData data, ControlReportLayout layout,
        bool portrait, HashSet<int> imaged, bool showNotes)
    {
        if (data.Entries.Count == 0)
            return [new ComplianceExportTable { Title = LogbookReportTexts.Entries, Lead = LogbookReportTexts.NoEntries }];

        var fields = layout.Content.HasFlag(ControlReportContent.SubControls) ? data.Fields : [];
        var chunks = fields.Count == 0
            ? [Array.Empty<ControlReportRowKey>()]
            : fields.Chunk(portrait ? PortraitRowKeys : LandscapeRowKeys).ToList();
        var tables = new List<ComplianceExportTable>();
        for (var i = 0; i < chunks.Count; i++)
        {
            var last = i == chunks.Count - 1;
            var table = new ComplianceExportTable
            {
                Title = i == 0 ? LogbookReportTexts.Entries : $"{LogbookReportTexts.Entries} ({ControlReportTexts.Continued})",
                RepeatHeaderRow = true,
                KeepFirstColumnWordsWhole = true
            };
            table.Columns.Add(Column(ControlReportTexts.Number));
            table.Columns.Add(Column(LogbookReportTexts.DateAndTime));
            foreach (var key in chunks[i]) table.Columns.Add(Column(key.Label));
            if (last) table.Columns.Add(Column(LogbookReportTexts.CreatedBy));
            foreach (var entry in data.Entries)
            {
                var cells = new List<ComplianceExportCell>
                {
                    Text(entry.EntryId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                    Text(LogbookReportTexts.When(entry.SubmittedAt, layout.DateFormat))
                };
                cells.AddRange(chunks[i].Select(key => LogbookValueCell(entry, key.FieldId)));
                if (last) cells.Add(LogbookCreatedByCell(entry, imaged.Contains(entry.EntryId), showNotes));
                table.Rows.Add(new ComplianceExportRow { Cells = cells });
            }

            tables.Add(table);
        }

        return tables;
    }

    /// <summary>The answer with its markers, as a control round's: " (!)" deviation, " A&lt;id&gt;" follow-up.</summary>
    private static ComplianceExportCell LogbookValueCell(LogbookReportEntry entry, int fieldId)
    {
        var text = entry.Cells.GetValueOrDefault(fieldId) ?? string.Empty;
        if (entry.DeviationFieldIds.Contains(fieldId)) text += $" {ControlReportTexts.DeviationMark}";
        if (entry.AdhocTaskIdByFieldId.TryGetValue(fieldId, out var task)) text += $" A{task}";
        text = text.Trim();
        return text.Length == 0 ? new ComplianceExportCell() : Text(text);
    }

    private static ComplianceExportCell LogbookCreatedByCell(LogbookReportEntry entry, bool showImage, bool showNote)
    {
        var text = entry.Initials?.Trim() ?? string.Empty;
        if (showImage && entry.ImageNo is { } image) text += $" B{image}";
        if (showNote && entry.NoteNo is { } note) text += $" K{note}";
        return Text(text.Trim());
    }

    private static ComplianceExportTable LogbookDeviationsTable(LogbookReportData data, ControlReportLayout layout)
    {
        var table = new ComplianceExportTable
        {
            Title = ControlReportTexts.Deviations,
            RepeatHeaderRow = true,
            Columns =
            [
                Column(LogbookReportTexts.DateAndTime), Column(ControlReportTexts.Field), Column(ControlReportTexts.Text),
                Column(ControlReportTexts.FollowUp), Column(ControlReportTexts.Status)
            ]
        };
        foreach (var d in data.Deviations)
            table.Rows.Add(new ComplianceExportRow
            {
                Cells =
                [
                    Text(LogbookReportTexts.When(d.Date, layout.DateFormat)), Text(d.FieldLabel), Text(d.Text),
                    Text(d.AdhocTaskId.HasValue ? $"A{d.AdhocTaskId.Value}" : null),
                    Text(d.Open ? ControlReportTexts.Open : ControlReportTexts.Closed)
                ]
            });
        return table;
    }

    private static ComplianceExportTable LogbookNotesTable(LogbookReportData data, ControlReportLayout layout)
    {
        var table = new ComplianceExportTable
        {
            Title = LogbookReportTexts.Comments,
            RepeatHeaderRow = true,
            Columns =
            [
                Column(ControlReportTexts.Number), Column(LogbookReportTexts.DateAndTime), Column(ControlReportTexts.Comment)
            ]
        };
        foreach (var note in data.Notes)
            table.Rows.Add(new ComplianceExportRow
            {
                Cells = [Text($"K{note.No}"), Text(LogbookReportTexts.When(note.Date, layout.DateFormat)), Text(note.Comment)]
            });
        return table;
    }

    /// <summary>One captioned block per entry with photos, within the document-wide image budget.</summary>
    private static ComplianceExportTable? LogbookImagesTable(LogbookReportData data, ComplianceExportDocument document,
        HashSet<int> imaged)
    {
        var table = new ComplianceExportTable { Title = ControlReportTexts.Images, AppendixLabel = ControlReportTexts.Images };
        foreach (var entry in data.Entries)
        {
            if (entry.ImageNo is not { } no) continue;
            var usable = entry.Images.Where(i => !string.IsNullOrWhiteSpace(i.FileName)).ToList();
            var allowed = ReserveAppendixImages(document, usable.Count);
            if (allowed == 0) continue;

            var block = new ComplianceExportImageBlock
            {
                Caption = $"B{no} · {ControlReportTexts.Number} {entry.EntryId} · {ControlReportDates.Full(entry.SubmittedAt)}",
                TotalImages = usable.Count
            };
            foreach (var image in usable.Take(allowed))
            {
                block.ImageNames.Add(image.FileName);
                block.GeoLinks.Add(image.GeoLink);
            }

            table.ImageBlocks.Add(block);
            imaged.Add(entry.EntryId);
        }

        return table.ImageBlocks.Count == 0 ? null : table;
    }
}
