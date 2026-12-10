#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Threading;
using System.Threading.Tasks;
using Access;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

/// <summary>
/// Spec §6.4: each minute reads the AdhocLegacyMigrationRequest row ("dryRun" or "run"), writes the report as running,
/// clears the request, runs the migrator in a new scope and writes the final report. Runs inside the tenant's plugin
/// so nothing depends on a request timeout. Never two passes at once: a guard in the process plus the cleared row.
/// </summary>
public sealed class AdhocLegacyMigrationWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<AdhocLegacyMigrationWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _passGuard = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval, timeProvider);
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogError(e, "AdhocLegacyMigrationWorker: poll failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>One poll: does nothing without a request, else runs the requested pass. Returns whether a request was handled.</summary>
    internal async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        if (!await _passGuard.WaitAsync(0, ct).ConfigureAwait(false))
        {
            return false;
        }

        try
        {
            bool dryRun;
            var startedAt = timeProvider.GetUtcNow().UtcDateTime;
            using (var scope = scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>();
                var request = await AdhocSettings.ReadLegacyMigrationRequestAsync(db, ct).ConfigureAwait(false);
                if (request == null)
                {
                    return false;
                }

                if (request is not (AdhocSettings.LegacyMigrationDryRunRequest or AdhocSettings.LegacyMigrationRunRequest))
                {
                    logger.LogWarning("AdhocLegacyMigrationWorker: ignoring unknown request value");
                    await AdhocSettings.ClearLegacyMigrationRequestAsync(db, ct).ConfigureAwait(false);
                    await AdhocSettings.WriteLegacyMigrationReportAsync(db, AdhocLegacyMigrationReportJson.Serialize(
                        new AdhocLegacyMigrationReport
                        {
                            StartedAt = startedAt,
                            FinishedAt = startedAt,
                            State = AdhocLegacyMigrationState.Failed,
                        }), ct).ConfigureAwait(false);
                    return true;
                }

                dryRun = request == AdhocSettings.LegacyMigrationDryRunRequest;
                await AdhocSettings.WriteLegacyMigrationReportAsync(db, AdhocLegacyMigrationReportJson.Serialize(
                    new AdhocLegacyMigrationReport
                    {
                        DryRun = dryRun,
                        StartedAt = startedAt,
                        State = AdhocLegacyMigrationState.Running,
                    }), ct).ConfigureAwait(false);
                await AdhocSettings.ClearLegacyMigrationRequestAsync(db, ct).ConfigureAwait(false);
            }

            var report = await RunMigratorAsync(dryRun, startedAt, ct).ConfigureAwait(false);

            using (var scope = scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>();
                await AdhocSettings.WriteLegacyMigrationReportAsync(db,
                    AdhocLegacyMigrationReportJson.Serialize(report), CancellationToken.None).ConfigureAwait(false);
                if (!dryRun && report.State == AdhocLegacyMigrationState.Done && report.Failed == 0)
                {
                    await AdhocSettings.SetLegacyMigratedAsync(db, true, CancellationToken.None).ConfigureAwait(false);
                }
            }

            return true;
        }
        finally
        {
            _passGuard.Release();
        }
    }

    private async Task<AdhocLegacyMigrationReport> RunMigratorAsync(bool dryRun, DateTime startedAt,
        CancellationToken ct)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var migrator = scope.ServiceProvider.GetRequiredService<IAdhocLegacyMigrator>();
            var report = await migrator.RunAsync(dryRun, ct).ConfigureAwait(false);
            if (report.State == AdhocLegacyMigrationState.Running)
            {
                report.State = AdhocLegacyMigrationState.Done;
            }

            report.FinishedAt ??= timeProvider.GetUtcNow().UtcDateTime;
            return report;
        }
        catch (Exception e)
        {
            logger.LogError(e, "AdhocLegacyMigrationWorker: the {Mode} pass failed",
                dryRun ? "dry-run" : "run");
            return new AdhocLegacyMigrationReport
            {
                DryRun = dryRun,
                StartedAt = startedAt,
                FinishedAt = timeProvider.GetUtcNow().UtcDateTime,
                State = AdhocLegacyMigrationState.Failed,
            };
        }
    }
}

/// <summary>DI wiring of the legacy migration worker.</summary>
public static class AdhocLegacyMigrationRegistration
{
    public static IServiceCollection AddAdhocLegacyMigrationWorker(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AdhocLegacyMigrationWorker>());
        return services;
    }
}
