#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceOwnPoints;

/// <summary>A property's own points on a control. Administrators only (decision 10); 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceOwnPointsController(
    IComplianceOwnPointsService ownPointsService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpPost("controls/{linkId:int}/own-points")]
    public Task<OperationDataResult<int>> Create(int linkId) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => ownPointsService.CreateAsync(linkId, HttpContext.RequestAborted),
            message => new OperationDataResult<int>(false, message));
}
