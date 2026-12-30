// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Files;

using System.Collections.Generic;

public class BackendConfigurationFileUpdateFilenameModel
{
	public int Id { get; set; }

	public string NewName { get; set; }

	public List<int> PropertyIds { get; set; }
		= [];
}