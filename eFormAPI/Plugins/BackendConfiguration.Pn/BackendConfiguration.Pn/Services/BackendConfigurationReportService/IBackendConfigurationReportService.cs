// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Report;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Application.Case.CaseEdit;

namespace BackendConfiguration.Pn.Services.BackendConfigurationReportService;

public interface IBackendConfigurationReportService
{
    Task<OperationDataResult<List<OldReportEformModel>>> GenerateReport(GenerateReportModel model, bool isDocx);
    Task<OperationDataResult<List<ReportEformModel>>> GenerateReportV2(GenerateReportModel model, bool isDocx);
    Task<OperationDataResult<Stream>> GenerateReportFile(GenerateReportModel model, bool version2);
    Task<OperationResult> Update(ReplyRequest model);
}