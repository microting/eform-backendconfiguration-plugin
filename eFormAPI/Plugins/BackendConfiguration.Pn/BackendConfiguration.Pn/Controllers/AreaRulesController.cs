// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.AreaRules;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Services.BackendConfigurationAreaRulePlanningsService;
using Services.BackendConfigurationAreaRulesService;

[Route("api/backend-configuration-pn/area-rules")]
public class AreaRulesController : Controller
{
    private readonly IBackendConfigurationAreaRulesService _backendConfigurationAreaRulesService;
    private readonly IBackendConfigurationAreaRulePlanningsService _backendConfigurationAreaRulePlanningsService;

    public AreaRulesController(
        IBackendConfigurationAreaRulesService backendConfigurationAreaRulesService,
        IBackendConfigurationAreaRulePlanningsService backendConfigurationAreaRulePlanningsService)
    {
        _backendConfigurationAreaRulesService = backendConfigurationAreaRulesService;
        _backendConfigurationAreaRulePlanningsService = backendConfigurationAreaRulePlanningsService;
    }

    [HttpGet]
    [Route("index")]
    public async Task<OperationDataResult<List<AreaRuleSimpleModel>>> Index(int propertyAreaId, string sort, bool isSortDsc)
    {
        return await _backendConfigurationAreaRulesService.Index(propertyAreaId, sort, isSortDsc).ConfigureAwait(false);
    }

    [HttpGet]
    [Route("index-by-propertyId-and-areaId")]
    public async Task<OperationDataResult<List<AreaRuleSimpleModel>>> Index(int propertyId, int areaId)
    {
        return await _backendConfigurationAreaRulesService.Index(propertyId, areaId);
    }

    [HttpGet]
    public async Task<OperationDataResult<AreaRuleModel>> Read(int ruleId, int propertyId)
    {
        return await _backendConfigurationAreaRulesService.Read(ruleId).ConfigureAwait(false);
    }

    [HttpPut]
    public async Task<OperationResult> Update([FromBody] AreaRuleUpdateModel updateModel)
    {
        return await _backendConfigurationAreaRulesService.Update(updateModel).ConfigureAwait(false);
    }

    [HttpDelete]
    public async Task<OperationResult> Delete(int areaId)
    {
        return await _backendConfigurationAreaRulesService.Delete(areaId).ConfigureAwait(false);
    }

    [HttpPost]
    [Route("multiple-delete")]
    public async Task<OperationResult> Delete([FromBody]List<int> areaRuleIds)
    {
        return await _backendConfigurationAreaRulesService.Delete(areaRuleIds).ConfigureAwait(false);
    }

    [HttpPost]
    public async Task<OperationResult> Create([FromBody] AreaRulesCreateModel createModel)
    {
        return await _backendConfigurationAreaRulesService.Create(createModel).ConfigureAwait(false);
    }

    [HttpPut]
    [Route("planning")]
    public async Task<OperationResult> UpdatePlanning([FromBody] AreaRulePlanningModel areaRulePlanningModel)
    {
        return await _backendConfigurationAreaRulePlanningsService.UpdatePlanning(areaRulePlanningModel).ConfigureAwait(false);
    }

    [HttpGet]
    [Route("planning")]
    public async Task<OperationDataResult<AreaRulePlanningModel>> GetPlanningByRuleId(int ruleId)
    {
        return await _backendConfigurationAreaRulePlanningsService.GetPlanningByRuleId(ruleId).ConfigureAwait(false);
    }

    [HttpGet]
    [Route("type-7")]
    public async Task<OperationDataResult<List<AreaRulesForType7>>> GetAreaRulesForType7()
    {
        return await _backendConfigurationAreaRulesService.GetAreaRulesForType7().ConfigureAwait(false);
    }

    [HttpGet]
    [Route("type-8")]
    public async Task<OperationDataResult<List<AreaRulesForType8>>> GetAreaRulesForType8()
    {
        return await _backendConfigurationAreaRulesService.GetAreaRulesForType8().ConfigureAwait(false);
    }

    [HttpGet]
    [Route("worker-plannings")]
    public async Task<OperationDataResult<Paged<TaskWorkerModel>>> GetPlanningsBySiteId(int siteId, FilterAndSortModel filterAndSortModel)
    {
        return await _backendConfigurationAreaRulePlanningsService.GetPlanningsBySiteId(siteId, filterAndSortModel).ConfigureAwait(false);
    }


    [HttpGet]
    [Route("planning-by-id")]
    public async Task<OperationDataResult<AreaRulePlanningModel>> GetPlanningById(int planningId)
    {
        return await _backendConfigurationAreaRulePlanningsService.GetPlanningById(planningId).ConfigureAwait(false);
    }
}