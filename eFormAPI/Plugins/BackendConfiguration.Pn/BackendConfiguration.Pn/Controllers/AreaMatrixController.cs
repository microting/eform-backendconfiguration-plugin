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
/// "Compliance (ny)" › "Ejendomme" › "Opsætning": the matrix of properties × area types (R5) and its "Godkend og
/// overfør" (N3). Admin only; 404 while the module is off. A refused cell answers HTTP 200 inside the result, so the
/// screen keeps the reason.
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class AreaMatrixController(
    AreaMatrixService matrix,
    AreaMatrixApplyService apply,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("area-matrix")]
    public Task<OperationDataResult<AreaMatrixModel>> Index([FromQuery] string? search, [FromQuery] int page = 0,
        [FromQuery] int pageSize = AreaMatrixService.MaxPageSize) =>
        ComplianceModuleResponses.RunAsync(this, localization, async () =>
            {
                var result = await matrix.GetAsync(search, page, pageSize, HttpContext.RequestAborted)
                    .ConfigureAwait(false);
                result.Model.DraftScope = apply.DraftScope();
                return result;
            },
            message => new OperationDataResult<AreaMatrixModel>(false, message));

    /// <summary>The areas one cell counts, for the cell dialog.</summary>
    [HttpGet("area-matrix/cell")]
    public Task<OperationDataResult<List<AreaMatrixCellAreaModel>>> Cell([FromQuery] int propertyId,
        [FromQuery] int typeId) =>
        ComplianceModuleResponses.RunAsync(this, localization,
            () => matrix.CellAreasAsync(propertyId, typeId, HttpContext.RequestAborted),
            message => new OperationDataResult<List<AreaMatrixCellAreaModel>>(false, message));

    /// <summary>"Godkend og overfør": the draft's changed cells, each re-checked against its count.</summary>
    [HttpPut("area-matrix")]
    public Task<OperationDataResult<AreaMatrixApplyResult>> Apply([FromBody] AreaMatrixApplyModel? model) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, async () =>
                new OperationDataResult<AreaMatrixApplyResult>(true,
                    await apply.ApplyAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted)
                        .ConfigureAwait(false)),
            message => new OperationDataResult<AreaMatrixApplyResult>(false, message));
}
