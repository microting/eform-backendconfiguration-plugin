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

/// <summary>
/// The Skabeloner library routes of roadmap S2: delete an empty folder tree, move many templates, and where a template
/// is used. Admin only; 404 while the module is off. Its own controller, so the routes of
/// <see cref="ComplianceFoldersController"/> and <see cref="ComplianceTemplatesController"/> stay as Task 6 recorded
/// them.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceTemplateLibraryController(
    IComplianceFolderService folderService,
    IComplianceTemplateService templateService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpDelete("folders/{id:int}/tree")]
    public Task<OperationResult> DeleteTree(int id) =>
        Run(() => folderService.DeleteTreeAsync(id, HttpContext.RequestAborted));

    [HttpPost("templates/move")]
    public Task<OperationResult> Move([FromBody] ComplianceTemplateMoveModel? model) =>
        Run(() => templateService.MoveAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpGet("templates/{id:int}/usage")]
    public Task<OperationDataResult<List<ComplianceTemplateUsageModel>>> Usage(int id) =>
        Run(() => templateService.GetUsageAsync(id, HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
