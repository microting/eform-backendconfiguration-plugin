#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

/// <summary>
/// A worker's three-character initials (R9). The base is the first letter of the first name and the first two letters of
/// the last name (Mette Lund → MLU); a clash with any stored initials, resigned and removed workers included, replaces
/// the end with the lowest free number (ML2 … ML9, then M10 … M99). Computed once and never changed by a rename.
/// </summary>
public static class WorkerInitials
{
    public const int Length = 3;

    private static readonly CultureInfo Danish = CultureInfo.GetCultureInfo("da-DK");

    /// <summary>The base initials: upper case letters only (Æ, Ø, Å kept), padded from the other name, then with X.</summary>
    public static string Base(string? firstName, string? lastName)
    {
        var first = Letters(firstName);
        var last = Letters(lastName);
        // A short last name borrows the first name's next letters, then the last name's (no first name), then X.
        var head = (first.Length > 0 ? first[..1] : "") + (last.Length > 2 ? last[..2] : last);
        var spare = (first.Length > 1 ? first[1..] : "") + (last.Length > 2 ? last[2..] : "");
        return (head + spare + "XXX")[..Length];
    }

    /// <summary>The base, or the first free numbered variant; null when all of them (99) are taken.</summary>
    public static string? Next(string? firstName, string? lastName, IReadOnlySet<string> taken)
    {
        var baseInitials = Base(firstName, lastName);
        return Candidates(baseInitials).FirstOrDefault(candidate => !taken.Contains(candidate));
    }

    /// <summary>The set the clash check compares with: stored initials, upper case.</summary>
    public static HashSet<string> TakenSet(IEnumerable<string?> stored) =>
        new(stored.Where(x => !string.IsNullOrEmpty(x)).Select(x => x!.ToUpperInvariant()), StringComparer.Ordinal);

    private static IEnumerable<string> Candidates(string b)
    {
        yield return b;
        for (var n = 2; n <= 9; n++)
        {
            yield return b[..2] + n.ToString(CultureInfo.InvariantCulture);
        }

        for (var n = 10; n <= 99; n++)
        {
            yield return b[..1] + n.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static string Letters(string? name) =>
        new((name ?? "").Trim().ToUpper(Danish).Where(char.IsLetter).ToArray());
}
