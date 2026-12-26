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

    /// <summary>
    /// Who the browser draft (N3) belongs to: a hash of the tenant's database and the user, so two users or tenants in
    /// one browser never share a draft.
    /// </summary>
    public string DraftScope { get; set; } = string.Empty;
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

/// <summary>"Godkend og overfør" (N3): the browser draft's changed cells.</summary>
public sealed class AreaMatrixApplyModel
{
    public List<AreaMatrixChangeModel>? Changes { get; set; }
}

/// <summary>One changed cell: the count the draft wants, and the count it saw.</summary>
public sealed class AreaMatrixChangeModel
{
    public int PropertyId { get; set; }
    public int TypeId { get; set; }
    public int TargetCount { get; set; }

    /// <summary>The cell's count when the draft changed it; the server refuses the cell when it is no longer so.</summary>
    public int ExpectedCount { get; set; }

    /// <summary>Which of the cell's areas to close, when the count goes down; required when the cell holds 2 or more.</summary>
    public List<int>? CloseLocationIds { get; set; }
}

/// <summary>What "Godkend og overfør" did.</summary>
public sealed class AreaMatrixApplyResult
{
    /// <summary>The areas added, over every applied cell.</summary>
    public int Added { get; set; }

    /// <summary>The areas closed, over every applied cell.</summary>
    public int Closed { get; set; }

    public List<AreaMatrixAppliedCell> Applied { get; set; } = new();
    public List<AreaMatrixRefusedCell> Refused { get; set; } = new();
}

/// <summary>A cell written as the draft wanted.</summary>
public sealed class AreaMatrixAppliedCell
{
    public int PropertyId { get; set; }
    public int TypeId { get; set; }
    public int Added { get; set; }
    public int Closed { get; set; }

    /// <summary>A type default the property could not take, as the single create says it; "" for none.</summary>
    public string Note { get; set; } = string.Empty;
}

/// <summary>A cell left as it was, and why.</summary>
public sealed class AreaMatrixRefusedCell
{
    public int PropertyId { get; set; }
    public int TypeId { get; set; }

    /// <summary>The refusal's localization key(s), comma separated.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>The refusal as the screen shows it.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>The name of the area that refused, or "".</summary>
    public string Detail { get; set; } = string.Empty;
}

/// <summary>An area a matrix cell counts.</summary>
public sealed class AreaMatrixCellAreaModel
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
}
