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
/// "Compliance (ny)" › "Ejendomme" › "Opsætning" (R5): the read-only matrix of properties × area types. Admin only;
/// 404 while the module is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class AreaMatrixController(
    AreaMatrixService matrix,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("area-matrix")]
    public Task<OperationDataResult<AreaMatrixModel>> Index([FromQuery] string? search, [FromQuery] int page = 0,
        [FromQuery] int pageSize = AreaMatrixService.MaxPageSize) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => matrix.GetAsync(search, page, pageSize, HttpContext.RequestAborted),
            message => new OperationDataResult<AreaMatrixModel>(false, message));
}
