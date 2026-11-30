#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.Calendar;
using BackendConfiguration.Pn.Services.GrpcServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;
using SdkConstants = Microting.eForm.Infrastructure.Constants.Constants;

namespace BackendConfiguration.Pn.Services.TaskReminders;

/// <summary>Wire names of the app-icon badge shared with clients (docs/task-reminders-contract.md).</summary>
public static class TaskBadgeContract
{
    /// <summary>
    /// Listed by <c>GetServerInfo</c>: the server accepts <c>RegisterPushTokenRequest.app_badge</c>,
    /// counts each opted-in worker's open tasks, and task reminders to an opted-in install carry
    /// that count as the app-icon badge.
    /// </summary>
    public const string Capability = "task_badge";
}

/// <summary>
/// The app-icon badge count of one worker on one property, from the same two lists the app shows
/// (its <c>TaskListModel</c>): open rows of the task tracker that are expired (overdue), plus open
/// rows of the worker's list of today (<see cref="EventsGrpcService.IsOnWorkerList"/>), each
/// (id, date) once. Upcoming days are not counted.
/// </summary>
public static class TaskBadgeCount
{
    /// <param name="trackerRows">The worker's <c>GetTaskTrackerList</c> rows of the property.</param>
    /// <param name="dayRows">The worker's <c>GetTasksForWeek(WorkerTaskListRequest(today))</c> rows.</param>
    /// <param name="todayKey">Today as yyyy-MM-dd.</param>
    public static int Count(IEnumerable<CalendarTaskResponseModel> trackerRows,
        IEnumerable<CalendarTaskResponseModel> dayRows, string todayKey)
    {
        var overdue = trackerRows.Where(t => t.TaskIsExpired && !t.Completed);
        var today = dayRows.Where(t => EventsGrpcService.IsOnWorkerList(t) && t.TaskDate == todayKey && !t.Completed);
        return overdue.Concat(today).Select(t => (t.Id, t.TaskDate)).Distinct().Count();
    }
}

/// <summary>
/// The planner's app-icon badge bookkeeping (in memory, per process): each badge worker's count on
/// each property as last read successfully, and the per-worker total written to
/// <c>WorkerTaskBadgeCounts</c>. A total is written only when every property the worker is on now
/// has a count read for its current local day within <see cref="PartMaxAge"/>.
/// </summary>
internal sealed class TaskBadgeTally(TimeProvider timeProvider, ILogger logger)
{
    /// <summary>How long a property's count may be summed (a property is re-read at least every 15 minutes).</summary>
    internal static readonly TimeSpan PartMaxAge = TimeSpan.FromMinutes(30);

    private static readonly TimeSpan WarningRepeat = TimeSpan.FromHours(1);

    private sealed record Part(int Count, string DayKey, DateTime ReadAtUtc);

    private readonly ConcurrentDictionary<(int Site, int PropertyId), Part> _parts = new();
    private readonly ConcurrentDictionary<int, DateTimeOffset> _warnings = new();

    /// <summary>The worker's count on the property is unknown until recorded again.</summary>
    public void Invalidate(int site, int propertyId) => _parts.TryRemove((site, propertyId), out _);

    public void Record(int site, int propertyId, int count, string dayKey) =>
        _parts[(site, propertyId)] = new Part(count, dayKey, timeProvider.GetUtcNow().UtcDateTime);

    /// <summary>Forgets the property's counts of workers not in <paramref name="keep"/>; returns those workers.</summary>
    public HashSet<int> DropAllBut(int propertyId, IReadOnlySet<int> keep)
    {
        var dropped = new HashSet<int>();
        foreach (var key in _parts.Keys.Where(k => k.PropertyId == propertyId && !keep.Contains(k.Site)))
        {
            if (_parts.TryRemove(key, out _)) dropped.Add(key.Site);
        }

        return dropped;
    }

    /// <summary>
    /// Writes the total of each of <paramref name="candidates"/> that has a badge install: the sum of
    /// their counts on every property they are on now (a live link to a live property), when all of
    /// them are known; a worker on no property gets 0. Otherwise nothing is written for that worker:
    /// the stored count stays, and the push sender stops using it once it is old. Throws on a
    /// database failure.
    /// </summary>
    public async Task SettleAsync(BackendConfigurationPnDbContext db, IReadOnlyCollection<int> candidates,
        CancellationToken cancellationToken)
    {
        if (candidates.Count == 0) return;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var workers = await TaskReminderPlanner.LiveTokens(db).Where(t => t.AppBadge && candidates.Contains(t.SdkSiteId))
            .Select(t => t.SdkSiteId).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (workers.Count == 0) return;
        var links = await db.PropertyWorkers.AsNoTracking()
            .Where(pw => workers.Contains(pw.WorkerId) && pw.WorkflowState != SdkConstants.WorkflowStates.Removed)
            .Join(db.Properties.AsNoTracking().Where(p => p.WorkflowState != SdkConstants.WorkflowStates.Removed),
                pw => pw.PropertyId, p => p.Id, (pw, p) => new { pw.WorkerId, PropertyId = p.Id, p.TimeZone })
            .Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var worker in workers)
        {
            var total = 0;
            var complete = true;
            foreach (var link in links.Where(l => l.WorkerId == worker).DistinctBy(l => l.PropertyId))
            {
                var dayKey = TaskReminderPlanner.DayKeyOf(
                    TaskReminderTime.LocalToday(now, PropertyTimeZones.Resolve(link.TimeZone)));
                if (!_parts.TryGetValue((worker, link.PropertyId), out var part) || part.DayKey != dayKey
                    || now - part.ReadAtUtc > PartMaxAge)
                {
                    complete = false;
                    break;
                }

                total += part.Count;
            }

            if (complete) await UpsertAsync(db, worker, total, now, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>At most one Warning per property per hour (ids only), then Debug.</summary>
    public void WarnOncePerHour(int propertyId, Exception? e)
    {
        var now = timeProvider.GetUtcNow();
        if (_warnings.TryGetValue(propertyId, out var last) && now - last < WarningRepeat)
        {
            logger.LogDebug(e, "Task badge: property {PropertyId} could not be counted again", propertyId);
            return;
        }

        _warnings[propertyId] = now;
        logger.LogWarning(e, "Task badge: property {PropertyId} could not be counted; its next plan retries it", propertyId);
    }

    /// <summary>One row per worker, inserted or updated in place (never deleted); atomic for concurrent writers.</summary>
    private static async Task UpsertAsync(BackendConfigurationPnDbContext db, int sdkSiteId, int count,
        DateTime nowUtc, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO WorkerTaskBadgeCounts (SdkSiteId, OpenTaskCount, ComputedAtUtc, CreatedAtUtc, UpdatedAtUtc)
            VALUES ({sdkSiteId}, {count}, {nowUtc}, {nowUtc}, {nowUtc})
            ON DUPLICATE KEY UPDATE OpenTaskCount = VALUES(OpenTaskCount), ComputedAtUtc = VALUES(ComputedAtUtc),
                UpdatedAtUtc = VALUES(UpdatedAtUtc)
            """, cancellationToken).ConfigureAwait(false);
    }
}
