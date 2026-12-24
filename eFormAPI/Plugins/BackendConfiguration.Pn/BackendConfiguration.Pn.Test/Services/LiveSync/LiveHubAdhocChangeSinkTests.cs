#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using BackendConfiguration.Pn.Services.LiveNotifier;
using BackendConfiguration.Pn.Test.Services.LiveChanges;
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

    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(5);

    private static LiveConnectionRegistry Connected()
    {
        var registry = new LiveConnectionRegistry(TimeProvider.System);
        registry.TryConnect("c1", 1, DateTimeOffset.MaxValue, () => { }, 10);
        return registry;
    }

    private static LiveHubAdhocChangeSink Sink(ILiveNotifier notifier, LiveConnectionRegistry registry,
        CountingLogger<LiveHubAdhocChangeSink>? logger = null) =>
        new(notifier, registry, logger ?? new CountingLogger<LiveHubAdhocChangeSink>());

    [Test]
    public async Task Sends_nothing_without_a_connection()
    {
        var notifier = Substitute.For<ILiveNotifier>();
        var sink = Sink(notifier, new LiveConnectionRegistry(TimeProvider.System));

        await sink.PublishAsync(Batches);
        await sink.WhenIdleAsync();

        await notifier.DidNotReceiveWithAnyArgs().AdhocChangedAsync(default, default!, default!, default!);
    }

    [Test]
    public async Task Sends_one_AdhocChanged_per_batch_in_order()
    {
        var notifier = Substitute.For<ILiveNotifier>();
        var sink = Sink(notifier, Connected());

        await sink.PublishAsync(Batches);
        await sink.WhenIdleAsync().WaitAsync(Bound);

        await notifier.Received(1).AdhocChangedAsync(1,
            Arg.Is<IReadOnlyCollection<int>>(s => s.Count == 2 && new HashSet<int>(s).SetEquals(new[] { 100, 101 })),
            Arg.Is<IReadOnlyCollection<int>>(t => new List<int>(t).SequenceEqual(new[] { 10, 11 })),
            AdhocChangeKinds.Changed);
        await notifier.Received(1).AdhocChangedAsync(2, Arg.Is<IReadOnlyCollection<int>>(s => s.Count == 0),
            Arg.Is<IReadOnlyCollection<int>>(t => t.Count == 1), AdhocChangeKinds.Removed);
        Assert.That(notifier.ReceivedCalls().Select(c => (int)c.GetArguments()[0]!), Is.EqualTo(new[] { 1, 2 }));
    }

    [Test]
    public async Task Returns_before_a_stalled_send_completes()
    {
        var stalled = new TaskCompletionSource();
        var notifier = Substitute.For<ILiveNotifier>();
        notifier.AdhocChangedAsync(default, default!, default!, default!).ReturnsForAnyArgs(stalled.Task);
        var sink = Sink(notifier, Connected());

        var publish = sink.PublishAsync(Batches);

        Assert.That(publish.IsCompletedSuccessfully, Is.True, "the write's path does not wait for the socket");
        var idle = sink.WhenIdleAsync();
        Assert.That(idle.IsCompleted, Is.False, "the send is still tracked");

        stalled.SetResult();
        await idle.WaitAsync(Bound);
        await notifier.ReceivedWithAnyArgs(2).AdhocChangedAsync(default, default!, default!, default!);
    }

    [Test]
    public async Task A_failing_send_is_logged_and_the_next_batch_still_goes_out()
    {
        var notifier = Substitute.For<ILiveNotifier>();
        notifier.AdhocChangedAsync(1, Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<IReadOnlyCollection<int>>(),
                Arg.Any<string>())
            .Returns<Task>(_ => throw new InvalidOperationException("hub down"));
        var logger = new CountingLogger<LiveHubAdhocChangeSink>();
        var sink = Sink(notifier, Connected(), logger);

        await sink.PublishAsync(Batches); // does not throw
        await sink.WhenIdleAsync().WaitAsync(Bound);

        Assert.That(logger.Warnings, Is.EqualTo(1));
        await notifier.Received(1).AdhocChangedAsync(2, Arg.Any<IReadOnlyCollection<int>>(),
            Arg.Any<IReadOnlyCollection<int>>(), AdhocChangeKinds.Removed);
    }
}
