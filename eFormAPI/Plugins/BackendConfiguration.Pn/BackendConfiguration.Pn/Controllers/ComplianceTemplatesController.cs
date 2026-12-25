#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceTemplates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceTemplates;

/// <summary>Compliance templates, their editor and their preview. Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceTemplatesController(
    IComplianceTemplateService templateService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("templates")]
    public Task<OperationDataResult<List<ComplianceTemplateListItemModel>>> List(
        [FromQuery] ComplianceTemplateListRequest request) =>
        Run(() => templateService.ListAsync(request, HttpContext.RequestAborted));

    [HttpGet("templates/{id:int}")]
    public Task<OperationDataResult<ComplianceTemplateModel>> Get(int id) =>
        Run(() => templateService.GetAsync(id, HttpContext.RequestAborted));

    [HttpPost("templates")]
    public Task<OperationDataResult<int>> Create([FromBody] ComplianceTemplateCreateModel? model) =>
        Run(() => templateService.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPut("templates/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] ComplianceTemplateModel? model) =>
        Run(() => templateService.UpdateAsync(id, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    [HttpPost("templates/{id:int}/copy")]
    public Task<OperationDataResult<int>> Copy(int id, [FromBody] ComplianceTemplateCopyModel? model) =>
        Run(() => templateService.CopyAsync(id, model ?? new ComplianceTemplateCopyModel(),
            HttpContext.RequestAborted));

    [HttpDelete("templates/{id:int}")]
    public Task<OperationResult> Delete(int id) =>
        Run(() => templateService.DeleteAsync(id, HttpContext.RequestAborted));

    [HttpPost("templates/move")]
    public Task<OperationResult> Move([FromBody] ComplianceTemplateMoveModel? model) =>
        Run(() => templateService.MoveAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpGet("templates/{id:int}/usage")]
    public Task<OperationDataResult<List<ComplianceTemplateUsageModel>>> Usage(int id) =>
        Run(() => templateService.GetUsageAsync(id, HttpContext.RequestAborted));

    [HttpGet("templates/{id:int}/preview")]
    public Task<OperationDataResult<List<CompliancePreviewFieldModel>>> Preview(int id, [FromQuery] int languageId) =>
        Run(() => templateService.PreviewAsync(id, languageId, HttpContext.RequestAborted));

    [HttpGet("field-types")]
    public OperationDataResult<List<string>> GetFieldTypes() => new(true, templateService.GetFieldTypes());

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
