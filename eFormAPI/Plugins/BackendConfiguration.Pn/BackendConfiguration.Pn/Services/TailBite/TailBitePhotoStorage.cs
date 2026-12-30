// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.


#nullable enable

namespace BackendConfiguration.Pn.Services.TailBite;

using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Amazon.S3;
using BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Abstractions;
using Sentry;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>Owns the SDK UploadedData row and the stored bytes of a tail-bite photo.</summary>
public interface ITailBitePhotoStorage
{
    /// <summary>Stores the bytes and returns the id of the SDK UploadedData row that points at them.</summary>
    Task<int> StoreAsync(byte[] bytes, string contentType);

    /// <summary>Opens the stored bytes of an UploadedData row, with the content type its extension implies.</summary>
    Task<(Stream Content, string ContentType)> OpenAsync(int uploadedDataId);
}

// Mirrors the storage sequence of BackendConfigurationAdhocService.SavePhoto so both land in the same store; keep the two in sync.
public class TailBitePhotoStorage(IAdhocPhotoStorage inner, IEFormCoreService coreHelper) : ITailBitePhotoStorage
{
    public async Task<int> StoreAsync(byte[] bytes, string contentType)
    {
        if (bytes is null || bytes.Length == 0) throw new TailBiteValidationException("The photo is empty.");
        var extension = PhotoExtension(contentType);

        var core = await coreHelper.GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        string checksum;
        using (var md5 = MD5.Create())
        {
            checksum = BitConverter.ToString(md5.ComputeHash(bytes)).Replace("-", string.Empty).ToLowerInvariant();
        }

        // Two-phase FileName write: create first to get the row's Id, then fold it into the final storage key
        // so rows sharing a checksum (re-uploads) don't collide. FileLocation stays blank: the bytes are reached
        // only through the photo storage by FileName.
        var uploadedData = new SdkUploadedData
        {
            Checksum = checksum,
            FileName = $"{checksum}.{extension}",
            FileLocation = "",
            Extension = $".{extension}",
        };
        await uploadedData.Create(sdkDbContext);

        var fileName = $"{uploadedData.Id}_{uploadedData.FileName}";
        try
        {
            uploadedData.FileName = fileName;
            await uploadedData.Update(sdkDbContext);

            using var stream = new MemoryStream(bytes);
            await inner.PutAsync(fileName, stream);
        }
        catch
        {
            // With no bytes behind it the row would be an orphan; a failed cleanup must not replace the real error.
            try
            {
                await uploadedData.Delete(sdkDbContext);
            }
            catch (Exception cleanupException)
            {
                SentrySdk.CaptureException(cleanupException);
            }

            throw;
        }

        return uploadedData.Id;
    }

    public async Task<(Stream Content, string ContentType)> OpenAsync(int uploadedDataId)
    {
        var core = await coreHelper.GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();
        var uploadedData = await sdkDbContext.UploadedDatas.AsNoTracking().FirstOrDefaultAsync(u => u.Id == uploadedDataId)
                           ?? throw TailBiteNotFoundException.PhotoNotFound();
        Stream content;
        try
        {
            content = await inner.GetAsync(uploadedData.FileName);
        }
        // Bytes gone from the store (a reset local folder, a deleted S3 object) answer like any other missing photo.
        catch (Exception e) when (e is FileNotFoundException or AmazonS3Exception { StatusCode: HttpStatusCode.NotFound })
        {
            throw TailBiteNotFoundException.PhotoNotFound();
        }
        // TailBiteRegistrationPhoto has no ContentType column; StoreAsync only ever writes .jpg or .png.
        return (content, uploadedData.Extension == ".png" ? "image/png" : "image/jpeg");
    }

    private static string PhotoExtension(string contentType) => contentType?.Trim().ToLowerInvariant() switch
    {
        "image/jpeg" or "image/jpg" => "jpg",
        "image/png" => "png",
        _ => throw new TailBiteValidationException($"contentType must be image/jpeg, image/jpg or image/png (was '{contentType}').")
    };
}
