#nullable enable
using BackendConfiguration.Pn.Hubs;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Folders;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LiveSync;
using eFormCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Live sync phase 1: the decorators over the real Adhoc services send one batch per write with the written task ids,
/// and nothing when the write is refused. A works on the property and receives the seeded task; B only works there.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class SignallingAdhocServiceTests : TestBaseSetup
{
    private Core _core = null!;
    private int _property;
    private int _a, _b;
    private RecordingAdhocChangeSink _sink = null!;

    [SetUp]
    public async Task SeedAsync()
    {
        var db = BackendConfigurationPnDbContext!;
        _core = await GetCore();
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, true);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        (_a, _b) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _a, _b);
        _sink = new RecordingAdhocChangeSink();
    }

    private AdhocChangeSignal Signal()
    {
        var gate = Substitute.For<IAdhocLiveSyncGate>();
        gate.IsEnabledAsync(Arg.Any<CancellationToken>()).Returns(true);
        var resolver = new AdhocAudienceResolver(BackendConfigurationPnDbContext!, AdhocTestKit.NoGroups(),
            LederTestData.CoreHelper(_core), BaseDbContext);
        return new AdhocChangeSignal(gate, resolver, [_sink], NullLogger<AdhocChangeSignal>.Instance);
    }

    private SignallingAdhocService Sut() =>
        new(AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!), Signal());

    private SignallingAdhocFolderService Folders()
    {
        var db = BackendConfigurationPnDbContext!;
        return new SignallingAdhocFolderService(new AdhocFolderService(db, new AdhocAccessResolver(db)), Signal(), db);
    }

    private AdhocTaskCreateModel Model(params int[] assigned) =>
        new()
        {
            Title = Guid.NewGuid().ToString("N"),
            PropertyId = _property,
            AssignedWorkerIds = [..assigned],
        };

    private async Task<AdhocTaskModel> SeedTaskAsync()
    {
        var task = await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!)
            .CreateTask(AdhocTestKit.Owner(), Model(_a));
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();
        return task;
    }

    [Test]
    public async Task UpdateTask_from_web_publishes_once_with_task_id()
    {
        var task = await SeedTaskAsync();

        await Sut().UpdateTask(AdhocTestKit.Owner(), task.Id, Model(_a));

        var batch = _sink.Batches.Single();
        Assert.That(batch.PropertyId, Is.EqualTo(_property));
        Assert.That(batch.TaskIds, Is.EqualTo(new[] { task.Id }));
        Assert.That(batch.SiteIds, Is.EquivalentTo(new[] { _a }));
        Assert.That(batch.Kind, Is.EqualTo(AdhocChangeKinds.Changed));
    }

    [Test]
    public async Task CreateTask_publishes_the_new_id()
    {
        var created = await Sut().CreateTask(AdhocTestKit.Owner(), Model(_a));

        var batch = _sink.Batches.Single();
        Assert.That(batch.TaskIds, Is.EqualTo(new[] { created.Id }));
        Assert.That(batch.SiteIds, Is.EquivalentTo(new[] { _a }));
    }

    [Test]
    public async Task Delete_publishes_removed()
    {
        var task = await SeedTaskAsync();

        await Sut().Delete(AdhocTestKit.Owner(), task.Id);

        var batch = _sink.Batches.Single();
        Assert.That((batch.Kind, batch.TaskIds.Single()), Is.EqualTo((AdhocChangeKinds.Removed, task.Id)));
        Assert.That(batch.SiteIds, Is.EquivalentTo(new[] { _a }));
    }

    [Test]
    public async Task Denied_write_publishes_nothing_and_rethrows()
    {
        var task = await SeedTaskAsync();
        var undecorated = (await Assert.CatchAsync(async () =>
            await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!)
                .UpdateTask(AdhocTestKit.Worker(_b, newClient: true), task.Id, Model(_b))))!;
        BackendConfigurationPnDbContext!.ChangeTracker.Clear();

        var decorated = (await Assert.CatchAsync(async () =>
            await Sut().UpdateTask(AdhocTestKit.Worker(_b, newClient: true), task.Id, Model(_b))))!;

        Assert.That(decorated.GetType(), Is.EqualTo(undecorated.GetType()));
        Assert.That(_sink.Batches, Is.Empty);
    }

    [Test]
    public async Task Folder_MoveTasks_publishes_moved_ids()
    {
        var first = await SeedTaskAsync();
        var second = await SeedTaskAsync();
        var folders = Folders();
        var folder = await folders.Create(AdhocTestKit.Owner(), new AdhocFolderCreateModel { Name = "Drift" });
        Assert.That(_sink.Batches, Is.Empty, "creating a folder changes no task");

        await folders.MoveTasks(AdhocTestKit.Owner(),
            new AdhocTasksMoveModel { TaskIds = [first.Id, second.Id], FolderId = folder.Id });

        var batch = _sink.Batches.Single();
        Assert.That(batch.TaskIds, Is.EquivalentTo(new[] { first.Id, second.Id }));
        Assert.That(batch.PropertyId, Is.EqualTo(_property));
    }

    [Test]
    public async Task Folder_Delete_publishes_the_tasks_it_empties_and_dry_run_nothing()
    {
        var task = await SeedTaskAsync();
        var folders = Folders();
        var folder = await folders.Create(AdhocTestKit.Owner(), new AdhocFolderCreateModel { Name = "Drift" });
        await folders.MoveTasks(AdhocTestKit.Owner(), new AdhocTasksMoveModel { TaskIds = [task.Id], FolderId = folder.Id });
        _sink.Batches.Clear();

        await folders.Delete(AdhocTestKit.Owner(), folder.Id, dryRun: true);
        Assert.That(_sink.Batches, Is.Empty);

        await folders.Delete(AdhocTestKit.Owner(), folder.Id, dryRun: false);
        Assert.That(_sink.Batches.Single().TaskIds, Is.EqualTo(new[] { task.Id }));
    }
}
