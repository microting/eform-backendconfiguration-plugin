// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalReporting;

using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;

public interface IChemicalHistoryService
{
    /// <summary>W6 table: filtered, newest first, one page. ArgumentException for an invalid period.</summary>
    Task<ChemicalHistoryPageModel> GetPageAsync(int propertyId, ChemicalHistoryQuery query);

    /// <summary>W6 Excel: every filtered event of the period (Page/PageSize ignored).</summary>
    Task<IReadOnlyList<ChemicalHistoryEventModel>> GetAllAsync(int propertyId, ChemicalHistoryQuery query);

    /// <summary>
    /// The picker's "All": one page of the merged log of <paramref name="propertyIds"/> (the caller's visible
    /// properties), newest first. Ids of removed or unknown properties are skipped; none gives an empty page.
    /// </summary>
    Task<ChemicalHistoryPageModel> GetPageForPropertiesAsync(IReadOnlyCollection<int> propertyIds, ChemicalHistoryQuery query);

    /// <summary>The picker's "All" for the Excel: every filtered event of the properties (Page/PageSize ignored).</summary>
    Task<IReadOnlyList<ChemicalHistoryEventModel>> GetAllForPropertiesAsync(IReadOnlyCollection<int> propertyIds, ChemicalHistoryQuery query);
}
