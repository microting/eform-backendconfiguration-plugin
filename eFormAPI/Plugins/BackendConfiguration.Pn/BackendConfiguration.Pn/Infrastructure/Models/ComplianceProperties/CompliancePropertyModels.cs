#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceProperties;

using System.Collections.Generic;

/// <summary>"Compliance (ny)" › "Ejendomme" (R7): the overview.</summary>
public sealed class PropertyOverviewModel
{
    /// <summary>Every live property, whatever the filters ("Viser x af y").</summary>
    public int Total { get; set; }

    /// <summary>The postcodes of every live property, for "Alle postnumre (n)".</summary>
    public List<PropertyZipCodeModel> ZipCodes { get; set; } = [];

    public List<PropertyOverviewRow> Items { get; set; } = [];
}

public sealed class PropertyZipCodeModel
{
    public string Zip { get; set; } = "";

    /// <summary>The most common City among the properties with this postcode.</summary>
    public string? City { get; set; }

    public int Count { get; set; }
}

public sealed class PropertyOverviewRow
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public string? Street { get; set; }
    public string? ZipCode { get; set; }
    public string? City { get; set; }
    public string? Chr { get; set; }
    public string? Cvr { get; set; }
    public string? OwnerName { get; set; }

    /// <summary>The open, typed, top-level areas (as Opsætning counts them).</summary>
    public int OpenTypedAreaCount { get; set; }

    /// <summary>The type colour of the first five of those areas.</summary>
    public List<string?> TypeColours { get; set; } = [];

    /// <summary>"Klar til drift" (N5): the items done and the items shown, from the card's rule.</summary>
    public int ReadyCount { get; set; }

    public int ReadyTotal { get; set; }
}

public sealed class PropertyOverviewRequest
{
    public string? Search { get; set; }
    public string? Zip { get; set; }
}

/// <summary>"Ny ejendom" and "Redigér ejendom". <see cref="LanguageIds"/> is read on create only.</summary>
public sealed class PropertySaveModel
{
    public string? Street { get; set; }
    public string? ZipCode { get; set; }
    public string? City { get; set; }
    public string? Name { get; set; }
    public string? Chr { get; set; }
    public string? Cvr { get; set; }
    public string? OwnerName { get; set; }
    public List<int> LanguageIds { get; set; } = [];
}

public sealed class PropertySaveResultModel
{
    public int Id { get; set; }
}

public sealed class CvrLookupResultModel
{
    /// <summary>The company's name, or null when the lookup found nothing or failed.</summary>
    public string? OwnerName { get; set; }
}

/// <summary>"Slet ejendom" (EM-2): what uses the property; the delete is refused while the list is not empty.</summary>
public sealed class PropertyUsageModel
{
    public List<PropertyUsageItem> Items { get; set; } = [];
}

public sealed class PropertyUsageItem
{
    /// <summary>One of <see cref="PropertyUsageKeys"/>.</summary>
    public string Key { get; set; } = "";

    public int Count { get; set; }
}

/// <summary>The kinds of use the dialog names, in its order.</summary>
public static class PropertyUsageKeys
{
    public const string Workers = "workers";
    public const string Controls = "controls";
    public const string Rollouts = "rollouts";
    public const string Areas = "areas";
    public const string AdhocTasks = "adhocTasks";
    public const string Tasks = "tasks";
    public const string Files = "files";
    public const string TailBite = "tailBite";
}
