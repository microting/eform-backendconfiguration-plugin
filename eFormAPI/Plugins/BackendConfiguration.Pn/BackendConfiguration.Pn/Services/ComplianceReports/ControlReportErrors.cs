namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// Localization keys of the control reports' refusals. A missing set and an invalid period reuse the Status tab's
/// keys, and a failed render reuses the platform's report-generation message. A saved report's name reuses the control
/// set's name rule, and a folder the caller cannot write to the archive upload's refusal.
/// </summary>
internal static class ControlReportErrors
{
    public const string SetNotFound = ComplianceStatus.ComplianceStatusErrors.SetNotFound;
    public const string InvalidPeriod = ComplianceStatus.ComplianceStatusErrors.InvalidPeriod;
    public const string PropertyNotInSet = "ControlReportPropertyNotInSet";
    public const string NoControls = "ControlReportNoControls";
    public const string TooManyProperties = "ControlReportTooManyProperties";
    public const string RenderFailed = "ErrorWhileGeneratingReportFile";
    public const string NameInvalid = ComplianceControlSets.ComplianceControlSetErrors.SetNameInvalid;
    public const string FolderNotFound = "ArchiveFolderNotFound";
    public const string AutoUpdateNotAllowed = "ControlReportAutoUpdateNotAllowed";
    public const string Stopped = "ControlReportStopped";
    public const string ReportNotFound = "ControlReportNotFound";
}
