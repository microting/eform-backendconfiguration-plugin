#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Access;

using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>What <see cref="AdhocPolicy"/> needs to know about a task.</summary>
/// <param name="ExecutionRule">0 assignedOnly, 1 everyone.</param>
/// <param name="RecipientSiteIds">Explicitly assigned sites ∪ live members of assigned groups on the property.</param>
/// <param name="PhotoUploadedByWorkerId">Set only for <see cref="AdhocOperation.RemovePhoto"/>.</param>
/// <param name="PhotoUploadedByUserId">Set only for <see cref="AdhocOperation.RemovePhoto"/>.</param>
public sealed record AdhocTaskFacts(
    int TaskId,
    int PropertyId,
    int CreatedByWorkerId,
    AdhocActorKind CreatedByKind,
    int? CreatedByEformUserId,
    int ExecutionRule,
    IReadOnlySet<int> RecipientSiteIds,
    int? CompletedByWorkerId,
    int? CompletedByUserId,
    int? PhotoUploadedByWorkerId = null,
    int? PhotoUploadedByUserId = null);
