#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;

/// <summary>
/// One saved setup in "Planlægning" (E2): a live rollout of a control, with what its controls are doing now. The
/// counts are of its live controls (main parts) that are not closed, by the state their task has.
/// </summary>
public sealed class PlanningSetupModel
{
    public int RolloutId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int ControlSetId { get; set; }

    /// <summary>The locked Miljøtilsyn control's setup: listed first, its name cannot be changed.</summary>
    public bool IsMiljoetilsyn { get; set; }

    /// <summary>The control was deleted after it ran (spec E0, call 5): the setup stays until it is reset.</summary>
    public bool ControlRemoved { get; set; }

    /// <summary>The setup's live properties, by name.</summary>
    public List<PlanningSetupPropertyModel> Properties { get; set; } = new();

    /// <summary>The control's live tasks (set rows).</summary>
    public int TaskCount { get; set; }

    /// <summary>The setup's own-points controls that are not closed.</summary>
    public int OwnPointsCount { get; set; }

    public int NotStartedCount { get; set; }

    /// <summary>Not started, with a task and a group: what "Start planlagte" starts.</summary>
    public int PlannedCount { get; set; }

    public int RunningCount { get; set; }
    public int PausedCount { get; set; }

    /// <summary>The highest run number; 0 before the first run.</summary>
    public int RunCount { get; set; }

    /// <summary>"Senest gemt": when the setup was last saved or run.</summary>
    public DateTime SavedAt { get; set; }
}

public sealed class PlanningSetupPropertyModel
{
    public int PropertyId { get; set; }
    public string PropertyName { get; set; } = string.Empty;
}

/// <summary>"Start planlagte" of the chosen setups.</summary>
public sealed class PlanningStartPlannedModel
{
    public List<int> RolloutIds { get; set; } = new();
}

/// <summary>What "Start planlagte" did.</summary>
public sealed class PlanningStartPlannedResultModel
{
    /// <summary>Controls started (main parts; their own points follow them).</summary>
    public int Started { get; set; }

    /// <summary>Not started controls left alone because they have no group (Ikke tildelt) or no task yet.</summary>
    public int NotPlanned { get; set; }

    /// <summary>"&lt;ejendom&gt;: &lt;opgave&gt;: &lt;the reason&gt;" per control the start refused.</summary>
    public List<string> Failures { get; set; } = new();
}
