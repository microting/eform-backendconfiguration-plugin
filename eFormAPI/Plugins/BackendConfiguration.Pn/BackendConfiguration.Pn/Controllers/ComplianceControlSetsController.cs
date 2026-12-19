#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceControlSets;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceControlSets;

/// <summary>Control sets ("Program"). Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceControlSetsController(
    IComplianceControlSetService setService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("sets")]
    public Task<OperationDataResult<List<ControlSetListItemModel>>> List() =>
        Run(() => setService.ListAsync(HttpContext.RequestAborted));

    [HttpGet("sets/{id:int}")]
    public Task<OperationDataResult<ControlSetModel>> Get(int id) =>
        Run(() => setService.GetAsync(id, HttpContext.RequestAborted));

    [HttpPost("sets")]
    public Task<OperationDataResult<int>> Create([FromBody] ControlSetCreateModel? model) =>
        Run(() => setService.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPut("sets/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] ControlSetCreateModel? model) =>
        Run(() => setService.UpdateAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpDelete("sets/{id:int}")]
    public Task<OperationResult> Delete(int id) =>
        Run(() => setService.DeleteAsync(id, HttpContext.RequestAborted));

    [HttpPost("sets/{id:int}/copy")]
    public Task<OperationDataResult<int>> Copy(int id) =>
        Run(() => setService.CopyAsync(id, HttpContext.RequestAborted));

    [HttpPut("sets/{id:int}/templates")]
    public Task<OperationResult> ReplaceTemplates(int id, [FromBody] List<ControlSetTemplateModel>? templates) =>
        Run(() => setService.ReplaceTemplatesAsync(id, ComplianceModuleResponses.Required(templates),
            HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
