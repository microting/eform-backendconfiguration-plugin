#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.SharedAreas;

/// <summary>
/// "Bruges i" in "Områder": which modules use a shared area. The tree, create, rename, move and delete stay on
/// <see cref="ComplianceLocationsController"/>'s routes. Admin only; 404 while the module is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class SharedLocationsController(
    SharedLocationService shared,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpPut("shared-locations/{id:int}/modules")]
    public Task<OperationResult> SetModules(int id, [FromBody] SharedLocationModulesModel? model) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => shared.SetModulesAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationResult(false, message));
}
