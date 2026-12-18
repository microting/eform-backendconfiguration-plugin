#nullable enable
using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceRollouts;

/// <summary>One rollout in the list.</summary>
public sealed class ControlRolloutListItemModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int ControlSetId { get; set; }
    public string SetName { get; set; } = string.Empty;
    public int PropertyCount { get; set; }
    public ControlRolloutRunModel? LastRun { get; set; }
}

/// <summary>A rollout as the dialog edits it. On save <see cref="Id"/> and the read-only property facts are ignored.</summary>
public sealed class ControlRolloutModel
{
    public int Id { get; set; }
    public int ControlSetId { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>Today or later; the dialog suggests next Monday.</summary>
    public DateTime DefaultStartDate { get; set; }

    public int DefaultWorkerTagId { get; set; }

    /// <summary>The hour the tasks show in the calendar, 0 to 23.5.</summary>
    public double StartHour { get; set; }

    /// <summary>Hours in the calendar, more than 0.</summary>
    public double Duration { get; set; }

    public List<ControlRolloutPropertyModel> Properties { get; set; } = new();
}

public sealed class ControlRolloutPropertyModel
{
    public int PropertyId { get; set; }

    /// <summary>Read only.</summary>
    public string PropertyName { get; set; } = string.Empty;

    /// <summary>The property's own group; null uses the rollout's default.</summary>
    public int? WorkerTagId { get; set; }

    /// <summary>Read only: the effective group has a live member on the property.</summary>
    public bool GroupHasMembers { get; set; }
}

/// <summary>A run of a rollout; the browser runs <see cref="PropertyIds"/> one request at a time, in this order.</summary>
public sealed class ControlRolloutRunModel
{
    public int RunId { get; set; }
    public int RunNumber { get; set; }
    public List<int> PropertyIds { get; set; } = new();
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public int New { get; set; }
    public int Changed { get; set; }
    public int Unchanged { get; set; }
    public int LeftOut { get; set; }
    public int Failed { get; set; }
}

/// <summary>One control of the preview.</summary>
public sealed class ControlPreviewRowModel
{
    public int PropertyId { get; set; }
    public string PropertyName { get; set; } = string.Empty;
    public int ControlTemplateId { get; set; }

    /// <summary>The control's Danish name, "&lt;template&gt; – &lt;place&gt;".</summary>
    public string Name { get; set; } = string.Empty;

    public int? PropertyLocationId { get; set; }

    /// <summary>Null when the control is skipped.</summary>
    public ControlChange? Change { get; set; }

    /// <summary>"findes allerede via &lt;rollout&gt;" or "Ingen felter vises".</summary>
    public string? SkippedReason { get; set; }

    /// <summary>What the run writes, e.g. the rhythm "Hver uge".</summary>
    public List<string> Details { get; set; } = new();

    public bool OverwritesLocalEdit { get; set; }
}

/// <summary>What one property request did.</summary>
public sealed class ControlPropertyRunResultModel
{
    public int New { get; set; }
    public int Changed { get; set; }
    public int Unchanged { get; set; }
    public int LeftOut { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public List<string> Messages { get; set; } = new();
}
