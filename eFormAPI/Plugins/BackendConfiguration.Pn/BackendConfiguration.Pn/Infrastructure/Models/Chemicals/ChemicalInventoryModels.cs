// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Chemicals;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Const;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// A property the caller may see, with EFFECTIVE flags (Admin expanded). CallerWorkerId is the
/// app caller's SDK worker id on the property; null for a web admin.
/// </summary>
public sealed record ChemicalPropertyAccessModel(
    int PropertyId, string Name, ChemicalPermissionFlagsModel Permissions, bool StockEnabled, int? CallerWorkerId);

/// <summary>
/// A Kemi place: a shared area that Kemi uses (R15). Id is the area id and Name the area's name. Path is the names
/// from the top-level area down, joined with " › " (a top-level area's is its name). AlsoUsedIn lists the other modules
/// with a live row on the area; a place with any is shared, and Kemi may not rename it. Archived: the place left Kemi.
/// </summary>
public sealed record ChemicalLocationModel(
    int Id, int PropertyId, string Name, string Description, string PhotoFileName,
    int SortOrder, bool Archived, DateTime UpdatedAt, string Path, IReadOnlyList<LocationModule> AlsoUsedIn);

public sealed record ChemicalPlacementModel(
    int Id, int LocationId, int PropertyId, int ChemicalId, int? ProductId, string PlacementNote,
    int RegisteredByUserId, string RegisteredByName, DateTime RegisteredAt,
    int? RemovedByUserId, string RemovedByName, DateTime? RemovedAt,
    ChemicalRemovalReasonEnum? RemovalReason, string RemovalNote, int? MovedFromPlacementId,
    decimal Balance, ChemicalStockUnitEnum? Unit, DateTime UpdatedAt, int? WriteOffEntryId);

/// <summary>
/// BalanceAfter: the placement's balance right after this entry, in write (id) order.
/// CounterpartPlacementId: the other placement of a move (MovedOut → created, MovedIn → source).
/// </summary>
public sealed record ChemicalStockEntryModel(
    int Id, int PlacementId, ChemicalStockEntryKindEnum Kind, decimal? ContainerSize, ChemicalStockUnitEnum Unit,
    decimal Amount, int? ContainerCount, string BatchLot, string Note, int ByUserId, string ByName, DateTime At,
    decimal BalanceAfter, ChemicalStockEntryOriginEnum Origin, int? CounterpartPlacementId);

/// <summary>Why the server wrote a stock entry; numbers match chemicals.proto ChemicalStockEntryOrigin.</summary>
public enum ChemicalStockEntryOriginEnum
{
    /// <summary>AddStockEntry, or initial stock on RegisterPlacement.</summary>
    Manual = 1,

    /// <summary>RemovePlacement zeroing the balance.</summary>
    RemovalWriteOff = 2,

    /// <summary>MovePlacement (MovedOut / MovedIn).</summary>
    Move = 3,
}

/// <summary>What a write returns: the touched placements, all their entries, their chemicals.</summary>
public sealed record ChemicalPlacementChangeModel(
    IReadOnlyList<ChemicalPlacementModel> Placements,
    IReadOnlyList<ChemicalStockEntryModel> StockEntries,
    IReadOnlyList<ChemicalRegisterEntryModel> RegisterEntries);

/// <summary>
/// The W6 location filter under the picker's "All": every visible property (its name) and its locations, archived
/// ones included. Light on purpose: no placements, stock entries or register entries.
/// </summary>
public sealed record ChemicalPropertyLocationsModel(
    IReadOnlyList<ChemicalPropertyAccessModel> Properties,
    IReadOnlyList<ChemicalLocationModel> Locations);

public sealed record ChemicalInventoryModel(
    IReadOnlyList<ChemicalPropertyAccessModel> Properties,
    IReadOnlyList<ChemicalLocationModel> Locations,
    IReadOnlyList<ChemicalPlacementModel> Placements,
    IReadOnlyList<ChemicalStockEntryModel> StockEntries,
    IReadOnlyList<ChemicalRegisterEntryModel> RegisterEntries,
    string SyncToken,
    bool Full);

public sealed record ChemicalSettingsModel(int PropertyId, bool StockEnabled, IReadOnlyList<string> DigestRecipients);
