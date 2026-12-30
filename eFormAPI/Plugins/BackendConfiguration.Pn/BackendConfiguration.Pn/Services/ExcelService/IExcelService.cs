// Copyright (c) 2007 - 2022 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using BackendConfiguration.Pn.Infrastructure.Models.Report;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;

namespace BackendConfiguration.Pn.Services.ExcelService;

using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Infrastructure.Models.TaskManagement;
using Infrastructure.Models.TaskTracker;

public interface IExcelService
{
    Task<Stream> GenerateWorkOrderCaseReport(TaskManagementFiltersModel filtersModel, List<WorkorderCaseModel> workOrderCaseModels);

    Task<OperationDataResult<Stream>> GenerateExcelDashboard(List<OldReportEformModel> reportModel);
    Task<OperationDataResult<Stream>> GenerateExcelDashboard(List<ReportEformModel> reportModel);

    Task<Stream> GenerateTaskTracker(List<TaskTrackerModel> model);
}