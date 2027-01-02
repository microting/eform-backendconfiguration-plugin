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
/// The "Logbøger" switch of the plugin settings page (LogbooksSwitch; GET compliance-module/status reads it). Admin
/// only, 404 while the module is off (the switch counts only while it is on), and first user only: the same 403 as
/// PUT compliance-module/status.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module/logbooks-switch")]
public class ComplianceLogbooksSwitchController(IComplianceModuleSwitchService switchService) : Controller
{
    /// <summary>Without [ApiController] a missing or unreadable body binds to null; that is refused, never read as off.</summary>
    [HttpPut]
    [FirstUserOnly]
    public async Task<OperationResult> Put([FromBody] ComplianceLogbooksSwitchModel? model)
        => model == null
            ? new OperationResult(false, "Request body is required")
            : await switchService.SetLogbooksAsync(model.Enabled, HttpContext.RequestAborted);
}
