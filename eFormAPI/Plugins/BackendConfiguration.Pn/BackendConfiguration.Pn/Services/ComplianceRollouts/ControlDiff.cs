#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.ComplianceRollouts;

/// <summary>What differs between what a rollout last wrote on a control and what it wants now.</summary>
[Flags]
public enum ControlDifference
{
    None = 0,
    Name = 1,
    Form = 2,
    Rhythm = 4,
    Group = 8,

    /// <summary>The planned start date (E2); compared on a NotStarted control only, a started one keeps its own.</summary>
    StartDate = 16
}

/// <summary>
/// The comparison a re-run makes (spec section 5, C4). It is with what the rollout last WROTE (the link's
/// Written* values), never with the task, so an edit an administrator made in today's task list is not reset.
/// </summary>
internal static class ControlDiff
{
    /// <summary>
    /// Changes a NotStarted control gets at once and a Running or Paused one only on "Anvend": rhythm, group and,
    /// since René's ruling of 18 Dec, the name. A new form is applied at once.
    /// </summary>
    internal const ControlDifference WaitsForApply =
        ControlDifference.Rhythm | ControlDifference.Group | ControlDifference.Name;

    internal static ControlDifference Compare(ControlTaskLink link, DesiredControl desired)
    {
        var difference = ControlDifference.None;
        if (!string.Equals(link.WrittenName, desired.DanishName, StringComparison.Ordinal))
        {
            difference |= ControlDifference.Name;
        }

        if (link.WrittenCheckListId != desired.CheckListId)
        {
            difference |= ControlDifference.Form;
        }

        if (desired.Rhythm is { } rhythm &&
            (rhythm.RepeatType != link.WrittenRepeatType || rhythm.RepeatEvery != link.WrittenRepeatEvery))
        {
            difference |= ControlDifference.Rhythm;
        }

        if (link.WrittenWorkerTagId != desired.WorkerTagId)
        {
            difference |= ControlDifference.Group;
        }

        if (desired.PlannedStartDate is { } planned && link.State == ControlState.NotStarted
                                                    && link.PlannedStartDate?.Date != planned.Date)
        {
            difference |= ControlDifference.StartDate;
        }

        return difference;
    }

    /// <summary>
    /// One Danish line per difference, in the order name, form, rhythm, group: "Navn: A → B", "Hver uge → Hver måned".
    /// A group shows by its name when <paramref name="groupName"/> knows it, otherwise by its id.
    /// </summary>
    /// <summary>The start of the name's line, "Navn: A → B".</summary>
    internal const string NameLinePrefix = "Navn: ";

    private static string DanishDate(DateTime? date) => date?.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) ?? "–";

    internal static IReadOnlyList<string> Describe(ControlDifference difference, ControlTaskLink link,
        DesiredControl desired, Func<int, string?>? groupName = null)
    {
        var lines = new List<string>();
        if (difference.HasFlag(ControlDifference.Name))
        {
            lines.Add($"{NameLinePrefix}{link.WrittenName} → {desired.DanishName}");
        }

        if (difference.HasFlag(ControlDifference.Form))
        {
            lines.Add("Nyt skema");
        }

        if (difference.HasFlag(ControlDifference.Rhythm) && desired.Rhythm is { } rhythm)
        {
            var written = new ControlRhythm(link.WrittenRepeatType, link.WrittenRepeatEvery);
            lines.Add($"{ControlRhythmText.Danish(written)} → {ControlRhythmText.Danish(rhythm)}");
        }

        if (difference.HasFlag(ControlDifference.Group))
        {
            Func<int, string> groupLabel = id => groupName?.Invoke(id) ?? $"#{id}";
            lines.Add($"Gruppe: {groupLabel(link.WrittenWorkerTagId)} → {groupLabel(desired.WorkerTagId)}");
        }

        if (difference.HasFlag(ControlDifference.StartDate) && desired.PlannedStartDate is { } planned)
        {
            lines.Add($"Startdato: {DanishDate(link.PlannedStartDate)} → {DanishDate(planned)}");
        }

        return lines;
    }
}
