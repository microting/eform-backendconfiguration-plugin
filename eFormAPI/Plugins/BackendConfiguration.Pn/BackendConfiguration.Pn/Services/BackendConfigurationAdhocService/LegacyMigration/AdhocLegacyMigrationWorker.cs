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
/// Spec §6.4: each minute reads the AdhocLegacyMigrationRequest row ("dryRun" or "run"), claims it, writes the report as
/// running, runs the migrator in a new scope and writes the final report. Runs inside the tenant's plugin so nothing
/// depends on a request timeout. Never two passes at once: the claim is one conditional UPDATE, so of several pods only
/// one gets the request; a guard in the process covers the same pod.
/// </summary>
public sealed class AdhocLegacyMigrationWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<AdhocLegacyMigrationWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);

    internal static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(1);

    /// <summary>A running report whose heartbeat (else its start) is older than this belongs to a process that ended mid-pass.</summary>
    internal static readonly TimeSpan StaleRunningAfter = TimeSpan.FromMinutes(10);

    internal const string StaleReason = "stale (process ended mid-pass)";
    internal const string UnknownRequestReason = "unknown request value";
    internal const string PassFailedReason = "the pass threw";

    private readonly SemaphoreSlim _passGuard = new(1, 1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield(); // never hold up the host's start
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "AdhocLegacyMigrationWorker: poll failed");
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await Task.Delay(PollInterval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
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
            var startedAt = timeProvider.GetUtcNow().UtcDateTime;
            await FailStaleRunningReportAsync(startedAt, ct).ConfigureAwait(false);

            var request = await TryClaimRequestAsync(ct).ConfigureAwait(false);
            if (request == null)
            {
                return false;
            }

            if (request is not (AdhocSettings.LegacyMigrationDryRunRequest or AdhocSettings.LegacyMigrationRunRequest))
            {
                logger.LogWarning("AdhocLegacyMigrationWorker: ignoring unknown request value");
                await PublishReportAsync(FailedReport(false, startedAt, UnknownRequestReason), CancellationToken.None)
                    .ConfigureAwait(false);
                return true;
            }

            var dryRun = request == AdhocSettings.LegacyMigrationDryRunRequest;
            var running = new AdhocLegacyMigrationReport
            {
                DryRun = dryRun,
                StartedAt = startedAt,
                HeartbeatAt = startedAt,
                State = AdhocLegacyMigrationState.Running,
            };
            await PublishReportAsync(running, ct).ConfigureAwait(false);

            var runningJson = AdhocLegacyMigrationReportJson.Serialize(running);
            AdhocLegacyMigrationReport report;
            using (var passCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                var heartbeat = HeartbeatAsync(running, runningJson, passCts);
                try
                {
                    report = await RunMigratorAsync(dryRun, startedAt, passCts.Token).ConfigureAwait(false);
                }
                finally
                {
                    // The heartbeat must be over before the final report is written, or it could overwrite it.
                    await passCts.CancelAsync().ConfigureAwait(false);
                    runningJson = await heartbeat.ConfigureAwait(false);
                }
            }

            if (!await TryReplaceReportAsync(runningJson, report).ConfigureAwait(false))
            {
                logger.LogWarning("AdhocLegacyMigrationWorker: the report was changed by another process; " +
                                  "the final report is dropped");
                return true;
            }

            if (!dryRun && report.State == AdhocLegacyMigrationState.Done && report.Failed == 0)
            {
                using var scope = scopeFactory.CreateScope();
                await AdhocSettings.MarkLegacyMigratedAsync(
                    scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>(),
                    CancellationToken.None).ConfigureAwait(false);
            }

            return true;
        }
        finally
        {
            _passGuard.Release();
        }
    }

    /// <summary>The request this poll won ("dryRun", "run" or an unknown value), or null when there is none or another pod took it.</summary>
    private async Task<string?> TryClaimRequestAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>();
        var request = await AdhocSettings.ReadLegacyMigrationRequestAsync(db, ct).ConfigureAwait(false);
        return request != null && await AdhocSettings.TryClaimLegacyMigrationRequestAsync(db, request, ct)
            .ConfigureAwait(false)
            ? request
            : null;
    }

    private async Task PublishReportAsync(AdhocLegacyMigrationReport report, CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        await AdhocSettings.WriteLegacyMigrationReportAsync(
            scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>(),
            AdhocLegacyMigrationReportJson.Serialize(report), ct).ConfigureAwait(false);
    }

    private async Task<bool> TryReplaceReportAsync(string expectedJson, AdhocLegacyMigrationReport report)
    {
        using var scope = scopeFactory.CreateScope();
        return await AdhocSettings.TryReplaceLegacyMigrationReportAsync(
            scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>(), expectedJson,
            AdhocLegacyMigrationReportJson.Serialize(report), CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Rewrites the running report with a fresh HeartbeatAt every minute until the pass token is cancelled. Each write
    /// only replaces what this pass last wrote; when that no longer matches (another pod marked the pass stale) it
    /// cancels the pass. Returns the JSON this pass last wrote.
    /// </summary>
    private async Task<string> HeartbeatAsync(AdhocLegacyMigrationReport running, string lastJson,
        CancellationTokenSource pass)
    {
        try
        {
            using var timer = new PeriodicTimer(HeartbeatInterval, timeProvider);
            while (await timer.WaitForNextTickAsync(pass.Token).ConfigureAwait(false))
            {
                try
                {
                    running.HeartbeatAt = timeProvider.GetUtcNow().UtcDateTime;
                    var next = AdhocLegacyMigrationReportJson.Serialize(running);
                    using var scope = scopeFactory.CreateScope();
                    if (!await AdhocSettings.TryReplaceLegacyMigrationReportAsync(
                            scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>(), lastJson, next,
                            CancellationToken.None).ConfigureAwait(false))
                    {
                        logger.LogWarning("AdhocLegacyMigrationWorker: the report was changed by another process; " +
                                          "cancelling the pass");
                        await pass.CancelAsync().ConfigureAwait(false);
                        return lastJson;
                    }

                    lastJson = next;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "AdhocLegacyMigrationWorker: heartbeat write failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // the pass ended
        }

        return lastJson;
    }

    /// <summary>A report left "running" by a process that died would make the scripts wait for ever.</summary>
    private async Task FailStaleRunningReportAsync(DateTime now, CancellationToken ct)
    {
        string? json;
        using (var scope = scopeFactory.CreateScope())
        {
            json = await AdhocSettings.ReadLegacyMigrationReportAsync(
                scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>(), ct).ConfigureAwait(false);
        }

        var report = AdhocLegacyMigrationReportJson.TryDeserialize(json);
        if (report is { State: AdhocLegacyMigrationState.Running } && now - (report.HeartbeatAt ?? report.StartedAt) > StaleRunningAfter)
        {
            logger.LogWarning("AdhocLegacyMigrationWorker: a running pass with no heartbeat for over {Minutes} min was marked failed",
                StaleRunningAfter.TotalMinutes);
            await PublishReportAsync(FailedReport(report.DryRun, report.StartedAt, StaleReason, now), ct)
                .ConfigureAwait(false);
        }
    }

    private AdhocLegacyMigrationReport FailedReport(bool dryRun, DateTime startedAt, string reason,
        DateTime? finishedAt = null) => new()
    {
        DryRun = dryRun,
        StartedAt = startedAt,
        FinishedAt = finishedAt ?? timeProvider.GetUtcNow().UtcDateTime,
        State = AdhocLegacyMigrationState.Failed,
        FailureReason = reason,
    };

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
            logger.LogError(e, "AdhocLegacyMigrationWorker: the {Mode} pass failed", dryRun ? "dry-run" : "run");
            return FailedReport(dryRun, startedAt, PassFailedReason);
        }
    }
}

/// <summary>DI wiring of the legacy migration worker.</summary>
public static class AdhocLegacyMigrationRegistration
{
    public static IServiceCollection AddAdhocLegacyMigrationWorker(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IAdhocLegacyMigrator, CoreAdhocLegacyMigrator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, AdhocLegacyMigrationWorker>());
        return services;
    }
}
