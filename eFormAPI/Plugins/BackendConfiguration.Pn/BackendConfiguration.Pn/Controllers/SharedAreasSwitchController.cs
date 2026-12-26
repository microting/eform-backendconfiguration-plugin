#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceLocations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.SharedAreas;

/// <summary>
/// "Compliance (ny)" › "Indstillinger" › "Fælles områder" (6c): "Brug fælles områder i Adhoc og flydelag". Admin only;
/// 404 while the compliance module is off. A failure answers HTTP 200 with a failure result, so the screen shows it.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module/shared-areas")]
public class SharedAreasSwitchController(
    SharedAreasSwitchService service,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("switch")]
    public Task<OperationDataResult<SharedAreasSwitchModel>> Get() =>
        Run(async () => new OperationDataResult<SharedAreasSwitchModel>(true,
            await service.GetAsync(HttpContext.RequestAborted).ConfigureAwait(false)));

    [HttpPut("switch")]
    public Task<OperationDataResult<SharedAreasSwitchModel>> Set([FromBody] SharedAreasSwitchSetModel? model) =>
        Run(async () => new OperationDataResult<SharedAreasSwitchModel>(true,
            await service.SetAsync(ComplianceModuleResponses.Required(model).Enabled, HttpContext.RequestAborted)
                .ConfigureAwait(false)));

    [HttpGet("switch/preview")]
    public Task<OperationDataResult<SharedAreasSwitchPreviewListModel>> Preview() =>
        Run(async () => new OperationDataResult<SharedAreasSwitchPreviewListModel>(true,
            await service.PreviewAsync(HttpContext.RequestAborted).ConfigureAwait(false)));

    [HttpGet("switch-runs")]
    public Task<OperationDataResult<List<SharedAreasSwitchRunModel>>> Runs() =>
        Run(async () => new OperationDataResult<List<SharedAreasSwitchRunModel>>(true,
            await service.RunsAsync(ct: HttpContext.RequestAborted).ConfigureAwait(false)));

    private Task<OperationDataResult<T>> Run<T>(System.Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action,
            message => new OperationDataResult<T>(false, message));
}
