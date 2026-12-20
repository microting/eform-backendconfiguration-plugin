#nullable enable
using BackendConfiguration.Pn.Infrastructure.Models.CompliancePlanning;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <summary>
/// "The task decides, the link remembers" (spec section 7): control tasks can still be paused, activated or deleted
/// in today's task list, and the tab shows what the task does. Closed is final whatever the task does.
/// </summary>
internal static class ControlEffectiveStateReader
{
    /// <param name="taskActive">The task's active flag; null when the task is removed.</param>
    /// <param name="taskCreated">False while the link has no task id yet (AreaRulePlanningId 0).</param>
    internal static ControlEffectiveState Read(ControlState link, bool? taskActive, bool taskCreated = true) =>
        (link, taskActive, taskCreated) switch
    {
        (ControlState.Closed, _, _) => ControlEffectiveState.Closed,
        (_, _, false) => ControlEffectiveState.NotCreated,
        (_, null, _) => ControlEffectiveState.DeletedOutside,
        (ControlState.Running, false, _) => ControlEffectiveState.PausedOutside,
        (ControlState.Running, true, _) => ControlEffectiveState.Running,
        (ControlState.NotStarted or ControlState.Paused, true, _) => ControlEffectiveState.RunningOutside,
        (ControlState.Paused, false, _) => ControlEffectiveState.Paused,
        _ => ControlEffectiveState.NotStarted
    };

    /// <summary>
    /// The link's state once it has followed the task, as the next action sets it first. A removed task leaves the
    /// link as it is: only "Opret igen" or "Luk" act on it; so does a task not made yet (only "Luk").
    /// </summary>
    internal static ControlState LinkStateFrom(ControlEffectiveState effective, ControlState current) => effective switch
    {
        ControlEffectiveState.NotStarted => ControlState.NotStarted,
        ControlEffectiveState.Running or ControlEffectiveState.RunningOutside => ControlState.Running,
        ControlEffectiveState.Paused or ControlEffectiveState.PausedOutside => ControlState.Paused,
        ControlEffectiveState.Closed => ControlState.Closed,
        _ => current
    };

    internal static string Danish(ControlEffectiveState state) => state switch
    {
        ControlEffectiveState.NotStarted => "Ikke startet",
        ControlEffectiveState.Running => "Kører",
        ControlEffectiveState.Paused => "Sat på pause",
        ControlEffectiveState.Closed => "Lukket",
        ControlEffectiveState.PausedOutside => "Sat på pause uden for Compliance",
        ControlEffectiveState.RunningOutside => "Kører (startet uden for Compliance)",
        ControlEffectiveState.DeletedOutside => "Slettet uden for Compliance",
        ControlEffectiveState.NotCreated => "Ikke oprettet endnu",
        _ => state.ToString()
    };
}
