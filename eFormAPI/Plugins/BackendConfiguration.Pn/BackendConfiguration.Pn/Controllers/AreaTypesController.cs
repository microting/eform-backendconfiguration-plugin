#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.SharedAreas;

/// <summary>
/// "Compliance (ny)" › "Områder" › "Typer": the customer's area types. Admin only; 404 while the module is off. A
/// refused change answers HTTP 200 with a failure result, so the host keeps the message.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class AreaTypesController(
    AreaTypeService areaTypes,
    IBackendConfigurationLocalizationService localization) : Controller
{
    /// <summary>Every type that is not removed, live and closed, with its property count.</summary>
    [HttpGet("area-types")]
    public Task<OperationDataResult<List<AreaTypeModel>>> Index() =>
        ComplianceModuleResponses.RunAsync(this, localization, () => areaTypes.IndexAsync(HttpContext.RequestAborted),
            message => new OperationDataResult<List<AreaTypeModel>>(false, message));

    [HttpPost("area-types")]
    public Task<OperationDataResult<int>> Create([FromBody] AreaTypeCreateModel? model) =>
        RunRefusals(() => areaTypes.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<int>(false, message));

    [HttpPut("area-types/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] AreaTypeUpdateModel? model) =>
        RunRefusals(() => areaTypes.UpdateAsync(id, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    /// <summary>"Afslut".</summary>
    [HttpPut("area-types/{id:int}/close")]
    public Task<OperationResult> Close(int id) =>
        RunRefusals(() => areaTypes.CloseAsync(id, HttpContext.RequestAborted));

    [HttpPut("area-types/{id:int}/reopen")]
    public Task<OperationResult> Reopen(int id) =>
        RunRefusals(() => areaTypes.ReopenAsync(id, HttpContext.RequestAborted));

    /// <summary>Refused while a live area has the type.</summary>
    [HttpDelete("area-types/{id:int}")]
    public Task<OperationResult> Delete(int id) =>
        RunRefusals(() => areaTypes.DeleteAsync(id, HttpContext.RequestAborted));

    private Task<OperationResult> RunRefusals(Func<Task<OperationResult>> action) =>
        RunRefusals(action, message => new OperationResult(false, message));

    /// <summary>Every write: a refusal answers HTTP 200 with the failure result.</summary>
    private Task<TResult> RunRefusals<TResult>(Func<Task<TResult>> action, Func<string, TResult> failure) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action, failure);
}
