#nullable enable
using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>The answer rules of a submitted logbook entry (L3): its hits, then their follow-ups.</summary>
public interface ILogbookEntryRules
{
    /// <summary>
    /// Never throws: failures are logged (ids only). Idempotent: a repeat adds nothing (the hits' unique key, the
    /// follow-ups' claim and reference).
    /// </summary>
    Task ProcessSubmittedAsync(int logbookEntryId, CancellationToken ct = default);
}
