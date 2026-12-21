#nullable enable
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Infrastructure.Models.ComplianceSharedCalendar;

/// <summary>
/// A property's show-only calendar (spec section 4): its fields are the allow-list, filled field by field by
/// <c>SharedCalendarReader</c>, never copied from the calendar model. No task, planning, case, site, user or tag id,
/// no name of a person, no description, attachment or time of day.
/// </summary>
public sealed class SharedCalendarModel
{
    public string Property { get; set; } = "";

    public List<SharedCalendarSetModel> Sets { get; set; } = [];

    /// <summary>When the answer was made, UTC, to the second ("2026-12-19T08:14:00Z").</summary>
    public string GeneratedAt { get; set; } = "";

    /// <summary>The asked range, "yyyy-MM-dd", Monday to Sunday.</summary>
    public string From { get; set; } = "";

    public string To { get; set; } = "";

    public List<SharedCalendarEntryModel> Entries { get; set; } = [];
}

/// <summary>A control set shown in the answer; <see cref="Key"/> is local to the answer, not a database id.</summary>
public sealed class SharedCalendarSetModel
{
    public int Key { get; set; }

    public string Name { get; set; } = "";
}

/// <summary>One round of a control on its calendar date.</summary>
public sealed class SharedCalendarEntryModel
{
    public const string Done = "done";
    public const string Missed = "missed";
    public const string Upcoming = "upcoming";

    /// <summary>"yyyy-MM-dd": the done date of a done round, else its deadline or moved date.</summary>
    public string Date { get; set; } = "";

    /// <summary>The <see cref="SharedCalendarSetModel.Key"/> of the control's set.</summary>
    public int Set { get; set; }

    /// <summary>The template's top-level folder; null when it has none.</summary>
    public string? Group { get; set; }

    public string Control { get; set; } = "";

    /// <summary>The shared place; null for the whole property.</summary>
    public string? Place { get; set; }

    /// <summary><see cref="Done"/>, <see cref="Missed"/> or <see cref="Upcoming"/>.</summary>
    public string State { get; set; } = Upcoming;

    /// <summary>"yyyy-MM-dd" for a done round, else null.</summary>
    public string? DoneOn { get; set; }
}
