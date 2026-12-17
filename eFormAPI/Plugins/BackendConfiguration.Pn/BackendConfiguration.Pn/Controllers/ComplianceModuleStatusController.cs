#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.ComplianceModule;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.ComplianceModule;

/// <summary>
/// The compliance module's per-tenant switch. Admin only. The one compliance-module controller without
/// <see cref="ComplianceModuleFilter"/>: GET must answer while the module is off (the Angular guard reads it), and
/// PUT is how it is turned on. PUT is first user only: Microting turns the module on for a pilot tenant.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[Route("api/backend-configuration-pn/compliance-module/status")]
public class ComplianceModuleStatusController(IComplianceModuleSwitchService switchService) : Controller
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<OperationDataResult<ComplianceModuleStatusModel>> Get()
        => await switchService.GetStatusAsync(HttpContext.RequestAborted);

    /// <summary>Without [ApiController] a missing or unreadable body binds to null; that is refused, never read as off.</summary>
    [HttpPut]
    [FirstUserOnly]
    public async Task<OperationResult> Put([FromBody] ComplianceModuleStatusModel? model)
        => model == null
            ? new OperationResult(false, "Request body is required")
            : await switchService.SetAsync(model.Enabled, HttpContext.RequestAborted);
}
