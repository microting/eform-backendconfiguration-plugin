#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// One legacy task family (a <c>GroupId</c>) as the migrator sees it. <see cref="Leading"/> is the newest generation's
/// visible row, <see cref="Root"/> the first row of the chain, <see cref="OlderGenerations"/> the ancestors of the
/// leading row (oldest first, intake placeholders and removed rows left out). <see cref="UploadedDataIds"/> are the
/// photos along the whole chain, deduped. All rows are detached read-only snapshots.
/// </summary>
public sealed record LegacyFamily(
    Guid GroupId,
    WorkorderCase Leading,
    WorkorderCase Root,
    IReadOnlyList<WorkorderCase> OlderGenerations,
    IReadOnlyList<int> UploadedDataIds,
    bool HadDuplicateLeading);
