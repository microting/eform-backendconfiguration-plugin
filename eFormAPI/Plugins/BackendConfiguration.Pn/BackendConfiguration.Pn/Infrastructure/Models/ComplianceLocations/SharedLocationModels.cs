#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;

/// <summary>
/// One area of a property's shared tree as "Områder" shows it, whichever module uses it, with the live areas below
/// it. Its JSON is a superset of <see cref="PropertyLocationModel"/>'s.
/// </summary>
public sealed class SharedLocationModel
{
    public int Id { get; set; }
    public int? ParentId { get; set; }
    public PropertyLocationKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }

    /// <summary>The customer's area type of the area; null when it has none.</summary>
    public int? AreaTypeId { get; set; }

    /// <summary>"Bruges i": the modules with a live row on the area, in enum order.</summary>
    public List<LocationModule> Modules { get; set; } = new();

    /// <summary>The modules the area may be used in: what the property offers and the parent uses, plus its own.</summary>
    public List<LocationModule> AllowedModules { get; set; } = new();

    /// <summary>Controls on this area (not below it) that are not closed.</summary>
    public int LiveControlCount { get; set; }

    public List<SharedLocationModel> Children { get; set; } = new();
}

/// <summary>A new area; a superset of <see cref="PropertyLocationCreateModel"/>.</summary>
public sealed class SharedLocationCreateModel
{
    public int? ParentId { get; set; }
    public PropertyLocationKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;

    /// <summary>Null: the parent's modules that the property offers; at the top, Compliance.</summary>
    public List<LocationModule>? Modules { get; set; }

    /// <summary>
    /// The area type to create the area from: the area takes its kind (<see cref="Kind"/> is ignored) and, without
    /// <see cref="Modules"/>, its default modules. Null: an area without a type, as before.
    /// </summary>
    public int? AreaTypeId { get; set; }
}

/// <summary>The body of "set modules": every module the area is to be used in.</summary>
public sealed class SharedLocationModulesModel
{
    public List<LocationModule> Modules { get; set; } = new();
}

/// <summary>The body of "+ / − ‹modul›" on several areas of one property.</summary>
public sealed class SharedLocationBulkModulesModel
{
    public List<int>? LocationIds { get; set; }
    public LocationModule Module { get; set; }

    /// <summary>True ticks the module, false unticks it.</summary>
    public bool Enabled { get; set; }
}

/// <summary>What "+ / − ‹modul›" did, per area.</summary>
public sealed class SharedLocationBulkModulesResult
{
    /// <summary>The areas that now have (or no longer have) the module, in the order they were written.</summary>
    public List<int> Changed { get; set; } = new();

    /// <summary>The areas that already were as wanted.</summary>
    public List<int> Unchanged { get; set; } = new();

    public List<SharedLocationBulkRefusal> Refused { get; set; } = new();
}

/// <summary>An area "+ / − ‹modul›" left as it was, and why.</summary>
public sealed class SharedLocationBulkRefusal
{
    public int LocationId { get; set; }

    /// <summary>The refusal's localization key(s), comma separated, e.g. SharedLocationModuleInUse.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>The refusal as the screen shows it.</summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>The body of "Afslut": whether to close the area's live controls first (else they answer 409).</summary>
public sealed class SharedLocationCloseModel
{
    public bool CloseControls { get; set; }
}
