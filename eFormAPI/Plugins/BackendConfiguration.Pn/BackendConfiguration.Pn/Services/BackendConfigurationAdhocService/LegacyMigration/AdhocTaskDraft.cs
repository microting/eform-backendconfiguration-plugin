#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

/// <summary>
/// What <see cref="LegacyTaskMapper"/> makes of one legacy family: the task and its children as unsaved entities
/// (not yet linked to a task id), the area name still to resolve, and what the report needs to know.
/// </summary>
public sealed record AdhocTaskDraft(
    AdhocTaskEntity Task,
    IReadOnlyList<AdhocTaskAssignment> Assignments,
    IReadOnlyList<AdhocTaskEvent> Events,
    IReadOnlyList<AdhocTaskComment> Comments,
    string? AreaName,
    IReadOnlyList<int> UploadedDataIds,
    int LegacyLeadingCaseId,
    bool AssigneeUnresolved,
    bool HadDuplicateLeading);

/// <summary>
/// Tenant facts the mapper needs and must not look up itself. <see cref="SiteIdByName"/> holds only site names that
/// are unique (an ambiguous name must be left out by the caller), matched exactly.
/// </summary>
public sealed record LegacyLookups(IReadOnlyDictionary<string, int> SiteIdByName, string TenantZone);
