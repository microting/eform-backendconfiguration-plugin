// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Services.ChemicalInventoryService;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Infrastructure.Models.Chemicals;

/// <param name="AccessChangedAt">
/// Latest UpdatedAt of the permission row and the PropertyWorker row. A sync
/// token older than this means the property may be newly visible and must be
/// sent in full.
/// </param>
public sealed record ChemicalPropertyAccessRow(ChemicalPropertyAccessModel Access, DateTime AccessChangedAt);

public interface IChemicalPermissionService
{
    /// <summary>Properties the caller may see (View or Admin), ordered by name. Web admins see every active property.</summary>
    Task<IReadOnlyList<ChemicalPropertyAccessRow>> ListVisiblePropertiesAsync(ChemicalCaller caller);

    /// <summary>
    /// Throws <see cref="ChemicalNotFoundException"/> for a missing or removed
    /// property and <see cref="ChemicalPermissionDeniedException"/> when the
    /// caller lacks the flag (Admin implies all; web admins always pass).
    /// </summary>
    Task RequireAsync(ChemicalCaller caller, int propertyId, ChemicalPermission permission);

    /// <summary>For register-wide actions (search, lookup, SDS): View on at least one property.</summary>
    Task RequireViewOnAnyPropertyAsync(ChemicalCaller caller);
}
