// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationPropertyAreasService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.PropertyAreas;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface IBackendConfigurationPropertyAreasService
{
    Task<OperationDataResult<List<PropertyAreaModel>>> Read(int propertyId);

    Task<OperationResult> Update(PropertyAreasUpdateModel updateModel);

    Task<OperationDataResult<AreaModel>> ReadAreaByPropertyAreaId(int propertyAreaId);

    Task<OperationDataResult<AreaModel>> ReadAreaByAreaRuleId(int areaRuleId);

    Task<OperationResult> CreateEntityList(List<EntityItem> entityItemsListForCreate, int propertyAreaId);
}