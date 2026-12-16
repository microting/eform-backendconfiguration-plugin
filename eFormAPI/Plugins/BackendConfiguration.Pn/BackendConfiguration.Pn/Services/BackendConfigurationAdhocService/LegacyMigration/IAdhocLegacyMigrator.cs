namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Copies the in-scope legacy Task management tasks into Adhoc. Idempotent; a dry run writes nothing; never modifies
/// the legacy tables.
/// </summary>
public interface IAdhocLegacyMigrator
{
    Task<AdhocLegacyMigrationReport> RunAsync(bool dryRun, CancellationToken ct);
}
