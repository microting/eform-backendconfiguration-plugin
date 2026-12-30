// Copyright (c) 2007 - 2026 Microting A/S
// Licensed under the Microting Noncommercial License 1.0.0. Companies and public bodies need a contract.
// See LICENSE and COMMERCIAL-LICENSE.md.

namespace BackendConfiguration.Pn.Infrastructure.Models.Chemicals;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Received/Consumed/initial stock: Amount, or ContainerSize × ContainerCount.
/// Adjusted: Amount is the newly counted balance.
/// </summary>
public sealed record ChemicalStockAmountModel(
    decimal? ContainerSize, int? ContainerCount, decimal? Amount, ChemicalStockUnitEnum Unit,
    string BatchLot, string Note, DateTime? At);

public sealed record ChemicalRegisterPlacementCommand(
    int LocationId, int ChemicalId, int? ProductId, string PlacementNote, ChemicalStockAmountModel InitialStock);

/// <summary>Amount null = move everything.</summary>
public sealed record ChemicalMovePlacementCommand(
    int PlacementId, int TargetLocationId, string TargetPlacementNote, decimal? Amount);

public sealed record ChemicalRemovePlacementCommand(
    int PlacementId, ChemicalRemovalReasonEnum Reason, DateTime? RemovedAt, string Note);

public sealed record ChemicalAddStockEntryCommand(
    int PlacementId, ChemicalStockEntryKindEnum Kind, ChemicalStockAmountModel Amount);

/// <summary>SortOrder null or &lt;= 0 = after the last location.</summary>
public sealed record ChemicalCreateLocationCommand(int PropertyId, string Name, string Description, int? SortOrder);

/// <summary>SortOrder null or &lt;= 0 = unchanged.</summary>
public sealed record ChemicalUpdateLocationCommand(int LocationId, string Name, string Description, int? SortOrder);

public sealed record ChemicalSetWorkerPermissionCommand(int WorkerId, ChemicalPermissionFlagsModel Flags);

public sealed record ChemicalSetSettingsCommand(int PropertyId, bool StockEnabled, IReadOnlyList<string> DigestRecipients);
