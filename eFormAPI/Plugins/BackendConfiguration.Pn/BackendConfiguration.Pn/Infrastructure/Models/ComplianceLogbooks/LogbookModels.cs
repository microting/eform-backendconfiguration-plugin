#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceLogbooks;

using System.Collections.Generic;

/// <summary>One live Logbook template on Program's rail (L3): "på N ejendomme".</summary>
public class LogbookListItemModel
{
    public int TemplateId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Live placements on live properties.</summary>
    public int PropertyCount { get; set; }

    /// <summary>Submitted entries, on any property.</summary>
    public int EntryCount { get; set; }
}

/// <summary>One live property in the placements dialog: whether the logbook is on it, and its submitted entries there.</summary>
public class LogbookPlacementModel
{
    public int PropertyId { get; set; }

    public string PropertyName { get; set; } = string.Empty;

    public bool Placed { get; set; }

    public int EntryCount { get; set; }
}

/// <summary>PUT logbooks/{templateId}/placements: the properties the logbook is on afterwards, all of them.</summary>
public class LogbookPlacementsUpdateModel
{
    public List<int> PropertyIds { get; set; } = [];
}
