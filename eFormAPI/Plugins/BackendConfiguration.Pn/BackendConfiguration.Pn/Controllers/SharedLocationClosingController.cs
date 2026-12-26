#nullable enable

namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceLocations;
using Services.SharedAreas;

/// <summary>
/// "Afslut" and "Genåbn" on a shared area (R3): a closed area keeps its rows and history, and every picker and reader
/// stops offering it. Admin only; 404 while the module is off. A refused change answers HTTP 200 with a failure
/// result, so the host keeps the message; only the live controls' 409 keeps its status, as the delete's.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class SharedLocationClosingController(
    SharedLocationService shared,
    IBackendConfigurationLocalizationService localization) : Controller
{
    /// <summary>
    /// Closes the area and the open areas below it. 409 "Luk kontrollerne på stedet?" while they have live controls,
    /// unless <see cref="SharedLocationCloseModel.CloseControls"/>.
    /// </summary>
    [HttpPut("shared-locations/{id:int}/close")]
    public Task<OperationResult> Close(int id, [FromBody] SharedLocationCloseModel? model) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization,
            () => shared.CloseAsync(id, model?.CloseControls ?? false, HttpContext.RequestAborted),
            message => new OperationResult(false, message), this, ComplianceLocationErrors.HasLiveControls);

    /// <summary>Reopens the area and the areas closed with it.</summary>
    [HttpPut("shared-locations/{id:int}/reopen")]
    public Task<OperationResult> Reopen(int id) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization,
            () => shared.ReopenAsync(id, HttpContext.RequestAborted),
            message => new OperationResult(false, message));
}
