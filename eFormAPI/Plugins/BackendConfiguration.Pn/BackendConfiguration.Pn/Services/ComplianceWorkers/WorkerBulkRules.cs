#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System.Collections.Generic;
using System.Linq;
using Infrastructure.Models.ComplianceWorkers;

/// <summary>
/// R13's bulk "Tildel", kept pure: what a worker's groups or properties become in each mode, and what they lose
/// (the pre-check's input). Spec 2026-12-26-compliance-bulk-assign-r13-design.md, "What each mode changes".
/// </summary>
internal static class WorkerBulkRules
{
    /// <summary>The ids after the change: add = current ∪ chosen, replace = chosen, remove = current − chosen.</summary>
    public static List<int> After(IEnumerable<int> current, IReadOnlyCollection<int> chosen, string mode) => mode switch
    {
        WorkerBulkModes.Replace => chosen.Distinct().ToList(),
        WorkerBulkModes.Remove => current.Except(chosen).ToList(),
        _ => current.Union(chosen).ToList()
    };

    /// <summary>The ids the worker has now and not after the change.</summary>
    public static List<int> Lost(IReadOnlyCollection<int> current, IReadOnlyCollection<int> chosen, string mode)
        => current.Except(After(current, chosen, mode)).ToList();

    /// <summary>The refusal keys of a properties or groups call, in order; <paramref name="removeAllowed"/> for groups.</summary>
    public static List<string> Validate(IReadOnlyCollection<int>? siteIds, IReadOnlyCollection<int>? ids, string? mode,
        bool removeAllowed)
    {
        var errors = new List<string>();
        if (siteIds is not { Count: > 0 })
        {
            errors.Add(ComplianceWorkerErrors.NotFound);
        }

        if (ids is not { Count: > 0 })
        {
            errors.Add(ComplianceWorkerErrors.BulkNothingChosen);
        }

        var modeValid = mode is WorkerBulkModes.Add or WorkerBulkModes.Replace
            || (removeAllowed && mode is WorkerBulkModes.Remove);
        if (!modeValid)
        {
            errors.Add(ComplianceWorkerErrors.BulkModeInvalid);
        }

        return errors;
    }
}
