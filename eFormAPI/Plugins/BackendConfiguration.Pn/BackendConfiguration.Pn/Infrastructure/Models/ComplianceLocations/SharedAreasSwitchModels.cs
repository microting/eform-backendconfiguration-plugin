#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceLocations;

/// <summary>"Brug fælles områder i Adhoc og flydelag": the setting and its latest switch-on run.</summary>
public sealed class SharedAreasSwitchModel
{
    public bool Enabled { get; set; }

    /// <summary>The latest finished switch-on, or null.</summary>
    public SharedAreasSwitchRunModel? LastRun { get; set; }
}

/// <summary>The request of <c>PUT shared-areas/switch</c>.</summary>
public sealed class SharedAreasSwitchSetModel
{
    public bool Enabled { get; set; }
}

/// <summary>One switch-on: how many places were linked to an existing area, how many areas were made, how many failed.</summary>
public sealed class SharedAreasSwitchRunModel
{
    public int Id { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public int StartedByUserId { get; set; }
    public int Linked { get; set; }
    public int Created { get; set; }
    public int Failed { get; set; }
    public string? ErrorText { get; set; }
}

/// <summary>What turning the switch on would do on one property ("3 områder knyttes til eksisterende, 2 oprettes").</summary>
public sealed class SharedAreasSwitchPreviewModel
{
    public int PropertyId { get; set; }
    public string PropertyName { get; set; } = string.Empty;
    public int Linked { get; set; }
    public int Created { get; set; }
}

/// <summary>The preview of every property that has something to link.</summary>
public sealed class SharedAreasSwitchPreviewListModel
{
    public List<SharedAreasSwitchPreviewModel> Properties { get; set; } = new();
}
