#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;

/// <summary>The live preview of "Rapporter": the data each PDF is built from, one document per property (CHR).</summary>
public sealed class ControlReportPreviewModel
{
    public List<ControlReportPreviewDocumentModel> Documents { get; init; } = [];
}

public sealed class ControlReportPreviewDocumentModel
{
    public int PropertyId { get; init; }
    public string SetName { get; init; } = "";
    public string PropertyName { get; init; } = "";
    public string? Chr { get; init; }
    public DateTime From { get; init; }
    public DateTime To { get; init; }
    public ControlStatusNumbers KeyFigures { get; init; } = new();
    public List<ControlReportNotDone> NotDone { get; init; } = [];
    public List<ControlReportPreviewControlModel> Controls { get; init; } = [];
    public int DeviationCount { get; init; }

    /// <summary>The report's data as the preview shows it. Initials are the only person text, as in the PDF.</summary>
    public static ControlReportPreviewDocumentModel FromData(int propertyId, ControlReportData data) => new()
    {
        PropertyId = propertyId,
        SetName = data.SetName,
        PropertyName = data.PropertyName,
        Chr = data.Chr,
        From = data.From,
        To = data.To,
        KeyFigures = data.KeyFigures,
        NotDone = data.NotDone.ToList(),
        DeviationCount = data.Deviations.Count,
        Controls = data.Controls.Select(c => new ControlReportPreviewControlModel
        {
            Name = c.Name, GroupName = c.GroupName, AreaName = c.AreaName,
            Rounds = c.Rounds.Select(r => new ControlReportPreviewRoundModel
            {
                Date = r.Date, Done = r.Done, DoneDate = r.DoneDate, Initials = r.Initials
            }).ToList()
        }).ToList()
    };
}

public sealed class ControlReportPreviewControlModel
{
    public string Name { get; init; } = "";
    public string GroupName { get; init; } = "";
    public string? AreaName { get; init; }
    public List<ControlReportPreviewRoundModel> Rounds { get; init; } = [];
}

public sealed class ControlReportPreviewRoundModel
{
    public DateTime Date { get; init; }
    public bool Done { get; init; }
    public DateTime? DoneDate { get; init; }
    public string? Initials { get; init; }
}
