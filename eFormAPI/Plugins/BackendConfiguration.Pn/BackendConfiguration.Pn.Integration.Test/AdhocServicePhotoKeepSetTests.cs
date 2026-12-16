#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Adhoc;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using NSubstitute;
using AdhocEventType = Microting.EformBackendConfigurationBase.Infrastructure.Enum.AdhocEventType;

namespace BackendConfiguration.Pn.Integration.Test;

/// <summary>
/// Photos (spec §10.3, WS-G Task 3): explicit RemovePhoto, the protected legacy keep-set (decision G5), the skip
/// flags, and null lists on the REST PUT (decision G6).
/// </summary>
[Parallelizable(ParallelScope.Fixtures)]
[TestFixture]
public class AdhocServicePhotoKeepSetTests : TestBaseSetup
{
    /// <summary>Written before web creates without recipients landed in Til fordeling (WS-O O7): keep them in "ny".</summary>
    [SetUp]
    public Task KeepWebCreatesWithoutRecipientsInNew() =>
        AdhocTestKit.SetWebCreateToDistributeAsync(BackendConfigurationPnDbContext!, false);

    // SDK site ids no seeded PropertyWorker row uses.
    private const int Creator = 73001;
    private const int Recipient = 73003;
    private const int Leader = 73005;
    private const int WebUserId = 73501;

