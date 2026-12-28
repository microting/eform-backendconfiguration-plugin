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

    /// <summary>
    /// The plan per task (E2, step 2 "Planlæg"): one row per live row of the set. Null on save keeps the one-step
    /// rollout of before (one start date and group for all). On read: the stored rows, or, for a rollout saved before,
    /// the defaults for every set row.
    /// </summary>
    public List<ControlRolloutTemplateModel>? Templates { get; set; }

    /// <summary>Read only: how many runs the rollout has had (0 before its first).</summary>
    public int RunCount { get; set; }
}

/// <summary>One task's plan in a rollout: its start date and worker group (0 = unassigned, "Ikke tildelt").</summary>
public sealed class ControlRolloutTemplateModel
{
    public int ControlSetTemplateId { get; set; }

    /// <summary>Required on save, today or later.</summary>
    public DateTime? StartDate { get; set; }

    /// <summary>Required on save.</summary>
    public int? WorkerTagId { get; set; }
}

/// <summary>What step 2 of a run ("Planlæg") asks: the set's tasks and the groups on the chosen properties.</summary>
public sealed class ControlRolloutPlanRequestModel
{
    public int ControlSetId { get; set; }

    /// <summary>The set's rollout being run again, or 0 for its first run.</summary>
    public int RolloutId { get; set; }

    public List<int> PropertyIds { get; set; } = new();
}

/// <summary>The answer to <see cref="ControlRolloutPlanRequestModel"/>.</summary>
public sealed class ControlRolloutPlanModel
{
    public List<ControlRolloutPlanTaskModel> Tasks { get; set; } = new();

    /// <summary>The worker groups with a live member on at least one chosen property, by name.</summary>
    public List<ControlRolloutPlanGroupModel> Groups { get; set; } = new();
}

/// <summary>One task (set row) in step 2.</summary>
public sealed class ControlRolloutPlanTaskModel
{
    public int ControlSetTemplateId { get; set; }
    public int ControlTemplateId { get; set; }

    /// <summary>The template's Danish name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The template's folder path, "Miljøtilsyn › Kontrolplan"; empty outside a folder.</summary>
    public string FolderPath { get; set; } = string.Empty;

    public int FieldCount { get; set; }

    /// <summary>"Hver måned", or "Ingen felter vises".</summary>
    public string RhythmText { get; set; } = string.Empty;

    /// <summary>Other setups that already have this task as a control on some of the chosen properties.</summary>
    public List<ControlRolloutPlanExistsModel> ExistsVia { get; set; } = new();
}

/// <summary>"Findes allerede via &lt;opsætning&gt; på N af M ejendomme".</summary>
public sealed class ControlRolloutPlanExistsModel
{
    public string RolloutName { get; set; } = string.Empty;
    public int PropertyCount { get; set; }
}

/// <summary>"&lt;navn&gt; (n af M)": a group and how many chosen properties it has a live member on.</summary>
public sealed class ControlRolloutPlanGroupModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public int PropertyCount { get; set; }

    /// <summary>The chosen properties where the group has no live member.</summary>
    public List<int> PropertyIdsWithout { get; set; } = new();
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
