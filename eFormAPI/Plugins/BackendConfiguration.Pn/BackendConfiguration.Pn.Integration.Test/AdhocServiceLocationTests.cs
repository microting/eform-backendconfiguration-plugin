#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using AdhocEventType = Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocEventType;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The completion location (WS-T S4): stamped on the Completed event when valid, dropped when out of range (the task
/// still completes), ignored on an uncomplete; an old app without a location completes as before.
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceLocationTests : TestBaseSetup
{
    private int _property;
    private int _worker;

    [SetUp]
    public async Task SetUpProperty()
    {
        var db = BackendConfigurationPnDbContext!;
        await AdhocTestKit.CleanAdhocAsync(db);
        await AdhocTestKit.SetAccessEnforcedAsync(db, false);
        await AdhocTestKit.SetWebCreateToDistributeAsync(db, false);
        _worker = AdhocTestKit.NextSiteId();
        _property = await AdhocTestKit.PropertyWithAsync(db, _worker);
        await db.UserNotificationPreferences.ExecuteDeleteAsync();
    }

    /// <summary>The worker's own "location on completion" switch (no row = off).</summary>
    private async Task GpsAsync(bool on)
    {
        var row = Microting.EformBackendConfigurationBase.Infrastructure.Helpers.UserNotificationPreferenceDefaults
            .ForSite(_worker, "adhoc");
        row.GpsOnCompletion = on;
        row.CreatedByUserId = 1;
        row.UpdatedByUserId = 1;
        await row.Create(BackendConfigurationPnDbContext!);
    }

    private AdhocGrpcServiceFacade Grpc() => new(AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, _worker));

    private sealed class AdhocGrpcServiceFacade(BackendConfiguration.Pn.Services.GrpcServices.AdhocGrpcService grpc)
    {
        public Task<TaskResponse> SetCompleted(int taskId, bool completed, CompletionLocation? location = null,
            string? clientVersion = AdhocTestKit.NewClientVersion) =>
            grpc.SetCompleted(new SetCompletedRequest
            {
                TaskId = taskId.ToString(), Completed = completed, Location = location,
            }, new AdhocCallContext(clientVersion));
    }

    private async Task<int> TaskAsync() =>
        (await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!).CreateTask(AdhocTestKit.Worker(_worker),
            new AdhocTaskCreateModel { Title = "Tjek vandkop", PropertyId = _property, AssignedWorkerIds = [_worker] })).Id;

    private Task<AdhocTaskEvent[]> EventsAsync(int taskId, AdhocEventType type) =>
        BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == taskId && e.Type == type).OrderBy(e => e.Id).ToArrayAsync();

    private static CompletionLocation Location(double lat, double lng, double accuracy, DateTime? capturedAt = null) => new()
    {
        Latitude = lat, Longitude = lng, AccuracyMeters = accuracy,
        CapturedAt = capturedAt == null ? null : Timestamp.FromDateTime(capturedAt.Value),
    };

    [Test]
    public async Task Complete_WithLocation_StampsCompletedEvent()
    {
        await GpsAsync(true);
        var taskId = await TaskAsync();
        var capturedAt = new DateTime(2026, 12, 10, 9, 59, 0, DateTimeKind.Utc);

        var response = await Grpc().SetCompleted(taskId, true, Location(55.6761, 12.5683, 8.5, capturedAt));

        Assert.That(response.Task.Completed, Is.True);
        var completed = (await EventsAsync(taskId, AdhocEventType.Completed)).Single();
        Assert.That((completed.Latitude, completed.Longitude, completed.AccuracyMeters),
            Is.EqualTo(((double?)55.6761, (double?)12.5683, (double?)8.5)));
        using var payload = JsonDocument.Parse(completed.PayloadJson);
        Assert.That(payload.RootElement.GetProperty("capturedAt").GetDateTime().ToUniversalTime(), Is.EqualTo(capturedAt));
        Assert.That(payload.RootElement.TryGetProperty("performerName", out _), Is.True, "the existing payload is kept");
    }

    [TestCase(91, 12.5, 5)]
    [TestCase(55.6, -181, 5)]
    [TestCase(55.6, 12.5, -1)]
    [TestCase(double.NaN, 12.5, 5)]
    public async Task Complete_OutOfRange_DropsIt_StillCompletes(double lat, double lng, double accuracy)
    {
        await GpsAsync(true);
        var taskId = await TaskAsync();

        var response = await Grpc().SetCompleted(taskId, true, Location(lat, lng, accuracy, DateTime.UtcNow));

        Assert.That(response.Task.Completed, Is.True);
        var completed = (await EventsAsync(taskId, AdhocEventType.Completed)).Single();
        Assert.That((completed.Latitude, completed.Longitude, completed.AccuracyMeters),
            Is.EqualTo(((double?)null, (double?)null, (double?)null)));
        using var payload = JsonDocument.Parse(completed.PayloadJson);
        Assert.That(payload.RootElement.TryGetProperty("capturedAt", out _), Is.False);
    }

    [Test]
    public async Task Uncomplete_IgnoresLocation()
    {
        await GpsAsync(true);
        var taskId = await TaskAsync();
        await Grpc().SetCompleted(taskId, true);

        var response = await Grpc().SetCompleted(taskId, false, Location(55.6761, 12.5683, 8.5));

        Assert.That(response.Task.Completed, Is.False);
        var uncompleted = (await EventsAsync(taskId, AdhocEventType.Uncompleted)).Single();
        Assert.That(uncompleted.Latitude, Is.Null);
    }

    [Test]
    public async Task OldClient_WithoutLocation_Unchanged()
    {
        var taskId = await TaskAsync();

        var response = await Grpc().SetCompleted(taskId, true, clientVersion: null);

        Assert.That(response.Task.Completed, Is.True);
        var completed = (await EventsAsync(taskId, AdhocEventType.Completed)).Single();
        Assert.That(completed.Latitude, Is.Null);
        using var payload = JsonDocument.Parse(completed.PayloadJson);
        Assert.That(payload.RootElement.EnumerateObject().Select(p => p.Name),
            Is.EquivalentTo(new[] { "performerSiteId", "performerName" }));
    }

    [TestCase(false, TestName = "Complete_GpsSwitchedOff_DropsTheLocation")]
    [TestCase(null, TestName = "Complete_NoPrefsRow_DropsTheLocation")]
    public async Task Complete_WithoutTheWorkersGpsSetting_DropsTheLocation(bool? gps)
    {
        if (gps != null)
        {
            await GpsAsync(gps.Value);
        }

        var taskId = await TaskAsync();

        var response = await Grpc().SetCompleted(taskId, true, Location(55.6761, 12.5683, 8.5, DateTime.UtcNow));

        Assert.That(response.Task.Completed, Is.True, "the completion stands");
        var completed = (await EventsAsync(taskId, AdhocEventType.Completed)).Single();
        Assert.That(completed.Latitude, Is.Null);
        using var payload = JsonDocument.Parse(completed.PayloadJson);
        Assert.That(payload.RootElement.TryGetProperty("capturedAt", out _), Is.False);
    }
}
