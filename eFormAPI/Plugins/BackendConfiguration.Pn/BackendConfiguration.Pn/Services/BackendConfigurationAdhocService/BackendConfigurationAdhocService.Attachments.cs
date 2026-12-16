/*
The MIT License (MIT)

Copyright (c) 2007 - 2022 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Comments and photos.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<AdhocTaskModel> AddComment(AdhocActor actor, int taskId, string text, string? clientRequestId = null)
    {
        var key = AdhocIdempotency.Normalize(clientRequestId);
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.Comment, access, facts);

        // §10.2: a retried comment (same task, author and key) adds nothing and answers with the task.
        if (key == null || await FindOwnCommentAsync(actor, taskId, key) == null)
        {
            // §5.2: an archived task takes no comments (a replay above still answers).
            AdhocTransitions.Require(AdhocTransition.Comment, task);
            await AdhocIdempotency.InsertOrRecoverAsync(dbContext, key,
                () => InsertCommentAsync(access, facts, task, text, key),
                () => FindOwnCommentAsync(actor, taskId, key!));
        }

        // The insert touched UpdatedAt behind the tracker (and a recovery cleared it): read the row once more.
        task = await LoadTaskOrThrowAsync(taskId);
        await dbContext.Entry(task).ReloadAsync();
        return await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(taskId));
    }

    /// <summary>
    /// The comment stamped with its author (also what the actor-bound replay lookup matches); touches the task. A
    /// recipient's first comment starts the task (§5.2 auto-start). Queues the comment push here, on the insert path
    /// only, so a replay never notifies anyone twice.
    /// </summary>
    private async Task<AdhocTaskComment> InsertCommentAsync(AdhocAccess access, AdhocTaskFacts facts,
        AdhocTaskEntity task, string text, string? key)
    {
        var actor = access.Actor;
        var comment = new AdhocTaskComment
        {
            AdhocTaskId = task.Id,
            AuthorWorkerId = access.StampSiteFor(task.PropertyId) ?? 0,
            AuthorKind = actor.Kind,
            AuthorUserId = actor.Kind == AdhocActorKind.User ? actor.UserId : null,
            AuthorName = actor.Name,
            Text = text,
            ClientRequestId = key,
        };
        await comment.Create(dbContext);
        await AdhocWrite.TouchAsync(dbContext, task.Id);
        await AutoStartAsync(task, access, facts);
        await QueueCommentAsync(access, task, comment);
        return comment;
    }

    /// <summary>This actor's comment on the task under the key; removed comments count (a key is spent once used).</summary>
    private Task<AdhocTaskComment?> FindOwnCommentAsync(AdhocActor actor, int taskId, string clientRequestId)
    {
        if (AdhocActorKey.For(actor) is not { } owner)
        {
            return Task.FromResult<AdhocTaskComment?>(null);
        }

        var (kind, siteIds, userId) = owner;
        return dbContext.AdhocTaskComments.AsNoTracking().FirstOrDefaultAsync(c =>
            c.AdhocTaskId == taskId && c.ClientRequestId == clientRequestId && c.AuthorKind == kind
            && ((kind == AdhocActorKind.Worker && siteIds.Contains(c.AuthorWorkerId))
                || (kind == AdhocActorKind.User && c.AuthorUserId == userId)));
    }

    // --- Photos (IAdhocPhotoStorage + SDK UploadedData) ---

    public async Task<int> SavePhoto(AdhocActor actor, int taskId, byte[] bytes, string contentType, string? clientRequestId = null)
    {
        if (bytes == null || bytes.Length == 0)
        {
            throw new ArgumentException("Photo bytes must not be empty.", nameof(bytes));
        }

        var extension = NormalizePhotoExtension(contentType);
        var key = AdhocIdempotency.Normalize(clientRequestId);

        var (task, access, facts) = await LoadForAsync(actor, taskId);
        AdhocPolicy.Require(AdhocOperation.AddPhoto, access, facts);

        // §10.2: a retried upload answers with the photo the first call stored, before any bytes are written.
        if (key != null && await FindOwnUploadAsync(actor, taskId, key) is { } existing)
        {
            return existing.PhotoId;
        }

        // §5.2: an archived task takes no photos.
        AdhocTransitions.Require(AdhocTransition.AddPhoto, task);

        var uploadedData = await StorePhotoBytesAsync(bytes, extension);

        var stored = await AdhocIdempotency.InsertOrRecoverAsync(dbContext, key,
            async () =>
            {
                var photo = new AdhocTaskPhoto
                {
                    AdhocTaskId = taskId,
                    UploadedDataId = uploadedData.Id,
                    ContentType = contentType,
                    UploadedByWorkerId = access.StampSiteFor(task.PropertyId),
                    UploadedByUserId = actor.Kind == AdhocActorKind.User ? actor.UserId : null,
                };
                await photo.Create(dbContext);
                // Decision G4: the event carries the photo id, so a replay can answer with it. It also touches the task.
                var payload = new AdhocPhotoPayload(photo.Id);
                await AdhocEvents.AppendAsync(dbContext, access, taskId, task.PropertyId, AdhocEventType.PhotoAdded,
                    payload, key);
                // §5.2: a recipient's first photo starts the task (its own Started event).
                await AutoStartAsync(task, access, facts);
                return payload;
            },
            () => FindOwnUploadAsync(actor, taskId, key!),
            // Ours is rolled back, so its UploadedData row goes too. The blob stays behind (IAdhocPhotoStorage has no
            // delete); nothing references it.
            () => DiscardUploadAsync(uploadedData));
        return stored.PhotoId;
    }

    /// <summary>An UploadedData row with its bytes stored, and the SDK context that wrote it (for a later discard).</summary>
    private sealed record StoredUpload(SdkUploadedData Data, Microting.eForm.Infrastructure.MicrotingDbContext Sdk)
    {
        public int Id => Data.Id;
    }

    /// <summary>
    /// Writes the SDK UploadedData row and the bytes behind it (IAdhocPhotoStorage). A failed upload removes the row
    /// again and rethrows.
    /// </summary>
    private async Task<StoredUpload> StorePhotoBytesAsync(byte[] bytes, string extension)
    {
        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        string checksum;
        using (var md5 = MD5.Create())
        {
            checksum = BitConverter.ToString(md5.ComputeHash(bytes))
                .Replace("-", string.Empty)
                .ToLowerInvariant();
        }

        // Two-phase FileName write mirrors EventsGrpcService.UploadPhoto /
        // BackendConfigurationTaskManagementService.CreateTask: create first
        // to get the row's Id, then fold it into the final storage key so rows
        // sharing a checksum (re-uploads) don't collide.
        // FileLocation is left blank - the bytes are reached only through
        // IAdhocPhotoStorage by FileName (S3, or LocalAdhocPhotoStorage's temp
        // dir when s3Enabled is false), never by a recorded path.
        var uploadedData = new SdkUploadedData
        {
            Checksum = checksum,
            FileName = $"{checksum}.{extension}",
            FileLocation = "",
            Extension = $".{extension}",
        };
        await uploadedData.Create(sdkDbContext).ConfigureAwait(false);

        var fileName = $"{uploadedData.Id}_{uploadedData.FileName}";
        try
        {
            uploadedData.FileName = fileName;
            await uploadedData.Update(sdkDbContext).ConfigureAwait(false);

            using var stream = new MemoryStream(bytes);
            await photoStorage.PutAsync(fileName, stream).ConfigureAwait(false);
        }
        catch
        {
            // The row above exists only to key the upload; with no bytes
            // behind it, it would be an orphan nothing ever references. A
            // failed cleanup must not replace the error the caller needs.
            try
            {
                await uploadedData.Delete(sdkDbContext).ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                SentrySdk.CaptureException(cleanupException);
            }

            throw;
        }

        return new StoredUpload(uploadedData, sdkDbContext);
    }

    /// <summary>Removes an UploadedData row whose AdhocTaskPhoto was never written; a failed cleanup only reports.</summary>
    private static async Task DiscardUploadAsync(StoredUpload upload)
    {
        try
        {
            await upload.Data.Delete(upload.Sdk).ConfigureAwait(false);
        }
        catch (Exception cleanupException)
        {
            SentrySdk.CaptureException(cleanupException);
        }
    }

    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>This actor's PhotoAdded event under the key (the actor stamp on the event), as its payload.</summary>
    private async Task<AdhocPhotoPayload?> FindOwnUploadAsync(AdhocActor actor, int taskId, string clientRequestId)
    {
        if (AdhocActorKey.For(actor) is not { } owner)
        {
            return null;
        }

        var (kind, siteIds, userId) = owner;
        var payload = await dbContext.AdhocTaskEvents.AsNoTracking()
            .Where(e => e.AdhocTaskId == taskId && e.ClientRequestId == clientRequestId
                        && e.Type == AdhocEventType.PhotoAdded && e.ActorKind == kind
                        && ((kind == AdhocActorKind.Worker && e.ActorSiteId != null && siteIds.Contains(e.ActorSiteId.Value))
                            || (kind == AdhocActorKind.User && e.ActorUserId == userId)))
            .Select(e => e.PayloadJson)
            .FirstOrDefaultAsync();
        return string.IsNullOrEmpty(payload) ? null : JsonSerializer.Deserialize<AdhocPhotoPayload>(payload, PayloadJson);
    }

    public async Task<(Stream Content, string ContentType)> GetPhoto(AdhocActor actor, int photoId)
    {
        var photo = await dbContext.AdhocTaskPhotos
            .FirstOrDefaultAsync(p => p.Id == photoId && p.WorkflowState != Constants.WorkflowStates.Removed);
        if (photo == null)
        {
            throw new AdhocTaskPhotoNotFoundException(photoId);
        }

        var (_, access, facts) = await LoadForAsync(actor, photo.AdhocTaskId);
        AdhocPolicy.Require(AdhocOperation.See, access, facts);

        var core = await coreHelper.GetCore().ConfigureAwait(false);
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        var uploadedData = await sdkDbContext.UploadedDatas
            .FirstOrDefaultAsync(u => u.Id == photo.UploadedDataId).ConfigureAwait(false);
        if (uploadedData == null)
        {
            throw new AdhocTaskPhotoNotFoundException(photoId);
        }

        var content = await photoStorage.GetAsync(uploadedData.FileName).ConfigureAwait(false);
        return (content, photo.ContentType);
    }

    private static string NormalizePhotoExtension(string contentType)
    {
        return contentType?.Trim().ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => "jpg",
            "image/png" => "png",
            _ => throw new ArgumentException(
                $"contentType must be image/jpeg, image/jpg, or image/png (was '{contentType}').",
                nameof(contentType)),
        };
    }

    // --- Explicit photo removal (spec §10.3, WS-G) ---

    public async Task<AdhocTaskModel> RemovePhoto(AdhocActor actor, int taskId, int photoId)
    {
        var (task, access, facts) = await LoadForAsync(actor, taskId);
        var photo = await dbContext.AdhocTaskPhotos.FirstOrDefaultAsync(p => p.Id == photoId && p.AdhocTaskId == taskId)
                    ?? throw new AdhocTaskPhotoNotFoundException(photoId);
        AdhocPolicy.Require(AdhocOperation.RemovePhoto, access,
            facts with { PhotoUploadedByWorkerId = photo.UploadedByWorkerId, PhotoUploadedByUserId = photo.UploadedByUserId });

        // A retry of an already-removed photo keeps its original success, also once the task is archived.
        if (photo.WorkflowState != Constants.WorkflowStates.Removed)
        {
            AdhocTransitions.Require(AdhocTransition.RemovePhoto, task);
            await AdhocWrite.InTransactionAsync(dbContext, async () =>
            {
                await photo.Delete(dbContext);
                // Decision G4: the event names the photo. It also touches the task.
                await AdhocEvents.AppendAsync(dbContext, access, taskId, task.PropertyId, AdhocEventType.PhotoRemoved,
                    new AdhocPhotoPayload(photoId));
                return true;
            });
            await dbContext.Entry(task).ReloadAsync();
        }

        return await MapToModelAsync(task, await LoadAssignedWorkerIdsAsync(taskId));
    }
}
