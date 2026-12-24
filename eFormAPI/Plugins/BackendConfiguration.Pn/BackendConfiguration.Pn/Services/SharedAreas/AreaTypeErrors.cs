#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

/// <summary>The localization keys (Resources/localization.json) of the area-type refusals and notes.</summary>
public static class AreaTypeErrors
{
    public const string NameInvalid = "AreaTypeNameInvalid";
    public const string NameTaken = "AreaTypeNameTaken";
    public const string ColorInvalid = "AreaTypeColorInvalid";
    public const string ModuleNotAllowed = "AreaTypeModuleNotAllowed";
    public const string NotFound = "AreaTypeNotFound";
    public const string Closed = "AreaTypeClosed";
    public const string InUse = "AreaTypeInUse";
    public const string KindLockedByCompliance = "AreaTypeKindLockedByCompliance";
    public const string KindLockedByTailBite = "AreaTypeKindLockedByTailBite";

    /// <summary>A note, not a refusal: a default the property does not offer; "{0}" is the module's name.</summary>
    public const string DefaultNotOnProperty = "AreaTypeDefaultNotOnProperty";

    /// <summary>A note, not a refusal: a default the parent area does not use; "{0}" is the module's name.</summary>
    public const string DefaultNotOnParent = "AreaTypeDefaultNotOnParent";

    /// <summary>A note, not a refusal: a requested module the type's kind may not carry; "{0}" is the module's name.</summary>
    public const string DefaultNotForKind = "AreaTypeDefaultNotForKind";
}
