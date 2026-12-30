// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalReporting;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;

/// <summary>W1 and W6 downloads. userId is the eForm web admin (ChemicalCaller.Web).</summary>
public interface IChemicalExportService
{
    Task<ChemicalExportFile> AuthorityListPdfAsync(int userId, int propertyId);

    Task<ChemicalExportFile> InventoryXlsxAsync(int userId, int propertyId, IReadOnlyCollection<int> placementIds);

    Task<ChemicalExportFile> RemovedPlacementsXlsxAsync(int userId, int propertyId);

    Task<ChemicalExportFile> HistoryXlsxAsync(int propertyId, ChemicalHistoryQuery query);

    /// <summary>The picker's "All": the W1 Excel over every property the user may view, with the Ejendom column.</summary>
    Task<ChemicalExportFile> AllPropertiesInventoryXlsxAsync(int userId, IReadOnlyCollection<int> placementIds);

    /// <summary>The picker's "All": the W6 Excel over <paramref name="propertyIds"/> (the caller's visible properties).</summary>
    Task<ChemicalExportFile> AllPropertiesHistoryXlsxAsync(IReadOnlyCollection<int> propertyIds, ChemicalHistoryQuery query);
}
