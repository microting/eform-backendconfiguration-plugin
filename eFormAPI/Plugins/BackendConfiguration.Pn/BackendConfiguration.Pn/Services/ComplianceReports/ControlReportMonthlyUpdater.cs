#nullable enable
using System;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Services.ComplianceModule;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;

namespace BackendConfiguration.Pn.Services.ComplianceReports;

/// <summary>
/// The tick of the monthly update of saved control reports: first a minute after start, then hourly. Each tick
/// creates one scope and reads the module switch through the plugin context alone; while it is off nothing else is
/// resolved, read or written. On, it hands the moment to <see cref="IControlReportMonthlyRun"/>. A failed tick is
/// logged and waits for the next one; cancellation stops the loop promptly.
/// </summary>
public sealed class ControlReportMonthlyUpdater(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ControlReportMonthlyUpdater> logger) : BackgroundService
{
    internal static readonly TimeSpan FirstTick = TimeSpan.FromMinutes(1);
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstTick, timeProvider, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await TickAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(Interval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // stopping
        }
    }

    /// <summary>One tick. Never throws but for cancellation of <paramref name="ct"/>; returns the reports run.</summary>
    internal async Task<int> TickAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<BackendConfigurationPnDbContext>();
            if (!await ComplianceModuleSwitch.IsEnabledAsync(db, ct).ConfigureAwait(false))
            {
                return 0;
            }

            var run = scope.ServiceProvider.GetRequiredService<IControlReportMonthlyRun>();
            return await run.RunDueAsync(timeProvider.GetUtcNow().UtcDateTime, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Control report monthly update: the tick failed; the next tick tries again");
            return 0;
        }
    }
}
