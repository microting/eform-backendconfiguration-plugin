#nullable enable
using System.Collections.Generic;
using System.Linq;
using Microting.eForm.Infrastructure.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The values of "Vis feltet". The editor's list, in its order: Altid (null), Hver uge, Hver 2./3./4. uge,
/// Hver måned, Hver 3./6./12. måned, Aldrig. "Andet …" adds every N days, weeks or months, within
/// <see cref="MaxDays"/>, <see cref="MaxWeeks"/> and <see cref="MaxMonths"/>. Nothing else is accepted.
/// </summary>
public static class ComplianceFrequencyOptions
{
    /// <summary>The highest N for "Hver N. dag": a year.</summary>
    public const int MaxDays = 365;

    /// <summary>The highest N for "Hver N. uge": a year.</summary>
    public const int MaxWeeks = 52;

    /// <summary>The highest N for "Hver N. måned": two years.</summary>
    public const int MaxMonths = 24;

    public static readonly IReadOnlyList<(FieldFrequencyUnit? Unit, int? Every)> All =
    [
        (null, null),
        (FieldFrequencyUnit.Week, 1),
        (FieldFrequencyUnit.Week, 2),
        (FieldFrequencyUnit.Week, 3),
        (FieldFrequencyUnit.Week, 4),
        (FieldFrequencyUnit.Month, 1),
        (FieldFrequencyUnit.Month, 3),
        (FieldFrequencyUnit.Month, 6),
        (FieldFrequencyUnit.Month, 12),
        (FieldFrequencyUnit.Never, null)
    ];

    public static bool IsAllowed(FieldFrequencyUnit? unit, int? every) =>
        All.Contains((unit, every)) || every >= 1 && every <= MaxEvery(unit);

    /// <summary>The highest N of "Andet …" for the unit; 0 for a unit it does not offer.</summary>
    private static int MaxEvery(FieldFrequencyUnit? unit) => unit switch
    {
        FieldFrequencyUnit.Day => MaxDays,
        FieldFrequencyUnit.Week => MaxWeeks,
        FieldFrequencyUnit.Month => MaxMonths,
        _ => 0
    };
}
