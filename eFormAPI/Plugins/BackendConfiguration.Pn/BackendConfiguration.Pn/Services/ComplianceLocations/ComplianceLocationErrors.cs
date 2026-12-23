#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceLocations;

/// <summary>The localization keys (Resources/localization.json) of the place refusals.</summary>
public static class ComplianceLocationErrors
{
    public const string PropertyNotFound = "ComplianceLocationPropertyNotFound";
    public const string LocationNotFound = "ComplianceLocationNotFound";
    public const string NameInvalid = "ComplianceLocationNameInvalid";
    public const string NameTaken = "ComplianceLocationNameTaken";
    public const string KindInvalid = "ComplianceLocationKindInvalid";
    public const string ParentInvalid = "ComplianceLocationParentInvalid";
    public const string HasLiveControls = "ComplianceLocationHasLiveControls";
    public const string TankNotOffered = "ComplianceLocationTankNotOffered";
    public const string ChangedMeanwhile = "ComplianceLocationChangedMeanwhile";
}
