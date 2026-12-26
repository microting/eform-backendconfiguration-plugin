#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.IO;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceTemplates;
using Services.ComplianceWorkers.Import;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere" › "Importér medarbejdere" (N6): the template, the dry run (writes nothing) and
/// the commit (R9's Opret per row). Admin only; 404 while the module is off. A refusal answers HTTP 200 with a failure
/// result, as ComplianceWorkersController does.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module/workers/import")]
public class ComplianceWorkerImportController(
    ComplianceWorkerImportService import,
    IBackendConfigurationLocalizationService localization) : Controller
{
    /// <summary>The file limit plus 1 MB for the multipart envelope (the host lifts Kestrel's limit to 100 MB).</summary>
    private const long MaxRequestBytes = WorkerImportParser.MaxBytes + 1024 * 1024;

    /// <summary>"Hent skabelon (XLSX)" / "Hent skabelon (CSV)".</summary>
    [HttpGet("template")]
    public IActionResult Template([FromQuery] string? format)
    {
        var (content, contentType, fileName) = ComplianceWorkerImportService.Template(format);
        return File(content, contentType, fileName);
    }

    /// <summary>"Tjek rækker": every row's status. Writes nothing.</summary>
    [HttpPost("dry-run")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public Task<OperationDataResult<WorkerImportPreviewModel>> DryRun(IFormFile? file) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, async () =>
            {
                var content = await ReadAsync(file).ConfigureAwait(false);
                return await import.DryRunAsync(file!.FileName, content, HttpContext.RequestAborted)
                    .ConfigureAwait(false);
            },
            message => new OperationDataResult<WorkerImportPreviewModel>(false, message));

    /// <summary>"Importér ‹n› medarbejdere": the same file again; every row still Klar goes through Opret.</summary>
    [HttpPost("commit")]
    [RequestSizeLimit(MaxRequestBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxRequestBytes)]
    public Task<OperationDataResult<WorkerImportResultModel>> Commit(IFormFile? file) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, async () =>
            {
                var content = await ReadAsync(file).ConfigureAwait(false);
                return await import.CommitAsync(file!.FileName, content).ConfigureAwait(false);
            },
            message => new OperationDataResult<WorkerImportResultModel>(false, message));

    private async Task<byte[]> ReadAsync(IFormFile? file)
    {
        if (file == null)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileUnreadable);
        }

        if (file.Length > WorkerImportParser.MaxBytes)
        {
            throw ComplianceRequestException.BadRequest(WorkerImportErrors.FileTooLarge);
        }

        await using var stream = new MemoryStream();
        await file.CopyToAsync(stream, HttpContext.RequestAborted).ConfigureAwait(false);
        return stream.ToArray();
    }
}
