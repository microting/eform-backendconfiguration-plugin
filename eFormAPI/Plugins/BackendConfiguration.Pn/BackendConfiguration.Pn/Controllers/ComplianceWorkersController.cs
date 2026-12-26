#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceWorkers;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere" (R9): Oversigt, Opret, Redigér, Ophør and Genansæt; Redigér, Ophør and the bulk
/// Tildel (R13) run the coverage pre-check and takeover first (R10). Admin only; 404 while the
/// module is off. A refusal answers HTTP 200 with a failure result, so the host keeps the message.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceWorkersController(
    ComplianceWorkersService workers,
    ComplianceWorkerCoverageService coverage,
    ComplianceWorkerBulkService bulk,
    IBackendConfigurationLocalizationService localization) : Controller
{
    /// <summary>One tab ("active" or "resigned") with both tab counts.</summary>
    [HttpGet("workers")]
    public Task<OperationDataResult<WorkerListModel>> Index([FromQuery] WorkerListRequest request) =>
        RunRefusals(() => workers.IndexAsync(request, HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerListModel>(false, message));

    [HttpGet("worker-roles")]
    public Task<OperationDataResult<List<WorkerRoleModel>>> Roles() =>
        RunRefusals(() => workers.RolesAsync(HttpContext.RequestAborted),
            message => new OperationDataResult<List<WorkerRoleModel>>(false, message));

    [HttpPost("workers")]
    public Task<OperationDataResult<WorkerSaveResultModel>> Create([FromBody] WorkerSaveModel? model) =>
        RunRefusals(() => workers.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerSaveResultModel>(false, message));

    [HttpPut("workers/{siteId:int}")]
    public Task<OperationDataResult<WorkerSaveResultModel>> Update(int siteId, [FromBody] WorkerSaveModel? model) =>
        RunRefusals(() => coverage.UpdateAsync(siteId, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerSaveResultModel>(false, message));

    /// <summary>
    /// "Ophør", through the takeover (R10): while a gap is unresolved it answers success false with no message and
    /// the coverage in the model.
    /// </summary>
    [HttpPost("workers/{siteId:int}/resign")]
    public Task<OperationDataResult<WorkerResignResultModel>> Resign(int siteId, [FromBody] WorkerResignModel? model) =>
        RunRefusals(() => coverage.ResignAsync(siteId, ComplianceModuleResponses.Required(model),
                HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerResignResultModel>(false, message));

    /// <summary>R10: the gaps one change would leave (the pre-check R13's bulk calls use too). Writes nothing.</summary>
    [HttpPost("workers/coverage-check")]
    public Task<OperationDataResult<WorkerCoverageModel>> CoverageCheck([FromBody] WorkerCoverageCheckModel? model) =>
        RunRefusals(() => coverage.CheckAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerCoverageModel>(false, message));

    /// <summary>
    /// R13 bulk "Tildel ejendom" / "Tildel gruppe" / "Tildel sprog": one result per worker. A change that would leave a
    /// gap answers success false with no message and the coverage, as Redigér does (R10).
    /// </summary>
    [HttpPost("workers/bulk/properties")]
    public Task<OperationDataResult<WorkerBulkResultModel>> BulkProperties([FromBody] WorkerBulkPropertiesModel? model) =>
        RunRefusals(() => bulk.PropertiesAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerBulkResultModel>(false, message));

    [HttpPost("workers/bulk/groups")]
    public Task<OperationDataResult<WorkerBulkResultModel>> BulkGroups([FromBody] WorkerBulkGroupsModel? model) =>
        RunRefusals(() => bulk.GroupsAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerBulkResultModel>(false, message));

    [HttpPost("workers/bulk/language")]
    public Task<OperationDataResult<WorkerBulkResultModel>> BulkLanguage([FromBody] WorkerBulkLanguageModel? model) =>
        RunRefusals(() => bulk.LanguageAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerBulkResultModel>(false, message));

    /// <summary>"Genansæt".</summary>
    [HttpPost("workers/{siteId:int}/rehire")]
    public Task<OperationResult> Rehire(int siteId) =>
        RunRefusals(() => workers.RehireAsync(siteId, HttpContext.RequestAborted));

    private Task<OperationResult> RunRefusals(Func<Task<OperationResult>> action) =>
        RunRefusals(action, message => new OperationResult(false, message));

    /// <summary>Every call: a refusal answers HTTP 200 with the failure result.</summary>
    private Task<TResult> RunRefusals<TResult>(Func<Task<TResult>> action, Func<string, TResult> failure) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action, failure);
}
