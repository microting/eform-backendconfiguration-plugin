// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

#nullable enable
namespace BackendConfiguration.Pn.Infrastructure.Models.Files;

using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using System;
using System.Collections.Generic;

public class BackendConfigurationFileRequestModel : FilterAndSortModel
{
	public List<int> PropertyIds { get; set; }
		= [];

	public List<int> TagIds { get; set; }
		= [];

	public DateTime? DateFrom { get; set; }

	public DateTime? DateTo { get; set; }

	public string? SoftwareVersion { get; set; }

	public string? Model { get; set; }

	public string? Manufacturer { get; set; }

	public string? OsVersion { get; set; }

	/// <summary>Documents lying directly in this folder (a top folder's subfolders are not included).</summary>
	public int? FolderId { get; set; }

	/// <summary>"Dato skal tjekkes" = <see cref="DocumentDateState.Suggested"/>.</summary>
	public DocumentDateState? DateState { get; set; }
}
