// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Infrastructure.Models.Report;

namespace BackendConfiguration.Pn.Services.WordService;

using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Infrastructure.Models.TaskManagement;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

public interface IWordService
{
    Task<OperationDataResult<Stream>> GenerateReport(int propertyId, int areaId, int year);

    Task<Stream> GenerateWorkOrderCaseReport(TaskManagementFiltersModel filtersModel, List<WorkorderCaseModel> workOrderCaseModels);

    Task<OperationDataResult<Stream>> GenerateWordDashboard(List<OldReportEformModel> reportModel);
    Task<OperationDataResult<Stream>> GenerateWordDashboard(List<ReportEformModel> reportModel);
}