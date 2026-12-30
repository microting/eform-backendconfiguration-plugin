// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationAreaRulePlanningsService;

using System.Threading.Tasks;
using Infrastructure.Models.AreaRules;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

public interface IBackendConfigurationAreaRulePlanningsService
{
    Task<OperationResult> UpdatePlanning(AreaRulePlanningModel areaRulePlanningModel);

    Task<OperationDataResult<AreaRulePlanningModel>> GetPlanningByRuleId(int ruleId);

    Task<OperationDataResult<Paged<TaskWorkerModel>>> GetPlanningsBySiteId(int siteId, FilterAndSortModel filterAndSortModel);

    Task<OperationDataResult<AreaRulePlanningModel>> GetPlanningById(int planningId);
}