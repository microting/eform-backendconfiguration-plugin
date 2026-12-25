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

/// <summary>The compliance templates' folder tree. Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceFoldersController(
    IComplianceFolderService folderService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("folders")]
    public Task<OperationDataResult<List<ComplianceFolderModel>>> GetTree() =>
        Run(() => folderService.GetTreeAsync(HttpContext.RequestAborted));

    [HttpPost("folders")]
    public Task<OperationDataResult<int>> Create([FromBody] ComplianceFolderCreateModel? model) =>
        Run(() => folderService.CreateAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPut("folders/{id:int}")]
    public Task<OperationResult> Update(int id, [FromBody] ComplianceFolderUpdateModel? model) =>
        Run(() => folderService.UpdateAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpDelete("folders/{id:int}")]
    public Task<OperationResult> Delete(int id) =>
        Run(() => folderService.DeleteAsync(id, HttpContext.RequestAborted));

    [HttpDelete("folders/{id:int}/tree")]
    public Task<OperationResult> DeleteTree(int id) =>
        Run(() => folderService.DeleteTreeAsync(id, HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
