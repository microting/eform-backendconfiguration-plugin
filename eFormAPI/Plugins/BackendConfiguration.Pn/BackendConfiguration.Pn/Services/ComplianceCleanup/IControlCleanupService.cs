#nullable enable
using System.Threading;
using System.Threading.Tasks;

namespace BackendConfiguration.Pn.Services.ComplianceCleanup;

/// <summary>What deleting a property leaves behind in the Compliance module's controls (section 9 of the design).</summary>
public interface IControlCleanupService
{
    /// <summary>
    /// Not gated by the switch: it is driven by rows that exist only where controls were made. A tenant with none costs
    /// one existence query. Never throws: a failure goes to Sentry and the log, the property delete stands, and a later
    /// call finishes the work (every step reads only what is still live).
    /// </summary>
    Task PropertyDeletedAsync(int propertyId, CancellationToken ct = default);

    /// <summary>
    /// Runs <see cref="PropertyDeletedAsync"/> for every removed property that still has live rows: a clean-up that
    /// failed, or a property delete that stopped before it. Idempotent; one query when there is nothing left. Never
    /// throws. Returns how many properties it ran for.
    /// </summary>
    Task<int> SweepRemovedPropertiesAsync(CancellationToken ct = default);
}
