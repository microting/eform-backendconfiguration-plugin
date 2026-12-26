#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.CompliancePropertyCard;

using System.Collections.Generic;

/// <summary>"Klar til drift: n af m" (N5): the items of one property, in the card's order.</summary>
public sealed class PropertyReadinessModel
{
    public int ReadyCount { get; set; }
    public int ReadyTotal { get; set; }
    public List<PropertyReadinessItem> Items { get; set; } = [];

    /// <summary>Set while Miljøteam is ok: "Vælg fra Miljøteam" then opens "Tildel Miljøteam" on the property.</summary>
    public int? MiljoeteamTagId { get; set; }
}

public sealed class PropertyReadinessItem
{
    /// <summary>One of <see cref="PropertyReadinessKeys"/>; the client holds the texts.</summary>
    public string Key { get; set; } = "";

    public bool Ok { get; set; }
}

/// <summary>The items, in the card's order. The eBoard item stays hidden until the eBoard phase.</summary>
public static class PropertyReadinessKeys
{
    public const string MasterData = "masterData";
    public const string Areas = "areas";
    public const string Workers = "workers";
    public const string Miljoeteam = "miljoeteam";
    public const string Controls = "controls";
}
