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

    /// <summary>Test seam: runs after a family was read and before its transaction (attempt is 1-based).</summary>
    public Func<LegacyFamily, int, Task>? BeforeWrite { get; set; }

    /// <summary>Test seam: runs inside the transaction after the family's rows were written, before the commit.</summary>
    public Func<LegacyFamily, Task>? AfterWrite { get; set; }

    private bool _photosReachable = true;

    private sealed class FamilyChangedException : Exception;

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
            var knownAreas = (await db.AdhocAreas.AsNoTracking()
                    .Where(a => a.WorkflowState != Constants.WorkflowStates.Removed)
                    .Select(a => new { a.PropertyId, a.Name })
                    .ToListAsync(ct))
                .Select(a => (a.PropertyId, a.Name))
                .ToHashSet();

            foreach (var family in families)
            {
                ct.ThrowIfCancellationRequested();
                if (family.HadDuplicateLeading)
                {
                    report.DuplicateLeadingLegacyIds.Add(family.Leading.Id);
                }

                if (existing.Contains(family.GroupId.ToString()))
                {
                    report.SkippedExisting++;
                    continue;
                }

                if (dryRun)
                {
                    var draft = LegacyTaskMapper.Map(family, lookups);
                    report.Migrated++;
                    CountDraft(report, draft);
                    if (draft.AreaName != null && knownAreas.Add((draft.Task.PropertyId, draft.AreaName)))
                    {
                        report.AreasCreated++;
                    }

                    continue;
                }

                await MigrateFamilyAsync(family, lookups, report, ct);
            }

            report.State = AdhocLegacyMigrationState.Done;
        }
        catch (OperationCanceledException)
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

    private async Task MigrateFamilyAsync(LegacyFamily first, LegacyLookups lookups, AdhocLegacyMigrationReport report,
        CancellationToken ct)
    {
        var family = first;
        var copies = new Dictionary<int, CopiedPhoto>();
        var failedPhotos = new HashSet<int>();
        var skippedPhotos = new HashSet<int>();

        try
        {
            for (var attempt = 1; ; attempt++)
            {
                // Photos first: an orphan copy after a crash is harmless, a half-written family is not.
                foreach (var legacyId in family.UploadedDataIds
                             .Where(id => !copies.ContainsKey(id) && !failedPhotos.Contains(id)))
                {
                    if (!_photosReachable)
                    {
                        skippedPhotos.Add(legacyId);
                        failedPhotos.Add(legacyId);
                        continue;
                    }

                    var result = await _copier.CopyAsync(legacyId, ct);
                    if (result.Photo != null)
                    {
                        copies[legacyId] = result.Photo;
                    }
                    else
                    {
                        failedPhotos.Add(legacyId);
                    }
                }

                if (BeforeWrite != null)
                {
                    await BeforeWrite(family, attempt);
                }

                try
                {
                    var created = await WriteFamilyAsync(family, lookups, copies);
                    ApplyCommitted(report, created, copies, failedPhotos, skippedPhotos, family);
                    return;
                }
                catch (FamilyChangedException) when (attempt < MaxAttempts)
                {
                    db.ChangeTracker.Clear();
                    var fresh = (await _reader.ReadInScopeAsync(_clock.GetUtcNow().UtcDateTime, ct))
                        .FirstOrDefault(f => f.GroupId == first.GroupId);
                    if (fresh == null)
                    {
                        // the family left the scope while we looked at it
                        return;
                    }

                    family = fresh;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            db.ChangeTracker.Clear();
            report.Failed++;
            report.FailedFamilyLegacyIds.Add(first.Leading.Id);
            var failedList = failedPhotos.Where(id => !skippedPhotos.Contains(id)).ToList();
            report.PhotosFailed += failedList.Count;
            report.FailedPhotoLegacyIds.AddRange(failedList);
        }
    }

    private static void ApplyCommitted(AdhocLegacyMigrationReport report, (AdhocTaskDraft Draft, bool AreaCreated) created,
        Dictionary<int, CopiedPhoto> copies, HashSet<int> failedPhotos, HashSet<int> skippedPhotos,
        LegacyFamily family)
    {
        report.Migrated++;
        CountDraft(report, created.Draft);
        if (created.AreaCreated)
        {
            report.AreasCreated++;
        }

        var used = family.UploadedDataIds.Where(copies.ContainsKey).Count();
        report.PhotosCopied += used;
        report.PhotosSkippedNoS3 += family.UploadedDataIds.Count(skippedPhotos.Contains);
        var failed = family.UploadedDataIds.Where(id => failedPhotos.Contains(id) && !skippedPhotos.Contains(id)).ToList();
        report.PhotosFailed += failed.Count;
        report.FailedPhotoLegacyIds.AddRange(failed);
    }

    private async Task<(AdhocTaskDraft Draft, bool AreaCreated)> WriteFamilyAsync(LegacyFamily family,
        LegacyLookups lookups, Dictionary<int, CopiedPhoto> copies)
    {
        // Cancellation is honoured between families, never inside a family's transaction.
        return await AdhocWrite.InTransactionAsync(db, async () =>
        {
            // The draft is built inside the unit of work: a re-run of it gets fresh, unsaved entities.
            var draft = LegacyTaskMapper.Map(family, lookups);

            // C-10: has a device answer or a web edit touched the family since it was read?
            var current = await db.WorkorderCases.AsNoTracking().Where(x => x.Id == family.Leading.Id)
                .Select(x => x.UpdatedAt).FirstAsync();
            var newerChild = await db.WorkorderCases.AsNoTracking()
                .AnyAsync(x => x.ParentWorkorderCaseId == family.Leading.Id, default);
            if (current != family.Leading.UpdatedAt || newerChild)
            {
                throw new FamilyChangedException();
            }

            var areaCreated = false;
            if (draft.AreaName != null)
            {
                var area = await db.AdhocAreas.FirstOrDefaultAsync(a =>
                    a.PropertyId == draft.Task.PropertyId && a.Name == draft.AreaName &&
                    a.WorkflowState != Constants.WorkflowStates.Removed, default);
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

            return (draft, areaCreated);
        });
    }
}
