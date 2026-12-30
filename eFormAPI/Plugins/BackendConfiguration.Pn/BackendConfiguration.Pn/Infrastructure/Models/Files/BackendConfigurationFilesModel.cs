// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Files;

using System;
using System.Collections.Generic;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

public class BackendConfigurationFilesModel : IArchiveFileRow
{
	public int Id { get; set; }
	public DateTime CreateDate { get; set; }
	public string FileName { get; set; }
	public string FileExtension { get; set; }

	public List<string> Properties { get; set; }
		= [];
	public List<CommonTagModel> Tags { get; set; }
		= [];

	public int FolderId { get; set; }
	/// <summary>["Drift", "Fakturaer"]</summary>
	public List<string> FolderPath { get; set; } = [];
	public DateTime? DocumentDate { get; set; }
	public DocumentDateState DocumentDateState { get; set; }
	/// <summary>The effective read groups (own when <see cref="OwnAccess"/>, else inherited); empty = open.</summary>
	public List<CommonTagModel> ReadGroups { get; set; } = [];
	public bool OwnAccess { get; set; }
}
