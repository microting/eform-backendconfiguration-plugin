#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.ComplianceMiljoetilsyn;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceMiljoetilsyn;

/// <summary>The Miljøtilsyn version banner on Egenkontrol › Program (E5). Admin only; 404 while the module is off.</summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module/miljoetilsyn/version")]
public class ComplianceMiljoetilsynVersionController(
    IMiljoetilsynVersionService versionService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet]
    public Task<OperationDataResult<MiljoetilsynVersionModel>> Get() =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => versionService.GetAsync(HttpContext.RequestAborted),
            message => new OperationDataResult<MiljoetilsynVersionModel>(false, message));

    [HttpPost("dismiss")]
    public Task<OperationResult> Dismiss() =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => versionService.DismissAsync(HttpContext.RequestAborted),
            message => new OperationResult(false, message));
}
