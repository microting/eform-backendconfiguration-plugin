#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceTemplates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Sentry;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceTemplates;

/// <summary>The PDF (SOP) of a template's ShowPdf field. Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceTemplateSopController(
    IComplianceTemplateSopService sopService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpPost("templates/{id:int}/fields/{fieldId:int}/sop")]
    public Task<OperationDataResult<ComplianceSopModel>> Upload(int id, int fieldId, IFormFile? file) =>
        ComplianceModuleResponses.RunAsync(this, localization, async () =>
            {
                if (file == null || file.Length == 0 || file.Length > ComplianceTemplateSopService.MaxBytes)
                {
                    throw ComplianceRequestException.BadRequest(ComplianceTemplateErrors.SopNotPdf);
                }

                await using var content = file.OpenReadStream();
                return await sopService.UploadAsync(id, fieldId, content, file.FileName, HttpContext.RequestAborted)
                    .ConfigureAwait(false);
            },
            message => new OperationDataResult<ComplianceSopModel>(false, message));

    [HttpGet("templates/{id:int}/fields/{fieldId:int}/sop")]
    public async Task<IActionResult> Download(int id, int fieldId)
    {
        try
        {
            var sop = await sopService.DownloadAsync(id, fieldId, HttpContext.RequestAborted).ConfigureAwait(false);
            return File(sop.Content, "application/pdf", sop.FileName);
        }
        catch (ComplianceRequestException e)
        {
            return StatusCode(e.StatusCode, string.Join(" ", e.ErrorKeys.Select(localization.GetString)));
        }
        catch (Exception e)
        {
            SentrySdk.CaptureException(e);
            return StatusCode(StatusCodes.Status500InternalServerError,
                localization.GetString(ComplianceTemplateErrors.UnexpectedError));
        }
    }

    [HttpDelete("templates/{id:int}/fields/{fieldId:int}/sop")]
    public Task<OperationResult> Delete(int id, int fieldId) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => sopService.DeleteAsync(id, fieldId, HttpContext.RequestAborted),
            message => new OperationResult(false, message));
}
