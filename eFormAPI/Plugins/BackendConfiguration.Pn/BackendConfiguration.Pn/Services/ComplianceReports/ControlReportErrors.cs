namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// Localization keys of the control reports' refusals. A missing set and an invalid period reuse the Status tab's
/// keys, and a failed render reuses the platform's report-generation message.
/// </summary>
internal static class ControlReportErrors
{
    public const string SetNotFound = ComplianceStatus.ComplianceStatusErrors.SetNotFound;
    public const string InvalidPeriod = ComplianceStatus.ComplianceStatusErrors.InvalidPeriod;
    public const string PropertyNotInSet = "ControlReportPropertyNotInSet";
    public const string NoControls = "ControlReportNoControls";
    public const string TooManyProperties = "ControlReportTooManyProperties";
    public const string RenderFailed = "ErrorWhileGeneratingReportFile";
}
