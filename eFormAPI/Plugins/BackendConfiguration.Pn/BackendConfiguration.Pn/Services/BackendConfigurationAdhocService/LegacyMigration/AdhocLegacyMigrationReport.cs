#nullable enable
namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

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

    /// <summary>Families left alone because they start at a row without a GroupId (the plugin backfill has not run); a later run migrates them.</summary>
    public int PendingGroupId { get; set; }

    /// <summary>Families skipped because the leading row's property worker or property is removed or missing.</summary>
    public int InvalidPropertyWorker { get; set; }

    /// <summary>Families that left the scope (or were removed) between the read and the write.</summary>
    public int LeftScope { get; set; }
    public int AreasCreated { get; set; }

    public List<int> UnresolvedAssigneeLegacyIds { get; set; } = new();
    public List<int> FailedPhotoLegacyIds { get; set; } = new();
    public List<int> FailedFamilyLegacyIds { get; set; } = new();

    /// <summary>Why each family in <see cref="FailedFamilyLegacyIds"/> failed, in the same order.</summary>
    public List<AdhocLegacyFamilyFailure> FailedFamilies { get; set; } = new();
    public List<int> DuplicateLeadingLegacyIds { get; set; } = new();
    public List<int> PendingGroupIdLegacyIds { get; set; } = new();
    public List<int> InvalidPropertyWorkerLegacyIds { get; set; } = new();

    /// <summary>New UploadedData ids copied for a family that then failed or left the scope: harmless, but not referenced by any task.</summary>
    public List<int> OrphanPhotoUploadIds { get; set; } = new();
}

/// <summary>
/// One failed family: its leading row id and the reason - <see cref="ChangedDuringMigration"/>, or the root exception's
/// type and message, cut to <see cref="MaxReasonLength"/> characters. Quoted parts of the message are blanked, since
/// that is where database and storage errors put row values ("Duplicate entry '...' for key '...'").
/// </summary>
public sealed record AdhocLegacyFamilyFailure(int LegacyId, string Reason)
{
    public const string ChangedDuringMigration = "Changed during migration (still changing after every attempt)";
    public const int MaxReasonLength = 300;

    private static readonly Regex Quoted = new("'[^']*'|\"[^\"]*\"|`[^`]*`", RegexOptions.Compiled);

    public static AdhocLegacyFamilyFailure From(int legacyId, Exception ex)
    {
        var root = ex.GetBaseException();
        var reason = $"{root.GetType().Name}: {Quoted.Replace(root.Message, "'…'")}";
        return new AdhocLegacyFamilyFailure(legacyId,
            reason.Length > MaxReasonLength ? reason[..MaxReasonLength] : reason);
    }
}
