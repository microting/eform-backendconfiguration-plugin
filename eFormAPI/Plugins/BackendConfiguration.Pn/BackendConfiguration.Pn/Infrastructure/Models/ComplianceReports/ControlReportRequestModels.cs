#nullable enable
using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceReports;

/// <summary>What a render or a save of a control report chooses. One report is made per property (CHR).</summary>
public class ControlReportSpecModel
{
    public int SetId { get; set; }

    /// <summary>The chosen properties; null is every live property of the set.</summary>
    public List<int>? PropertyIds { get; set; }

    /// <summary>Only the controls whose template lies in this control folder or below it; null is every folder.</summary>
    public int? ControlFolderId { get; set; }

    /// <summary>The set's templates the user unticked.</summary>
    public List<int> ExcludedTemplateIds { get; set; } = [];

    public ControlReportPeriodKind PeriodKind { get; set; } = ControlReportPeriodKind.YearToDate;

    /// <summary>The year of a CalendarYear period.</summary>
    public int? PeriodYear { get; set; }

    /// <summary>The first day of a Free period.</summary>
    public DateTime? PeriodFrom { get; set; }

    /// <summary>The last day of a Free period.</summary>
    public DateTime? PeriodTo { get; set; }

    public ControlReportDateFormat DateFormat { get; set; } = ControlReportDateFormat.DayMonthName;

    public ControlReportTableLayout TableLayout { get; set; } = ControlReportTableLayout.DatesInColumns;

    public ControlReportOrientation Orientation { get; set; } = ControlReportOrientation.Landscape;

    public ControlReportContent Content { get; set; } = ControlReportContent.KeyFigures
                                                         | ControlReportContent.SubControls
                                                         | ControlReportContent.CommentsAndReminders
                                                         | ControlReportContent.Deviations
                                                         | ControlReportContent.ImageAppendix;

    /// <summary>
    /// L5: a logbook report ("Logbog · navn") instead of a set's; <see cref="SetId"/>, the folder and the unticked
    /// templates are then not read. Read only while the logbook switch is on; null (and never written) otherwise.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition =
        System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public int? LogbookTemplateId { get; set; }
}

/// <summary>The choices of the "Rapporter" form: the live sets, and for a chosen set its properties and folders.</summary>
public sealed class ControlReportFormModel
{
    /// <summary>Every live set, locked first, then by name.</summary>
    public List<ControlReportSetOptionModel> Sets { get; set; } = [];

    /// <summary>The set the properties and folders below belong to; null when none was asked for.</summary>
    public int? SetId { get; set; }

    /// <summary>The set's live rollout properties, by name.</summary>
    public List<ControlReportPropertyOptionModel> Properties { get; set; } = [];

    /// <summary>The top-level control folders that hold (or lie above) a template of the set.</summary>
    public List<ControlReportFolderOptionModel> Folders { get; set; } = [];

    /// <summary>The set's templates that lie in no live control folder.</summary>
    public List<ControlReportTemplateOptionModel> Templates { get; set; } = [];

    /// <summary>
    /// L5: the logbooks a report can be made of, by name, each with its properties. Only while the logbook switch is
    /// on; null, and then not written, so the answer is as before.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition =
        System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public List<ControlReportLogbookOptionModel>? Logbooks { get; set; }
}

/// <summary>A logbook of the form (L5): its properties are those it is placed on or has entries on, by name.</summary>
public sealed class ControlReportLogbookOptionModel
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public List<ControlReportPropertyOptionModel> Properties { get; set; } = [];
}

public sealed class ControlReportSetOptionModel
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public bool IsLocked { get; set; }

    /// <summary>The set's live rollout properties: one report each ("Rapporter (én pr. CHR)" on the list).</summary>
    public int PropertyCount { get; set; }
}

/// <summary>A property as the form lists it ("navn – CHR nr"); the client joins the two.</summary>
public sealed class ControlReportPropertyOptionModel
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public string? Chr { get; set; }
}

public sealed class ControlReportFolderOptionModel
{
    public int Id { get; set; }

    public string Name { get; set; } = "";

    public List<ControlReportFolderOptionModel> Children { get; set; } = [];

    /// <summary>The set's templates directly in this folder.</summary>
    public List<ControlReportTemplateOptionModel> Templates { get; set; } = [];
}

public sealed class ControlReportTemplateOptionModel
{
    public int Id { get; set; }

    public string Name { get; set; } = "";
}
