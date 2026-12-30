// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Controllers;

using Services.BackendConfigurationFileTagsService;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using System.Threading.Tasks;
using System.Collections.Generic;
using Infrastructure.Models.Files;

[Authorize]
[ArchiveAccessFilter]
[Route("api/backend-configuration-pn/file-tags")]
public class FileTagsController : Controller
{
	private readonly IBackendConfigurationTagsService _backendConfigurationTagsService;

	public FileTagsController(IBackendConfigurationTagsService backendConfigurationTagsService)
	{
		_backendConfigurationTagsService = backendConfigurationTagsService;
	}

	[HttpGet]
	public async Task<OperationDataResult<List<CommonTagModel>>> Index()
	{
		return await _backendConfigurationTagsService.GetTags();
	}

	/// <summary>Renaming an etiket is admin/Leder-only (D-L11): it changes every document carrying it.</summary>
	[HttpPut]
	[ArchiveManager]
	public async Task<OperationResult> Update([FromBody] CommonTagModel tag)
	{
		return await _backendConfigurationTagsService.UpdateTag(tag);
	}

	[HttpPost]
	public async Task<OperationResult> Create([FromBody] CommonTagModel tag)
	{
		return await _backendConfigurationTagsService.CreateTag(tag);
	}

	/// <summary>Deleting an etiket is admin/Leder-only (D-L11).</summary>
	[HttpDelete]
	[Route("{id}")]
	[ArchiveManager]
	public async Task<OperationResult> Delete(int id)
	{
		return await _backendConfigurationTagsService.DeleteTag(id);
	}

	[HttpGet]
	[Route("{id}")]
	public async Task<OperationDataResult<CommonTagModel>> GetById(int id)
	{
		return await _backendConfigurationTagsService.GetById(id);
	}


	[HttpPost]
	[Route("bulk")]
	public async Task<OperationResult> BulkFileTags([FromBody] BackendConfigurationFileBulkTags tags)
	{
		return await _backendConfigurationTagsService.BulkFileTags(tags);
	}
}