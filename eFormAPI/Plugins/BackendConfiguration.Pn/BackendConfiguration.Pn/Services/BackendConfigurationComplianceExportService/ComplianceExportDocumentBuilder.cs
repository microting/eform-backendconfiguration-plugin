using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Services.BackendConfigurationComplianceReportService;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using BackendConfiguration.Pn.Services.TailBite;
using Microting.eForm.Infrastructure.Constants;

namespace BackendConfiguration.Pn.Services.BackendConfigurationComplianceExportService;

/// <summary>
/// Maps each of the three compliance view models onto the format-agnostic
/// <see cref="ComplianceExportDocument"/> (#1169 §2).
///
/// <para>
/// PURE — no database, no clock, no I/O. Every input is a read model that
/// <c>BackendConfigurationComplianceReportService</c> already produced, so nothing
/// here re-queries or re-aggregates: the weighted totals, the null-not-zero
/// compliance percentage and the strictly-before-today overdue count are TAKEN
/// FROM <c>Overview</c>'s output, never recomputed. That is deliberate — #1162
/// ran server-side precisely so the export could render the same numbers as the
/// screen.
/// </para>
///
/// <para>
/// Being pure is also what makes the column sets, the empty-cell marking, the
/// totals-row and done-row marking and the date typing testable without a
/// container.
/// </para>
/// </summary>
public static partial class ComplianceExportDocumentBuilder
{
    /// <summary>
    /// Oversigt (#1169 §2). Three columns — property name, overdue count,
    /// compliance percentage — followed by the weighted totals row appended as the
    /// LAST DATA ROW (the prototype's shape,
    /// <c>compliance-overview.js:222-241</c>), marked
    /// <see cref="ComplianceExportRow.IsTotal"/> so every renderer can set it apart.
    ///
    /// <para>
    /// <c>CompliancePct</c> is <c>null</c> — never 0 — for a property whose work has
    /// not fallen due. It renders as the en dash, not as a red 0 %.
    /// </para>
    ///
    /// <para>
    /// <b>The first column's header is "Virksomhed" (key <c>Company</c>), per the
    /// #1190 mock-up, deliberately reversing the #1164 header wording for the
    /// EXPORT ONLY — the screen's Oversigt table and the page-header line above
    /// this table keep "Ejendom".</b> The <c>Property</c> key itself is untouched
    /// because Detaljer and the page header use it.
    /// </para>
    ///
    /// <para>
    /// The document title is "Compliance oversigt" (key
    /// <c>ComplianceOverviewTitle</c>), not the bare view label "Oversigt" (key
    /// <c>ComplianceOverview</c>). The view label is what <c>BuildFileName</c>
    /// prefixes the download with (<c>Oversigt-…</c>), so it stays as it is.
    /// </para>
    ///
    /// <para>
    /// <c>Compliance %</c> is a TEXT column carrying <c>"{pct}%"</c> (#1190), for
    /// the data rows and the totals row alike, so every renderer prints the sign
    /// — a typed Number cell is decorated by no renderer. The value is still taken
    /// verbatim from the read model; only the suffix is added. <c>Overskredet</c>
    /// stays a Number column.
    /// </para>
    /// </summary>
    public static ComplianceExportDocument BuildOverview(
        ComplianceReportOverviewModel model,
        string period,
        IBackendConfigurationLocalizationService localizationService)
    {
        var document = new ComplianceExportDocument
        {
            Title = localizationService.GetString("ComplianceOverviewTitle"),
            Period = period
        };

        var table = new ComplianceExportTable
        {
            Columns =
            [
                // "Virksomhed" — see the type comment: export-only wording, the
                // screen keeps "Ejendom".
                new ComplianceExportColumn { Header = localizationService.GetString("Company") },
                new ComplianceExportColumn
                {
                    Header = localizationService.GetString("Overdue"),
                    Type = ComplianceExportCellType.Number
                },
                // Text, not Number: the cell carries its own "%" suffix.
                new ComplianceExportColumn { Header = localizationService.GetString("CompliancePercentage") }
            ]
        };

        foreach (var row in model?.Rows ?? [])
        {
            table.Rows.Add(new ComplianceExportRow
            {
                Cells =
                [
                    ComplianceExportCell.FromText(row.PropertyName),
                    ComplianceExportCell.FromNumber(row.Overdue),
                    PercentCell(row.CompliancePct)
                ]
            });
        }

        // The totals row is ALWAYS emitted, including for an empty result: the
        // service guarantees a non-null Totals with all-zero counters and a null
        // percentage, and a reader who sees no "I alt" line cannot tell an empty
        // report from a truncated one.
        var totals = model?.Totals ?? new ComplianceReportOverviewRowModel();
        table.Rows.Add(new ComplianceExportRow
        {
            IsTotal = true,
            Cells =
            [
                ComplianceExportCell.FromText(localizationService.GetString("Total")),
                ComplianceExportCell.FromNumber(totals.Overdue),
                PercentCell(totals.CompliancePct)
            ]
        });

        document.Tables.Add(table);
        return document;
    }

