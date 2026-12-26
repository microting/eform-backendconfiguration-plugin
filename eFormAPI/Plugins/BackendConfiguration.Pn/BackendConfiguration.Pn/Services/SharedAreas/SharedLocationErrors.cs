#nullable enable
namespace BackendConfiguration.Pn.Services.SharedAreas;

/// <summary>
/// The localization keys (Resources/localization.json) of the refusals that only shared areas have. The refusals part 3
/// already had keep their <see cref="ComplianceLocations.ComplianceLocationErrors"/> keys.
/// </summary>
public static class SharedLocationErrors
{
    public const string ModuleNotAllowed = "SharedLocationModuleNotAllowed";
    public const string ModuleKeptBelow = "SharedLocationModuleKeptBelow";
    public const string ModuleInUse = "SharedLocationModuleInUse";
    public const string NeedsModule = "SharedLocationNeedsModule";
    public const string ParentLacksModule = "SharedLocationParentLacksModule";
    public const string HasOpenOutbreak = "SharedLocationHasOpenOutbreak";
    public const string MoveBreaksTailBiteRule = "SharedLocationMoveBreaksTailBiteRule";
    public const string ChangedRefresh = "SharedLocationChangedRefresh";
    public const string AreaClosed = "SharedLocationAreaClosed";
    public const string ParentClosed = "SharedLocationParentClosed";
    public const string NameTakenByClosed = "SharedLocationNameTakenByClosed";
    public const string LiveChemicals = "SharedLocationLiveChemicals";
    public const string LiveAdhocTasks = "SharedLocationLiveAdhocTasks";
    public const string LiveTank = "SharedLocationLiveTank";
    public const string TankAreaMissing = "SharedLocationTankAreaMissing";
    public const string TankAreaNotOutdoor = "SharedLocationTankAreaNotOutdoor";
    public const string ConfirmTaskRename = "SharedLocationConfirmTaskRename";
}
