#nullable enable
using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;

/// <summary>An action of the "Planlægning" tab, applied to every selected control one by one.</summary>
public enum ControlPlanningAction
{
    Start = 1,
    Pause = 2,
    Resume = 3,
    Close = 4,
    ApplyPending = 5,
    ChangeGroup = 6,
    ChangeStartDate = 7,
    Recreate = 8
}

/// <summary>
/// The state the tab shows: the link's state, unless today's task list changed the task ("the task decides, the link
/// remembers", spec section 7).
/// </summary>
public enum ControlEffectiveState
{
    NotStarted = 1,
    Running = 2,
    Paused = 3,
    Closed = 4,

    /// <summary>The link is Running and the task is inactive.</summary>
    PausedOutside = 5,

    /// <summary>The link is NotStarted or Paused and the task is active.</summary>
    RunningOutside = 6,

    /// <summary>The task is removed.</summary>
    DeletedOutside = 7,

    /// <summary>The rollout's create of the task is still running or failed (AreaRulePlanningId 0); "Kør igen" makes it.</summary>
    NotCreated = 8
}

/// <summary>The controls of one property.</summary>
public sealed class CompliancePlanningModel
{
    public List<ControlPlanningRowModel> Controls { get; set; } = new();

    /// <summary>Running or paused controls a rollout no longer wants ("Udeladt"); they wait for "Luk".</summary>
    public List<ControlPlanningRowModel> LeftOut { get; set; } = new();
}

/// <summary>One control (its main task) as the tab lists it.</summary>
public sealed class ControlPlanningRowModel
{
    public int LinkId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? PlaceName { get; set; }
    public string RhythmText { get; set; } = string.Empty;
    public DateTime? StartDate { get; set; }
    public int WorkerTagId { get; set; }
    public string WorkerTagName { get; set; } = string.Empty;
    public ControlEffectiveState State { get; set; }
    public string StateText { get; set; } = string.Empty;
    public ControlChange LastChange { get; set; }

    /// <summary>"Hver uge → Hver måned" while a changed rhythm or group waits for "Anvend".</summary>
    public string? PendingChangeText { get; set; }

    /// <summary>"Gruppen har ingen medarbejdere på ejendommen", "Gruppen findes ikke længere".</summary>
    public List<string> Warnings { get; set; } = new();

    public int OwnPointsCount { get; set; }
    public int? OwnPointsLinkId { get; set; }
}

public sealed class ControlPlanningActionModel
{
    public ControlPlanningAction Action { get; set; }
    public List<int> LinkIds { get; set; } = new();

    /// <summary>Start (optional: the task's own start date) and ChangeStartDate; today or later.</summary>
    public DateTime? StartDate { get; set; }

    /// <summary>ChangeGroup: a group with live members on the property.</summary>
    public int? WorkerTagId { get; set; }
}

/// <summary>What one action did to one control.</summary>
public sealed class ControlActionResultModel
{
    public int LinkId { get; set; }
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
}
