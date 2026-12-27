#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System.Threading.Tasks;
using Infrastructure.Models.ComplianceWorkers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceWorkers;

/// <summary>
/// "Compliance (ny)" › "Medarbejdere › Opsætning" (R12): the workers × functions matrix and its "Godkend og overfør".
/// Admin only; 404 while the module is off. A refused cell is listed inside a successful result; a refused request
/// answers HTTP 200 with a failure result, so the host keeps the message.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module/worker-functions")]
public class ComplianceWorkerFunctionsController(
    ComplianceWorkerFunctionsService functions,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet]
    public Task<OperationDataResult<WorkerFunctionsModel>> Index() =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization,
            () => functions.IndexAsync(HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerFunctionsModel>(false, message));

    [HttpPut]
    public Task<OperationDataResult<WorkerFunctionsApplyResult>> Apply([FromBody] WorkerFunctionsApplyModel? model) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization,
            () => functions.ApplyAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted),
            message => new OperationDataResult<WorkerFunctionsApplyResult>(false, message));
}
