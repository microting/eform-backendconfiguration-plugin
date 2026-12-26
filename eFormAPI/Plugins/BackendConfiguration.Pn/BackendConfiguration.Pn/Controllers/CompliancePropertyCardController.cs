#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.CompliancePropertyCard;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.CompliancePropertyCard;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" › ‹navn› (R6): the card's own reads. The open areas ("Områder"'s tree), the workers
/// (R9's list) and every write (R2's bulk ticks, R3's "Afslut" and "Genåbn") stay on their controllers. Admin only;
/// 404 while the module is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class CompliancePropertyCardController(
    PropertyCardService card,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("properties/{id:int}/card")]
    public Task<OperationDataResult<PropertyCardModel>> Get(int id) =>
        Run(() => card.GetAsync(id, HttpContext.RequestAborted));

    /// <summary>"Afsluttede (n)": the closed areas, and why "Genåbn" is not offered where it is not.</summary>
    [HttpGet("properties/{id:int}/card/closed-areas")]
    public Task<OperationDataResult<List<PropertyCardClosedAreaModel>>> ClosedAreas(int id) =>
        Run(() => card.GetClosedAreasAsync(id, HttpContext.RequestAborted));

    /// <summary>"Kontroller": the Program rollouts on the property and their live controls.</summary>
    [HttpGet("properties/{id:int}/card/controls")]
    public Task<OperationDataResult<PropertyCardControlsModel>> Controls(int id) =>
        Run(() => card.GetControlsAsync(id, HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