    /// <summary>
    /// The Oversigt percentage as a text cell with the <c>%</c> sign attached
    /// (#1190): <c>25</c> → <c>25%</c>. Invariant formatting — the value is an
    /// integer, but the intent is stated.
    ///
    /// <para>
    /// <c>null</c> — a property whose work has not fallen due — stays the shared
    /// empty cell: the en dash in Word/PDF, a blank field in CSV (#1191's rule,
    /// applied by the CSV writer through <see cref="ComplianceExportCell.IsEmpty"/>),
    /// never <c>0%</c> and never <c>%</c> alone. This builder only emits the
    /// empty cell and does not decide its rendering.
    /// </para>
    /// </summary>
    private static ComplianceExportCell PercentCell(int? pct) =>
        pct.HasValue
            ? ComplianceExportCell.FromText(pct.Value.ToString(CultureInfo.InvariantCulture) + "%")
            : new ComplianceExportCell();

    /// <summary>
    /// Detaljer (#1169 §2, mock-up p8 via #1191): Dato / Ejendom / Kalender / Kl.
    /// / Opgave / Medarbejder / Tags / Status, over the FULL filtered set.
    ///
    /// <para>
    /// The date column is TYPED (<see cref="ComplianceExportCellType.Date"/>), which
    /// is what gives the two renderings from one source: CSV writes ISO
    /// <c>yyyy-MM-dd</c>, while Word/PDF print the cell's
    /// <see cref="ComplianceExportCell.DisplayText"/> — the screen's long weekday
    /// form, <c>Tirsdag 21. juli</c> (#1191, see <see cref="FormatWeekdayDate"/>).
    /// The row model carries <c>TaskDate</c> as a STRING
    /// formatted by <c>Index</c> with the CURRENT culture, so it is parsed back with
    /// <c>yyyy-MM-dd</c> + InvariantCulture; a value that will not parse (possible
    /// only under a non-Gregorian server culture) degrades to a text cell carrying
    /// the original string rather than being dropped — and then has no weekday
    /// text either, because there is no date to derive one from.
    /// </para>
    ///
    /// <para>
    /// <c>Kl.</c> is the RANGE <c>13:00 - 14:00</c> (hyphen-minus with spaces, as
    /// the mock-up; not the en dash used elsewhere), computed from
    /// <c>StartHour</c> + <c>Duration</c> exactly as the screen's
    /// <c>formatComplianceTimeRange</c> does (#1191). An all-day row has no clock
    /// time and gets the empty cell.
    /// </para>
    ///
    /// <para>
    /// The document title is "Compliance" (key <c>ComplianceDetailsTitle</c>),
    /// not the view label "Detaljer" (key <c>ComplianceDetails</c>), which
    /// <c>BuildFileName</c> still prefixes the download with — the same
    /// title-vs-view-label split Oversigt uses. The <c>Tags</c> header reads the
    /// NEW <c>TagsPlain</c> key ("Tags"), not <c>Tags</c> ("Etiketter"): the
    /// export says what the mock-up says, and the <c>Tags</c> key is untouched
    /// because other screens read it.
    /// </para>
    ///
    /// <para>
    /// A completed row is marked <see cref="ComplianceExportRow.IsDone"/> so
    /// Word/PDF can tint it; the <c>Status</c> cell still carries the label, which
    /// is what CSV readers get.
    /// </para>
    ///
    /// <para>
    /// A planned occurrence (#1332, <see cref="ComplianceReportRowModel.IsProjected"/>)
    /// reads "Planlagt" (key <c>Planned</c>), matching its status on screen.
    /// </para>
    /// </summary>
    public static ComplianceExportDocument BuildDetails(
        List<ComplianceReportRowModel> rows,
        string period,
        IBackendConfigurationLocalizationService localizationService)
    {
        var document = new ComplianceExportDocument
        {
            Title = localizationService.GetString("ComplianceDetailsTitle"),
            Period = period
        };

        var table = new ComplianceExportTable
        {
            Columns =
            [
                new ComplianceExportColumn
                {
                    Header = localizationService.GetString("Date"),
                    Type = ComplianceExportCellType.Date
                },
                new ComplianceExportColumn { Header = localizationService.GetString("Property") },
                new ComplianceExportColumn { Header = localizationService.GetString("CalendarBoard") },
                new ComplianceExportColumn { Header = localizationService.GetString("StartTime") },
                new ComplianceExportColumn { Header = localizationService.GetString("Task") },
                new ComplianceExportColumn { Header = localizationService.GetString("Worker") },
                // "Tags", not "Etiketter" — see the method comment.
                new ComplianceExportColumn { Header = localizationService.GetString("TagsPlain") },
                new ComplianceExportColumn { Header = localizationService.GetString("Status") }
            ]
        };

        var doneLabel = localizationService.GetString("Done");
        var notDoneLabel = localizationService.GetString("NotDone");
        var plannedLabel = localizationService.GetString("Planned");

        foreach (var row in rows ?? [])
        {
            var dateCell = DateCellFromIsoString(row.TaskDate);
            if (dateCell.Date.HasValue)
            {
                dateCell.DisplayText = FormatWeekdayDate(dateCell.Date.Value);
            }

            table.Rows.Add(new ComplianceExportRow
            {
                IsDone = row.Completed,
                Cells =
                [
                    dateCell,
                    ComplianceExportCell.FromText(row.PropertyName),
                    ComplianceExportCell.FromText(row.BoardName),
                    // An all-day occurrence has no clock time; the prototype shows
                    // nothing there, which is the empty cell (en dash in Word/PDF,
                    // blank in CSV).
                    row.IsAllDay
                        ? new ComplianceExportCell()
                        : ComplianceExportCell.FromText(FormatTimeRange(row.StartHour, row.Duration)),
                    ComplianceExportCell.FromText(row.Title),
                    ComplianceExportCell.FromText(JoinNames(row.WorkerNames)),
                    ComplianceExportCell.FromText(JoinNames(row.Tags)),
                    ComplianceExportCell.FromText(StatusLabel(row))
                ]
            });
        }

        document.Tables.Add(table);
        return document;

        string StatusLabel(ComplianceReportRowModel row)
        {
            if (row.IsProjected) return plannedLabel;
            return row.Completed ? doneLabel : notDoneLabel;
        }
    }

