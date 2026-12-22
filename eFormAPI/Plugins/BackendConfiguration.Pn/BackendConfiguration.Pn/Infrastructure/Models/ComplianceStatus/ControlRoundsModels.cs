#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceStatus;

/// <summary>The Status tab's side panel: one control's sub-controls and its rounds in the period, newest first.</summary>
public sealed class ControlRoundsModel
{
    public int LinkId { get; init; }
    public string ControlName { get; init; } = "";
    public string PropertyName { get; init; } = "";
    public List<ControlSubControlModel> SubControls { get; init; } = [];
    public List<ControlRoundModel> Rounds { get; init; } = [];
}

/// <summary>A field of the control's template, with its Danish label.</summary>
public sealed class ControlSubControlModel
{
    public int FieldId { get; init; }
    public string Label { get; init; } = "";
}

public sealed class ControlRoundModel
{
    public int ComplianceId { get; init; }

    /// <summary>The round's deadline (the day it is planned for).</summary>
    public DateTime Date { get; init; }

    /// <summary>The Compliance page's due rule: dated before today, or today and done.</summary>
    public bool Due { get; init; }
    public bool Done { get; init; }
    public DateTime? DoneDate { get; init; }

    /// <summary>The worker's initials (first letter of the first and the last word of the site name).</summary>
    public string? WorkerInitials { get; init; }

    /// <summary>"reg. af kontoret": the round was registered from the office. Internal only.</summary>
    public bool RegisteredByOffice { get; init; }
    public string? RegisteredByName { get; init; }
    public List<ControlRoundDeviationModel> Deviations { get; init; } = [];

    /// <summary>"påmindelse &lt;dato&gt;": the earliest reminder day of the round's reminder rules (part 4b).</summary>
    public DateTime? RemindOn { get; init; }

    /// <summary>The red "Ikke udført" chip may open "Udfør fra kontoret".</summary>
    public bool CanRegister { get; init; }

    /// <summary>
    /// The office registered the round but a deviation's follow-up is not made yet (its creation failed), or (part 4b)
    /// a done round's app rule follow-up is not made yet: "Opret opfølgninger igen" may make it. The same hits the
    /// registration's repeat, or the app round's retry, makes follow-ups for.
    /// </summary>
    public bool FollowUpsPending { get; init; }
}

public sealed class ControlRoundDeviationModel
{
    public int FieldId { get; init; }
    public string FieldLabel { get; init; } = "";
    public string? Text { get; init; }
    public int? AdhocTaskId { get; init; }

    /// <summary>The follow-up task is still open.</summary>
    public bool Open { get; init; }
}
