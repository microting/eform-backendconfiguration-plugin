#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Linq;
using System.Threading.Tasks;
using System.Collections.Generic;
using Access;
using Infrastructure.Models.Adhoc;
using LegacyMigration;
using LiveSync;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <inheritdoc />
public sealed class AdhocAdminService(BackendConfigurationPnDbContext dbContext, IAdhocChangeSignal? signal = null)
    : IAdhocAdminService
{
    // These writes bypass the signalling decorators, so they bump UpdatedAt (delta sync) and hint the hub themselves.
    private async Task TouchAndSignalAsync(IReadOnlyCollection<int> ids)
    {
        if (ids.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        await dbContext.AdhocTasks
            .Where(t => ids.Contains(t.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UpdatedAt, now));
        if (signal != null)
        {
            signal.Changed(ids);
            await signal.FlushAsync();
        }
    }

    public async Task<AdhocDeadlineBackfillResult> BackfillDeadlinesAsync(bool dryRun)
    {
        var zone = await AdhocTimeZone.ResolveAsync(dbContext);
        var candidates = await dbContext.AdhocTasks
            .Where(t => t.Deadline != null && t.DeadlineDate == null)
            .Select(t => new { t.Id, Deadline = t.Deadline!.Value })
            .ToListAsync();

        var result = new AdhocDeadlineBackfillResult
        {
            DryRun = dryRun,
            Candidates = candidates.Count,
            MidnightTakenAsDate = candidates.Count(c => c.Deadline.TimeOfDay == TimeSpan.Zero),
        };
        result.InstantConverted = result.Candidates - result.MidnightTakenAsDate;
        if (dryRun)
        {
            return result;
        }

        // One UPDATE per distinct date; the DeadlineDate == null guard keeps a concurrent write's value.
        foreach (var byDate in candidates.GroupBy(c => AdhocDeadline.FromLegacy(c.Deadline, zone)))
        {
            var ids = byDate.Select(c => c.Id).ToList();
            DateOnly? date = byDate.Key;
            result.Written += await dbContext.AdhocTasks
                .Where(t => ids.Contains(t.Id) && t.DeadlineDate == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.DeadlineDate, date));
            await TouchAndSignalAsync(ids);
        }

        return result;
    }

    public async Task<AdhocStatusResyncResult> ResyncStatusAsync(bool dryRun)
    {
        var drifted = dbContext.AdhocTasks.Where(t => t.Status == AdhocTaskStatus.New && (t.Archived || t.Completed));
        var result = new AdhocStatusResyncResult
        {
            DryRun = dryRun,
            TasksToArchived = await drifted.CountAsync(t => t.Archived),
            TasksToDone = await drifted.CountAsync(t => !t.Archived),
            VersionRowsToFix = await dbContext.AdhocTaskVersions
                .CountAsync(v => v.Status == AdhocTaskStatus.New && (v.Archived || v.Completed)),
        };
        if (dryRun)
        {
            return result;
        }

        // Same WHERE as the UPDATE below, read first: the UPDATE flips the rows out of it.
        var ids = await drifted.Select(t => t.Id).ToListAsync();

        // Verbatim from WS-C (D5), on both tables.
        result.Written += await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE `AdhocTasks` SET `Status` = CASE WHEN `Archived` = 1 THEN 5 ELSE 4 END WHERE `Status` = 2 AND (`Archived` = 1 OR `Completed` = 1);");
        result.Written += await dbContext.Database.ExecuteSqlRawAsync(
            "UPDATE `AdhocTaskVersions` SET `Status` = CASE WHEN `Archived` = 1 THEN 5 ELSE 4 END WHERE `Status` = 2 AND (`Archived` = 1 OR `Completed` = 1);");
        await TouchAndSignalAsync(ids);
        return result;
    }

    public Task RequestLegacyMigrationAsync(bool dryRun) =>
        AdhocSettings.WriteLegacyMigrationRequestAsync(dbContext,
            dryRun ? AdhocSettings.LegacyMigrationDryRunRequest : AdhocSettings.LegacyMigrationRunRequest);

    public async Task<AdhocLegacyMigrationStatus> LegacyMigrationStatusAsync() => new()
    {
        Request = await AdhocSettings.ReadLegacyMigrationRequestAsync(dbContext),
        Report = AdhocLegacyMigrationReportJson.TryDeserialize(
            await AdhocSettings.ReadLegacyMigrationReportAsync(dbContext)),
        LegacyMigrated = await AdhocSettings.IsLegacyMigratedAsync(dbContext),
    };
}
