#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;

/// <summary>State of a migration pass.</summary>
public enum AdhocLegacyMigrationState
{
    Running,
    Done,
    Failed,
}

/// <summary>Counts and legacy row ids only - no names or e-mail addresses.</summary>
public sealed class AdhocLegacyMigrationReport
{
    public bool DryRun { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    /// <summary>Written every minute by the worker while the pass runs; a running report without a recent one is stale.</summary>
    public DateTime? HeartbeatAt { get; set; }
    public AdhocLegacyMigrationState State { get; set; }

    /// <summary>Why the pass failed (a fixed text, never data); null otherwise.</summary>
    public string? FailureReason { get; set; }

    public int InScopeOpen { get; set; }
    public int InScopeDone { get; set; }

    public int Migrated { get; set; }
    public int SkippedExisting { get; set; }
    public int Failed { get; set; }
    public int PhotosCopied { get; set; }
    public int PhotosFailed { get; set; }

    /// <summary>Photos not copied because the tenant has no S3 storage (local storage cannot reach legacy photos); counted once, not listed.</summary>
    public int PhotosSkippedNoS3 { get; set; }
    public int AssigneesUnresolved { get; set; }
    public int AreasCreated { get; set; }

    public List<int> UnresolvedAssigneeLegacyIds { get; set; } = new();
    public List<int> FailedPhotoLegacyIds { get; set; } = new();
    public List<int> FailedFamilyLegacyIds { get; set; } = new();
    public List<int> DuplicateLeadingLegacyIds { get; set; } = new();
}
