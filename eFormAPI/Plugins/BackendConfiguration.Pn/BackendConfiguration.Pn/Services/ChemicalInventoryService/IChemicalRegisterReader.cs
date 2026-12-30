// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;

/// <summary>Read-only access to the customer's chemical-base copy (spec §4: never written).</summary>
public interface IChemicalRegisterReader
{
    /// <summary>Details by id, INCLUDING chemicals the nightly sync removed (they may still be placed).</summary>
    Task<IReadOnlyList<ChemicalRegisterEntryModel>> GetByIdsAsync(IReadOnlyCollection<int> chemicalIds);

    /// <summary>The ids among <paramref name="chemicalIds"/> whose chemical or products changed after <paramref name="sinceUtc"/>.</summary>
    Task<IReadOnlyList<int>> ChangedSinceAsync(IReadOnlyCollection<int> chemicalIds, DateTime sinceUtc);

    /// <summary>
    /// Active chemicals with a product carrying the barcode: any GS1 spelling (Digital Link,
    /// element string, GTIN-14/EAN-13/UPC-A forms) matches. Throws ArgumentException on a non-barcode.
    /// </summary>
    Task<IReadOnlyList<ChemicalRegisterEntryModel>> LookupBarcodeAsync(string barcode);

    /// <summary>
    /// Active chemicals whose name or reg.nr contains the query, or whose product barcode equals it
    /// (a GS1 scan is searched as its GTIN; a junk scan throws ArgumentException); ordered by name.
    /// </summary>
    Task<ChemicalRegisterPageModel> SearchAsync(string query, int page, int pageSize);

    /// <summary>
    /// The active chemical (NotFound otherwise) and, when given, its product
    /// (ArgumentException when the product belongs to another chemical).
    /// </summary>
    Task<ChemicalProductRef> FindProductAsync(int chemicalId, int? productId);

    /// <summary>
    /// The stored SDS file name of an active product matching <paramref name="fileName"/>
    /// (by the register's collation), or null when there is none or it means "no SDS".
    /// </summary>
    Task<string> FindSdsFileNameAsync(string fileName);

    /// <summary>The stored md5 of an Active, non-removed Label or MinorUse document, or null.</summary>
    Task<string> FindLabelFileNameAsync(string fileName);
}
