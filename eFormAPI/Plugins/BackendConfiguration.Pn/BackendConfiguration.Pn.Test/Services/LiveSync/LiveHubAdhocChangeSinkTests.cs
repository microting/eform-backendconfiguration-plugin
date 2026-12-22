#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using BackendConfiguration.Pn.Services.LiveNotifier;
using NSubstitute;
using NUnit.Framework;

namespace BackendConfiguration.Pn.Test.Services.LiveSync;

[TestFixture]
public class LiveHubAdhocChangeSinkTests
{
    private static readonly AdhocChangeBatch[] Batches =
    [
        new(1, [10, 11], new HashSet<int> { 100, 101 }, AdhocChangeKinds.Changed),
        new(2, [20], new HashSet<int>(), AdhocChangeKinds.Removed),
    ];

    [Test]
    public async Task Sends_nothing_without_a_connection()
    {
        var notifier = Substitute.For<ILiveNotifier>();

        await new LiveHubAdhocChangeSink(notifier, new LiveConnectionRegistry(TimeProvider.System)).PublishAsync(Batches);

        await notifier.DidNotReceiveWithAnyArgs().AdhocChangedAsync(default, default!, default!, default!);
    }

    [Test]
    public async Task Sends_one_AdhocChanged_per_batch()
    {
        var notifier = Substitute.For<ILiveNotifier>();
        var registry = new LiveConnectionRegistry(TimeProvider.System);
        registry.TryConnect("c1", 1, DateTimeOffset.MaxValue, () => { }, 10);

        await new LiveHubAdhocChangeSink(notifier, registry).PublishAsync(Batches);

        await notifier.Received(1).AdhocChangedAsync(1,
            Arg.Is<IReadOnlyCollection<int>>(s => s.Count == 2 && new HashSet<int>(s).SetEquals(new[] { 100, 101 })),
            Arg.Is<IReadOnlyCollection<int>>(t => new List<int>(t).SequenceEqual(new[] { 10, 11 })),
            AdhocChangeKinds.Changed);
        await notifier.Received(1).AdhocChangedAsync(2, Arg.Is<IReadOnlyCollection<int>>(s => s.Count == 0),
            Arg.Is<IReadOnlyCollection<int>>(t => t.Count == 1), AdhocChangeKinds.Removed);
    }
}
