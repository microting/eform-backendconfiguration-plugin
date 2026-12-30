// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Controllers;

using Infrastructure.Models.TaskTracker;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Services.BackendConfigurationTaskTrackerService;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Threading.Tasks;

[Authorize]
[Route("api/backend-configuration-pn/task-tracker")]
public class TaskTrackerController : Controller
{
	private readonly IBackendConfigurationTaskTrackerService _backendConfigurationTaskTrackerService;

	public TaskTrackerController(
		IBackendConfigurationTaskTrackerService backendConfigurationTaskTrackerService
		)
	{
		_backendConfigurationTaskTrackerService = backendConfigurationTaskTrackerService;
	}


	[HttpPost("index")]
	public async Task<OperationDataResult<List<TaskTrackerModel>>> Index([FromBody] TaskTrackerFiltrationModel filtersModel)
	{
		return await _backendConfigurationTaskTrackerService.Index(filtersModel);
	}

	[HttpGet("columns")]
	public async Task<OperationDataResult<List<TaskTrackerColumn>>> GetColumns()
	{
		return await _backendConfigurationTaskTrackerService.GetColumns();
	}

	[HttpPost("columns")]
	public async Task<OperationResult> UpdateColumns([FromBody] List<TaskTrackerColumns> updatedColumns)
	{
		return await _backendConfigurationTaskTrackerService.UpdateColumns(updatedColumns);
	}

	[HttpPost("excel")]
	public async Task GenerateExcelReport([FromBody] TaskTrackerFiltrationModel filtersModel)
	{
		var result = await _backendConfigurationTaskTrackerService.GenerateExcelReport(filtersModel);
		const int bufferSize = 4086;
		byte[] buffer = new byte[bufferSize];
		Response.OnStarting(async () =>
		{
			if (!result.Success)
			{
				Response.ContentLength = result.Message.Length;
				Response.ContentType = "text/plain";
				Response.StatusCode = (int)HttpStatusCode.InternalServerError;
				byte[] bytes = Encoding.UTF8.GetBytes(result.Message);
				await Response.Body.WriteAsync(bytes, 0, result.Message.Length);
				await Response.Body.FlushAsync();
			}
			else
			{
				await using var excelReportStream = result.Model;
				int bytesRead;
				Response.StatusCode = (int)HttpStatusCode.OK;
				Response.ContentLength = excelReportStream.Length;
				Response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

				while ((bytesRead = excelReportStream.Read(buffer, 0, buffer.Length)) > 0 &&
				       !HttpContext.RequestAborted.IsCancellationRequested)
				{
					await Response.Body.WriteAsync(buffer, 0, bytesRead);
					await Response.Body.FlushAsync();
				}
			}
		});
	}
}