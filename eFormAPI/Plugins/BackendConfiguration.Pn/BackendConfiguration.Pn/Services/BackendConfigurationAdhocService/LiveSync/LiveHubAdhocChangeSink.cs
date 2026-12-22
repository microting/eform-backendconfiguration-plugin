#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Hubs;
using LiveNotifier;

/// <summary>One <c>AdhocChanged</c> per batch to the hub; nothing while no hub connection exists.</summary>
public sealed class LiveHubAdhocChangeSink(ILiveNotifier notifier, LiveConnectionRegistry registry) : IAdhocChangeSink
{
    public async Task PublishAsync(IReadOnlyList<AdhocChangeBatch> batches, CancellationToken ct = default)
    {
        if (!registry.HasConnections)
        {
            return;
        }

        foreach (var batch in batches)
        {
            await notifier.AdhocChangedAsync(batch.PropertyId, [..batch.SiteIds], batch.TaskIds, batch.Kind);
        }
    }
}
