#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceReport;
using Infrastructure.Models.ComplianceReports;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationComplianceExportService;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceReports;

/// <summary>
/// The "Rapporter" tab: control reports per CHR. Not <c>compliance-report</c>, which is the standalone Compliance
/// page. Admin only; 404 while the module is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceReportsController(
    IControlReportService reportService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("reports/form")]
    public Task<OperationDataResult<ControlReportFormModel>> GetForm([FromQuery] int? setId) =>
        Run(() => reportService.GetFormAsync(setId, HttpContext.RequestAborted));

    /// <summary>
    /// The PDF (one property) or the zip (several), as <see cref="ComplianceReportController.Export"/> answers a file:
    /// <c>Content-Disposition</c> with an ASCII fallback and an RFC 5987 name. A refusal answers its status (404 or
    /// 400) with the message as plain text.
    /// </summary>
    [HttpPost("reports/render")]
    [ProducesResponseType(typeof(string), 400)]
    [ProducesResponseType(typeof(string), 404)]
    public async Task<IActionResult> Render([FromBody] ControlReportSpecModel? spec)
    {
        var aborted = HttpContext.RequestAborted;
        var clientAborted = false;
        var result = await Run(async () =>
        {
            try
            {
                return await reportService.RenderAsync(ComplianceModuleResponses.Required(spec), aborted);
            }
            catch (OperationCanceledException) when (aborted.IsCancellationRequested)
            {
                // The user went away mid-render (up to 50 soffice runs). Routine, as the Compliance export treats it:
                // caught here, before RunAsync's catch-all would send it to Sentry. Nobody reads the answer.
                clientAborted = true;
                return new OperationDataResult<ComplianceExportFileModel>(false, "");
            }
        });
        if (clientAborted)
        {
            return new EmptyResult();
        }

        if (!result.Success)
        {
            // RunAsync set the refusal's status; anything else is a 400, as the export answers it.
            var status = Response.StatusCode;
            return StatusCode(status >= 400 ? status : StatusCodes.Status400BadRequest, result.Message);
        }

        Response.Headers["Content-Disposition"] =
            ComplianceExportFileNaming.BuildContentDisposition(result.Model.FileName);
        return File(result.Model.Content, result.Model.MimeType);
    }

    private Task<OperationDataResult<T>> Run<T>(Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
