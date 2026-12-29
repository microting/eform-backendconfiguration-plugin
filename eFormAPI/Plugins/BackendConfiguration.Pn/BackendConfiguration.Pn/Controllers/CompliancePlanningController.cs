#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.CompliancePlanning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.CompliancePlanning;

/// <summary>The "Planlægning" tab: a property's controls and their actions. Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class CompliancePlanningController(
    ICompliancePlanningService planningService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("planning")]
    public Task<OperationDataResult<CompliancePlanningModel>> Get([FromQuery] int propertyId,
        [FromQuery] int? rolloutId) =>
        Run(() => planningService.GetAsync(propertyId, rolloutId, HttpContext.RequestAborted));

    [HttpPost("planning/actions")]
    public Task<OperationDataResult<List<ControlActionResultModel>>> Apply(
        [FromBody] ControlPlanningActionModel? model) =>
        Run(() => planningService.ApplyAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
