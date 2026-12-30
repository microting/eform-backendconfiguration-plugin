// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Infrastructure.Models;

namespace BackendConfiguration.Pn.Controllers;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.AssignmentWorker;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformAngularFrontendBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Services.BackendConfigurationAssignmentWorkerService;

/// <summary>
/// Every action requires plugin access. Each action that creates, changes or
/// removes a worker or its property assignments also requires the core
/// device-user policy the client checks before offering it. Reads stay at
/// plugin access: compliance, calendar and task pages open to every plugin
/// user load them, and a 403 on a page-load call ends the session.
/// </summary>
[Authorize(Policy = BackendConfigurationClaims.AccessBackendConfigurationPlugin)]
[Route("api/backend-configuration-pn/properties/assignment")]
public class AssignmentWorkerController : Controller
{
    private readonly IBackendConfigurationAssignmentWorkerService _backendConfigurationAssignmentWorkerService;

    public AssignmentWorkerController(IBackendConfigurationAssignmentWorkerService backendConfigurationAssignmentWorkerService)
    {
        _backendConfigurationAssignmentWorkerService = backendConfigurationAssignmentWorkerService;
    }

    [HttpGet]
    public Task<OperationDataResult<List<PropertyAssignWorkersModel>>> GetPropertiesAssignment([FromQuery] List<int> propertyIds)
    {
        return _backendConfigurationAssignmentWorkerService.GetPropertiesAssignment(propertyIds);
    }

    [HttpGet]
    [Route("simple")]
    public Task<OperationDataResult<List<PropertyAssignWorkersModel>>> GetSimplePropertiesAssignment([FromQuery] List<int> propertyIds)
    {
        return _backendConfigurationAssignmentWorkerService.GetSimplePropertiesAssignment(propertyIds);
    }

    [HttpPost]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Create)]
    public Task<OperationResult> Create([FromBody] PropertyAssignWorkersModel createModel)
    {
        return _backendConfigurationAssignmentWorkerService.Create(createModel);
    }

    [HttpPut]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Update)]
    public Task<OperationResult> Update([FromBody] PropertyAssignWorkersModel updateModel)
    {
        return _backendConfigurationAssignmentWorkerService.Update(updateModel);
    }

    [HttpDelete]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Delete)]
    public Task<OperationResult> Delete(int deviceUserId)
    {
        return _backendConfigurationAssignmentWorkerService.Delete(deviceUserId);
    }
        
    [HttpPost]
    [Route("index-device-user")]
    public async Task<OperationDataResult<List<DeviceUserModel>>> Index([FromBody] PropertyWorkersFiltrationModel requestModel)
    {
        return await _backendConfigurationAssignmentWorkerService.IndexDeviceUser(requestModel).ConfigureAwait(false);
    }

    [HttpPost]
    [Route("update-device-user")]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Update)]
    public async Task<OperationResult> UpdateDeviceUser([FromBody] DeviceUserModel deviceUserModel)
    {
        return await _backendConfigurationAssignmentWorkerService.UpdateDeviceUser(deviceUserModel).ConfigureAwait(false);
    }

    [HttpPut]
    [Route("create-device-user")]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Create)]
    public async Task<OperationDataResult<int>> Create([FromBody] DeviceUserModel deviceUserModel)
    {
        // if (!ModelState.IsValid)
        //     return new OperationDataResult<int>(false,
        //         _localizationService.GetString("DeviceUserCouldNotBeCreated"));

        return await _backendConfigurationAssignmentWorkerService.CreateDeviceUser(deviceUserModel).ConfigureAwait(false);
    }

    [HttpPut]
    [Route("update-simplified-device-user")]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Update)]
    public async Task<OperationResult> UpdateSimplifiedDeviceUser([FromBody] SimpleDeviceUserModel deviceUserModel, bool isFullyUpdate = false)
    {
        return await _backendConfigurationAssignmentWorkerService.UpdateSimplifiedDeviceUser(deviceUserModel).ConfigureAwait(false);
    }

    /// <summary>
    /// #1380 — adds or removes worker tags on several workers at once. Same policy as
    /// editing one worker's tags in the edit dialog (update-device-user).
    /// </summary>
    [HttpPut]
    [Route("bulk-tags")]
    [Authorize(Policy = AuthConsts.EformPolicies.DeviceUsers.Update)]
    public async Task<OperationResult> BulkUpdateWorkerTags([FromBody] WorkerTagsBulkUpdateModel model)
    {
        return await _backendConfigurationAssignmentWorkerService.BulkUpdateWorkerTags(model).ConfigureAwait(false);
    }
}