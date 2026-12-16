#nullable enable

namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

using System;
using System.Collections.Generic;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>One row of a task's timeline (spec §14), as the REST model carries it. Filled from S3 (WS-H).</summary>
public class AdhocEventModel
{
    public int Id { get; set; }
    public AdhocEventType Type { get; set; }
    public AdhocActorKind ActorKind { get; set; }
    public int? ActorSiteId { get; set; }
    public int? ActorUserId { get; set; }
    public string ActorName { get; set; } = "";
    public DateTime OccurredAt { get; set; }
    public AdhocChannel Channel { get; set; }
    public List<int> AddedSiteIds { get; set; } = [];
    public List<int> RemovedSiteIds { get; set; } = [];
    public List<int> AddedGroupIds { get; set; } = [];
    public List<int> RemovedGroupIds { get; set; } = [];
    public string? Comment { get; set; }
    public string? FolderPath { get; set; }

    /// <summary>A dispatch that removed the deadline ("Fjern frist" before Udsend).</summary>
    public bool DeadlineCleared { get; set; }

    /// <summary>True for an event built from a legacy row (assignment log, comment) rather than an AdhocTaskEvents row.</summary>
    public bool Synthesized { get; set; }
}

/// <summary>Who has opened a task, and when (spec §13.4). Filled from S6 (WS-K).</summary>
public class AdhocSeenModel
{
    public string Name { get; set; } = "";
    public DateTime At { get; set; }
}
