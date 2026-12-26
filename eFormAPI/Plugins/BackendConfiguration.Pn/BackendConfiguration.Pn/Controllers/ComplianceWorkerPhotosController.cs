#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.IO;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Sentry;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceTemplates;
using Services.ComplianceWorkers;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere" › Redigér › Billede (N7). Admin only and logged in, 404 while the module is off:
/// there is no public, signed or QR address (X3). The writes answer a refusal with HTTP 200 and a failure result, as
/// ComplianceWorkersController does; the read answers a bare status.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceWorkerPhotosController(
    ComplianceWorkerPhotoService photos,
    IBackendConfigurationLocalizationService localization) : Controller
{
    /// <summary>
    /// The photo limit plus 1 MB for the multipart envelope. The host lifts Kestrel's limit to 100 MB, so the route sets
    /// its own (as ChemicalsController does).
    /// </summary>
    private const long MaxRequestBytes = ComplianceWorkerPhotoService.MaxBytes + 1024 * 1024;

    /// <summary>"Vælg fil".</summary>
    [HttpPost("workers/{siteId:int}/photo")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public Task<OperationDataResult<WorkerPhotoModel>> Upload(int siteId, IFormFile? file) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, async () =>
            {
                // The size and the type are checked by UploadAsync; the route's limit already bounds the copy.
                if (file == null)
                {
                    throw ComplianceRequestException.BadRequest(ComplianceWorkerErrors.PhotoInvalid);
                }

                await using var stream = new MemoryStream();
                await file.CopyToAsync(stream, HttpContext.RequestAborted).ConfigureAwait(false);
                return await photos.UploadAsync(siteId, stream.ToArray(), file.ContentType, HttpContext.RequestAborted)
                    .ConfigureAwait(false);
            },
            message => new OperationDataResult<WorkerPhotoModel>(false, message));

    /// <summary>"Fjern billede".</summary>
    [HttpDelete("workers/{siteId:int}/photo")]
    public Task<OperationResult> Remove(int siteId) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization,
            () => photos.RemoveAsync(siteId, HttpContext.RequestAborted),
            message => new OperationResult(false, message));

    /// <summary>The photo for the list and the dialog, read with the admin's token. Never cached by a proxy.</summary>
    [HttpGet("workers/{siteId:int}/photo")]
    public async Task<IActionResult> Read(int siteId)
    {
        try
        {
            var content = await photos.ReadAsync(siteId, HttpContext.RequestAborted).ConfigureAwait(false);
            Response.Headers.CacheControl = "no-store";
            return File(content, ComplianceWorkerPhotoService.ContentType);
        }
        catch (ComplianceRequestException e)
        {
            return StatusCode(e.StatusCode);
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return StatusCode(StatusCodes.Status500InternalServerError);
        }
    }
}
