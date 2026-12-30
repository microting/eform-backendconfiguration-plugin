// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System.Collections.Generic;
using System.Threading.Tasks;

/// <summary>Display names for ids stored on chemical rows.</summary>
public interface IChemicalNameDirectory
{
    /// <summary>"First Last" per eForm user id; unknown ids and 0 are left out.</summary>
    Task<IReadOnlyDictionary<int, string>> UserNamesAsync(IEnumerable<int> userIds);

    /// <summary>SDK Site.Name per SDK site id (the worker ids of ChemicalWorkerPermission).</summary>
    Task<IReadOnlyDictionary<int, string>> WorkerNamesAsync(IEnumerable<int> sdkSiteIds);
}
