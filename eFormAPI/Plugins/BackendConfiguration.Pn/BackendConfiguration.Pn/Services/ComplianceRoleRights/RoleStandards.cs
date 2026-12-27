#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceRoleRights;

using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using Infrastructure.Models.ComplianceWorkers;

/// <summary>
/// The role standards (R17b, R17-standard B, spec 2026-12-27-compliance-r17-role-rights-design.md): the writable
/// functions each seeded role gives by default, keyed by <c>WorkerRole.Key</c>. Microting owns the list; the read-only
/// functions are never applied. An unknown key has no standard, so its worker keeps today's flags.
/// </summary>
public static class RoleStandards
{
    private static readonly FrozenSet<string> Top =
        FrozenSet.Create(StringComparer.Ordinal, WorkerFunctionNames.Adhoc, WorkerFunctionNames.Archive,
            WorkerFunctionNames.Chemical);

    private static readonly FrozenSet<string> Section =
        FrozenSet.Create(StringComparer.Ordinal, WorkerFunctionNames.Adhoc, WorkerFunctionNames.Chemical);

    private static readonly FrozenSet<string> Staff = FrozenSet.Create(StringComparer.Ordinal, WorkerFunctionNames.Adhoc);

    private static readonly FrozenDictionary<string, FrozenSet<string>> ByRoleKey =
        new Dictionary<string, FrozenSet<string>>(StringComparer.Ordinal)
        {
            ["owner"] = Top,
            ["production-manager"] = Top,
            ["operations-manager"] = Top,
            ["section-manager"] = Section,
            ["employee"] = Staff,
            ["apprentice"] = Staff
        }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The role keys with a standard.</summary>
    public static IEnumerable<string> RoleKeys => ByRoleKey.Keys;

    /// <summary>The standard of the role, or null for no role or an unknown key.</summary>
    public static IReadOnlySet<string>? For(string? roleKey) =>
        roleKey != null && ByRoleKey.TryGetValue(roleKey, out var standard) ? standard : null;

    /// <summary>
    /// The spec's effective-value rule, pinned by the unit tests; the sync and Opsætning follow it through
    /// <see cref="Target"/> and the stored own choices. What a function shows and enforces: with the switch off or no
    /// standard, today's flag; otherwise the own choice, or the role's standard when there is none.
    /// </summary>
    public static bool Effective(string fn, bool flag, bool switchOn, IReadOnlySet<string>? standard, bool? ownChoice) =>
        !switchOn || standard == null ? flag : ownChoice ?? standard.Contains(fn);

    /// <summary>
    /// The value a sync writes into the flag of <paramref name="fn"/> for a worker who now has the standard
    /// <paramref name="after"/>.
    /// <para><paramref name="before"/> null (the switch is turned on, or the worker had no standard): gains only. A
    /// flag that is on stays on, and a flag that is off follows the standard (R17-switchon A).</para>
    /// <para>Otherwise (a role change): a flag that has an own choice, or that differs from the old standard (it was
    /// changed elsewhere), is kept; any other flag follows the new standard.</para>
    /// </summary>
    public static bool Target(string fn, bool flag, bool? ownChoice, IReadOnlySet<string>? before,
        IReadOnlySet<string> after)
    {
        if (before == null)
        {
            return flag || after.Contains(fn);
        }

        if (ownChoice != null || flag != before.Contains(fn))
        {
            return flag;
        }

        return after.Contains(fn);
    }
}
