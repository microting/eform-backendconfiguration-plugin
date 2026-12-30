// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalReporting;

using System.Collections.Generic;
using System.Linq;
using Infrastructure.Models.Chemicals;

/// <summary>Id lookups over one inventory, shared by the PDF and the Excel exports so the "#id" fallback is the same everywhere.</summary>
public sealed class ChemicalInventoryLookup(ChemicalInventoryModel model)
{
    private readonly Dictionary<int, ChemicalLocationModel> locations = model.Locations.ToDictionary(l => l.Id);
    private readonly Dictionary<int, ChemicalRegisterEntryModel> entries = model.RegisterEntries.ToDictionary(e => e.ChemicalId);

    public ChemicalLocationModel Location(int locationId) => locations.GetValueOrDefault(locationId);

    public ChemicalRegisterEntryModel Entry(int chemicalId) => entries.GetValueOrDefault(chemicalId);

    /// <summary>The register name, or "#id" when the chemical is no longer in the register.</summary>
    public string ProductName(int chemicalId) => Entry(chemicalId)?.Name ?? FallbackProductName(chemicalId);

    /// <summary>A chemical missing from the register keeps its row under its id (W1 exports and W6 alike).</summary>
    public static string FallbackProductName(int chemicalId) => $"#{chemicalId}";

    public string PropertyName(int propertyId) => model.Properties.FirstOrDefault(p => p.PropertyId == propertyId)?.Name ?? string.Empty;
}
