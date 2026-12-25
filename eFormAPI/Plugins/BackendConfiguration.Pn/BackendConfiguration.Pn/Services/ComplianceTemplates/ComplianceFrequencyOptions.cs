#nullable enable
using System.Collections.Generic;
using System.Linq;
using Microting.eForm.Infrastructure.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The values of "Vis feltet". The editor's list, in its order: Altid (null), Hver uge, Hver 2./3./4. uge,
/// Hver måned, Hver 3./6./12. måned, Aldrig. "Andet …" adds every N days, within <see cref="MaxDays"/>.
/// Nothing else is accepted.
/// </summary>
public static class ComplianceFrequencyOptions
{
    /// <summary>The highest N for "Hver N. dag": a year.</summary>
    public const int MaxDays = 365;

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
        All.Contains((unit, every)) || unit == FieldFrequencyUnit.Day && every is >= 1 and <= MaxDays;
}
