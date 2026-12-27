#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLogbooks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceLogbooks;

/// <summary>
/// Status's logbook packs (L5), on the Status tab's route. Its own controller, so
/// <see cref="ComplianceStatusController"/>'s contract does not change. Admin only; 404 while the module or the
/// logbook switch is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[ServiceFilter(typeof(LogbooksFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceLogbookStatusController(
    ILogbookStatusReader reader,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("control-status/logbooks")]
    public Task<OperationDataResult<List<LogbookStatusRowModel>>> List([FromQuery] DateTime from,
        [FromQuery] DateTime to) =>
        Run(() => reader.ListAsync(from, to, HttpContext.RequestAborted));

    [HttpGet("control-status/logbooks/{templateId:int}/entries")]
    public Task<OperationDataResult<List<LogbookStatusEntryModel>>> Entries(int templateId, [FromQuery] DateTime from,
        [FromQuery] DateTime to, [FromQuery] int? propertyId) =>
        Run(() => reader.EntriesAsync(templateId, from, to, propertyId, HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
