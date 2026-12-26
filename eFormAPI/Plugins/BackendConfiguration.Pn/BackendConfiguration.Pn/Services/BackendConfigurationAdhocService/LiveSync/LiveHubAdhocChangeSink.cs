#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Hubs;
using LiveNotifier;
using Microsoft.Extensions.Logging;

/// <summary>
/// One <c>AdhocChanged</c> per batch to the hub; nothing while no hub connection exists. Singleton.
/// <para>
/// The sends run on the thread pool and <see cref="PublishAsync"/> returns at once, as eform's
/// <c>LiveChangePublisher.Dispatch</c> does: a stalled client's socket never holds up the write's response. The
/// detached work uses only this sink's singletons (notifier, registry, logger) and a copy of the batches, which are
/// plain ids; nothing request-scoped (no DbContext, no request token). The batches of one flush go out one after
/// another, so a connection receives them in the order the signal built them.
/// </para>
/// </summary>
public sealed class LiveHubAdhocChangeSink(
    ILiveNotifier notifier,
    LiveConnectionRegistry registry,
    ILogger<LiveHubAdhocChangeSink> logger) : IAdhocChangeSink
{
    private readonly ConcurrentDictionary<Task, byte> _inFlight = new();

    public Task PublishAsync(IReadOnlyList<AdhocChangeBatch> batches, CancellationToken ct = default)
    {
        if (batches.Count == 0 || !registry.HasConnections)
        {
            return Task.CompletedTask;
        }

        // The request's token is not passed on: the sends outlive the request by design.
        var snapshot = batches.ToList();
        Track(Task.Run(() => SendAllAsync(snapshot), CancellationToken.None));
        return Task.CompletedTask;
    }

    /// <summary>Completes when every detached send has finished. For tests and shutdown.</summary>
    public async Task WhenIdleAsync()
    {
        while (!_inFlight.IsEmpty)
        {
            await Task.WhenAll(_inFlight.Keys.ToList()).ConfigureAwait(false);
        }
    }

    private async Task SendAllAsync(IReadOnlyList<AdhocChangeBatch> batches)
    {
        foreach (var batch in batches)
        {
            try
            {
                await notifier.AdhocChangedAsync(batch.PropertyId, [..batch.SiteIds], batch.TaskIds, batch.Kind)
                    .ConfigureAwait(false);
            }
            catch (Exception e)
            {
                logger.LogWarning(e, "Adhoc live sync: AdhocChanged for property {PropertyId} failed", batch.PropertyId);
            }
        }
    }

    private void Track(Task task)
    {
        if (task.IsCompleted) return;
        _inFlight.TryAdd(task, 0);
        _ = task.ContinueWith(t => _inFlight.TryRemove(t, out _), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
