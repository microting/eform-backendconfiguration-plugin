// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationTaskManagementService;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.TaskManagement;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface IBackendConfigurationTaskManagementService
{
    Task<List<WorkorderCaseModel>> Index(TaskManagementRequestModel filtersModel);

    Task<OperationDataResult<WorkOrderCaseReadModel>> GetTaskById(int workOrderCaseId);

    Task<OperationDataResult<List<string>>> GetItemsEntityListByPropertyId(int propertyId);

    Task<OperationResult> DeleteTaskById(int workOrderCaseId);

    Task<OperationResult> CreateTask(WorkOrderCaseCreateModel createModel);

    Task<OperationResult> UpdateTask(WorkOrderCaseUpdateModel createModel);
}