#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceRollouts;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceRollouts;

/// <summary>Rollouts of a control set to properties and their runs. Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceRolloutsController(
    IComplianceRolloutService rolloutService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("rollouts")]
    public Task<OperationDataResult<List<ControlRolloutListItemModel>>> List() =>
        Run(() => rolloutService.ListAsync(HttpContext.RequestAborted));

    [HttpGet("rollouts/{id:int}")]
    public Task<OperationDataResult<ControlRolloutModel>> Get(int id) =>
        Run(() => rolloutService.GetAsync(id, HttpContext.RequestAborted));

    [HttpPost("rollouts")]
    public Task<OperationDataResult<int>> Create([FromBody] ControlRolloutModel? model) =>
        Run(() => rolloutService.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPut("rollouts/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] ControlRolloutModel? model) =>
        Run(() => rolloutService.UpdateAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpGet("rollouts/group-check")]
    public Task<OperationDataResult<List<int>>> CheckGroup([FromQuery] int workerTagId,
        [FromQuery] List<int>? propertyIds) =>
        Run(() => rolloutService.CheckGroupAsync(workerTagId, propertyIds ?? [], HttpContext.RequestAborted));

    /// <summary>Step 2 of a run ("Planlæg", E2): the set's tasks and the groups on the chosen properties.</summary>
    [HttpPost("rollouts/plan")]
    public Task<OperationDataResult<ControlRolloutPlanModel>> Plan([FromBody] ControlRolloutPlanRequestModel? model) =>
        Run(() => rolloutService.PlanAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPost("rollouts/{id:int}/preview")]
    public Task<OperationDataResult<List<ControlPreviewRowModel>>> Preview(int id) =>
        Run(() => rolloutService.PreviewAsync(id, HttpContext.RequestAborted));

    [HttpPost("rollouts/{id:int}/runs")]
    public Task<OperationDataResult<ControlRolloutRunModel>> StartRun(int id) =>
        Run(() => rolloutService.StartRunAsync(id, HttpContext.RequestAborted));

    [HttpPost("rollouts/{id:int}/runs/{runId:int}/properties/{propertyId:int}")]
    public Task<OperationDataResult<ControlPropertyRunResultModel>> RunProperty(int id, int runId, int propertyId) =>
        Run(() => rolloutService.RunPropertyAsync(id, runId, propertyId, HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
