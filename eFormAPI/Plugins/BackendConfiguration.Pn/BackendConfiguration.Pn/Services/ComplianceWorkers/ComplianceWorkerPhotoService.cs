#nullable enable
namespace BackendConfiguration.Pn.Services.ComplianceWorkers;

using System;
using System.IO;
using System.Net;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Amazon.S3;
using BackendConfigurationAdhocService;
using ComplianceTemplates;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// The worker's photo on "Compliance (ny)" › "Medarbejdere" (N7). Admin only, through the logged-in web (X3: no QR link,
/// no anonymous upload). The bytes go through the same <see cref="IAdhocPhotoStorage"/> as the Kemi place photo (S3 or
/// local disk by the SDK's s3Enabled setting); <see cref="WorkerProfile.PhotoKey"/> holds the file name.
/// </summary>
public sealed class ComplianceWorkerPhotoService(
    ComplianceWorkersService workers,
    IAdhocPhotoStorage storage,
    BackendConfigurationPnDbContext db,
    IUserService userService)
{
    /// <summary>The browser sends a 400 × 400 JPEG of about 50 KB; this bounds a direct API call.</summary>
    internal const int MaxBytes = 5 * 1024 * 1024;

    internal const string ContentType = "image/jpeg";

    private const string Removed = Constants.WorkflowStates.Removed;

    /// <summary>
    /// Only a JPEG that starts as one: the file is served back to the browser with this content type, so the bytes must
    /// match it. Everything else, and an empty or oversize file, is refused before anything is stored.
    /// </summary>
    internal static bool IsValid(byte[]? content, string? contentType) =>
        string.Equals(contentType, ContentType, StringComparison.OrdinalIgnoreCase)
        && content is { Length: >= 3 and <= MaxBytes }
        && content[0] == 0xFF && content[1] == 0xD8 && content[2] == 0xFF;

    /// <summary>A new name per upload, so a cached image never shows an older photo.</summary>
    internal static string FileName(int siteId) => $"worker-photo-{siteId}-{Guid.NewGuid():N}.jpg";

    /// <summary>"Vælg fil": an active worker only; a worker made on the old page gets its profile (and initials) here.</summary>
    public async Task<OperationDataResult<WorkerPhotoModel>> UploadAsync(int siteId, byte[] content, string? contentType,
        CancellationToken ct = default)
    {
        if (!IsValid(content, contentType))
        {
            throw ComplianceRequestException.BadRequest(ComplianceWorkerErrors.PhotoInvalid);
        }

        var worker = await workers.ActiveWorkerAsync(siteId).ConfigureAwait(false);
        var fileName = FileName(siteId);
        await using (var stream = new MemoryStream(content))
        {
            await storage.PutAsync(fileName, stream).ConfigureAwait(false);
        }

        var profile = await workers.SaveProfileAsync(siteId, worker.UserFirstName, worker.UserLastName,
            p => p.PhotoKey = fileName, ct).ConfigureAwait(false);
        return new OperationDataResult<WorkerPhotoModel>(true, new WorkerPhotoModel { PhotoKey = profile.PhotoKey });
    }

    /// <summary>"Fjern billede": clears the key. No photo (or no profile) is already the result, so it succeeds.</summary>
    public async Task<OperationResult> RemoveAsync(int siteId, CancellationToken ct = default)
    {
        var profile = await LiveProfile(siteId).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(profile?.PhotoKey))
        {
            profile.PhotoKey = null;
            profile.UpdatedByUserId = userService.UserId;
            await profile.Update(db).ConfigureAwait(false);
        }

        return new OperationResult(true);
    }

    /// <summary>The photo's bytes, for the list and the dialog. No photo is a not-found.</summary>
    public async Task<byte[]> ReadAsync(int siteId, CancellationToken ct = default)
    {
        var photoKey = await LiveProfile(siteId).AsNoTracking().Select(x => x.PhotoKey).SingleOrDefaultAsync(ct)
            .ConfigureAwait(false);
        if (string.IsNullOrEmpty(photoKey))
        {
            throw ComplianceRequestException.NotFound(ComplianceWorkerErrors.PhotoNotFound);
        }

        Stream stream;
        try
        {
            stream = await storage.GetAsync(photoKey).ConfigureAwait(false);
        }
        catch (Exception e) when (e is FileNotFoundException or AmazonS3Exception { StatusCode: HttpStatusCode.NotFound })
        {
            // A lost object (local disk lives in the container's temp dir and does not survive its reset) is a missing
            // photo, not an error: the list shows the initials instead of one Sentry event per row.
            throw ComplianceRequestException.NotFound(ComplianceWorkerErrors.PhotoNotFound);
        }

        await using (stream)
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
            return buffer.ToArray();
        }
    }

    /// <summary>The worker's profile unless it is removed (SiteId is unique, so at most one).</summary>
    private IQueryable<WorkerProfile> LiveProfile(int siteId) =>
        db.WorkerProfiles.Where(x => x.SiteId == siteId && x.WorkflowState != Removed);
}
