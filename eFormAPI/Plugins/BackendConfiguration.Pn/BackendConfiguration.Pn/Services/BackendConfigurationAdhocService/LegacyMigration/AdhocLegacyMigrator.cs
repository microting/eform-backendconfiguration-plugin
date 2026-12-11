#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.LegacyMigration;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

/// <summary>
/// Copies the in-scope legacy tasks into Adhoc (design §6). One transaction per family, photos copied before it,
/// families already present (Source Legacy + SourceRef) skipped. Legacy tables are only read. It returns the report;
/// setting AdhocLegacyMigrated is the worker's job.
/// </summary>
public class AdhocLegacyMigrator(
    BackendConfigurationPnDbContext db,
    MicrotingDbContext sdkDb,
    IAdhocPhotoStorage photos,
    TimeProvider? clock = null,
    Func<Task<bool>>? photoStorageReachable = null) : IAdhocLegacyMigrator
{
    public const int MaxAttempts = 3;
    private const string TenantZone = "Europe/Copenhagen";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly LegacyTaskReader _reader = new(db);
    private readonly LegacyPhotoCopier _copier = new(sdkDb, photos);

    /// <summary>
    /// Test seam: runs after a family was read and before its transaction (attempt is 1-based). A dry run calls it
    /// too, before its read-only check.
    /// </summary>
    public Func<LegacyFamily, int, Task>? BeforeWrite { get; set; }

    /// <summary>Test seam: runs inside the transaction after the family's rows were written, before the commit.</summary>
    public Func<LegacyFamily, Task>? AfterWrite { get; set; }

    private bool _photosReachable = true;

    /// <summary>
    /// Areas that exist or that this dry run would create, so each new area is counted once. Names are compared
    /// case-insensitively, like the run's lookup under the database collation.
    /// </summary>
    private HashSet<(int PropertyId, string Name)> _knownAreas = new();

    private static (int, string) AreaKey(int propertyId, string name) => (propertyId, name.ToUpperInvariant());

    private sealed class FamilyChangedException : Exception;

    private static AdhocLegacyFamilyFailure FailureOf(int legacyId, Exception ex) =>
        ex is FamilyChangedException
            ? new AdhocLegacyFamilyFailure(legacyId, AdhocLegacyFamilyFailure.ChangedDuringMigration)
            : AdhocLegacyFamilyFailure.From(legacyId, ex);

    public async Task<AdhocLegacyMigrationReport> RunAsync(bool dryRun, CancellationToken ct)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var report = new AdhocLegacyMigrationReport
        {
            DryRun = dryRun,
            StartedAt = now,
            State = AdhocLegacyMigrationState.Running,
        };

        try
        {
            var families = await _reader.ReadInScopeAsync(now, ct);
            report.InScopeOpen = families.Count(f => f.Leading.CaseStatusesEnum != CaseStatusesEnum.Completed);
            report.InScopeDone = families.Count - report.InScopeOpen;

            var existing = (await db.AdhocTasks.AsNoTracking()
                    .Where(t => t.Source == AdhocTaskSource.Legacy && t.SourceRef != null)
                    .Select(t => t.SourceRef)
                    .ToListAsync(ct))
                .ToHashSet();
            var lookups = await BuildLookupsAsync(ct);
            _photosReachable = photoStorageReachable == null || await photoStorageReachable();
            _knownAreas = (await db.AdhocAreas.AsNoTracking()
                    .Where(a => a.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(a => new { a.PropertyId, a.Name })
                    .ToListAsync(ct))
                .Select(a => AreaKey(a.PropertyId, a.Name))
                .ToHashSet();

            foreach (var family in families)
            {
                ct.ThrowIfCancellationRequested();
                if (family.HadDuplicateLeading)
                {
                    report.DuplicateLeadingLegacyIds.Add(family.Leading.Id);
                }

                if (family.PendingGroupId)
                {
                    report.PendingGroupId++;
                    report.PendingGroupIdLegacyIds.Add(family.Leading.Id);
                }
                else if (family.InvalidPropertyWorker)
                {
                    report.InvalidPropertyWorker++;
                    report.InvalidPropertyWorkerLegacyIds.Add(family.Leading.Id);
                }
                else if (existing.Contains(family.GroupId.ToString()))
                {
                    report.SkippedExisting++;
                }
                else
                {
                    // A dry run goes the same way as a run, C-10 check included, so it predicts the run's counts.
                    await MigrateFamilyAsync(family, lookups, report, dryRun, ct);
                }
            }

            report.State = AdhocLegacyMigrationState.Done;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            report.State = AdhocLegacyMigrationState.Failed;
            report.FailureReason = "The migration pass failed before all families were processed.";
        }

        report.FinishedAt = _clock.GetUtcNow().UtcDateTime;
        return report;
    }

    private static void CountDraft(AdhocLegacyMigrationReport report, AdhocTaskDraft draft)
    {
        if (draft.AssigneeUnresolved)
        {
            report.AssigneesUnresolved++;
            report.UnresolvedAssigneeLegacyIds.Add(draft.LegacyLeadingCaseId);
        }
    }

    private async Task<LegacyLookups> BuildLookupsAsync(CancellationToken ct)
    {
        var sites = await sdkDb.Sites.AsNoTracking()
            .Where(s => s.WorkflowState != Constants.WorkflowStates.Removed && s.Name != null)
            .Select(s => new { s.Id, s.Name })
            .ToListAsync(ct);
        var unique = sites.GroupBy(s => s.Name!).Where(g => g.Count() == 1)
            .ToDictionary(g => g.Key, g => g.Single().Id);
        return new LegacyLookups(unique, TenantZone);
    }

    /// <summary>What one family's photo copies came to: the new copies, the legacy ids that failed, and those skipped for lack of S3.</summary>
    private sealed class PhotoState
    {
        public Dictionary<int, CopiedPhoto> Copies { get; } = new();
        public HashSet<int> Failed { get; } = new();
        public HashSet<int> SkippedNoS3 { get; } = new();

        public IEnumerable<int> FailedNotSkipped => Failed.Where(id => !SkippedNoS3.Contains(id));
    }

    private sealed record Written(AdhocTaskDraft Draft, bool AreaCreated);

    private async Task MigrateFamilyAsync(LegacyFamily first, LegacyLookups lookups, AdhocLegacyMigrationReport report,
        bool dryRun, CancellationToken ct)
    {
        var family = first;
        var photosState = new PhotoState();

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                // Photos first: an orphan copy after a crash is harmless, a half-written family is not.
                if (!dryRun)
                {
                    await CopyMissingPhotosAsync(family, photosState, ct);
                }

                if (BeforeWrite != null)
                {
                    await BeforeWrite(family, attempt);
                }

                try
                {
                    var written = dryRun
                        ? await CheckFamilyAsync(family, lookups)
                        : await WriteFamilyAsync(family, lookups, photosState.Copies);
                    ApplyCommitted(report, written, photosState, family);
                    return;
                }
                catch (FamilyChangedException) when (attempt < MaxAttempts)
                {
                    var fresh = await ReReadFamilyAsync(first.GroupId, ct);
                    if (fresh == null)
                    {
                        // the family left the scope while we looked at it
                        report.LeftScope++;
                        AddOrphans(report, photosState);
                        return;
                    }

                    family = fresh;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            db.ChangeTracker.Clear();
            report.Failed++;
            report.FailedFamilyLegacyIds.Add(first.Leading.Id);
            report.FailedFamilies.Add(FailureOf(first.Leading.Id, ex));
            var failed = photosState.FailedNotSkipped.ToList();
            report.PhotosFailed += failed.Count;
            report.FailedPhotoLegacyIds.AddRange(failed);
            AddOrphans(report, photosState);
        }
    }

    private static void AddOrphans(AdhocLegacyMigrationReport report, PhotoState photosState) =>
        report.OrphanPhotoUploadIds.AddRange(photosState.Copies.Values.Select(c => c.UploadedDataId));

    private async Task<LegacyFamily?> ReReadFamilyAsync(Guid groupId, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var fresh = await _reader.ReadInScopeAsync(_clock.GetUtcNow().UtcDateTime, ct, groupId);
        return fresh.FirstOrDefault(f => f.GroupId == groupId && !f.PendingGroupId && !f.InvalidPropertyWorker);
    }

    private async Task CopyMissingPhotosAsync(LegacyFamily family, PhotoState state, CancellationToken ct)
    {
        foreach (var legacyId in family.UploadedDataIds
                     .Where(id => !state.Copies.ContainsKey(id) && !state.Failed.Contains(id)))
        {
            if (!_photosReachable)
            {
                state.SkippedNoS3.Add(legacyId);
                state.Failed.Add(legacyId);
                continue;
            }

            var result = await _copier.CopyAsync(legacyId, ct);
            if (result.Photo != null)
            {
                state.Copies[legacyId] = result.Photo;
            }
            else
            {
                state.Failed.Add(legacyId);
            }
        }
    }

    private static void ApplyCommitted(AdhocLegacyMigrationReport report, Written written, PhotoState photosState,
        LegacyFamily family)
    {
        report.Migrated++;
        CountDraft(report, written.Draft);
        if (written.AreaCreated)
        {
            report.AreasCreated++;
        }

        report.PhotosCopied += family.UploadedDataIds.Count(photosState.Copies.ContainsKey);
        report.PhotosSkippedNoS3 += family.UploadedDataIds.Count(photosState.SkippedNoS3.Contains);
        var failed = family.UploadedDataIds.Where(id => photosState.FailedNotSkipped.Contains(id)).ToList();
        report.PhotosFailed += failed.Count;
        report.FailedPhotoLegacyIds.AddRange(failed);
    }

    /// <summary>The dry run's stand-in for <see cref="WriteFamilyAsync"/>: the same C-10 check and mapping, nothing written.</summary>
    private async Task<Written> CheckFamilyAsync(LegacyFamily family, LegacyLookups lookups)
    {
        var draft = LegacyTaskMapper.Map(family, lookups);
        await ThrowIfChangedSinceReadAsync(family);
        var areaCreated = draft.AreaName != null && _knownAreas.Add(AreaKey(draft.Task.PropertyId, draft.AreaName));
        return new Written(draft, areaCreated);
    }

    /// <summary>
    /// C-10: has a device answer or a web edit touched the family since it was read? Either the leading row changed,
    /// or a row was added under it after the read. The rows that were already there when the family was read are not
    /// a change: legacy hangs one non-leading copy per property worker (with a real CaseId) under the leading row.
    /// An intake row (not leading, CaseId 0) under the leading row belongs to another family and is no change either.
    /// </summary>
    private async Task ThrowIfChangedSinceReadAsync(LegacyFamily family)
    {
        var leadingId = family.Leading.Id;
        var currentUpdatedAt = await db.WorkorderCases.AsNoTracking().Where(x => x.Id == leadingId)
            .Select(x => x.UpdatedAt).FirstAsync();
        var newChild = await db.WorkorderCases.AsNoTracking().AnyAsync(x =>
            x.ParentWorkorderCaseId == leadingId
            && x.Id > family.SnapshotMaxRowId
            && (x.GroupId == null || x.GroupId == family.GroupId)
            && (x.LeadingCase || x.CaseId != 0));
        if (currentUpdatedAt != family.Leading.UpdatedAt || newChild)
        {
            throw new FamilyChangedException();
        }
    }

    private async Task<Written> WriteFamilyAsync(LegacyFamily family, LegacyLookups lookups,
        Dictionary<int, CopiedPhoto> copies)
    {
        // Cancellation is honoured between families, never inside a family's transaction.
        return await AdhocWrite.InTransactionAsync(db, async () =>
        {
            // An execution-strategy retry re-enters here: start from a clean tracker and fresh entities.
            db.ChangeTracker.Clear();
            var draft = LegacyTaskMapper.Map(family, lookups);

            await ThrowIfChangedSinceReadAsync(family);

            var areaCreated = false;
            if (draft.AreaName != null)
            {
                var area = await db.AdhocAreas.FirstOrDefaultAsync(a =>
                    a.PropertyId == draft.Task.PropertyId && a.Name == draft.AreaName &&
                    a.WorkflowState != Constants.WorkflowStates.Removed);
                if (area == null)
                {
                    area = new AdhocArea { PropertyId = draft.Task.PropertyId, Name = draft.AreaName };
                    await area.Create(db);
                    areaCreated = true;
                }

                draft.Task.AreaId = area.Id;
            }

            var createdAt = draft.Task.CreatedAt;
            await draft.Task.Create(db);
            if (createdAt != default)
            {
                // Create stamps "now"; the task keeps its legacy initiation time (a second Version row).
                draft.Task.CreatedAt = createdAt;
                await draft.Task.Update(db);
            }

            var taskId = draft.Task.Id;
            foreach (var assignment in draft.Assignments)
            {
                assignment.AdhocTaskId = taskId;
                await assignment.Create(db);
            }

            foreach (var ev in draft.Events)
            {
                ev.AdhocTaskId = taskId;
                await ev.Create(db);
            }

            foreach (var comment in draft.Comments)
            {
                comment.AdhocTaskId = taskId;
                await comment.Create(db);
            }

            foreach (var legacyId in draft.UploadedDataIds.Where(copies.ContainsKey))
            {
                var copy = copies[legacyId];
                await new AdhocTaskPhoto
                {
                    AdhocTaskId = taskId,
                    UploadedDataId = copy.UploadedDataId,
                    ContentType = copy.ContentType,
                }.Create(db);
            }

            if (AfterWrite != null)
            {
                await AfterWrite(family);
            }

            return new Written(draft, areaCreated);
        });
    }
}
