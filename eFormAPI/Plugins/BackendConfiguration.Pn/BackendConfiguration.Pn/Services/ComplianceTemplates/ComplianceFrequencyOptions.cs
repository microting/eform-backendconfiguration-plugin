#nullable enable
using System.Collections.Generic;
using System.Linq;
using Microting.eForm.Infrastructure.Constants;

namespace BackendConfiguration.Pn.Services.ComplianceTemplates;

/// <summary>
/// The values of "Vis feltet" that part 1 supports, in the order the editor offers them: Altid (null), Hver uge,
/// Hver 2./3./4. uge, Hver måned, Hver 3./6./12. måned, Aldrig. Nothing else is accepted.
/// </summary>
public static class ComplianceFrequencyOptions
{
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

    public static bool IsAllowed(FieldFrequencyUnit? unit, int? every) => All.Contains((unit, every));
}
