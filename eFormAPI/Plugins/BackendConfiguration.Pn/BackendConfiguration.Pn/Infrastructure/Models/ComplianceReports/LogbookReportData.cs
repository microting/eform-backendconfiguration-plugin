#nullable enable
using System;
using System.Collections.Generic;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;

// The input of the logbook report builder (L5): one logbook on one property (CHR) for a period. As in the control
// report, initials are the only person text.

public sealed record LogbookReportData(string LogbookName, string PropertyName, string? Chr, string? Address,
    DateTime From, DateTime To, LogbookReportKeyFigures KeyFigures, IReadOnlyList<ControlReportRowKey> Fields,
    IReadOnlyList<LogbookReportEntry> Entries, IReadOnlyList<ControlReportDeviation> Deviations,
    IReadOnlyList<ControlReportNote> Notes);

/// <summary>The submitted entries, those with a deviation, and their follow-ups that are open now.</summary>
public sealed record LogbookReportKeyFigures(int Entries, int WithDeviation, int OpenFollowUps);

/// <summary>
/// One entry: its id (the report's "Nr."), its submit time in Copenhagen, the cells by field id, the fields with a
/// deviation and their follow-ups, and its comment and image numbers.
/// </summary>
public sealed record LogbookReportEntry(int EntryId, DateTime SubmittedAt, string? Initials,
    IReadOnlyDictionary<int, string> Cells, IReadOnlySet<int> DeviationFieldIds,
    IReadOnlyDictionary<int, int> AdhocTaskIdByFieldId, int? NoteNo, int? ImageNo,
    IReadOnlyList<ComplianceReportImageModel> Images);
