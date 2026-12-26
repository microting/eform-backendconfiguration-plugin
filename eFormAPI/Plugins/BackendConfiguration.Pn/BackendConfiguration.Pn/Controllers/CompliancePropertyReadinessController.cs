#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.CompliancePropertyCard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.CompliancePropertyCard;

/// <summary>
/// "Klar til drift: n af m" on the property card (N5). The overview's tag comes with R7's list, from the same
/// <see cref="PropertyReadinessService"/>. Admin only; 404 while the module is off. Read-only.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class CompliancePropertyReadinessController(
    PropertyReadinessService readiness,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("properties/{id:int}/readiness")]
    public Task<OperationDataResult<PropertyReadinessModel>> Get(int id) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => readiness.GetAsync(id, HttpContext.RequestAborted),
            message => new OperationDataResult<PropertyReadinessModel>(false, message));
}
