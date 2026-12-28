#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceTemplates;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceTemplates;

/// <summary>
/// "Oversæt N skabeloner" on Tjeklister (P4): how many templates miss a translation, and translating them all.
/// Admin only; 404 while the module is off. Its own controller, so the routes the other template controllers'
/// baselines record stay as they are.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceTemplateTranslationController(
    IComplianceTemplateTranslationService translationService,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("templates/translation-status")]
    public Task<OperationDataResult<ComplianceTemplateTranslationStatusModel>> Status() =>
        Run(() => translationService.GetStatusAsync(HttpContext.RequestAborted));

    [HttpPost("templates/translate")]
    public Task<OperationDataResult<ComplianceTemplateTranslationResultModel>> TranslateAll() =>
        Run(() => translationService.TranslateAllAsync(HttpContext.RequestAborted));

    private Task<OperationDataResult<T>> Run<T>(Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunAsync(this, localization, action,
            message => new OperationDataResult<T>(false, message));
}
