// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.PropertyAreas;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eForm.Infrastructure.Models;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Services.BackendConfigurationPropertyAreasService;

[Authorize]
[Route("api/backend-configuration-pn")]
public class PropertyAreasController : Controller
{
    private readonly IBackendConfigurationPropertyAreasService _backendConfigurationPropertyAreasService;
        
    public PropertyAreasController(IBackendConfigurationPropertyAreasService backendConfigurationPropertyAreasService)
    {
        _backendConfigurationPropertyAreasService = backendConfigurationPropertyAreasService;
    }

    [HttpGet]
    [Route("property-areas")]
    public Task<OperationDataResult<List<PropertyAreaModel>>> Read(int propertyId)
    {
        return _backendConfigurationPropertyAreasService.Read(propertyId);
    }

    [HttpPut]
    [Route("property-areas")]
    [Authorize(Roles = EformRole.Admin)]
    public Task<OperationResult> Update([FromBody] PropertyAreasUpdateModel updateModel)
    {
        return _backendConfigurationPropertyAreasService.Update(updateModel);
    }

    [HttpGet]
    [Route("area")]
    public Task<OperationDataResult<AreaModel>> ReadAreaByPropertyAreaId(int propertyAreaId)
    {
        return _backendConfigurationPropertyAreasService.ReadAreaByPropertyAreaId(propertyAreaId);
    }
        
    [HttpGet]
    [Route("area-by-rule-id")]
    public Task<OperationDataResult<AreaModel>> ReadAreaByAreaRuleId(int areaRuleId)
    {
        return _backendConfigurationPropertyAreasService.ReadAreaByAreaRuleId(areaRuleId);
    }

    [HttpPost]
    [Route("property-areas/create-entity-list/{propertyAreaId}")]
    public Task<OperationResult> CreateEntityList([FromBody] List<EntityItem> entityItemsListForCreate, int propertyAreaId)
    {
        return _backendConfigurationPropertyAreasService.CreateEntityList(entityItemsListForCreate, propertyAreaId);
    }
}