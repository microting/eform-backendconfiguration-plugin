#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Grpc.Adhoc;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;
using BackendConfiguration.Pn.Services.GrpcServices;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// The optimistic <c>EditVersion</c> check (spec §10.4, WS-G Task 4): a stale <c>expected_edit_version</c> is
/// <c>edit_conflict</c> and changes nothing; an applied edit bumps the version; comments, photos and touches never
/// bump it. An expected version of 0 is checked like any other for web callers and new apps (#1599: a never-edited
/// task is at 0); only an old app (no version header) sends 0 meaning "no check".
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServiceEditVersionTests : TestBaseSetup
{
    // SDK site ids no seeded PropertyWorker row uses.
    private const int Creator = 74001;

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

    private async Task<AdhocTaskModel> TaskAsync()
    {
        var propertyId = await AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, Creator);
        return await Sut().CreateTask(AdhocTestKit.Worker(Creator), new AdhocTaskCreateModel
        {
            Title = "Fix the leak",
            PropertyId = propertyId,
            AssignedWorkerIds = [],
            PhotoIds = [],
        });
    }

    /// <summary>A task after one unchecked edit, so its EditVersion is above 0 (0 means "no check").</summary>
    private async Task<AdhocTaskModel> VersionedTaskAsync()
    {
        var task = await TaskAsync();
        return await Sut().UpdateTask(AdhocTestKit.Worker(Creator), task.Id, Edit(task, "First", 0));
    }

    private static AdhocTaskCreateModel Edit(AdhocTaskModel task, string title, int expectedEditVersion) => new()
    {
        Title = title,
        Description = task.Description,
        PropertyId = task.PropertyId,
        AssignedWorkerIds = task.AssignedWorkerIds,
        PhotoIds = task.Photos.Select(p => p.Id).ToList(),
        ExpectedEditVersion = expectedEditVersion,
    };

    private Task<AdhocTaskEntity> RowAsync(int taskId) =>
        BackendConfigurationPnDbContext!.AdhocTasks.AsNoTracking().SingleAsync(t => t.Id == taskId);

    [Test]
    public async Task StaleVersion_IsEditConflict_AndChangesNothing()
    {
        var first = await VersionedTaskAsync();
        await Sut().UpdateTask(AdhocTestKit.Worker(Creator, true), first.Id, Edit(first, "Second", first.EditVersion));
        var before = await RowAsync(first.Id);

        // A second editor still holds "first" and saves on top of "Second".
        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() =>
            Sut().UpdateTask(AdhocTestKit.Worker(Creator, true), first.Id, Edit(first, "Stale", first.EditVersion)));

        Assert.That(ex!.Reason, Is.EqualTo(AdhocPreconditionException.EditConflict));
        var after = await RowAsync(first.Id);
        Assert.That(after.Title, Is.EqualTo("Second"));
        Assert.That(after.EditVersion, Is.EqualTo(before.EditVersion));
        Assert.That(after.Version, Is.EqualTo(before.Version));
    }

    [Test]
    public async Task MatchingVersion_Applies_AndBumps()
    {
        var task = await VersionedTaskAsync();
        Assert.That(task.EditVersion, Is.GreaterThan(0));

        var updated = await Sut().UpdateTask(AdhocTestKit.Worker(Creator, true), task.Id,
            Edit(task, "Renamed", task.EditVersion));
        var again = await Sut().UpdateTask(AdhocTestKit.Worker(Creator, true), task.Id,
            Edit(updated, "Renamed again", updated.EditVersion));

        Assert.That(updated.Title, Is.EqualTo("Renamed"));
        Assert.That(updated.EditVersion, Is.EqualTo(task.EditVersion + 1));
        Assert.That(again.EditVersion, Is.EqualTo(task.EditVersion + 2));
        Assert.That((await RowAsync(task.Id)).EditVersion, Is.EqualTo(task.EditVersion + 2));
    }

    private static AdhocActor ZeroCheckingCaller(string kind) => kind == "web"
        ? AdhocTestKit.Owner()
        : AdhocTestKit.Worker(Creator, newClient: true);

    /// <summary>#1599: the first edit of a fresh task is checked at 0, applies and bumps to 1.</summary>
    [TestCase("newApp")]
    [TestCase("web")]
    public async Task ExpectedZero_OnAFreshTask_Applies_AndBumpsTo1(string kind)
    {
        var task = await TaskAsync();
        Assert.That(task.EditVersion, Is.Zero);

        var updated = await Sut().UpdateTask(ZeroCheckingCaller(kind), task.Id, Edit(task, "First", 0));

        Assert.That(updated.Title, Is.EqualTo("First"));
        Assert.That(updated.EditVersion, Is.EqualTo(1));
    }

    /// <summary>#1599: a second editor that also read version 0 no longer overwrites the first one silently.</summary>
    [TestCase("newApp")]
    [TestCase("web")]
    public async Task ExpectedZero_AfterAnotherEdit_IsEditConflict(string kind)
    {
        var task = await TaskAsync();
        await Sut().UpdateTask(ZeroCheckingCaller(kind), task.Id, Edit(task, "First", 0));

        var ex = await Assert.ThrowsAsync<AdhocPreconditionException>(() =>
            Sut().UpdateTask(ZeroCheckingCaller(kind), task.Id, Edit(task, "Second", 0)));

        Assert.That(ex!.Reason, Is.EqualTo(AdhocPreconditionException.EditConflict));
        var row = await RowAsync(task.Id);
        Assert.That((row.Title, row.EditVersion), Is.EqualTo(("First", 1)));
    }

    /// <summary>#1599: two new-app saves racing on a fresh task, both read at 0: exactly one wins.</summary>
    [Test]
    public async Task ExpectedZero_ConcurrentEditsOnAFreshTask_OneWins_OneIsEditConflict()
    {
        var task = await TaskAsync();
        await using var dbA = CreateFreshBackendConfigurationDbContext();
        await using var dbB = CreateFreshBackendConfigurationDbContext();

        var results = await Task.WhenAll(
            Outcome(AdhocTestKit.CreateSut(dbA).UpdateTask(AdhocTestKit.Worker(Creator, true), task.Id, Edit(task, "A", 0))),
            Outcome(AdhocTestKit.CreateSut(dbB).UpdateTask(AdhocTestKit.Worker(Creator, true), task.Id, Edit(task, "B", 0))));

        Assert.That(results.Count(r => r == "ok"), Is.EqualTo(1));
        Assert.That(results.Count(r => r == AdhocPreconditionException.EditConflict), Is.EqualTo(1));
        Assert.That((await RowAsync(task.Id)).EditVersion, Is.EqualTo(1));

        static async Task<string> Outcome(Task<AdhocTaskModel> save)
        {
            try
            {
                await save;
                return "ok";
            }
            catch (AdhocPreconditionException ex)
            {
                return ex.Reason;
            }
        }
    }

    [Test]
    public async Task NewAppExpectedZero_OnAnEditedTask_IsFailedPreconditionOverGrpc()
    {
        var task = await VersionedTaskAsync();
        var grpc = AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, Creator);
        var request = new UpdateTaskRequest
        {
            Id = task.Id.ToString(),
            Title = "Zero",
            PropertyId = task.PropertyId.ToString(),
            ExpectedEditVersion = 0,
        };

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.UpdateTask(request, new AdhocCallContext(AdhocTestKit.NewClientVersion)));

        Assert.That((ex!.StatusCode, ex.Status.Detail), Is.EqualTo((StatusCode.FailedPrecondition, "edit_conflict")));
        Assert.That((await RowAsync(task.Id)).Title, Is.EqualTo("First"));
    }

    /// <summary>An old app (no version header) sends 0 meaning "no check": unchanged by #1599.</summary>
    [Test]
    public async Task ZeroVersion_SkipsTheCheck()
    {
        var task = await TaskAsync();
        await Sut().UpdateTask(AdhocTestKit.Worker(Creator), task.Id, Edit(task, "First", 0));

        var second = await Sut().UpdateTask(AdhocTestKit.Worker(Creator), task.Id, Edit(task, "Old client", 0));

        Assert.That(second.Title, Is.EqualTo("Old client"));
        Assert.That(second.EditVersion, Is.EqualTo(task.EditVersion + 2), "an applied old-client edit still bumps");
    }

    [Test]
    public async Task CommentPhotoAndTouch_DoNotBumpTheVersion()
    {
        var task = await TaskAsync();
        var db = BackendConfigurationPnDbContext!;
        var photo = new AdhocTaskPhoto
        {
            AdhocTaskId = task.Id, UploadedDataId = 0, ContentType = "image/png", UploadedByWorkerId = Creator,
        };
        await photo.Create(db);

        await Sut().AddComment(AdhocTestKit.Worker(Creator), task.Id, "hi");
        await Sut().RemovePhoto(AdhocTestKit.Worker(Creator), task.Id, photo.Id);
        await AdhocWrite.TouchAsync(db, task.Id);

        Assert.That((await RowAsync(task.Id)).EditVersion, Is.EqualTo(task.EditVersion));
    }

    [Test]
    public async Task StaleVersion_IsFailedPreconditionEditConflict()
    {
        var task = await VersionedTaskAsync();
        await Sut().UpdateTask(AdhocTestKit.Worker(Creator, true), task.Id, Edit(task, "First", task.EditVersion));
        var grpc = AdhocTestKit.GrpcAs(BackendConfigurationPnDbContext!, BaseDbContext, Creator);

        var request = new UpdateTaskRequest
        {
            Id = task.Id.ToString(),
            Title = "Stale",
            PropertyId = task.PropertyId.ToString(),
            ExpectedEditVersion = task.EditVersion,
        };
        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            grpc.UpdateTask(request, new AdhocCallContext(AdhocTestKit.NewClientVersion)));

        Assert.That(ex!.StatusCode, Is.EqualTo(StatusCode.FailedPrecondition));
        Assert.That(ex.Status.Detail, Is.EqualTo("edit_conflict"));
        Assert.That((await RowAsync(task.Id)).Title, Is.EqualTo("First"));
    }
}
