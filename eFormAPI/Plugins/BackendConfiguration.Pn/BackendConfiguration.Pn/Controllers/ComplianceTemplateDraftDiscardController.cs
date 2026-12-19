#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceControlSets;

/// <summary>
/// "Kassér kladden": removes a template's draft without publishing it. Admin only; 404 while the module is off. Its
/// own controller, so <see cref="ComplianceTemplateDraftsController"/>'s routes stay as Task 9 recorded them.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceTemplateDraftDiscardController(
    IComplianceTemplateDraftService draftService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpDelete("templates/{id:int}/draft")]
    public Task<OperationResult> DeleteDraft(int id) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => draftService.DeleteDraftAsync(id, HttpContext.RequestAborted),
            message => new OperationResult(false, message));
}
