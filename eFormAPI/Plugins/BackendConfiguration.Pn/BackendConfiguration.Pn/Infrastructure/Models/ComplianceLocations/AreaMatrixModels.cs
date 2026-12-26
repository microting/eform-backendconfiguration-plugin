#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;

/// <summary>"Ejendomme › Opsætning" (R5): the live properties × the open area types, with a count per cell.</summary>
public sealed class AreaMatrixModel
{
    /// <summary>The open, live types: the columns, in the order of the "Typer" list.</summary>
    public List<AreaMatrixTypeModel> Types { get; set; } = new();

    /// <summary>One page of live properties, by name.</summary>
    public List<AreaMatrixRowModel> Rows { get; set; } = new();

    /// <summary>The live properties that match the search, on every page.</summary>
    public int Total { get; set; }
}

/// <summary>A column of the matrix.</summary>
public sealed class AreaMatrixTypeModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public PropertyLocationKind Kind { get; set; }
    public string? Color { get; set; }
    public int SortOrder { get; set; }
}

/// <summary>A property's row.</summary>
public sealed class AreaMatrixRowModel
{
    public int PropertyId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Address { get; set; }

    /// <summary>Type id → the open top-level areas of that type; only counts above 0.</summary>
    public Dictionary<int, int> Cells { get; set; } = new();

    /// <summary>"+n uden type": the open areas without a type, and those below another area.</summary>
    public int UntypedCount { get; set; }
}
