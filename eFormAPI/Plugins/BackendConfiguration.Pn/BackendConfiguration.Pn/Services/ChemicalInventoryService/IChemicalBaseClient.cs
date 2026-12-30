// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System.Threading;
using System.Threading.Tasks;

public interface IChemicalBaseClient
{
    /// <summary>The PDF, or null when chemicalbase has no file of that name. UNAVAILABLE on other failures.</summary>
    Task<byte[]> DownloadSdsAsync(string fileName, CancellationToken cancellationToken = default);

    /// <summary>The label PDF, or null when chemicalbase has no file of that name. UNAVAILABLE on other failures.</summary>
    Task<byte[]> DownloadLabelAsync(string fileName, CancellationToken cancellationToken = default);
}
