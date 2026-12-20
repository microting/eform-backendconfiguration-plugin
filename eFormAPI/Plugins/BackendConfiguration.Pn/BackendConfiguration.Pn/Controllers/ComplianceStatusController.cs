#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceStatus;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceStatus;

/// <summary>
/// The "Status" tab: per control set, how far it has come in a period, down to the single round. Not
/// <c>compliance-module/status</c>, which is the module switch. Admin only; 404 while the module is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceStatusController(
    IComplianceStatusService statusService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("control-status")]
    public Task<OperationDataResult<List<ControlStatusSetRowModel>>> List([FromQuery] DateTime from,
        [FromQuery] DateTime to) =>
        Run(() => statusService.ListAsync(from, to, HttpContext.RequestAborted));

    [HttpGet("control-status/sets/{id:int}")]
    public Task<OperationDataResult<ControlStatusSetModel>> GetSet(int id, [FromQuery] DateTime from,
        [FromQuery] DateTime to) =>
        Run(() => statusService.GetSetAsync(id, from, to, HttpContext.RequestAborted));

    [HttpGet("control-status/controls/{linkId:int}/rounds")]
    public Task<OperationDataResult<ControlRoundsModel>> GetRounds(int linkId, [FromQuery] DateTime from,
        [FromQuery] DateTime to) =>
        Run(() => statusService.GetRoundsAsync(linkId, from, to, HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