    /// <summary>
    /// Rapport (#1169 §2, regrouped by #1188, split per template by #1276): ONE
    /// SECTION PER REPORT HEADLINE — the PDF's "Tabel_Rapport" rule ("one table
    /// per Rapportoverskrift, not per tag") — and under it ONE TABLE PER eFORM
    /// TEMPLATE, which is also how <c>ReportEformModel</c>'s old Rapport grouped
    /// (headline → eForm).
    ///
    /// <para>
    /// <b>Reversed decisions.</b> Until #1188 this method produced one table per
    /// tag group per template (#1160 decision 5 / #1167), titled and keyed by the
    /// composite <c>{tag} – {template}</c> label that PR #1178 decided the
    /// <c>Delrapport</c> column would carry ("ONE COMPOSITE column, not two"). All
    /// of that read the prototype's literal <c>Rapportoverskrift</c> heading as a
    /// placeholder. The customer's PDF (pages 4–5, 9–10) shows the actual model:
    /// a small caption of the tags joined <c>" - "</c>, a bold heading that IS
    /// the report headline, and a <c>Delrapport</c> cell carrying the ROW's own
    /// tags — no headline column anywhere. Hence, per section:
    /// <see cref="ComplianceExportTable.Caption"/> = the group's
    /// <c>TagsCaption</c>, <see cref="ComplianceExportTable.Title"/> = the
    /// headline label, and the <c>Delrapport</c> cell = the row's
    /// <c>Tags</c> joined <c>" - "</c> (an untagged row gets the empty cell).
    /// There is deliberately NO "Rapportoverskrift" column (#1188 decision 4: the
    /// mock-up has none; the <c>ReportHeadline</c> localisation key exists for
    /// #1192 should that be revisited).
    /// </para>
    ///
    /// <para>
    /// One table per template, in the service's order, each under its template's
    /// name (<see cref="ComplianceExportTable.Subtitle"/>, see
    /// <see cref="TemplateLabel"/>) with only that template's answer columns
    /// (#1276, see <see cref="ComplianceReportTemplateTableModel"/>). The
    /// section's caption, headline, appendix label and image blocks live on its
    /// FIRST table, so each prints once and the appendix stays one page per
    /// SECTION (#1192).
    /// </para>
    ///
    /// <para>
    /// Fixed columns, then the table's REAL answer columns:
    /// Delrapport / ID / Ejendom / Udført af / Udført dato / Område / Billeder,
    /// then one column per <c>ComplianceReportColumnModel</c> of THAT template,
    /// keyed <c>f{fieldId}</c>. <c>Handlinger</c> is absent (buttons are not data)
    /// and the placeholders <c>Note</c>, <c>Option 1</c> and <c>Option 2</c>
    /// appear nowhere — the answer headers come from the template schemas.
    /// </para>
    ///
    /// <para>
    /// Cells are addressed by <c>ComplianceReportColumnModel.Key</c> against
    /// <c>ComplianceReportCaseModel.Cells</c>. A missing key means UNANSWERED and
    /// renders as the en dash. Because the loop walks the COLUMN list and looks up
    /// by key — rather than zipping a header list against a value list — the
    /// #1160-finding-3 desync cannot occur here. An answer column is TYPED by its
    /// <c>FieldType</c> (#1276, <see cref="AnswerColumnType"/>): a <c>CheckBox</c>
    /// cell becomes <see cref="ComplianceExportCell.Checked"/> and a <c>Date</c>
    /// cell a typed date, and each writer decides what they look like in its
    /// format — the builder never emits a writer's glyph.
    /// </para>
    ///
    /// <para>
    /// <b>Word/PDF vs CSV shape (#1192).</b> <c>Delrapport</c> is marked
    /// <see cref="ComplianceExportColumn.CsvOnly"/>: the PDF table starts at
    /// <c>ID</c> (page 9 — the section caption above the table already says what
    /// <c>Delrapport</c> would), while the flat CSV (page 10) keeps it as its
    /// first column. Every column carries a <see cref="ComplianceExportColumn.Key"/>
    /// so the CSV writer can union the tables' columns: the fixed ones by
    /// localisation key, the answer ones by the service's <c>f{fieldId}</c>.
    /// </para>
    ///
    /// <para>
    /// <c>Billeder</c> is the image COUNT, not the images
    /// (<c>compliance.js:1773-1790</c>) — a <c>Number</c> cell whose Word/PDF text
    /// is the localised <c>{0} billeder</c> (<c>ImagesCount</c>; no emoji, the
    /// container's LibreOffice has no colour-emoji font) and whose CSV value is
    /// the bare count, both as the mock-ups show; a case with no images gets the
    /// EMPTY cell, so the PDF prints the en dash and the CSV a blank. The images
    /// themselves only ever reach the optional Word/PDF appendix: one page per
    /// section, headed by <see cref="ComplianceExportTable.AppendixLabel"/> —
    /// the tags caption (<c>Bilag – Miljøtilsyn - Brand</c>, PDF page 9) or the
    /// headline label when the group has no tags — and under it one block per
    /// case captioned <c>Sag {SdkCaseId} · {Område} · {dd.MM.yyyy}</c>, table by
    /// table in document order.
    /// </para>
    ///
    /// <para>
    /// The appendix is emitted once per <c>SdkCaseId</c>. Since #1188 a case is in
    /// exactly one group (and since #1276 in exactly one table of it), so the
    /// de-duplication is redundant — but it is kept: it is the invariant the
    /// document-wide <see cref="MaxAppendixImages"/> ceiling (the only thing
    /// bounding the Word writer's base64 accumulation) was reasoned about with,
    /// and it costs a hash set.
    /// </para>
    ///
    /// <para>
    /// <b>Halebid (#1517).</b> When <paramref name="tailBite"/> is non-null its
    /// section is appended AFTER the eForm sections by
    /// <see cref="ComplianceExportTailBiteBuilder.Append"/>, sharing the
    /// document-wide appendix budget. Null — the caller sees no Halebid section —
    /// leaves the document exactly as it was without the argument.
    /// <paramref name="namePropertyInPdfLocations"/> is passed through: with no
    /// property in the filter the PDF's Halebid places lead with the property.
    /// </para>
    /// </summary>
    public static ComplianceExportDocument BuildReport(
        List<ComplianceReportHeadlineGroupModel> groups,
        string period,
        bool includeImageAppendix,
        IBackendConfigurationLocalizationService localizationService,
        TailBiteComplianceReport tailBite = null,
        bool namePropertyInPdfLocations = false)
    {
        // No document Title (#1328): the Rapport PDF opens with the first report
        // headline, not a "Rapport" line — the view is already in the file name.
        var document = new ComplianceExportDocument { Period = period };

        var columnsUnavailableLabel = localizationService.GetString("ColumnsUnavailable");
        var caseLabel = localizationService.GetString("Case");

        // De-duplication of the image appendix, and the document-wide image
        // budget. Both are per-DOCUMENT, so they live outside the group loop.
        var casesWithAnAppendixBlock = new HashSet<int>();

        foreach (var group in groups ?? [])
        {
            // #1301: tasks without a report headline are not part of the report.
            // The service (EformColumns) already excludes them; skipping a
            // headline-less group here too keeps the export honest should any
            // other caller hand one in.
            if (!group.HeadlineTagId.HasValue) continue;

            var headlineLabel = HeadlineLabel(group);
            var caption = group.TagsCaption ?? string.Empty;

            // The section's FIRST table carries the caption, the headline and the
            // appendix (label and every block of the section), so each prints once
            // per headline however many eForms the headline holds.
            ComplianceExportTable headingTable = null;

            foreach (var template in group.Templates ?? [])
            {
                var table = new ComplianceExportTable
                {
                    Subtitle = TemplateLabel(template, columnsUnavailableLabel),
                    Columns = FixedReportColumns(localizationService)
                };

                if (headingTable == null)
                {
                    table.Caption = caption;
                    table.Title = headlineLabel;
                    // The appendix page's heading leads with the tags caption (PDF
                    // page 9) and falls back to the headline label, so an untagged
                    // group's blocks are still attributable to their section.
                    table.AppendixLabel = string.IsNullOrEmpty(caption) ? headlineLabel : caption;
                    headingTable = table;
                }

                var answerColumns = template.Columns ?? [];
                foreach (var column in answerColumns)
                {
                    table.Columns.Add(new ComplianceExportColumn
                    {
                        // The service's f{fieldId}: what the CSV writer unions the
                        // tables' answer columns on. Two templates' fields that
                        // share a LABEL keep separate columns; the same field
                        // answered under two headlines shares one.
                        Key = column.Key,
                        Header = string.IsNullOrWhiteSpace(column.Label) ? column.Key : column.Label,
                        Type = AnswerColumnType(column.FieldType)
                    });
                }

                foreach (var caseModel in template.Cases ?? [])
                {
                    table.Rows.Add(ReportRow(caseModel, answerColumns, localizationService));

                    if (!includeImageAppendix) continue;

                    // ONE block per case — see the method comment on why the guard
                    // is kept although a case is now in exactly one table.
                    if (!casesWithAnAppendixBlock.Add(caseModel.SdkCaseId)) continue;

                    var block = BuildImageBlock(caseModel, caseLabel, document);
                    if (block != null) headingTable.ImageBlocks.Add(block);
                }

                document.Tables.Add(table);
            }
        }

        ComplianceExportTailBiteBuilder.Append(
            document, tailBite, includeImageAppendix, localizationService, namePropertyInPdfLocations);

        return document;
    }

