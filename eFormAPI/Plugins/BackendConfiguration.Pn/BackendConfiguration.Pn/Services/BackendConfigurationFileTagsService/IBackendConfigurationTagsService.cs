// Copyright (c) 2007 - 2021 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.BackendConfigurationFileTagsService;

using System.Collections.Generic;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Files;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;

public interface IBackendConfigurationTagsService
{
	Task<OperationDataResult<List<CommonTagModel>>> GetTags();

	Task<OperationResult> UpdateTag(CommonTagModel requestModel);

	Task<OperationResult> DeleteTag(int id);

	Task<OperationResult> CreateTag(CommonTagModel requestModel);

	Task<OperationDataResult<CommonTagModel>> GetById(int id);

	public Task<OperationResult> BulkFileTags(BackendConfigurationFileBulkTags requestModel);

}