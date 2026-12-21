#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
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
/// The shared places of a property, as "Compliance (ny)" › "Områder" edits them for every module (the tank import is
/// part 3's). Admin only; 404 while the module is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceLocationsController(
    IComplianceLocationService locationService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    /// <summary>Every live area of the property (the root aside) with "Bruges i" and the modules it may be used in.</summary>
    [HttpGet("properties/{propertyId:int}/locations")]
    public Task<OperationDataResult<List<SharedLocationModel>>> GetTree(int propertyId,
        [FromServices] SharedLocationService shared) =>
        Run(() => shared.GetTreeAsync(propertyId, HttpContext.RequestAborted));

    /// <summary>Part 3's body still works: without <c>modules</c> the area takes its parent's (at the top, Compliance).</summary>
    [HttpPost("properties/{propertyId:int}/locations")]
    public Task<OperationDataResult<int>> Create(int propertyId, [FromBody] SharedLocationCreateModel? model,
        [FromServices] SharedLocationService shared) =>
        RunRefusals(() => shared.CreateAsync(propertyId, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    /// <summary>Rename or move, in every module that uses the area.</summary>
    [HttpPut("locations/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] PropertyLocationUpdateModel? model,
        [FromServices] SharedLocationService shared) =>
        RunRefusals(() => shared.UpdateAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    /// <summary>
    /// 409 "Luk kontrollerne på stedet?" while the place has live controls, unless closeControls. Every other refusal
    /// answers 200 with a failure result (the host drops the body of a 409 and re-sends a DELETE).
    /// </summary>
    [HttpDelete("locations/{id:int}")]
    public Task<OperationResult> Delete(int id, [FromQuery] bool closeControls,
        [FromServices] SharedLocationService shared) =>
        RunRefusals(() => shared.DeleteAsync(id, closeControls, HttpContext.RequestAborted));

    [HttpGet("properties/{propertyId:int}/locations/import-tanks")]
    public Task<OperationDataResult<List<string>>> GetTankNames(int propertyId) =>
        Run(() => locationService.GetTankNamesAsync(propertyId, HttpContext.RequestAborted));

    [HttpPost("properties/{propertyId:int}/locations/import-tanks")]
    public Task<OperationDataResult<int>> ImportTanks(int propertyId, [FromBody] List<string>? names) =>
        Run(() => locationService.ImportTanksAsync(propertyId, ComplianceModuleResponses.Required(names),
            HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));

    private Task<OperationDataResult<int>> RunRefusals(System.Func<Task<OperationDataResult<int>>> action) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action,
            message => new OperationDataResult<int>(false, message), this, ComplianceLocationErrors.HasLiveControls);

    private Task<OperationResult> RunRefusals(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action,
            message => new OperationResult(false, message), this, ComplianceLocationErrors.HasLiveControls);

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
