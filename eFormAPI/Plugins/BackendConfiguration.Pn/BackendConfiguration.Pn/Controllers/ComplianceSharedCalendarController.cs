#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceSharedCalendar;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceSharedCalendar;

/// <summary>
/// The "Kalender" tab: the properties with their sets, and a property's shared calendar in the admin's language.
/// Admin only; 404 while the module is off. The anonymous view lives in its own controller outside this route.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceSharedCalendarController(
    SharedCalendarService sharedCalendarService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("shared-calendars")]
    public Task<OperationDataResult<List<SharedCalendarRowModel>>> List() =>
        Run(() => sharedCalendarService.ListAsync(HttpContext.RequestAborted));

    [HttpGet("shared-calendars/{propertyId:int}")]
    public Task<OperationDataResult<SharedCalendarModel>> Get(int propertyId, [FromQuery] string? from,
        [FromQuery] string? to) =>
        Run(() => sharedCalendarService.GetCalendarAsync(propertyId, from, to, HttpContext.RequestAborted));

    [HttpPost("shared-calendars/{propertyId:int}/link")]
    public Task<OperationDataResult<SharedCalendarLinkModel>> CreateLink(int propertyId,
        [FromBody] SharedCalendarLinkCreateModel? model) =>
        Run(() => sharedCalendarService.CreateLinkAsync(propertyId,
            model ?? new SharedCalendarLinkCreateModel(), HttpContext.RequestAborted));

    [HttpDelete("shared-calendars/{propertyId:int}/link")]
    public Task<OperationResult> WithdrawLink(int propertyId) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => sharedCalendarService.WithdrawLinkAsync(propertyId, HttpContext.RequestAborted),
            message => new OperationResult(false, message));

    [HttpPut("shared-calendars/{propertyId:int}/sets")]
    public Task<OperationDataResult<List<int>>> SaveSets(int propertyId, [FromBody] SharedCalendarSetsModel? model) =>
        Run(() => sharedCalendarService.SaveSetsAsync(propertyId, model ?? new SharedCalendarSetsModel(),
            HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
