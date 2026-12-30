// Copyright (c) 2007 - 2023 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

using System;
using System.Collections.Generic;
using Microsoft.AspNetCore.Http;

namespace BackendConfiguration.Pn.Infrastructure.Models.Files;

public class BackendConfigurationFileCreate
{
    public List<int> PropertyIds { get; set; }
	    = [];

	public List<int> TagIds { get; set; }
        = [];

    public IFormFile File { get; set; }

    /// <summary><c>FilesForCreate[i][FolderId]</c>. Missing or 0 (older apps) → the default folder.</summary>
    public int? FolderId { get; set; }

    /// <summary><c>FilesForCreate[i][DocumentDate]</c>, yyyy-MM-dd. Given → Approved; missing → None (D10).</summary>
    public DateTime? DocumentDate { get; set; }
}