    /// <summary>
    /// One Rapport row: the fixed cells, then one typed cell per answer column of
    /// the row's table.
    /// </summary>
    private static ComplianceExportRow ReportRow(
        ComplianceReportCaseModel caseModel,
        List<ComplianceReportColumnModel> answerColumns,
        IBackendConfigurationLocalizationService localizationService)
    {
        var row = new ComplianceExportRow
        {
            Cells =
            [
                // The ROW's own tags, " - "-joined (PDF page 10); an untagged row
                // gets the empty cell, not the headline.
                ComplianceExportCell.FromText(JoinTags(caseModel.Tags)),
                ComplianceExportCell.FromNumber(caseModel.SdkCaseId),
                ComplianceExportCell.FromText(caseModel.PropertyName),
                ComplianceExportCell.FromText(JoinNames(caseModel.WorkerNames)),
                // Case METADATA, never an answer field (#1160 finding 7).
                ComplianceExportCell.FromDate(caseModel.DoneAt),
                ComplianceExportCell.FromText(caseModel.Title),
                ImagesCell(caseModel.ImagesCount, localizationService)
            ]
        };

        foreach (var column in answerColumns)
        {
            // Keyed lookup, never positional: a column with no matching key is
            // UNANSWERED and gets the en dash, and no later column shifts.
            var answered = caseModel.Cells != null
                           && caseModel.Cells.TryGetValue(column.Key, out var value)
                ? value
                : null;
            row.Cells.Add(AnswerCell(AnswerColumnType(column.FieldType), answered));
        }

        return row;
    }

