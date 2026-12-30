// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
using JetBrains.Annotations;

namespace BackendConfiguration.Pn.Controllers;

using Infrastructure.Helpers;
using Infrastructure.Models.Properties;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Database.Entities;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Services.BackendConfigurationPropertiesService;
using System.Collections.Generic;
using System.Threading.Tasks;

[Authorize]
[Route("api/backend-configuration-pn/properties")]
public class PropertiesController : Controller
{
    private readonly IBackendConfigurationPropertiesService _backendConfigurationPropertiesService;

    public PropertiesController(IBackendConfigurationPropertiesService backendConfigurationPropertiesService)
    {
        _backendConfigurationPropertiesService = backendConfigurationPropertiesService;
    }

    [HttpPost]
    [Route("index")]
    public Task<OperationDataResult<Paged<PropertiesModel>>> Index([FromBody]PropertiesRequestModel request)
    {
        return _backendConfigurationPropertiesService.Index(request);
    }

    [HttpPost]
    [Authorize(Roles = EformRole.Admin)]
    public Task<OperationResult> Create([FromBody] PropertyCreateModel createModel)
    {
        return _backendConfigurationPropertiesService.Create(createModel);
    }

    [HttpGet]
    public Task<OperationDataResult<PropertiesModel>> Read(int id)
    {
        return _backendConfigurationPropertiesService.Read(id);
    }

    [HttpPut]
    [Authorize(Roles = EformRole.Admin)]
    public Task<OperationResult> Update([FromBody] PropertiesUpdateModel updateModel)
    {
        return _backendConfigurationPropertiesService.Update(updateModel);
    }

    [HttpDelete]
    [Authorize(Roles = EformRole.Admin)]
    public Task<OperationResult> Delete(int propertyId)
    {
        return _backendConfigurationPropertiesService.Delete(propertyId);
    }

    [HttpGet]
    [Route("dictionary")]
    public Task<OperationDataResult<List<CommonDictionaryModel>>> GetCommonDictionary([FromQuery] bool fullNames)
    {
        return _backendConfigurationPropertiesService.GetCommonDictionary(fullNames);
    }

    [HttpGet]
    [AllowAnonymous]
    [Route("get-company-type")]
    public async Task<OperationDataResult<Result>> GetCompanyType(int cvrNumber)
    {
        return await _backendConfigurationPropertiesService.GetCompanyType(cvrNumber).ConfigureAwait(false);
    }

    [HttpGet]
    [AllowAnonymous]
    [Route("get-chr-information")]
    public async Task<OperationDataResult<ChrResult>> GetChrInformation(int cvrNumber)
    {
        return await _backendConfigurationPropertiesService.GetChrInformation(cvrNumber).ConfigureAwait(false);
    }

    [HttpGet]
    [Route("get-folder-dtos")]
    public async Task<OperationDataResult<List<PropertyFolderModel>>> GetFolderDtos(int propertyId)
    {
        return await _backendConfigurationPropertiesService.GetLinkedFolderDtos(propertyId);
    }

    [HttpPost]
    [Route("get-folder-dtos")]
    public async Task<OperationDataResult<List<PropertyFolderModel>>> GetFolderDtos([FromBody] List<int> propertyIds)
    {
        return await _backendConfigurationPropertiesService.GetLinkedFolderDtos(propertyIds);
    }

    [HttpGet]
    [Route("get-folder-list")]
    public async Task<OperationDataResult<List<CommonDictionaryModel>>> GetFolderList(int propertyId)
    {
        return await _backendConfigurationPropertiesService.GetLinkedFoldersList(propertyId);
    }

    [HttpPost]
    [Route("get-folder-list")]
    public async Task<OperationDataResult<List<CommonDictionaryModel>>> GetFolderList([FromBody] List<int> propertyIds)
    {
        return await _backendConfigurationPropertiesService.GetLinkedFoldersList(propertyIds);
    }

    [HttpGet]
    [Route("get-linked-sites")]
    public async Task<OperationDataResult<List<SiteLanguageDictionaryModel>>> GetLinkedSites(int? propertyId, bool compliance)
    {
        return await _backendConfigurationPropertiesService.GetLinkedSites(propertyId, compliance);
    }

    [HttpPost]
    [Route("get-linked-sites")]
    public async Task<OperationDataResult<List<CommonDictionaryModel>>> GetLinkedSites([FromBody] List<int>? propertyIds)
    {
        return await _backendConfigurationPropertiesService.GetLinkedSites(propertyIds);
    }
}