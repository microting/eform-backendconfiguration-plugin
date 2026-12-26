#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using PushNotificationService;

/// <summary>
/// A silent <c>adhoc_changed</c> push to the adhoc devices of every affected site. Singleton; same shape as
/// <see cref="LiveHubAdhocChangeSink"/>: the plan is built on the caller's thread (pure), and the sends run detached
/// on their own DI scope (pooled DbContext), so the write never waits on or fails because of a push.
/// </summary>
public sealed class AdhocSilentPushSink(
    IServiceScopeFactory scopeFactory,
    ILogger<AdhocSilentPushSink> logger) : IAdhocChangeSink
{
    private readonly ConcurrentDictionary<Task, byte> _inFlight = new();

    public Task PublishAsync(IReadOnlyList<AdhocChangeBatch> batches, CancellationToken ct = default)
    {
        var plan = AdhocSilentPushPlan.Build(batches);
        if (plan.Count == 0)
        {
            return Task.CompletedTask;
        }

        // The request's token is not passed on: the sends outlive the request by design.
        Track(Task.Run(() => SendAllAsync(plan), CancellationToken.None));
        return Task.CompletedTask;
    }

    /// <summary>Completes when every detached send has finished. Exists for tests (awaiting in-flight sends); nothing calls it on shutdown.</summary>
    public async Task WhenIdleAsync()
    {
        while (!_inFlight.IsEmpty)
        {
            await Task.WhenAll(_inFlight.Keys.ToList()).ConfigureAwait(false);
        }
    }

    private async Task SendAllAsync(IReadOnlyList<AdhocSilentPush> plan)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var sender = scope.ServiceProvider.GetRequiredService<IAdhocPushNotificationService>();
            foreach (var push in plan)
            {
                try
                {
                    await sender.SendSilentToSiteAsync(push.SdkSiteId, push.Data).ConfigureAwait(false);
                }
                catch (Exception e)
                {
                    logger.LogWarning(e, "Adhoc live sync: silent push to site {SiteId} failed", push.SdkSiteId);
                }
            }
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Adhoc live sync: silent push dispatch failed");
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
