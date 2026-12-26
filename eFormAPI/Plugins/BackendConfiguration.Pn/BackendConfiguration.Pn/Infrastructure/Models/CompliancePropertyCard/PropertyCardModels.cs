#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.CompliancePropertyCard;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;

/// <summary>"Compliance (ny)" › "Ejendomme" › ‹navn› (R6): the card's header and "Stamdata".</summary>
public sealed class PropertyCardModel
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    /// <summary>The free address every property has; the structured fields are null on rows made before N2.</summary>
    public string? Address { get; set; }
    public string? Street { get; set; }
    public string? ZipCode { get; set; }
    public string? City { get; set; }
    public string? Chr { get; set; }
    public string? Cvr { get; set; }
    public string? OwnerName { get; set; }
}

/// <summary>Why "Genåbn" is not offered on a closed area (R3's refusals).</summary>
public static class PropertyCardReopenBlock
{
    /// <summary>The area above is closed: reopen that one first.</summary>
    public const string Parent = "parent";

    /// <summary>The area, or one closed with it, has a closed type.</summary>
    public const string Type = "type";
}

/// <summary>One row of "Afsluttede (n)".</summary>
public sealed class PropertyCardClosedAreaModel
{
    public int Id { get; set; }
    public int? ParentId { get; set; }
    public string Name { get; set; } = "";
    public PropertyLocationKind Kind { get; set; }
    public int? AreaTypeId { get; set; }
    public DateTime ClosedAt { get; set; }

    /// <summary>Null when "Genåbn" would go through, else a <see cref="PropertyCardReopenBlock"/> value.</summary>
    public string? ReopenBlockedBy { get; set; }
}

/// <summary>"Kontroller": the Program rollouts that cover the property and their live controls on it.</summary>
public sealed class PropertyCardControlsModel
{
    public List<PropertyCardRolloutModel> Rollouts { get; set; } = [];
    public int LiveControlCount { get; set; }
}

public sealed class PropertyCardRolloutModel
{
    public int RolloutId { get; set; }
    public string Name { get; set; } = "";
    public string ControlSetName { get; set; } = "";
    public int LiveControlCount { get; set; }
}
