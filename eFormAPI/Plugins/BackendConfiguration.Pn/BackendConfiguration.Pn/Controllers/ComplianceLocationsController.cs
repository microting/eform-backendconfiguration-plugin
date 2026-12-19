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

/// <summary>The shared places of a property, as "Compliance (ny)" uses them. Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceLocationsController(
    IComplianceLocationService locationService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("properties/{propertyId:int}/locations")]
    public Task<OperationDataResult<List<PropertyLocationModel>>> GetTree(int propertyId) =>
        Run(() => locationService.GetTreeAsync(propertyId, HttpContext.RequestAborted));

    [HttpPost("properties/{propertyId:int}/locations")]
    public Task<OperationDataResult<int>> Create(int propertyId, [FromBody] PropertyLocationCreateModel? model) =>
        Run(() => locationService.CreateAsync(propertyId, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    [HttpPut("locations/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] PropertyLocationUpdateModel? model) =>
        Run(() => locationService.UpdateAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    /// <summary>409 "Luk kontrollerne på stedet?" while the place has live controls, unless closeControls.</summary>
    [HttpDelete("locations/{id:int}")]
    public Task<OperationResult> Delete(int id, [FromQuery] bool closeControls) =>
        Run(() => locationService.DeleteAsync(id, closeControls, HttpContext.RequestAborted));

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

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
