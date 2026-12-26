#nullable enable
using System;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.GrpcServices;
using Grpc.Core;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The dated client cutoff (spec §10.5, decision J13): after <c>AdhocClientCutoffUtc</c> every AdhocGrpc call from a
/// build below <c>AdhocMinClientVersion</c> is <c>FAILED_PRECONDITION client_unsupported</c>; before it, or without
/// both settings, nothing changes. GetCurrentWorker reports both settings so the new app can prompt in time.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocClientCutoffTests : TestBaseSetup
{
    private static readonly DateTime Now = new(2027, 3, 2, 12, 0, 0, DateTimeKind.Utc);

    private sealed class FixedClock(DateTime utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utcNow);
    }

    private int _site;

    [SetUp]
    public async Task SetUpWorker()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        _site = AdhocTestKit.NextSiteId();
        await AdhocTestKit.PropertyWithAsync(db, _site);
    }

    private async Task SetCutoffAsync(string? min, string? cutoff)
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.MinClientVersionName, min);
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.ClientCutoffUtcName, cutoff);
    }

    private AdhocGrpcService Grpc() =>
        AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _site, clock: new FixedClock(Now));

    private static void AssertUnsupported(RpcException? ex)
    {
        Assert.That(ex, Is.Not.Null);
        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.FailedPrecondition));
        Assert.That(ex.Status.Detail, Is.EqualTo(AdhocPreconditionException.ClientUnsupported));
    }

    [Test]
    public async Task AfterCutoff_OldClientWithoutHeader_GetsClientUnsupported_OnListTasksAndGetCurrentWorker()
    {
        await SetCutoffAsync("2.0.0", "2027-03-01T00:00:00Z");
        var grpc = Grpc();

        AssertUnsupported(await Assert.ThrowsAsync<RpcException>(() =>
            grpc.ListTasks(new ListTasksRequest(), new AdhocCallContext())));
        AssertUnsupported(await Assert.ThrowsAsync<RpcException>(() =>
            grpc.GetCurrentWorker(new GetCurrentWorkerRequest(), new AdhocCallContext())));
    }

    [TestCase("garbage")]
    [TestCase("1.9.9+40")]
    public async Task AfterCutoff_LowOrUnparsableVersion_GetsClientUnsupported(string version)
    {
        await SetCutoffAsync("2.0.0", "2027-03-01T00:00:00Z");

        AssertUnsupported(await Assert.ThrowsAsync<RpcException>(() =>
            Grpc().ListTasks(new ListTasksRequest(), new AdhocCallContext(version))));
    }

    [Test]
    public async Task AfterCutoff_BuildBelowTheMinimumBuild_GetsClientUnsupported_TheMinimumPasses()
    {
        await SetCutoffAsync("2.0.0+5", "2027-03-01T00:00:00Z");

        AssertUnsupported(await Assert.ThrowsAsync<RpcException>(() =>
            Grpc().ListTasks(new ListTasksRequest(), new AdhocCallContext("2.0.0"))));
        Assert.That(await Grpc().ListTasks(new ListTasksRequest(), new AdhocCallContext("2.0.0+5")), Is.Not.Null);
    }

    [Test]
    public async Task BeforeCutoff_OldClient_Unchanged()
    {
        await SetCutoffAsync("2.0.0", "2027-04-01T00:00:00Z");

        Assert.That(await Grpc().ListTasks(new ListTasksRequest(), new AdhocCallContext()), Is.Not.Null);
    }

    [Test]
    public async Task MinSetButNoCutoff_OldClient_Unchanged()
    {
        await SetCutoffAsync("2.0.0", null);

        Assert.That(await Grpc().ListTasks(new ListTasksRequest(), new AdhocCallContext()), Is.Not.Null);
    }

    [Test]
    public async Task GetCurrentWorker_ReportsMinVersionAndCutoff()
    {
        await SetCutoffAsync("2.0.0", "2027-03-01T00:00:00Z");

        var worker = await Grpc().GetCurrentWorker(new GetCurrentWorkerRequest(),
            new AdhocCallContext(AdhocTestKit.NewClientVersion));

        Assert.That(worker.MinClientVersion, Is.EqualTo("2.0.0"));
        Assert.That(worker.ClientUnsupportedAfter.ToDateTime(),
            Is.EqualTo(new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Test]
    public async Task GetCurrentWorker_reports_live_sync_from_the_gate()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LiveSyncEnabledName, null);
        Assert.That((await Grpc().GetCurrentWorker(new GetCurrentWorkerRequest(), new AdhocCallContext())).LiveSync,
            Is.False, "off by default");

        await AdhocTestKit.SetSettingAsync(db, AdhocSettings.LiveSyncEnabledName, "true");
        Assert.That((await Grpc().GetCurrentWorker(new GetCurrentWorkerRequest(), new AdhocCallContext())).LiveSync,
            Is.True);
    }

    [Test]
    public async Task NoSettings_FieldsEmpty()
    {
        await SetCutoffAsync(null, null);

        var worker = await Grpc().GetCurrentWorker(new GetCurrentWorkerRequest(), new AdhocCallContext());

        Assert.That(worker.MinClientVersion, Is.Empty);
        Assert.That(worker.ClientUnsupportedAfter, Is.Null);
    }
}
