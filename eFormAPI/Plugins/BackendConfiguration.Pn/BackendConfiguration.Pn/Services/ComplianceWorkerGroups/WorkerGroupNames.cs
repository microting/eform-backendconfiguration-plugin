#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkerGroups;

using System;
using System.Collections.Generic;
using System.Linq;

/// <summary>
/// The group-name rules of "Compliance (ny)" › "Grupper" (R11): a name is trimmed, 1..255 chars (the SDK column), and
/// equal to another when it is the same ignoring case. Also the fixed names: Miljøteam (M9) and the eight standard
/// groups "Opret standardgrupper" offers (M3), in Skallen's order.
/// </summary>
public static class WorkerGroupNames
{
    public const int MaxLength = 255;
    public const int DescriptionMaxLength = 500;
    public const string Miljoeteam = "Miljøteam";

    public static readonly IReadOnlyList<string> Standard =
    [
        "Teknik og vedligehold", "Foder", "Vask og hygiejne", "Sundhed og medicin", "Levering og logistik", "Gylle",
        "Kontor", "Mark"
    ];

    public static string Normalize(string? name) => (name ?? "").Trim();

    public static bool Same(string? a, string? b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The refusal keys of a name (empty when it is valid); uniqueness is checked against the database.</summary>
    public static List<string> Validate(string? name)
    {
        var normalized = Normalize(name);
        if (normalized.Length == 0)
        {
            return [ComplianceWorkerGroupErrors.NameRequired];
        }

        return normalized.Length > MaxLength ? [ComplianceWorkerGroupErrors.NameTooLong] : [];
    }

    /// <summary>The Ansvarsområde as stored: trimmed, empty is null. Too long is a refusal.</summary>
    public static string? Description(string? description)
    {
        var trimmed = description?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length > DescriptionMaxLength
            ? throw ComplianceTemplates.ComplianceRequestException.BadRequest(ComplianceWorkerGroupErrors.DescriptionTooLong)
            : trimmed;
    }

    /// <summary>The standard names, each marked when one of <paramref name="existing"/> already has it.</summary>
    public static List<(string Name, bool Exists)> Preview(IEnumerable<string> existing)
    {
        var names = existing.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Standard.Select(x => (x, names.Contains(x))).ToList();
    }
}
