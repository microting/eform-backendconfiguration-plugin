#nullable enable
using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;

/// <summary>One of the customer's area types, live or closed, as the "Typer" list shows it.</summary>
public sealed class AreaTypeModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public PropertyLocationKind Kind { get; set; }

    /// <summary>An eBoard colour (lowercase), only on a stable type; null when none.</summary>
    public string? Color { get; set; }

    public int SortOrder { get; set; }

    /// <summary>The modules a new area of the type starts with, in enum order.</summary>
    public List<LocationModule> Modules { get; set; } = new();

    /// <summary>Set while the type is closed ("Afslut"): it stays on its areas but cannot be chosen.</summary>
    public DateTime? ClosedAt { get; set; }

    /// <summary>The live properties with at least one live area of the type.</summary>
    public int PropertyCount { get; set; }
}

/// <summary>A new area type.</summary>
public sealed class AreaTypeCreateModel
{
    public string Name { get; set; } = string.Empty;
    public PropertyLocationKind Kind { get; set; }
    public string? Color { get; set; }

    /// <summary>The default modules; null means none.</summary>
    public List<LocationModule>? Modules { get; set; }
}

/// <summary>A change to an area type. Its kind never changes.</summary>
public sealed class AreaTypeUpdateModel
{
    public string Name { get; set; } = string.Empty;
    public string? Color { get; set; }

    /// <summary>The default modules; null leaves them unchanged.</summary>
    public List<LocationModule>? Modules { get; set; }

    public int SortOrder { get; set; }
}

/// <summary>The body of "set type" on a shared area: the type, or null for none.</summary>
public sealed class SharedLocationTypeModel
{
    public int? AreaTypeId { get; set; }
}

/// <summary>The line above the "Typer" list: "n navne · Bruges på n ejendomme".</summary>
public sealed class AreaTypeUsageModel
{
    /// <summary>The open types (not closed, not removed).</summary>
    public int TypeCount { get; set; }

    /// <summary>The live properties with at least one live area of an open type.</summary>
    public int PropertyCount { get; set; }
}
