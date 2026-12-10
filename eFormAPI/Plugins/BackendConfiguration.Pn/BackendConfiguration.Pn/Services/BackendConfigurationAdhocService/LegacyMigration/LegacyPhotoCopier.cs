#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Amazon.S3;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using SdkUploadedData = Microting.eForm.Infrastructure.Data.Entities.UploadedData;

/// <summary>
/// The new Adhoc upload a legacy photo was copied to. <see cref="UploadedDataId"/> is the NEW
/// <c>UploadedData</c> row (never the legacy id); <see cref="FileName"/> is its storage key.
/// </summary>
public sealed record CopiedPhoto(int UploadedDataId, string ContentType, string FileName);

/// <summary>Exactly one of <see cref="Photo"/> and <see cref="FailureReason"/> is set.</summary>
public sealed record LegacyPhotoCopyResult(CopiedPhoto? Photo, string? FailureReason);

/// <summary>
/// Spec §6.2 / C-4: copies a legacy task photo into a NEW <c>UploadedData</c> plus a NEW storage
/// key, so the Adhoc purge job can never delete bytes a legacy row still shows. The legacy
/// <c>UploadedData</c> row is only read, never modified. A storage error other than "object not
/// found" (auth, network, throttling) propagates, so the migrator fails that family and a re-run
/// retries it.
/// </summary>
public sealed class LegacyPhotoCopier
{
    private static readonly Dictionary<string, string> ContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".png"] = "image/png",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".heic"] = "image/heic",
    };

    private readonly MicrotingDbContext sdkDbContext;
    private readonly IAdhocPhotoStorage photoStorage;

    public LegacyPhotoCopier(MicrotingDbContext sdkDbContext, IAdhocPhotoStorage photoStorage)
    {
        this.sdkDbContext = sdkDbContext;
        this.photoStorage = photoStorage;
    }

    /// <summary>
    /// Copies the original (<c>{Id}_{Checksum}{Extension}</c>, falling back to <c>_700_</c>) to a
    /// new upload. The result carries a failure reason, never a photo, when the legacy row, its
    /// extension or both objects are missing, or when writing the copy fails.
    /// </summary>
    public async Task<LegacyPhotoCopyResult> CopyAsync(int legacyUploadedDataId, CancellationToken ct = default)
    {
        var legacy = await sdkDbContext.UploadedDatas.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == legacyUploadedDataId, ct).ConfigureAwait(false);
        if (legacy == null)
        {
            return Failed($"legacy UploadedData {legacyUploadedDataId} not found");
        }

        var extension = legacy.Extension ?? string.Empty;
        if (!ContentTypes.TryGetValue(extension, out var contentType))
        {
            return Failed($"legacy UploadedData {legacyUploadedDataId} has unsupported extension '{extension}'");
        }

        var bytes = await TryReadOriginalAsync(legacy.Id, legacy.Checksum, extension, ct).ConfigureAwait(false);
        if (bytes == null)
        {
            return Failed($"no stored object for legacy UploadedData {legacyUploadedDataId} (original and _700_ missing)");
        }

        try
        {
            var (id, fileName) = await PersistCopyAsync(bytes, extension.ToLowerInvariant()).ConfigureAwait(false);
            return new LegacyPhotoCopyResult(new CopiedPhoto(id, contentType, fileName), null);
        }
        catch (Exception e)
        {
            return Failed($"writing the copy of legacy UploadedData {legacyUploadedDataId} failed: {e.GetType().Name}");
        }
    }

    private static LegacyPhotoCopyResult Failed(string reason) => new(null, reason);

    /// <summary>The original's bytes, else the _700_ bytes; null when neither holds any.</summary>
    private async Task<byte[]?> TryReadOriginalAsync(int id, string? checksum, string extension, CancellationToken ct)
    {
        foreach (var key in new[] { $"{id}_{checksum}{extension}", $"{id}_700_{checksum}{extension}" })
        {
            var bytes = await TryReadAsync(key, ct).ConfigureAwait(false);
            if (bytes is { Length: > 0 })
            {
                return bytes;
            }
        }

        return null;
    }

    /// <summary>
    /// Same create / fold-the-Id-into-the-key / put sequence as
    /// <c>BackendConfigurationAdhocService.SavePhoto</c>; on failure the new row is removed and
    /// the error rethrown. Not shared with SavePhoto: that method's body is inline with its
    /// cleanup reporting to Sentry, and changing it is out of scope for a read-only migrator.
    /// </summary>
    private async Task<(int Id, string FileName)> PersistCopyAsync(byte[] bytes, string lowerExtension)
    {
        var checksum = Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
        var uploadedData = new SdkUploadedData
        {
            Checksum = checksum,
            FileName = $"{checksum}{lowerExtension}",
            FileLocation = "",
            Extension = lowerExtension,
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
            try
            {
                await uploadedData.Delete(sdkDbContext).ConfigureAwait(false);
            }
            catch
            {
                // the original failure is the one that matters
            }

            throw;
        }

        return (uploadedData.Id, fileName);
    }

    /// <summary>Null only for a genuine not-found; any other storage error propagates.</summary>
    private async Task<byte[]?> TryReadAsync(string key, CancellationToken ct)
    {
        try
        {
            await using var stream = await photoStorage.GetAsync(key).ConfigureAwait(false);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
            return ms.ToArray();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException
                                  || e is AmazonS3Exception { StatusCode: HttpStatusCode.NotFound })
        {
            return null;
        }
    }
}
