#nullable enable
using System;
using System.Collections.Generic;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceReport;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;

// The input of the control report builder. Initials are the only person text in the model: there is no registrar field,
// so an external report cannot show one.

public sealed record ControlReportData(string SetName, string PropertyName, string? Chr, string? Address,
    DateTime From, DateTime To, ControlStatusNumbers KeyFigures, IReadOnlyList<ControlReportNotDone> NotDone,
    IReadOnlyList<ControlReportControl> Controls, IReadOnlyList<ControlReportDeviation> Deviations,
    IReadOnlyList<ControlReportNote> Notes);

/// <summary>One matrix row. A field that was renamed during the period is two keys.</summary>
public sealed record ControlReportRowKey(int FieldId, string Label);

public sealed record ControlReportControl(int LinkId, string GroupName, string? AreaName, string Name,
    IReadOnlyList<ControlReportRowKey> Rows, IReadOnlyList<ControlReportRound> Rounds);

public sealed record ControlReportRound(int ComplianceId, DateTime Date, DateTime? DoneDate, bool Done, string? Initials,
    IReadOnlyDictionary<ControlReportRowKey, string> Cells, IReadOnlySet<int> DeviationFieldIds,
    IReadOnlyDictionary<int, int> AdhocTaskIdByFieldId, int? NoteNo, int? ImageNo,
    IReadOnlyList<ComplianceReportImageModel> Images);

public sealed record ControlReportNotDone(string ControlName, string? AreaName, DateTime Date);

public sealed record ControlReportDeviation(DateTime Date, string ControlName, string FieldLabel, string? Text,
    int? AdhocTaskId, bool Open);

public sealed record ControlReportNote(int No, DateTime Date, string ControlName, string? Comment, DateTime? RemindOn);

public sealed record ControlReportLayout(ControlReportDateFormat DateFormat, ControlReportTableLayout TableLayout,
    ControlReportOrientation Orientation, ControlReportContent Content);
