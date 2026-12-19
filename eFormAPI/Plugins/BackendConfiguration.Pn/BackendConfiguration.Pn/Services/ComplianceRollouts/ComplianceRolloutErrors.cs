#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>The localization keys (Resources/localization.json) of the rollout refusals.</summary>
public static class ComplianceRolloutErrors
{
    public const string ModuleOff = "ComplianceModuleSwitchedOff";
    public const string RolloutNotFound = "ComplianceRolloutNotFound";
    public const string RunNotFound = "ComplianceRolloutRunNotFound";
    public const string PropertyNotInRollout = "ComplianceRolloutPropertyNotInRollout";
    public const string NameInvalid = "ComplianceRolloutNameInvalid";
    public const string StartDateInPast = "ComplianceRolloutStartDateInPast";
    public const string GroupRequired = "ComplianceRolloutGroupRequired";
    public const string StartHourInvalid = "ComplianceRolloutStartHourInvalid";
    public const string DurationInvalid = "ComplianceRolloutDurationInvalid";
    public const string PropertiesRequired = "ComplianceRolloutPropertiesRequired";
    public const string PropertyNotFound = "ComplianceRolloutPropertyNotFound";
    public const string GroupHasNoMembers = "ComplianceRolloutGroupHasNoMembers";
    public const string PropertyBusy = "ComplianceRolloutPropertyBusy";

    /// <summary>Shown for a control task that could not be made; the exception goes only to Sentry and the log.</summary>
    public const string TaskNotCreated = "ComplianceRolloutTaskNotCreated";

    /// <summary>Shown for a control an unexpected error stopped during a run.</summary>
    public const string ControlNotProcessed = "ComplianceRolloutControlNotProcessed";
}