    /// <summary>
    /// Rapport's fixed columns, a FRESH list per table (#1276 builds several per
    /// section, and each gets its answer columns appended).
    /// </summary>
    private static List<ComplianceExportColumn> FixedReportColumns(
        IBackendConfigurationLocalizationService localizationService) =>
    [
        // CSV only (#1192): the PDF table starts at ID, page 9.
        new ComplianceExportColumn
        {
            Key = "SubReport",
            Header = localizationService.GetString("SubReport"),
            CsvOnly = true
        },
        new ComplianceExportColumn
        {
            Key = "CaseId",
            Header = localizationService.GetString("CaseId"),
            Type = ComplianceExportCellType.Number
        },
        new ComplianceExportColumn
        {
            Key = "Property",
            Header = localizationService.GetString("Property")
        },
        new ComplianceExportColumn
        {
            Key = "DoneBy",
            Header = localizationService.GetString("DoneBy")
        },
        new ComplianceExportColumn
        {
            Key = "CompletedDate",
            Header = localizationService.GetString("CompletedDate"),
            Type = ComplianceExportCellType.Date
        },
        new ComplianceExportColumn
        {
            Key = "Area",
            Header = localizationService.GetString("Area")
        },
        new ComplianceExportColumn
        {
            Key = "Images",
            Header = localizationService.GetString("Images"),
            Type = ComplianceExportCellType.Number
        }
    ];

    /// <summary>
    /// A template table's heading (#1276): the eForm's name, trimmed as the client
    /// trims it, or the neutral <c>#{CheckListId}</c> when that leaves nothing (the
    /// same form a nameless headline gets), suffixed with "(Kolonner
    /// utilgængelige)" when THIS template's schema could not be derived. Zero
    /// columns because derivation FAILED and zero columns because the template has
    /// no answerable fields are different facts, and the table must not render
    /// them identically.
    /// </summary>
    private static string TemplateLabel(ComplianceReportTemplateTableModel template, string columnsUnavailableLabel)
    {
        var name = template.CheckListName?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            name = $"#{template.CheckListId}";
        }

