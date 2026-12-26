#nullable enable
using System;
using System.Collections.Generic;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>The text of a field or option label at a round's done date, from the SDK's translation versions. Pure.</summary>
internal static class ControlLabelHistory
{
    /// <summary>
    /// The text of the highest version whose <c>UpdatedAt</c> is before the end of the done day (the text in force at
    /// the end of that day), else <paramref name="current"/>. The caller leaves out rows with no version or no time.
    /// </summary>
    internal static string LabelAt(IReadOnlyList<(int Version, DateTime UpdatedAt, string Text)> versions,
        DateTime doneDate, string current)
    {
        var end = doneDate.Date.AddDays(1);
        var found = false;
        var best = (Version: int.MinValue, UpdatedAt: DateTime.MinValue, Text: current);
        foreach (var (version, updatedAt, text) in versions)
        {
            if (updatedAt >= end || (found && version <= best.Version))
            {
                continue;
            }

            best = (version, updatedAt, text);
            found = true;
        }

        return best.Text;
    }
}
