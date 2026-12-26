#nullable enable
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;

/// <summary>One place of a property's tree as "Compliance (ny)" sees it, with its live Compliance places below.</summary>
public sealed class PropertyLocationModel
{
    public int Id { get; set; }
    public int? ParentId { get; set; }
    public PropertyLocationKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }

    /// <summary>The modules with a live row on the place; Compliance is always one of them.</summary>
    public List<LocationModule> Modules { get; set; } = new();

    /// <summary>Controls on this place (not below it) that are not closed.</summary>
    public int LiveControlCount { get; set; }

    public List<PropertyLocationModel> Children { get; set; } = new();
}

public sealed class PropertyLocationCreateModel
{
    public int? ParentId { get; set; }
    public PropertyLocationKind Kind { get; set; }
    public string Name { get; set; } = string.Empty;
}

public sealed class PropertyLocationUpdateModel
{
    public int? ParentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int SortOrder { get; set; }

    /// <summary>
    /// 6c: "Omdøb" on "Opgaven '&lt;navn&gt;' omdøbes også for medarbejderne". A rename of a tank's area is refused
    /// without it while the shared-areas switch is on; anything else ignores it.
    /// </summary>
    public bool ConfirmTaskRename { get; set; }
}
