#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLogbooks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceLogbooks;

/// <summary>Program's logbooks and their placements (L3). Admin only; 404 while the module or the logbook switch is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[ServiceFilter(typeof(LogbooksFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceLogbooksController(
    ILogbookPlacementService placements,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("logbooks")]
    public Task<OperationDataResult<List<LogbookListItemModel>>> List() =>
        Run(() => placements.ListAsync(HttpContext.RequestAborted));

    [HttpGet("logbooks/{templateId:int}/placements")]
    public Task<OperationDataResult<List<LogbookPlacementModel>>> GetPlacements(int templateId) =>
        Run(() => placements.GetPlacementsAsync(templateId, HttpContext.RequestAborted));

    [HttpPut("logbooks/{templateId:int}/placements")]
    public Task<OperationDataResult<List<LogbookPlacementModel>>> SetPlacements(int templateId,
        [FromBody] LogbookPlacementsUpdateModel? model) =>
        Run(() => placements.SetPlacementsAsync(templateId, ComplianceModuleResponses.Required(model).PropertyIds ?? [],
            HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
