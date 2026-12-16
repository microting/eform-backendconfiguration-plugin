namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;

/// <summary>
/// One-off, idempotent data fixes run per tenant by the fleet scripts through the owner-only admin routes - never
/// plugin startup code. A dry run counts and writes nothing.
/// </summary>
public interface IAdhocAdminService
{
    /// <summary>
    /// Spec §7.3: every task with a legacy Deadline and no DeadlineDate gets its date - the date part of a 00:00:00
    /// value (web wall clock), else the value's date in the tenant zone. Direct column update: no Version row, no
    /// EditVersion, no UpdatedAt.
    /// </summary>
    Task<AdhocDeadlineBackfillResult> BackfillDeadlinesAsync(bool dryRun);

    /// <summary>
    /// The WS-C D5 statement on AdhocTasks and AdhocTaskVersions: rows an old build left at New with Completed or
    /// Archived set move to Done or Archived. Rows already off New are untouched.
    /// </summary>
    Task<AdhocStatusResyncResult> ResyncStatusAsync(bool dryRun);

    /// <summary>
    /// Phase 5 (spec §6.4): writes the AdhocLegacyMigrationRequest row ("dryRun" or "run"); the background worker picks
    /// it up within a minute. Runs nothing itself.
    /// </summary>
    Task RequestLegacyMigrationAsync(bool dryRun);

    /// <summary>The pending request, the last report and the AdhocLegacyMigrated flag.</summary>
    Task<AdhocLegacyMigrationStatus> LegacyMigrationStatusAsync();
}
