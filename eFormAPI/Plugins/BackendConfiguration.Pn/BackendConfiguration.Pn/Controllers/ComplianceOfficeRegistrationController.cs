#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceOfficeRegistration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceOfficeRegistration;

/// <summary>
/// "Udfør fra kontoret" on the Status tab: register a round from the office on behalf of a worker. Admin only; 404
/// while the module is off.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceOfficeRegistrationController(
    IComplianceOfficeRegistrationService officeService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("control-status/rounds/{complianceId:int}/office-registration")]
    public Task<OperationDataResult<OfficeRegistrationFormModel>> Get(int complianceId) =>
        Run(() => officeService.GetAsync(complianceId, HttpContext.RequestAborted));

    [HttpPost("control-status/rounds/{complianceId:int}/office-registration")]
    public Task<OperationDataResult<OfficeRegistrationResultModel>> Register(int complianceId,
        [FromBody] OfficeRegistrationModel? model) =>
        Run(() => officeService.RegisterAsync(complianceId, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