    private BackendConfigurationAdhocService Sut() => AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!);

    private async Task<(int PropertyId, AdhocTaskModel Task)> TaskAsync()
    {
        var propertyId = await AdhocTestKit.PropertyWithAsync(BackendConfigurationPnDbContext!, Creator, Recipient);
        var task = await Sut().CreateTask(AdhocTestKit.Worker(Creator), new AdhocTaskCreateModel
        {
            Title = "Fix the leak",
            PropertyId = propertyId,
            AssignedWorkerIds = [Recipient],
            PhotoIds = [],
        });
        return (propertyId, task);
    }

    /// <summary>A photo row stamped with its uploader; no SDK blob is needed for removal.</summary>
    private async Task<int> PhotoAsync(int taskId, int? workerId = null, int? userId = null)
    {
        var photo = new AdhocTaskPhoto
        {
            AdhocTaskId = taskId,
            UploadedDataId = 0,
            ContentType = "image/png",
            UploadedByWorkerId = workerId,
            UploadedByUserId = userId,
        };
        await photo.Create(BackendConfigurationPnDbContext!);
        return photo.Id;
    }

    /// <summary>What an app sends: every field of the task, with the given keep-set.</summary>
    private static AdhocTaskCreateModel Edit(AdhocTaskModel task, List<int>? photoIds, List<int>? assigned) => new()
    {
        Title = task.Title,
        Description = task.Description,
        PropertyId = task.PropertyId,
        AreaId = task.AreaId,
        TagIds = task.TagIds,
        ExecutionRule = task.ExecutionRule,
        PhotoIds = photoIds,
        AssignedWorkerIds = assigned,
    };

    private Task<List<int>> LivePhotoIdsAsync(int taskId) =>
        BackendConfigurationPnDbContext!.AdhocTaskPhotos.AsNoTracking()
            .Where(p => p.AdhocTaskId == taskId && p.WorkflowState != Constants.WorkflowStates.Removed)
            .Select(p => p.Id).ToListAsync();

    // --- RemovePhoto ---

    [Test]
    public async Task RemovePhoto_RemovesOnlyThatPhoto()
    {
        var (_, task) = await TaskAsync();
        var gone = await PhotoAsync(task.Id, Creator);
        var kept = await PhotoAsync(task.Id, Recipient);

        var result = await Sut().RemovePhoto(AdhocTestKit.Worker(Creator), task.Id, gone);

        Assert.That(result.Photos.Select(p => p.Id), Is.EqualTo(new[] { kept }));
        Assert.That(await LivePhotoIdsAsync(task.Id), Is.EqualTo(new[] { kept }));
        var evt = await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .SingleAsync(e => e.AdhocTaskId == task.Id && e.Type == AdhocEventType.PhotoRemoved);
        Assert.That(evt.PayloadJson, Is.EqualTo($"{{\"photoId\":{gone}}}"));
    }

    [Test]
    public async Task AddPhoto_DoesNotTouchOtherPhotos()
    {
        var (_, task) = await TaskAsync();
        var existing = await PhotoAsync(task.Id, Creator);
        var added = await AdhocTestKit.CreateSut(BackendConfigurationPnDbContext!, AdhocTestKit.CoreHelperFor(await GetCore()))
            .SavePhoto(AdhocTestKit.Worker(Recipient), task.Id, Encoding.UTF8.GetBytes("x"), "image/png");

        Assert.That(await LivePhotoIdsAsync(task.Id), Is.EquivalentTo(new[] { existing, added }));
    }

    [Test]
    public async Task RemovePhoto_Twice_IsIdempotent()
    {
        var (_, task) = await TaskAsync();
        var photo = await PhotoAsync(task.Id, Creator);

        await Sut().RemovePhoto(AdhocTestKit.Worker(Creator), task.Id, photo);
        var again = await Sut().RemovePhoto(AdhocTestKit.Worker(Creator), task.Id, photo);

        Assert.That(again.Id, Is.EqualTo(task.Id));
        Assert.That(again.Photos, Is.Empty);
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskEvents.CountAsync(e =>
            e.AdhocTaskId == task.Id && e.Type == AdhocEventType.PhotoRemoved), Is.EqualTo(1));
    }

    [Test]
    public async Task RemovePhoto_OfAnotherTask_IsNotFound()
    {
        var (_, task) = await TaskAsync();
        var (_, other) = await TaskAsync();
        var photo = await PhotoAsync(other.Id, Creator);

        await Assert.ThrowsAsync<AdhocTaskPhotoNotFoundException>(() =>
            Sut().RemovePhoto(AdhocTestKit.Worker(Creator), task.Id, photo));
        Assert.That(await LivePhotoIdsAsync(other.Id), Is.EqualTo(new[] { photo }));
    }

    [Test]
    public async Task RemovePhoto_RecipientOwnUpload_Allowed_OthersRefused()
    {
        var (_, task) = await TaskAsync();
        var own = await PhotoAsync(task.Id, Recipient);
        var creators = await PhotoAsync(task.Id, Creator);

        await Sut().RemovePhoto(AdhocTestKit.Worker(Recipient), task.Id, own);
        await Assert.ThrowsAsync<AdhocTaskUnauthorizedException>(() =>
            Sut().RemovePhoto(AdhocTestKit.Worker(Recipient), task.Id, creators));

        Assert.That(await LivePhotoIdsAsync(task.Id), Is.EqualTo(new[] { creators }));
    }

    [Test]
    public async Task RemovePhoto_Leader_RemovesAnyPhoto()
    {
        var (propertyId, task) = await TaskAsync();
        await AdhocTestKit.GrantPropertyAccessAsync(BackendConfigurationPnDbContext!, propertyId, Leader);
        await AdhocTestKit.MakeLeaderAsync(BackendConfigurationPnDbContext!, Leader);
        var photo = await PhotoAsync(task.Id, Recipient);

        await Sut().RemovePhoto(AdhocTestKit.Worker(Leader), task.Id, photo);

        Assert.That(await LivePhotoIdsAsync(task.Id), Is.Empty);
    }

    // --- Legacy keep-set (old apps) ---

    [Test]
    public async Task LegacyKeepSet_DoesNotDeleteAnotherUsersPhoto()
    {
        var (_, task) = await TaskAsync();
        var recipients = await PhotoAsync(task.Id, Recipient);
        var webUsers = await PhotoAsync(task.Id, userId: WebUserId);

        // The creator's old phone has not synced either photo and saves an empty keep-set.
        await Sut().UpdateTask(AdhocTestKit.Worker(Creator), task.Id, Edit(task, [], [Recipient]));

        Assert.That(await LivePhotoIdsAsync(task.Id), Is.EquivalentTo(new[] { recipients, webUsers }));
    }

    [Test]
    public async Task LegacyKeepSet_StillDeletesTheCallersOwnAndLegacyPhotos()
    {
        var (_, task) = await TaskAsync();
        var own = await PhotoAsync(task.Id, Creator);
        var legacy = await PhotoAsync(task.Id);
        var kept = await PhotoAsync(task.Id, Creator);

        await Sut().UpdateTask(AdhocTestKit.Worker(Creator), task.Id, Edit(task, [kept], [Recipient]));

        Assert.That(await LivePhotoIdsAsync(task.Id), Is.EqualTo(new[] { kept }));
        var removedEvents = await BackendConfigurationPnDbContext!.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == task.Id && e.Type == AdhocEventType.PhotoRemoved)
            .Select(e => e.PayloadJson).ToListAsync();
        Assert.That(removedEvents, Is.EquivalentTo(new[] { $"{{\"photoId\":{own}}}", $"{{\"photoId\":{legacy}}}" }),
            "a keep-set removal writes PhotoRemoved like RemovePhoto");
    }

    [Test]
    public async Task SkipPhotoReconcile_LeavesPhotosAlone()
    {
        var (_, task) = await TaskAsync();
        var own = await PhotoAsync(task.Id, Creator);
        var model = Edit(task, [], [Recipient]);
        model.SkipPhotoReconcile = true;

        await Sut().UpdateTask(AdhocTestKit.Worker(Creator, newClient: true), task.Id, model);

        Assert.That(await LivePhotoIdsAsync(task.Id), Is.EqualTo(new[] { own }));
    }

    [Test]
    public async Task RestPut_NullPhotoIdsAndAssignees_LeavesThemAlone()
    {
        var (_, task) = await TaskAsync();
        var own = await PhotoAsync(task.Id, userId: 1);
        var model = Edit(task, null, null);
        model.Title = "Renamed";

        var result = await Sut().UpdateTask(AdhocTestKit.Owner(), task.Id, model);

        Assert.That(result.Title, Is.EqualTo("Renamed"));
        Assert.That(result.AssignedWorkerIds, Is.EqualTo(new[] { Recipient }));
        Assert.That(await LivePhotoIdsAsync(task.Id), Is.EqualTo(new[] { own }));
    }

    [Test]
    public async Task SkipAssigneeReconcile_LeavesAssigneesAlone()
    {
        var (_, task) = await TaskAsync();
        var model = Edit(task, [], []);
        model.SkipAssigneeReconcile = true;

        var result = await Sut().UpdateTask(AdhocTestKit.Worker(Creator, newClient: true), task.Id, model);

        Assert.That(result.AssignedWorkerIds, Is.EqualTo(new[] { Recipient }));
        Assert.That(await BackendConfigurationPnDbContext!.AdhocTaskAssignmentLogs.CountAsync(l =>
            l.AdhocTaskId == task.Id), Is.EqualTo(1), "only the create's log row");
    }

    // --- Delta (Task 2 contract: a photo removal is a change of the task) ---

    [Test]
    public async Task Delta_PhotoRemoval_BringsTheTaskBack()
    {
        var (propertyId, task) = await TaskAsync();
        var photo = await PhotoAsync(task.Id, Creator);
        var past = DateTime.UtcNow.AddHours(-1);
        await AdhocTestKit.SetUpdatedAtAsync(BackendConfigurationPnDbContext!, task.Id, past);
        var cursor = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture);

        await Sut().RemovePhoto(AdhocTestKit.Worker(Creator), task.Id, photo);
        // Its own context, as a separate request has: the test context still tracks the task with the old UpdatedAt.
        await using var fresh = CreateFreshBackendConfigurationDbContext();
        var delta = await AdhocTestKit.CreateSut(fresh)
            .ListTasksDelta(AdhocTestKit.Worker(Creator), TaskScopeFilter.All, propertyId, cursor);

        Assert.That(delta.Tasks.Select(t => t.Id), Is.EqualTo(new[] { task.Id }));
    }
}
