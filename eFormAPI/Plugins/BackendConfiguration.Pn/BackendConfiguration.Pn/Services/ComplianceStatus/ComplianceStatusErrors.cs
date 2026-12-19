namespace BackendConfiguration.Pn.Services.ComplianceStatus;

/// <summary>Localization keys of the Status tab's refusals. A missing set or control reuses part 3's keys.</summary>
internal static class ComplianceStatusErrors
{
    public const string InvalidPeriod = "ComplianceStatusInvalidPeriod";
    public const string SetNotFound = ComplianceControlSets.ComplianceControlSetErrors.SetNotFound;
    public const string ControlNotFound = CompliancePlanning.CompliancePlanningErrors.ControlNotFound;
}
