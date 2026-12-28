namespace BackendConfiguration.Pn.Services.CompliancePlanning;

/// <summary>Localization keys of the "Planlægning" tab's refusals.</summary>
internal static class CompliancePlanningErrors
{
    public const string ControlNotFound = "CompliancePlanningControlNotFound";
    public const string ControlClosed = "CompliancePlanningControlClosed";
    public const string ActionNotAllowed = "CompliancePlanningActionNotAllowed";
    public const string ActionInvalid = "CompliancePlanningActionInvalid";
    public const string TaskMissing = "CompliancePlanningTaskMissing";
    public const string NoPendingChange = "CompliancePlanningNoPendingChange";
    public const string NotInRollout = "CompliancePlanningNotInRollout";
    public const string CloseFailed = "CompliancePlanningCloseFailed";
    public const string TaskNotCreated = "CompliancePlanningTaskNotCreated";

    /// <summary>"Nulstil" left the setup because a control could not be deleted or closed.</summary>
    public const string ResetIncomplete = "CompliancePlanningResetIncomplete";

    /// <summary>The task list's own key, reused for a missing start date.</summary>
    public const string StartDateRequired = "StartDateIsRequired";
}
