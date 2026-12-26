#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceWorkerGroups;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceWorkerGroups;

/// <summary>
/// "Compliance (ny)" › "Grupper" (R11): groups, Ansvarsområde, members, "Opret standardgrupper", and Miljøteam (ensure
/// on first use, repair, the banner's coverage and "Tildel Miljøteam"). Admin only; 404 while the module is off. A
/// refusal answers HTTP 200 with a failure result, so the host keeps the message.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module/worker-groups")]
public class ComplianceWorkerGroupsController(
    ComplianceWorkerGroupsService groups,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("")]
    public Task<OperationDataResult<WorkerGroupListModel>> Index() =>
        Data(() => groups.ListAsync(HttpContext.RequestAborted));

    /// <summary>"Ny gruppe".</summary>
    [HttpPost("")]
    public Task<OperationDataResult<WorkerGroupCreatedModel>> Create([FromBody] WorkerGroupSaveModel? model) =>
        Data(() => groups.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPut("{tagId:int}")]
    public Task<OperationResult> Update(int tagId, [FromBody] WorkerGroupSaveModel? model) =>
        Done(() => groups.UpdateAsync(tagId, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpDelete("{tagId:int}")]
    public Task<OperationResult> Delete(int tagId) =>
        Done(() => groups.DeleteAsync(tagId, HttpContext.RequestAborted));

    /// <summary>"Tilføj".</summary>
    [HttpPost("{tagId:int}/members/{siteId:int}")]
    public Task<OperationResult> AddMember(int tagId, int siteId) =>
        Done(() => groups.SetMemberAsync(tagId, siteId, member: true, HttpContext.RequestAborted));

    /// <summary>"Fjern".</summary>
    [HttpDelete("{tagId:int}/members/{siteId:int}")]
    public Task<OperationResult> RemoveMember(int tagId, int siteId) =>
        Done(() => groups.SetMemberAsync(tagId, siteId, member: false, HttpContext.RequestAborted));

    [HttpGet("standard/preview")]
    public Task<OperationDataResult<StandardGroupsPreviewModel>> StandardPreview() =>
        Data(() => groups.StandardPreviewAsync(HttpContext.RequestAborted));

    /// <summary>"Opret standardgrupper".</summary>
    [HttpPost("standard")]
    public Task<OperationDataResult<StandardGroupsResultModel>> CreateStandard(
        [FromBody] StandardGroupsCreateModel? model) =>
        Data(() => groups.CreateStandardAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    /// <summary>Miljøteam on first use (and "Opret Miljøteam igen" with repair), with the banner's coverage.</summary>
    [HttpPost("miljoeteam/ensure")]
    public Task<OperationDataResult<MiljoeteamStatusModel>> EnsureMiljoeteam([FromBody] MiljoeteamEnsureModel? model) =>
        Data(() => groups.EnsureMiljoeteamAsync(model?.Repair == true, HttpContext.RequestAborted));

    /// <summary>"Tildel Miljøteam på ‹ejendom›".</summary>
    [HttpPost("miljoeteam/assign")]
    public Task<OperationDataResult<MiljoeteamAssignResultModel>> AssignMiljoeteam(
        [FromBody] MiljoeteamAssignModel? model) =>
        Data(() => groups.AssignMiljoeteamAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Data<T>(Func<Task<T>> action) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization,
            async () => new OperationDataResult<T>(true, await action().ConfigureAwait(false)),
            message => new OperationDataResult<T>(false, message));

    private Task<OperationResult> Done(Func<Task> action) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, async () =>
        {
            await action().ConfigureAwait(false);
            return new OperationResult(true);
        }, message => new OperationResult(false, message));
}
