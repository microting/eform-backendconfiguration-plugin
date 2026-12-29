#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceProperties;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceProperties;
using Services.CompliancePropertyCard;

/// <summary>
/// "Compliance (ny)" › "Ejendomme" (R7): the overview, "Ny ejendom", "Redigér ejendom" with "Slet ejendom" (EM-2), and the CVR lookup that
/// prefills Ejer. Admin only, and 404 while the module is off. The old properties endpoints are not used. Each row of
/// the overview carries "Klar til drift" (N5) from <see cref="PropertyReadinessService"/>, the card's own rule.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class CompliancePropertiesController(
    CompliancePropertiesService properties,
    CompliancePropertyDeleteService deletes,
    PropertyReadinessService readiness,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("properties")]
    public Task<OperationDataResult<PropertyOverviewModel>> Index([FromQuery] PropertyOverviewRequest request) =>
        RunRefusals(async () =>
            {
                var result = await properties.IndexAsync(request, HttpContext.RequestAborted);
                await readiness.FillAsync(result.Model.Items, HttpContext.RequestAborted);
                return result;
            },
            message => new OperationDataResult<PropertyOverviewModel>(false, message));

    [HttpPost("properties")]
    public Task<OperationDataResult<PropertySaveResultModel>> Create([FromBody] PropertySaveModel? model) =>
        RunRefusals(() => properties.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<PropertySaveResultModel>(false, message));

    [HttpPut("properties/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] PropertySaveModel? model) =>
        RunRefusals(() => properties.UpdateAsync(id, ComplianceModuleResponses.Required(model),
                HttpContext.RequestAborted),
            message => new OperationResult(false, message));

    /// <summary>"Slet ejendom": what uses the property; the button is off while anything does.</summary>
    [HttpGet("properties/{id:int}/usage")]
    public Task<OperationDataResult<PropertyUsageModel>> Usage(int id) =>
        RunRefusals(() => deletes.UsageAsync(id, HttpContext.RequestAborted),
            message => new OperationDataResult<PropertyUsageModel>(false, message));

    /// <summary>A soft delete, refused while anything uses the property.</summary>
    [HttpDelete("properties/{id:int}")]
    public Task<OperationResult> Delete(int id) =>
        RunRefusals(() => deletes.DeleteAsync(id, HttpContext.RequestAborted),
            message => new OperationResult(false, message));

    /// <summary>Best effort: <c>ownerName</c> is null when the register did not answer.</summary>
    [HttpGet("cvr-lookup/{cvr}")]
    public Task<OperationDataResult<CvrLookupResultModel>> CvrLookup(string cvr) =>
        RunRefusals(() => properties.CvrLookupAsync(cvr, HttpContext.RequestAborted),
            message => new OperationDataResult<CvrLookupResultModel>(false, message));

    /// <summary>Every call: a refusal answers HTTP 200 with the failure result, so the dialog can show the reason.</summary>
    private Task<TResult> RunRefusals<TResult>(Func<Task<TResult>> action, Func<string, TResult> failure) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action, failure);
}
