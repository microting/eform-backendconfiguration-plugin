/*
The MIT License (MIT)

Copyright (c) 2007 - 2021 Microting A/S

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
*/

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