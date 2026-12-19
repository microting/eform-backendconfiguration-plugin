#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.ComplianceTemplates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceControlSets;

/// <summary>Draft and publish of a template that live controls use. Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceTemplateDraftsController(
    IComplianceTemplateDraftService draftService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpPut("templates/{id:int}/draft")]
    public Task<OperationResult> SaveDraft(int id, [FromBody] ComplianceTemplateModel? model) =>
        Run(() => draftService.SaveDraftAsync(id, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    /// <summary>The draft and whether live controls use the template, so the editor knows where "Gem" goes.</summary>
    [HttpGet("templates/{id:int}/draft")]
    public Task<OperationDataResult<ComplianceTemplateDraftStateModel>> GetDraft(int id) =>
        Run(() => draftService.GetDraftStateAsync(id, HttpContext.RequestAborted));

    [HttpPost("templates/{id:int}/publish")]
    public Task<OperationResult> Publish(int id) =>
        Run(() => draftService.PublishAsync(id, HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));

    private Task<OperationResult> Run(System.Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action, message => new OperationResult(false, message));
}
