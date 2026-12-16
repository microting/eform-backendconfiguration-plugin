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
/// <see cref="PendingGroupId"/>: the family starts at a row without a GroupId (the plugin backfill has not run yet;
/// <see cref="GroupId"/> is then <see cref="Guid.Empty"/>), so the migrator must leave it for a later run.
/// <see cref="InvalidPropertyWorker"/>: the leading row's property worker or property is removed or missing.
/// <see cref="SnapshotMaxRowId"/>: the highest row id of the family as read. A row with a higher id was added after
/// the read (ids only grow), which is how the C-10 check tells a new row from the copies that were already there.
/// </summary>
public sealed record LegacyFamily(
    Guid GroupId,
    WorkorderCase Leading,
    WorkorderCase Root,
    IReadOnlyList<WorkorderCase> OlderGenerations,
    IReadOnlyList<int> UploadedDataIds,
    bool HadDuplicateLeading,
    int SnapshotMaxRowId,
    bool PendingGroupId = false,
    bool InvalidPropertyWorker = false);
