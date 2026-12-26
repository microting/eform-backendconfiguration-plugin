#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.Collections.Generic;
using System.Linq;
using Infrastructure.Models.ComplianceWorkers;

/// <summary>
/// The rules of "Medarbejdere › Opsætning" (R12), pure: which writable cell the shared saves would refuse, and the
/// request's validation. The screen locks a cell by the same rule the PUT refuses it with.
/// </summary>
public static class WorkerFunctionRules
{
    /// <summary>As the area matrix (N3).</summary>
    public const int MaxChanges = 5000;

    /// <summary>What the lock rules read about one worker.</summary>
    public sealed record Facts(bool HasProperty, bool HasOpenAdhocTasks, bool HasLoginEmail, bool IsChemicalAdmin,
        bool HasOtherChemicalRights);

    /// <summary>The refusal key of turning <paramref name="fn"/> to <paramref name="target"/>, or null.</summary>
    public static string? Lock(string fn, bool target, Facts facts) => fn switch
    {
        WorkerFunctionNames.Adhoc when target && !facts.HasProperty => ComplianceWorkerErrors.FunctionsNoProperty,
        WorkerFunctionNames.Adhoc when !target && facts.HasOpenAdhocTasks => ComplianceWorkerErrors.FunctionsAdhocOpenTasks,
        WorkerFunctionNames.Archive when target && !facts.HasLoginEmail => ComplianceWorkerErrors.FunctionsArchiveNeedsLogin,
        WorkerFunctionNames.Chemical when target && !facts.HasProperty => ComplianceWorkerErrors.FunctionsNoProperty,
        // Kemi option B: an untick clears View and Register only, and Admin would keep access.
        WorkerFunctionNames.Chemical when !target && facts.IsChemicalAdmin => ComplianceWorkerErrors.FunctionsChemicalAdmin,
        // Remove, Stock and ManageLocations are honoured without View, so the untick would leave real Kemi rights.
        WorkerFunctionNames.Chemical when !target && facts.HasOtherChemicalRights => ComplianceWorkerErrors.FunctionsChemicalRights,
        _ => null
    };

    /// <summary>
    /// The lock the screen shows: the rule for the one change the cell can make (the opposite of
    /// <paramref name="current"/>).
    /// </summary>
    public static string? LockOfCell(string fn, bool current, Facts facts) => Lock(fn, !current, facts);

    /// <summary>
    /// A real login address: not blank and not the old dialog's generated "…_invalid@…" placeholder,
    /// which the old dialog refuses for Arkiv.
    /// </summary>
    public static bool IsLoginEmail(string? email) =>
        !string.IsNullOrWhiteSpace(email) && !email.Contains("invalid", StringComparison.OrdinalIgnoreCase);

    /// <summary>The request's errors (a 400 for the whole request); empty when it may run.</summary>
    public static List<string> Validate(IReadOnlyCollection<WorkerFunctionChange>? changes)
    {
        if (changes is not { Count: > 0 } || changes.Any(x => x == null))
        {
            return [ComplianceWorkerErrors.FunctionsNothingChanged];
        }

        if (changes.Count > MaxChanges)
        {
            return [ComplianceWorkerErrors.FunctionsTooManyChanges];
        }

        if (changes.Any(x => !WorkerFunctionNames.Writable.Contains(x.Fn)))
        {
            return [ComplianceWorkerErrors.FunctionsNotWritable];
        }

        return changes.GroupBy(x => (x.SiteId, x.Fn)).Any(g => g.Count() > 1)
            ? [ComplianceWorkerErrors.FunctionsDuplicateCell]
            : [];
    }
}
