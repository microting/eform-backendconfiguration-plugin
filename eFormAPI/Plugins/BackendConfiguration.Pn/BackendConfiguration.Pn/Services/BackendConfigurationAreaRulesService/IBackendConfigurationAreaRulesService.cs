// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationAreaRulesService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.AreaRules;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface IBackendConfigurationAreaRulesService
{
	Task<OperationDataResult<List<AreaRuleSimpleModel>>> Index(int propertyAreaId, string sort, bool isSortDsc);

	Task<OperationDataResult<List<AreaRuleSimpleModel>>> Index(int propertyId, int areaId);

	Task<OperationDataResult<AreaRuleModel>> Read(int ruleId);

	Task<OperationResult> Update(AreaRuleUpdateModel updateModel);

	Task<OperationResult> Delete(int areaId);

	Task<OperationResult> Create(AreaRulesCreateModel createModel);

	Task<OperationDataResult<List<AreaRulesForType7>>> GetAreaRulesForType7();

	Task<OperationDataResult<List<AreaRulesForType8>>> GetAreaRulesForType8();

	Task<OperationResult> Delete(List<int> areaRuleIds);
}