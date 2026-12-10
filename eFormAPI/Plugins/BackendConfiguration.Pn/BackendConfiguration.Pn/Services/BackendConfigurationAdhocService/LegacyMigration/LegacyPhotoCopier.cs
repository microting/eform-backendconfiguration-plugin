#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>
/// The new Adhoc upload a legacy photo was copied to. <see cref="UploadedDataId"/> is the NEW
/// <c>UploadedData</c> row (never the legacy id); <see cref="FileName"/> is its storage key.
/// </summary>
public sealed record CopiedPhoto(int UploadedDataId, string ContentType, string FileName);

/// <summary>
/// Spec §6.2 / C-4: copies a legacy task photo into a NEW <c>UploadedData</c> plus a NEW storage
/// key, so the Adhoc purge job can never delete bytes a legacy row still shows. The legacy
/// <c>UploadedData</c> row is only read, never modified.
/// </summary>
public sealed class LegacyPhotoCopier
{
    private readonly MicrotingDbContext sdkDbContext;
    private readonly IAdhocPhotoStorage photoStorage;

    /// <summary>Why the last <see cref="CopyAsync"/> returned null (null after a success).</summary>
    public string? LastFailureReason { get; private set; }

    public LegacyPhotoCopier(MicrotingDbContext sdkDbContext, IAdhocPhotoStorage photoStorage)
    {
        this.sdkDbContext = sdkDbContext;
        this.photoStorage = photoStorage;
    }

    /// <summary>
    /// Copies the original (<c>{id}_{checksum}{ext}</c>, falling back to <c>_700_</c>) to a new
    /// upload. Returns null, with <paramref name="reason"/> set, when the legacy row or both
    /// objects are missing; the caller migrates the family without the photo and reports it.
    /// </summary>
    public async Task<CopiedPhoto?> CopyAsync(int legacyUploadedDataId, CancellationToken ct = default)
    {
        var (copied, reason) = await TryCopyAsync(legacyUploadedDataId, ct).ConfigureAwait(false);
        LastFailureReason = reason;
        return copied;
    }

    private async Task<(CopiedPhoto?, string?)> TryCopyAsync(int legacyId, CancellationToken ct)
    {
        var legacy = await sdkDbContext.UploadedDatas.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == legacyId, ct).ConfigureAwait(false);
        if (legacy == null)
        {
            return (null, $"legacy UploadedData {legacyId} not found");
        }

        var extension = (legacy.Extension ?? string.Empty).TrimStart('.').ToLowerInvariant();
        var contentType = ContentTypeFor(extension);
        if (contentType == null)
        {
            return (null, $"legacy UploadedData {legacyId} has unsupported extension '{extension}'");
        }

        byte[]? bytes = null;
        foreach (var key in new[]
                 {
                     $"{legacy.Id}_{legacy.Checksum}.{extension}",
                     $"{legacy.Id}_700_{legacy.Checksum}.{extension}",
                 })
        {
            bytes = await TryReadAsync(key, ct).ConfigureAwait(false);
            if (bytes != null)
            {
                break;
            }
        }

        if (bytes == null || bytes.Length == 0)
        {
            return (null, $"no stored object for legacy UploadedData {legacyId} (original and _700_ missing)");
        }

        var checksum = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();

        // Same two-phase naming as BackendConfigurationAdhocService.SavePhoto: create to get the
        // Id, fold it into the final key, then write the bytes.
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
        catch (Exception e)
        {
            // No bytes behind the new row: remove it so no orphan remains.
            try
            {
                await uploadedData.Delete(sdkDbContext).ConfigureAwait(false);
            }
            catch
            {
                // the original failure is the one that matters
            }

            return (null, $"writing the copy of legacy UploadedData {legacyId} failed: {e.GetType().Name}");
        }

        return (new CopiedPhoto(uploadedData.Id, contentType, fileName), null);
    }

    private async Task<byte[]?> TryReadAsync(string key, CancellationToken ct)
    {
        try
        {
            await using var stream = await photoStorage.GetAsync(key).ConfigureAwait(false);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // Storage backends signal a missing object differently (FileNotFound, S3 errors);
            // any failure to read this key means "try the next key".
            return null;
        }
    }

    private static string? ContentTypeFor(string extension) => extension switch
    {
        "jpg" or "jpeg" => "image/jpeg",
        "png" => "image/png",
        _ => null,
    };
}
