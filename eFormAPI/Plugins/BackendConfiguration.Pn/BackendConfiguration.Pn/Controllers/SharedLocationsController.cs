#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Linq;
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
/// <see cref="ComplianceLocationsController"/>'s routes. Admin only; 404 while the module is off. A refused change answers HTTP 200 with a failure result, so the host keeps the message.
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
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization,
            () => shared.SetModulesAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationResult(false, message));

    /// <summary>
    /// "+ / − ‹modul›" on several areas of the property: each area through the single write's rules; a refused area
    /// is named in the answer with its reason, and the others are still written.
    /// </summary>
    [HttpPut("properties/{propertyId:int}/shared-locations/modules")]
    public Task<OperationDataResult<SharedLocationBulkModulesResult>> SetModuleOnMany(int propertyId,
        [FromBody] SharedLocationBulkModulesModel? model) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, async () =>
            {
                var result = await shared.SetModuleOnManyAsync(propertyId, ComplianceModuleResponses.Required(model),
                    HttpContext.RequestAborted).ConfigureAwait(false);
                foreach (var refusal in result.Refused)
                {
                    refusal.Message = string.Join(" ", refusal.Reason.Split(',').Select(localization.GetString));
                }

                return new OperationDataResult<SharedLocationBulkModulesResult>(true, result);
            },
            message => new OperationDataResult<SharedLocationBulkModulesResult>(false, message));
}
