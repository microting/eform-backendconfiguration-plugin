#nullable enable
namespace BackendConfiguration.Pn.Controllers;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Infrastructure.Models.ComplianceMiljoetilsyn;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationLocalizationService;
using Services.ComplianceLocations;
using Services.ComplianceMiljoetilsyn;

/// <summary>
/// "Egenkontrol › Program › Miljøtilsyn" (E3): the property list, step 1 and the tanks (Tilføj beholder, Nedlæg,
/// Genopret), and steps 2 and 3 (E4: stall sections, checklists). Admin only, and 404 while the module is off. A refusal answers 200 with success false and the reason,
/// except Nedlæg's "Luk kontrollerne" which never asks here (the controls are closed with the tank).
/// </summary>
[Authorize(Roles = EformRole.Admin)]
[ServiceFilter(typeof(ComplianceModuleFilter))]
[Route("api/backend-configuration-pn/compliance-module")]
public class ComplianceMiljoetilsynController(
    MiljoetilsynSetupService setup,
    IBackendConfigurationLocalizationService localization) : Controller
{
    [HttpGet("miljoetilsyn/properties")]
    public Task<OperationDataResult<MiljoetilsynPropertyListModel>> Properties() =>
        Run(() => setup.ListPropertiesAsync(HttpContext.RequestAborted));

    /// <summary>Step 1 for the chosen properties, as <c>propertyIds=1,2,3</c>.</summary>
    [HttpGet("miljoetilsyn/setup")]
    public Task<OperationDataResult<MiljoetilsynSetupModel>> GetSetup([FromQuery] string? propertyIds) =>
        Run(() => setup.GetSetupAsync(ParseIds(propertyIds), HttpContext.RequestAborted));

    [HttpPut("miljoetilsyn/setup")]
    public Task<OperationResult> SaveSetup([FromBody] MiljoetilsynSetupSaveModel? model) =>
        Run(() => setup.SaveSetupAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPost("properties/{propertyId:int}/tanks")]
    public Task<OperationDataResult<int>> CreateTank(int propertyId, [FromBody] MiljoetilsynTankCreateModel? model) =>
        Run(() => setup.CreateTankAsync(propertyId, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    [HttpPut("tanks/{id:int}")]
    public Task<OperationResult> UpdateTank(int id, [FromBody] MiljoetilsynTankSave? model) =>
        Run(() => setup.UpdateTankAsync(id, ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpPut("tanks/{id:int}/close")]
    public Task<OperationResult> CloseTank(int id, [FromBody] MiljoetilsynTankCloseModel? model) =>
        Run(() => setup.CloseTankAsync(id, model ?? new MiljoetilsynTankCloseModel(), HttpContext.RequestAborted));

    [HttpPut("tanks/{id:int}/reopen")]
    public Task<OperationResult> ReopenTank(int id) =>
        Run(() => setup.ReopenTankAsync(id, HttpContext.RequestAborted));

    /// <summary>Step 2 (E4): the stall sections of the chosen properties with the per-section task ticked.</summary>
    [HttpGet("miljoetilsyn/sections")]
    public Task<OperationDataResult<MiljoetilsynSectionsModel>> GetSections([FromQuery] string? propertyIds) =>
        Run(() => setup.GetSectionsAsync(ParseIds(propertyIds), HttpContext.RequestAborted));

    /// <summary>"Opret flere": answers the new sections' ids.</summary>
    [HttpPost("miljoetilsyn/properties/{propertyId:int}/sections")]
    public Task<OperationDataResult<List<int>>> CreateSections(int propertyId,
        [FromBody] MiljoetilsynSectionsCreateModel? model) =>
        Run(() => setup.CreateSectionsAsync(propertyId, ComplianceModuleResponses.Required(model),
            HttpContext.RequestAborted));

    [HttpPut("miljoetilsyn/sections")]
    public Task<OperationResult> SaveSections([FromBody] MiljoetilsynSectionsSaveModel? model) =>
        Run(() => setup.SaveSectionsAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    [HttpDelete("miljoetilsyn/sections/{id:int}")]
    public Task<OperationResult> DeleteSection(int id) =>
        Run(() => setup.DeleteSectionAsync(id, HttpContext.RequestAborted));

    /// <summary>Step 3 (E4): a checklist per task, for all and per property, and the tanks' fixed checklists.</summary>
    [HttpGet("miljoetilsyn/templates")]
    public Task<OperationDataResult<MiljoetilsynTemplatesModel>> GetTemplates([FromQuery] string? propertyIds) =>
        Run(() => setup.GetTemplatesAsync(ParseIds(propertyIds), HttpContext.RequestAborted));

    /// <summary>"Gemmes som Miljøtilsyn": answers the setup's (rollout's) id, which the page then runs.</summary>
    [HttpPut("miljoetilsyn/templates")]
    public Task<OperationDataResult<int>> SaveTemplates([FromBody] MiljoetilsynTemplatesSaveModel? model) =>
        Run(() => setup.SaveTemplatesAsync(ComplianceModuleResponses.Required(model), HttpContext.RequestAborted));

    /// <summary>"1,2,3" to ids; a part that is not a number is left out (and so answers 404 when nothing is left).</summary>
    internal static List<int> ParseIds(string? ids) =>
        (ids ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(x => int.TryParse(x, out var id) ? id : 0)
        .Where(x => x > 0)
        .Distinct()
        .ToList();

    private Task<OperationDataResult<T>> Run<T>(Func<Task<OperationDataResult<T>>> action) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action,
            message => new OperationDataResult<T>(false, message), this, ComplianceLocationErrors.HasLiveControls);

    private Task<OperationResult> Run(Func<Task<OperationResult>> action) =>
        ComplianceModuleResponses.RunRefusalsAsResultAsync(localization, action,
            message => new OperationResult(false, message), this, ComplianceLocationErrors.HasLiveControls);
}
