// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationTaskTrackerService;

using Infrastructure.Models.TaskTracker;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

public interface IBackendConfigurationTaskTrackerService
{
	Task<OperationDataResult<List<TaskTrackerModel>>> Index(TaskTrackerFiltrationModel filtersModel);
	
	Task<OperationDataResult<List<TaskTrackerColumn>>> GetColumns();

	Task<OperationResult> UpdateColumns(List<TaskTrackerColumns> updatedColumns);

	Task<OperationDataResult<Stream>> GenerateExcelReport(TaskTrackerFiltrationModel filtersModel);
}