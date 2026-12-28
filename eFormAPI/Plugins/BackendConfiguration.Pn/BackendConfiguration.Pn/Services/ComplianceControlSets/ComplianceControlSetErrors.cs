#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceControlSets;

/// <summary>The localization keys (Resources/localization.json) of the control set and draft refusals.</summary>
public static class ComplianceControlSetErrors
{
    public const string SetNotFound = "ComplianceControlSetNotFound";
    public const string SetNameInvalid = "ComplianceControlSetNameInvalid";
    public const string SetDescriptionTooLong = "ComplianceControlSetDescriptionTooLong";
    public const string SetLocked = "ComplianceControlSetLocked";
    public const string SetNameTaken = "ComplianceControlSetNameTaken";
    public const string SetNoTemplates = "ComplianceControlSetNoTemplates";

    /// <summary>No longer answered: since E1 a set that has run can be deleted (spec E0, call 5).</summary>
    public const string SetInRollout = "ComplianceControlSetInRollout";
    public const string AppliesToInvalid = "ComplianceControlSetAppliesToInvalid";
    public const string FallbackInvalid = "ComplianceControlSetFallbackInvalid";
    public const string TemplateTwice = "ComplianceControlSetTemplateTwice";
    public const string TemplateNotUsable = "ComplianceControlSetTemplateNotUsable";
    public const string TemplateInUse = "ComplianceTemplateInUse";
    public const string TemplateHasLiveLink = "ComplianceTemplateSaveAsDraft";
    public const string DraftNotFound = "ComplianceTemplateDraftNotFound";
}
