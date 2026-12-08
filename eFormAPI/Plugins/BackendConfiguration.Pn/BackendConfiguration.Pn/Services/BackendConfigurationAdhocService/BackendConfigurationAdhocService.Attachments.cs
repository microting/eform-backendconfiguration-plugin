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
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Sentry;
using UserPropertyAccess;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Comments and photos.</summary>
public partial class BackendConfigurationAdhocService
{
    public async Task<AdhocTaskModel> AddComment(int workerId, int taskId, string text, bool isAdmin = false)
    {
        var task = await LoadTaskOrThrowAsync(taskId);
        var assignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
        var hasPropertyAccess = isAdmin || await propertyAccess.HasAccessAsync(workerId, task.PropertyId);

        if (!CanSee(task, workerId, isAdmin, hasPropertyAccess, assignedWorkerIds))
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not comment on adhoc task {taskId}.");
        }

        var comment = new AdhocTaskComment
        {
            AdhocTaskId = taskId,
            AuthorWorkerId = workerId,
            Text = text,
        };
        await comment.Create(dbContext);

        return await MapToModelAsync(task, assignedWorkerIds);
    }

    // --- Photos (IAdhocPhotoStorage + SDK UploadedData) ---

    public async Task<int> SavePhoto(int workerId, int taskId, byte[] bytes, string contentType, bool isAdmin = false)
    {
        if (bytes == null || bytes.Length == 0)
        {
            throw new ArgumentException("Photo bytes must not be empty.", nameof(bytes));
        }

        var extension = NormalizePhotoExtension(contentType);

        var task = await LoadTaskOrThrowAsync(taskId);
        var assignedWorkerIds = await LoadAssignedWorkerIdsAsync(taskId);
        var hasPropertyAccess = isAdmin || await propertyAccess.HasAccessAsync(workerId, task.PropertyId);

        if (!CanSee(task, workerId, isAdmin, hasPropertyAccess, assignedWorkerIds))
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not attach a photo to adhoc task {taskId}.");
        }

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

        var photo = new AdhocTaskPhoto
        {
            AdhocTaskId = taskId,
            UploadedDataId = uploadedData.Id,
            ContentType = contentType,
        };
        await photo.Create(dbContext).ConfigureAwait(false);

        return photo.Id;
    }

    public async Task<(Stream Content, string ContentType)> GetPhoto(int workerId, int photoId, bool isAdmin = false)
    {
        var photo = await dbContext.AdhocTaskPhotos
            .FirstOrDefaultAsync(p => p.Id == photoId && p.WorkflowState != Constants.WorkflowStates.Removed);
        if (photo == null)
        {
            throw new AdhocTaskPhotoNotFoundException(photoId);
        }

        var task = await LoadTaskOrThrowAsync(photo.AdhocTaskId);
        var assignedWorkerIds = await LoadAssignedWorkerIdsAsync(task.Id);
        var hasPropertyAccess = isAdmin || await propertyAccess.HasAccessAsync(workerId, task.PropertyId);

        if (!CanSee(task, workerId, isAdmin, hasPropertyAccess, assignedWorkerIds))
        {
            throw new AdhocTaskUnauthorizedException(
                $"Worker {workerId} may not view photo {photoId} on adhoc task {task.Id}.");
        }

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
}
