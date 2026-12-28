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

/// <summary>"Planlægning"'s saved setups (E2). Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class CompliancePlanningSetupsController(
    ICompliancePlanningSetupsService setupsService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("planning/setups")]
    public Task<OperationDataResult<List<PlanningSetupModel>>> List() =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => setupsService.ListAsync(HttpContext.RequestAborted),
            message => new OperationDataResult<List<PlanningSetupModel>>(false, message));

    [HttpPost("planning/setups/start")]
    public Task<OperationDataResult<PlanningStartPlannedResultModel>> StartPlanned(
        [FromBody] PlanningStartPlannedModel? model) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => setupsService.StartPlannedAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<PlanningStartPlannedResultModel>(false, message));

    /// <summary>"Nulstil kørsel" on Program and the delete of a setup in Planlægning: the same action.</summary>
    [HttpPost("rollouts/{id:int}/reset")]
    public Task<OperationResult> Reset(int id) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => setupsService.ResetAsync(id, HttpContext.RequestAborted),
            message => new OperationResult(false, message));
}
