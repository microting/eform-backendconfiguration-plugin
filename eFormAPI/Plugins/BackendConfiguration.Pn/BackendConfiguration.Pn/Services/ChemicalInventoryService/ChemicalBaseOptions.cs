// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;

/// <summary>
/// chemicalbase.microting.com access (anonymous SDS downloads). Bound from the
/// "ChemicalBase" section (env ChemicalBase__BaseUrl).
/// </summary>
public class ChemicalBaseOptions
{
    public const string SectionName = "ChemicalBase";

    public string BaseUrl { get; set; } = "https://chemicalbase.microting.com";

    /// <summary>Upper bound for one SDS download (env ChemicalBase__SdsDownloadTimeout, e.g. "00:00:30").</summary>
    public TimeSpan SdsDownloadTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
