// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Infrastructure.Models;

namespace BackendConfiguration.Pn.Services.BackendConfigurationAssignmentWorkerService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.AssignmentWorker;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface IBackendConfigurationAssignmentWorkerService
{
    Task<OperationDataResult<List<PropertyAssignWorkersModel>>> GetPropertiesAssignment(List<int> propertyIds);
    Task<OperationDataResult<List<PropertyAssignWorkersModel>>> GetSimplePropertiesAssignment(List<int> propertyIds);

    Task<OperationResult> Create(PropertyAssignWorkersModel createModel);

    Task<OperationResult> Update(PropertyAssignWorkersModel updateModel);

    /// <summary>
    /// R13: the shared assign service of the new view (live checks, skip or revive, compensation on a failed deploy).
    /// The old pages keep <see cref="Create"/>.
    /// </summary>
    Task<OperationResult> Assign(PropertyAssignWorkersModel model);

    Task<OperationResult> Delete(int deviceUserId);
        
    Task<OperationDataResult<List<DeviceUserModel>>> IndexDeviceUser(PropertyWorkersFiltrationModel requestModel);

    Task<OperationResult> UpdateDeviceUser(DeviceUserModel deviceUserModel);
        
    Task<OperationDataResult<int>> CreateDeviceUser(DeviceUserModel deviceUserModel);
    Task<OperationResult> UpdateSimplifiedDeviceUser(SimpleDeviceUserModel deviceUserModel);

    /// <summary>#1380 — adds or removes the given worker tags on every given worker.</summary>
    Task<OperationResult> BulkUpdateWorkerTags(WorkerTagsBulkUpdateModel model);
}