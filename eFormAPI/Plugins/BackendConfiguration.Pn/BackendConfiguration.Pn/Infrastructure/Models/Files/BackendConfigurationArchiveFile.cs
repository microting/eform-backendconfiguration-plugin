// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Files;

using System.Collections.Generic;

public class BackendConfigurationArchiveFile
{
	public List<int> FileIds { get; set; } = [];

	public string ArchiveName { get; set; }
}