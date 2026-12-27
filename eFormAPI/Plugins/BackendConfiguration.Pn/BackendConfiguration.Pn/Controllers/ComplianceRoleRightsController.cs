#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.ComplianceRoleRights;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.ComplianceRoleRights;

/// <summary>
/// The Rolle-rettigheder switch of "Medarbejdere › Opsætning" (R17a): GET preview ("who gains what", and whether it
/// is on) and PUT. Admin only; 404 while the module is off. It grants no web access to Compliance (ny).
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module/role-rights")]
public class ComplianceRoleRightsController(ComplianceRoleRightsService roleRights) : Controller
{
    [HttpGet("preview")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public Task<OperationDataResult<RoleRightsPreviewModel>> Preview() =>
        roleRights.PreviewAsync(HttpContext.RequestAborted);

    /// <summary>Without [ApiController] a missing or unreadable body binds to null; that is refused, never read as off.</summary>
    [HttpPut]
    public async Task<OperationResult> Put([FromBody] RoleRightsSwitchModel? model) =>
        model == null
            ? new OperationResult(false, "Request body is required")
            : await roleRights.SetAsync(model.Enabled, HttpContext.RequestAborted);
}
