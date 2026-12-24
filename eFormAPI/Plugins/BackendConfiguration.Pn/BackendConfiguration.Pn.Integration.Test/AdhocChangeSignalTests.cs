#nullable enable
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using eFormCore;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Records every batch an <see cref="AdhocChangeSignal"/> publishes; can be told to throw.</summary>
public sealed class RecordingAdhocChangeSink : IAdhocChangeSink
{
    public List<AdhocChangeBatch> Batches { get; } = [];

    public Exception? Throw { get; set; }

    public Task PublishAsync(IReadOnlyList<AdhocChangeBatch> batches, CancellationToken ct = default)
    {
        if (Throw is { } e) throw e;
        Batches.AddRange(batches);
        return Task.CompletedTask;
    }
}

/// <summary>
/// Live sync phase 1: the scoped signal unions the audience before and after a write, per task, and sends one batch per
/// property and kind. A, B and C work on the first property, D on the second.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocChangeSignalTests : TestBaseSetup
{
    private Core _core = null!;
    private int _property, _other;
    private int _a, _b, _c, _d;

    [SetUp]
    public async Task SeedAsync()
    {
        var db = BackendConfigurationPnDbContext!;
        _core = await GetCore();
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_a, _b, _c, _d) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(),
            AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _a, _b, _c);
        _other = await AdhocTestKit.PropertyWithAsync(db, _d);
    }

    private BackendConfigurationAdhocService Service() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

    private AdhocAudienceResolver Resolver() =>
        new(BackendConfigurationPnDbContext!, AdhocTestKit.NoGroups(), LederTestData.CoreHelper(_core), BaseDbContext);

    private static IAdhocLiveSyncGate Gate(bool on)
    {
        var gate = Substitute.For<IAdhocLiveSyncGate>();
        gate.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(on);
        return gate;
    }

    private static AdhocChangeSignal Signal(IAdhocLiveSyncGate gate, IAdhocAudienceResolver resolver,
        ILogger<AdhocChangeSignal>? logger = null, params IAdhocChangeSink[] sinks) =>
        new(gate, resolver, sinks, logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AdhocChangeSignal>.Instance);

    private AdhocTaskCreateModel Model(int propertyId, params int[] assigned) =>
        new()
        {
            Title = Guid.NewGuid().ToString("N"),
            PropertyId = propertyId,
            AssignedWorkerIds = [..assigned],
        };

    [Test]
    public async Task Gate_off_does_nothing()
    {
        var task = await Service().CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var resolver = Substitute.For<IAdhocAudienceResolver>();
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(false), resolver, null, sink);

        await signal.BeforeAsync([task.Id]);
        signal.Changed([task.Id]);
        await signal.FlushAsync();

        Assert.That(sink.Batches, Is.Empty);
        await resolver.DidNotReceiveWithAnyArgs().ResolveAsync(default!, default);
    }

    [Test]
    public async Task Reassign_reaches_old_and_new_assignee()
    {
        var sut = Service();
        var task = await sut.CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), null, sink);

        await signal.BeforeAsync([task.Id]);
        await sut.Reassign(AdhocTestKit.Owner(), task.Id, new AdhocReassignModel { SiteIds = [_b] });
        signal.Changed([task.Id]);
        await signal.FlushAsync();

        var batch = sink.Batches.Single();
        Assert.That(batch.PropertyId, Is.EqualTo(_property));
        Assert.That(batch.TaskIds, Is.EqualTo(new[] { task.Id }));
        Assert.That(batch.SiteIds, Is.EquivalentTo(new[] { _a, _b }));
        Assert.That(batch.Kind, Is.EqualTo(AdhocChangeKinds.Changed));
    }

    [Test]
    public async Task Move_to_another_property_reaches_the_old_and_the_new_property()
    {
        var sut = Service();
        var task = await sut.CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), null, sink);

        await signal.BeforeAsync([task.Id]);
        var move = Model(_other, _d);
        move.Title = task.Title;
        move.ExpectedEditVersion = task.EditVersion;
        await sut.UpdateTask(AdhocTestKit.Owner(), task.Id, move);
        signal.Changed([task.Id]);
        await signal.FlushAsync();

        Assert.That(sink.Batches, Has.Count.EqualTo(2));
        var (old, @new) = (sink.Batches[0], sink.Batches[1]);
        Assert.Multiple(() =>
        {
            // The old property's web group and A (who lost it) hear "removed"; it is sent first.
            Assert.That(old.PropertyId, Is.EqualTo(_property));
            Assert.That(old.Kind, Is.EqualTo(AdhocChangeKinds.Removed));
            Assert.That(old.TaskIds, Is.EqualTo(new[] { task.Id }));
            Assert.That(old.SiteIds, Is.EquivalentTo(new[] { _a }));
            // The new property's web group, and before ∪ after on the app side.
            Assert.That(@new.PropertyId, Is.EqualTo(_other));
            Assert.That(@new.Kind, Is.EqualTo(AdhocChangeKinds.Changed));
            Assert.That(@new.TaskIds, Is.EqualTo(new[] { task.Id }));
            Assert.That(@new.SiteIds, Is.EquivalentTo(new[] { _a, _d }));
        });
    }

    [Test]
    public async Task Update_on_the_same_property_sends_exactly_one_batch()
    {
        var sut = Service();
        var task = await sut.CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), null, sink);

        await signal.BeforeAsync([task.Id]);
        var edit = Model(_property, _a);
        edit.ExpectedEditVersion = task.EditVersion;
        await sut.UpdateTask(AdhocTestKit.Owner(), task.Id, edit);
        signal.Changed([task.Id]);
        await signal.FlushAsync();

        var batch = sink.Batches.Single();
        Assert.That(batch.PropertyId, Is.EqualTo(_property));
        Assert.That(batch.Kind, Is.EqualTo(AdhocChangeKinds.Changed));
        Assert.That(batch.SiteIds, Is.EquivalentTo(new[] { _a }));
    }

    [Test]
    public async Task Delete_sends_removed_to_before_audience()
    {
        var sut = Service();
        var task = await sut.CreateTask(AdhocTestKit.Owner(), Model(_property, _a, _c));
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), null, sink);

        await signal.BeforeAsync([task.Id]);
        await sut.Delete(AdhocTestKit.Owner(), task.Id);
        signal.Changed([task.Id], AdhocChangeKinds.Removed);
        await signal.FlushAsync();

        var batch = sink.Batches.Single();
        Assert.That(batch.PropertyId, Is.EqualTo(_property));
        Assert.That(batch.TaskIds, Is.EqualTo(new[] { task.Id }));
        Assert.That(batch.SiteIds, Is.EquivalentTo(new[] { _a, _c }));
        Assert.That(batch.Kind, Is.EqualTo(AdhocChangeKinds.Removed));
    }

    [Test]
    public async Task Removed_wins_over_changed_for_the_same_task()
    {
        var sut = Service();
        var task = await sut.CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), null, sink);

        await signal.BeforeAsync([task.Id]);
        await sut.Delete(AdhocTestKit.Owner(), task.Id);
        signal.Changed([task.Id], AdhocChangeKinds.Removed);
        signal.Changed([task.Id]);
        await signal.FlushAsync();

        Assert.That(sink.Batches.Select(b => (b.Kind, b.TaskIds.Single())),
            Is.EqualTo(new[] { (AdhocChangeKinds.Removed, task.Id) }));
    }

    [Test]
    public async Task Two_tasks_on_two_properties_give_two_batches()
    {
        var sut = Service();
        var first = await sut.CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var second = await sut.CreateTask(AdhocTestKit.Owner(), Model(_other, _d));
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), null, sink);

        await signal.BeforeAsync([first.Id, second.Id]);
        signal.Changed([first.Id, second.Id]);
        await signal.FlushAsync();

        Assert.That(sink.Batches, Has.Count.EqualTo(2));
        var byProperty = sink.Batches.ToDictionary(b => b.PropertyId);
        Assert.That(byProperty[_property].TaskIds, Is.EqualTo(new[] { first.Id }));
        Assert.That(byProperty[_property].SiteIds, Is.EquivalentTo(new[] { _a }));
        Assert.That(byProperty[_other].TaskIds, Is.EqualTo(new[] { second.Id }));
        Assert.That(byProperty[_other].SiteIds, Is.EquivalentTo(new[] { _d }));
    }

    [Test]
    public async Task Sink_exception_is_swallowed_and_logged()
    {
        var task = await Service().CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var warnings = new WarningCounter();
        using var factory = LoggerFactory.Create(b => b.AddProvider(warnings));
        var failing = new RecordingAdhocChangeSink { Throw = new InvalidOperationException("hub down") };
        var healthy = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), factory.CreateLogger<AdhocChangeSignal>(), failing, healthy);

        await signal.BeforeAsync([task.Id]);
        signal.Changed([task.Id]);
        await signal.FlushAsync(); // does not throw

        Assert.That(warnings.WarningsOf<AdhocChangeSignal>(), Is.EqualTo(1));
        Assert.That(healthy.Batches, Has.Count.EqualTo(1), "one failing sink does not stop the others");
    }

    [Test]
    public async Task Flush_clears_the_state()
    {
        var task = await Service().CreateTask(AdhocTestKit.Owner(), Model(_property, _a));
        var sink = new RecordingAdhocChangeSink();
        var signal = Signal(Gate(true), Resolver(), null, sink);

        await signal.BeforeAsync([task.Id]);
        signal.Changed([task.Id]);
        await signal.FlushAsync();
        await signal.FlushAsync();

        Assert.That(sink.Batches, Has.Count.EqualTo(1));
    }
}
