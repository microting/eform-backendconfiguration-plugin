#nullable enable
using System;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using Grpc.Core;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>Reassign over gRPC (spec §13.2, §17.2) through the real service and database.</summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocGrpcReassignTests : TestBaseSetup
{
    private int _property;
    private int _creator;
    private int _recipient;
    private int _other;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, true);
        (_creator, _recipient, _other) = (AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId(), AdhocTestKit.NextSiteId());
        _property = await AdhocTestKit.PropertyWithAsync(db, _creator, _recipient, _other);
    }

    private static AdhocCallContext NewClient() => new(AdhocTestKit.NewClientVersion);

    private async Task<AdhocTask> CreateAsync(params int[] assigned)
    {
        var request = new CreateTaskRequest { Title = "Skift filter", PropertyId = _property.ToString() };
        foreach (var site in assigned)
        {
            request.AssignedWorkerIds.Add(site.ToString());
        }

        return (await AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _creator)
            .CreateTask(request, NewClient())).Task;
    }

    [Test]
    public async Task Reassign_RoundTrip_NewClient()
    {
        var task = await CreateAsync(_recipient);
        var request = new ReassignRequest { TaskId = task.Id, ClientRequestId = Guid.NewGuid().ToString() };
        request.SiteIds.Add(_other.ToString());

        var response = await AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _recipient)
            .Reassign(request, NewClient());

        Assert.That(response.Task.AssignedWorkerIds, Is.EqualTo(new[] { _other.ToString() }));
        Assert.That(response.Task.Status, Is.EqualTo(AdhocStatus.New));
        Assert.That(response.Task.EditVersion, Is.EqualTo(task.EditVersion));
    }

    [Test]
    public async Task Reassign_OnToDistribute_FailedPrecondition_InvalidTransition()
    {
        // The creator's own submission (submit-only rule on) waits in "Til fordeling": only a leader distributes it.
        await AdhocTestKit.EnableSubmitOnlyAsync(BackendConfigurationPnDbContext!);
        var toDistribute = await CreateAsync(_recipient);
        Assert.That(toDistribute.Status, Is.EqualTo(AdhocStatus.ToDistribute));
        var request = new ReassignRequest { TaskId = toDistribute.Id };
        request.SiteIds.Add(_other.ToString());

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _creator).Reassign(request, NewClient()));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.FailedPrecondition));
        Assert.That(ex.Status.Detail, Is.EqualTo(AdhocPreconditionException.InvalidTransition));
    }
}
