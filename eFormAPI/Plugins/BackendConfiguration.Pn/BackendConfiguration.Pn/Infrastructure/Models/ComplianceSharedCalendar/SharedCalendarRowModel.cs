#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;

/// <summary>A row of the tab "Kalender": a property with a control link.</summary>
public sealed class SharedCalendarRowModel
{
    public int PropertyId { get; set; }

    public string PropertyName { get; set; } = "";

    public string? Chr { get; set; }

    /// <summary>The live sets with a control on the property, locked first, then by name.</summary>
    public List<SharedCalendarSetCountModel> Sets { get; set; } = [];

    /// <summary>The sets the shared calendar shows (the effective sets), in the answer's order; each one is in <see cref="Sets"/>.</summary>
    public List<int> ShownSetIds { get; set; } = [];

    /// <summary>The live link; null while there is none.</summary>
    public SharedCalendarLinkModel? Link { get; set; }
}

/// <summary>A set of a row: its controls on the property and how many of them run.</summary>
public sealed class SharedCalendarSetCountModel
{
    public int ControlSetId { get; set; }

    public string Name { get; set; } = "";

    public bool IsLocked { get; set; }

    public int ControlCount { get; set; }

    public int RunningCount { get; set; }
}

/// <summary>A property's live share link (p5s2).</summary>
public sealed class SharedCalendarLinkModel
{
    public string Code { get; set; } = "";

    public DateTime CreatedAt { get; set; }

    /// <summary>The link's last working day, date only as <c>yyyy-MM-dd</c>; null when it does not expire.</summary>
    public string? ExpiresAt { get; set; }
}
