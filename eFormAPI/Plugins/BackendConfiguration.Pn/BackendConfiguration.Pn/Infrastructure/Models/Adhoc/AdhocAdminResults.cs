namespace BackendConfiguration.Pn.Infrastructure.Models.Adhoc;

/// <summary>What <c>admin/backfill-deadlines</c> found (and, unless a dry run, wrote) - spec §7.3.</summary>
public sealed class AdhocDeadlineBackfillResult
{
    public bool DryRun { get; set; }

    /// <summary>Tasks with a legacy Deadline and no DeadlineDate.</summary>
    public int Candidates { get; set; }

    /// <summary>Candidates at exactly 00:00:00: web wall clock, the date part is the date.</summary>
    public int MidnightTakenAsDate { get; set; }

    /// <summary>Other candidates: a UTC instant, converted to the tenant zone.</summary>
    public int InstantConverted { get; set; }

    public int Written { get; set; }
}

/// <summary>What <c>admin/resync-status</c> found (and, unless a dry run, fixed) - the WS-C D5 statement.</summary>
public sealed class AdhocStatusResyncResult
{
    public bool DryRun { get; set; }

    /// <summary>Tasks at New with Completed set and Archived not: they become Done.</summary>
    public int TasksToDone { get; set; }

    /// <summary>Tasks at New with Archived set: they become Archived.</summary>
    public int TasksToArchived { get; set; }

    /// <summary>AdhocTaskVersions rows with the same drift.</summary>
    public int VersionRowsToFix { get; set; }

    public int Written { get; set; }
}

/// <summary>Body of POST adhoc/admin/legacy-migration. Dry run unless said otherwise.</summary>
public sealed class AdhocLegacyMigrationRequestModel
{
    public bool DryRun { get; set; } = true;
}

/// <summary>GET adhoc/admin/legacy-migration: the pending request, the last report and the migrated flag.</summary>
public sealed class AdhocLegacyMigrationStatus
{
    /// <summary>"dryRun" or "run" while a request waits for the worker; null when none.</summary>
    public string? Request { get; set; }

    public Services.BackendConfigurationAdhocService.LegacyMigration.AdhocLegacyMigrationReport? Report { get; set; }

    public bool LegacyMigrated { get; set; }
}