        return template.SchemaUnavailable ? $"{name} ({columnsUnavailableLabel})" : name;
    }

    /// <summary>
    /// How an answer column's cells are typed, from the SDK field type the service
    /// passes through on <c>ComplianceReportColumnModel.FieldType</c> (#1276).
    /// Only the two types the report used to print raw are typed; every other
    /// type stays text, exactly as before.
    /// </summary>
    private static ComplianceExportCellType AnswerColumnType(string fieldType) => fieldType switch
    {
        Constants.FieldTypes.CheckBox => ComplianceExportCellType.CheckBox,
        Constants.FieldTypes.Date => ComplianceExportCellType.Date,
        _ => ComplianceExportCellType.Text
    };

    /// <summary>
    /// One answer cell, typed by its column (#1276). The service's cells are
    /// canonical — <c>ComplianceReportEformProjector.Render</c> emits
    /// <c>checked</c>/<c>unchecked</c> for a checkbox and the stored ISO
    /// <c>yyyy-MM-dd</c> for a date — so this parses them into
    /// <see cref="ComplianceExportCell.Checked"/> and
    /// <see cref="ComplianceExportCell.Date"/> and leaves the presentation to each
    /// writer. A date is trimmed before the parse, as the client does; one that
    /// still will not parse stays a text cell carrying the stored string, never
    /// dropped or guessed at (<see cref="DateCellFromIsoString"/>). A checkbox
    /// token that is neither state is the empty cell, as the projector already
    /// gives such a value no cell at all.
    /// </summary>
    private static ComplianceExportCell AnswerCell(ComplianceExportCellType type, string value) => type switch
    {
        _ when value == ComplianceReportEformProjector.NotInThisRound => ComplianceExportCell.FromText(value),
        ComplianceExportCellType.CheckBox => ComplianceExportCell.FromCheckBox(value switch
        {
            ComplianceReportEformProjector.CheckBoxChecked => true,
            ComplianceReportEformProjector.CheckBoxUnchecked => false,
            _ => null
        }),
        ComplianceExportCellType.Date => DateCellFromIsoString(value?.Trim()) is { Date: not null } parsed
            ? parsed
            : ComplianceExportCell.FromText(value),
        _ => ComplianceExportCell.FromText(value)
    };

    /// <summary>
    /// The heading for a headline group, discriminating on the HEADLINE ID and
    /// never on the name.
    ///
    /// <para>
    /// The report service deliberately does NOT drop a headline id whose NAME
    /// could not be resolved: tag ids live in the BC database and tag names in the
    /// items-planning one with no foreign key between them, so a row keeps the
    /// headline it actually carries and the group's <c>HeadlineName</c> is simply
    /// null.
    /// </para>
    ///
    /// <para>
    /// A named group with no resolvable name is therefore labelled
    /// <c>#{HeadlineTagId}</c> — visibly not a NAME, so it cannot be mistaken for
    /// one, distinct from every other group, and naming the id a reader can look
    /// the tag up by — the same form the screen renders. Groups with NO headline
    /// id never reach this method (#1301: they are skipped in
    /// <see cref="BuildReport"/>).
    /// </para>
    /// </summary>
    private static string HeadlineLabel(ComplianceReportHeadlineGroupModel group)
    {
        return string.IsNullOrWhiteSpace(group.HeadlineName)
            ? $"#{group.HeadlineTagId.Value}"
            : group.HeadlineName;
    }

    /// <summary>
    /// The row's tags for the <c>Delrapport</c> cell — hyphen-minus with a space
    /// either side, verbatim from the PDF (page 10), NOT the en dash the empty
    /// cell and the period line use. Null (→ the empty cell) for an untagged row.
    /// </summary>
    private static string JoinTags(List<string> tags) =>
        tags == null || tags.Count == 0
            ? null
            : string.Join(" - ", tags.Where(t => !string.IsNullOrWhiteSpace(t)));

    /// <summary>
    /// The <c>Billeder</c> cell (#1192): a <c>Number</c> cell carrying the count
    /// for CSV and the localised <c>{0} billeder</c> for Word/PDF — or the EMPTY
    /// cell for a case with no images, which is what puts the en dash in the PDF
    /// and a blank in the CSV. <c>ImagesCount</c> is formatted through the
    /// localizer's <c>string.Format</c> overload, so every locale's value must
    /// carry the <c>{0}</c> placeholder. Exactly one image reads the singular
    /// <c>ImagesCountOne</c> (<c>1 billede</c>, no placeholder) rather than
    /// <c>1 billeder</c>; the plural key serves every count from two up.
    /// <c>internal</c> because the Halebid section (#1517) prints its photo
    /// counts the same way.
    /// </summary>
    internal static ComplianceExportCell ImagesCell(
        int imagesCount, IBackendConfigurationLocalizationService localizationService) =>
        imagesCount switch
        {
            <= 0 => new ComplianceExportCell(),
            1 => ComplianceExportCell.FromNumber(1, localizationService.GetString("ImagesCountOne")),
            _ => ComplianceExportCell.FromNumber(imagesCount, localizationService.GetString("ImagesCount", imagesCount))
        };

    /// <summary>
    /// The appendix block's date, <c>dd.MM.yyyy</c>: the case's <c>DoneAt</c> —
    /// the mock-up's date equals the <c>Udført dato</c> column — falling back to
    /// the ISO <c>TaskDate</c> when the case is not completed. An unparseable
    /// <c>TaskDate</c> is passed through as it is rather than dropped or guessed
    /// at; no date at all yields <c>null</c>, and the caption then ends at the
    /// area.
    /// </summary>
    private static string AppendixDate(ComplianceReportCaseModel caseModel)
    {
        if (caseModel.DoneAt.HasValue)
        {
            return caseModel.DoneAt.Value.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }

        if (string.IsNullOrWhiteSpace(caseModel.TaskDate)) return null;

        return DateTime.TryParseExact(caseModel.TaskDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsed)
            ? parsed.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
            : caseModel.TaskDate;
    }

    /// <summary>
    /// Per-case appendix block, capped at <see cref="MaxAppendixImagesPerCase"/>
    /// and further clipped to what is left of the document-wide
    /// <see cref="MaxAppendixImages"/> budget. Images whose display name the
    /// projector could not derive (the <c>UploadedData.FileName</c> existence check
    /// failed) are dropped: there is no file to read for them.
    ///
    /// <para>
    /// The caption is the mock-up's (PDF page 9):
    /// <c>Sag {SdkCaseId} · {Område} · {dd.MM.yyyy}</c> — <paramref name="caseLabel"/>
    /// is the localised <c>Case</c> key, the area is the case's title, and the
    /// date is <see cref="AppendixDate"/>. The SECTION is no longer in the
    /// caption: since #1192 the blocks sit under a per-section
    /// <c>Bilag – {AppendixLabel}</c> page heading, which carries it once.
    /// </para>
    ///
    /// <para>
    /// Returns the block, or <c>null</c> when nothing can be embedded for this
    /// case. The document's two counters are kept by
    /// <see cref="ReserveAppendixImages"/>, so a case the ceiling leaves nothing
    /// for still counts towards the requested total.
    /// </para>
    /// </summary>
    private static ComplianceExportImageBlock BuildImageBlock(
        ComplianceReportCaseModel caseModel, string caseLabel, ComplianceExportDocument document)
    {
        var usable = (caseModel.Images ?? [])
            .Where(i => !string.IsNullOrWhiteSpace(i.FileName))
            .ToList();

        var allowed = ReserveAppendixImages(document, usable.Count);
        // Nothing to embed, or the document ceiling is already spent: no block,
        // because a captioned block with no image in it is a page break carrying
        // nothing.
        if (allowed == 0) return null;

        var date = AppendixDate(caseModel);
        var block = new ComplianceExportImageBlock
        {
            Caption = string.IsNullOrEmpty(date)
                ? $"{caseLabel} {caseModel.SdkCaseId} · {caseModel.Title}"
                : $"{caseLabel} {caseModel.SdkCaseId} · {caseModel.Title} · {date}",
            // The case's OWN image count, NOT the post-drop count. An image whose
            // name could not be derived is dropped above, and the Billeder COLUMN
            // still prints caseModel.ImagesCount — so taking the total from the
            // filtered list would make the caption agree with itself while
            // disagreeing with the table, and would hide the very drop this filter
            // performed.
            TotalImages = caseModel.ImagesCount
        };

        foreach (var image in usable.Take(allowed))
        {
            block.ImageNames.Add(image.FileName);
            block.GeoLinks.Add(image.GeoLink);
        }

        return block;
    }

    /// <summary>
    /// The appendix budget, shared by the eForm cases and the Halebid
    /// registrations (#1517): of <paramref name="available"/> images, the
    /// per-case cap <see cref="MaxAppendixImagesPerCase"/> selects some
    /// ("wanted", added to <see cref="ComplianceExportDocument.AppendixImagesRequested"/>
    /// — that is what makes the document's "n of m" honest), and what is left of
    /// the document-wide <see cref="MaxAppendixImages"/> lets through some or all
    /// of those (added to <see cref="ComplianceExportDocument.AppendixImagesEmbedded"/>
    /// and returned). The caller embeds exactly the returned number.
    /// </summary>
    internal static int ReserveAppendixImages(ComplianceExportDocument document, int available)
    {
        var wanted = Math.Min(Math.Max(available, 0), MaxAppendixImagesPerCase);
        var allowed = Math.Min(wanted, Math.Max(MaxAppendixImages - document.AppendixImagesEmbedded, 0));
        document.AppendixImagesRequested += wanted;
        document.AppendixImagesEmbedded += allowed;
        return allowed;
    }

    /// <summary>
    /// Hard per-case ceiling on appendix images. The measured worst case was 111
    /// appendix sheets out of 135 for one quarter of completed work, so the
    /// appendix is opt-in AND capped; the document states the cap wherever it bit.
    /// </summary>
    public const int MaxAppendixImagesPerCase = 4;

    /// <summary>
    /// Hard DOCUMENT-wide ceiling on appendix images, on top of the per-case cap.
    ///
    /// <para>
    /// The per-case cap bounds a block, not the file. Nothing in the Word path
    /// streams: <c>ComplianceExportWordWriter.WriteAsync</c> accumulates every
    /// <c>data:&lt;mime&gt;;base64,…</c> payload into one <see cref="System.Text.StringBuilder"/>,
    /// then materialises it with <c>ToString()</c> and again with the
    /// <c>{%Content%}</c> replace — three live copies of the same string before
    /// HtmlToOpenXml sees it. The cap was sized at #1169's 600px-wide resized
    /// photograph, which base64-encodes to ~230 KB: 200 images is ~46 MB of
    /// UTF-16 per copy, so a worst-case export peaks at roughly 140 MB of
    /// large-object-heap string rather than the effectively unbounded figure the
    /// 5000-row ceiling would otherwise permit. Since #1192 the appendix embeds
    /// at <c>ComplianceExportWordWriter.AppendixImageWidthPx</c> = 300 px, a
    /// quarter of the pixels (~60 KB base64 each), so the same 200 now bounds the
    /// peak at roughly 35 MB — about 4× less; the number was kept rather than
    /// re-derived because the ceiling exists to bound memory, not to fill it.
    /// </para>
    ///
    /// <para>
    /// Those figures assume the payload stays JPEG, which is why #1219 fixed the
    /// mismatched <c>image/png</c> DECLARATION by declaring the truth rather than
    /// by re-encoding every photograph to PNG: PNG is lossless, so the latter would
    /// have multiplied both this peak and the size of the delivered file.
    /// </para>
    ///
    /// <para>
    /// 200 was chosen as the largest round number that keeps that peak inside a
    /// normal container budget while still carrying an ordinary quarter's appendix
    /// whole — the measured worst case of 111 blocks only reaches 200 images if
    /// most of those cases carry the full four photographs.
    /// </para>
    /// </summary>
    public const int MaxAppendixImages = 200;

    /// <summary>
    /// <c>yyyy-MM-dd</c> → a typed date cell. Anything else degrades to a text cell
    /// carrying the original string — never dropped, never guessed at with another
    /// format.
    /// </summary>
    private static ComplianceExportCell DateCellFromIsoString(string value)
    {
        if (!string.IsNullOrWhiteSpace(value)
            && DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
        {
            return ComplianceExportCell.FromDate(parsed);
        }

        return ComplianceExportCell.FromText(value);
    }

    /// <summary>
    /// A fractional hour-of-day (9.5) as <c>HH:mm</c> (09:30). Values outside
    /// [0, 24) are clamped rather than producing "25:00": <c>StartHour</c> is a
    /// free <c>double</c> on the occurrence-exception row and nothing constrains it
    /// at the database.
    /// </summary>
    public static string FormatStartHour(double startHour)
    {
        var totalMinutes = (int)Math.Round(startHour * 60d, MidpointRounding.AwayFromZero);
        totalMinutes = Math.Clamp(totalMinutes, 0, 24 * 60 - 1);
        return $"{totalMinutes / 60:00}:{totalMinutes % 60:00}";
    }

    /// <summary>
    /// Detaljer's <c>Kl.</c> range, <c>13:00 - 14:00</c> for start 13.0 and
    /// duration 1.0 — the screen's formula (<c>formatComplianceTimeRange</c> in
    /// <c>compliance-week-grouping.ts</c>), plus <see cref="FormatStartHour"/>'s
    /// 23:59 clamp required by #1191. The separator is a hyphen-minus with a
    /// space either side, verbatim from the mock-up; it is NOT the en dash the
    /// period line and the empty cell use.
    ///
    /// <para>
    /// Both ends go through <see cref="FormatStartHour"/>, so the end is clamped
    /// the same way the start is: 23.5 + 1.0 renders <c>23:30 - 23:59</c> here,
    /// where the screen (which has no clamp and rounds each part on its own)
    /// shows <c>23:30 - 24:30</c>; likewise the export rounds TOTAL minutes
    /// (<c>10:00</c>) whereas the screen rounds hours and minutes separately and
    /// can yield <c>09:60</c>. <c>Duration</c> is a non-nullable <c>double</c>
    /// on the row model, so a row with no duration carries 0 and renders a
    /// zero-width range (<c>13:00 - 13:00</c>) — the screen does the same for a 0
    /// duration, and a fabricated end would be a guess.
    /// </para>
    /// </summary>
    public static string FormatTimeRange(double startHour, double duration) =>
        $"{FormatStartHour(startHour)} - {FormatStartHour(startHour + duration)}";

    /// <summary>
    /// Detaljer's <c>Dato</c> as the screen shows it: <c>dddd d. MMMM</c> with the
    /// first letter upper-cased — <c>Tirsdag 21. juli</c> under a Danish culture
    /// (#1191; the screen's <c>formatComplianceDayLabel</c>). No year: the period
    /// in the page header carries it.
    ///
    /// <para>
    /// Formatted with <see cref="CultureInfo.CurrentCulture"/> — the culture the
    /// JSON <c>IStringLocalizer</c> (<c>JsonStringLocalizer</c>) resolves the column
    /// headers through (it reads <c>CurrentCulture</c>, not <c>CurrentUICulture</c>),
    /// so the weekday and the headers around it are always in the same language.
    /// Under a non-Danish request culture the LANGUAGE of the weekday and month
    /// follows the culture, but the <c>dddd d. MMMM</c> day-dot-month shape is
    /// fixed — unlike the screen, whose <c>toLocaleDateString</c> would give
    /// <c>Tuesday, July 21</c> for en-US. The DATE was parsed with the invariant culture
    /// (<see cref="DateCellFromIsoString"/>); only the rendering is
    /// culture-dependent.
    /// </para>
    /// </summary>
    public static string FormatWeekdayDate(DateTime date)
    {
        var text = date.ToString("dddd d. MMMM", CultureInfo.CurrentCulture);
        return text.Length == 0
            ? text
            : char.ToUpper(text[0], CultureInfo.CurrentCulture) + text[1..];
    }

    private static string JoinNames(List<string> values) =>
        values == null || values.Count == 0
            ? null
            : string.Join(", ", values.Where(v => !string.IsNullOrWhiteSpace(v)));
}
