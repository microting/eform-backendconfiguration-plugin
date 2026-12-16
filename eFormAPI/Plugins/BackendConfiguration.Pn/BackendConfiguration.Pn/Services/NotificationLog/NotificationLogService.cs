using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Helpers;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using BackendConfiguration.Pn.Services.BackendConfigurationLocalizationService;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microting.eForm.Infrastructure.Constants;
using Microting.eFormApi.BasePn.Abstractions;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Sentry;

namespace BackendConfiguration.Pn.Services.NotificationLog;

/// <summary>
/// Phase 1 of the notification dashboard: reads the TaskNotifications outbox (task reminders; rows are kept 30 days)
/// and the eForm app's DeviceTokens, and lists the logged sends of the other visible kinds next to the reminders (see
/// NotificationLogService.Overview.cs). No schema of its own and no writes.
/// <para>
/// Two things never leave this class: the Firebase service-account key (only whether it is set) and a device's FCM
/// token (only whether it has one). Both are kept out of the SQL projections, not just out of the DTOs.
/// </para>
/// <para>
/// "Day" always means a day in the viewer's time zone (the request's IANA zone, Europe/Copenhagen when missing or
/// unknown): "today", the day series, the worker strips and the default period start. SQL groups by SendAtUtc truncated
/// to the UTC hour; the hours are re-bucketed into local days here with <see cref="TimeZoneInfo"/>, so the database
/// needs no time-zone tables. (A zone with a non-whole-hour offset can put a row within that offset of midnight on
/// the neighbouring day.)
/// </para>
/// <para>
/// "Accepted" means FCM took the message (SentAtUtc is set) - the outbox cannot know whether it reached the phone.
/// A Failed row that has SentAtUtc is a reminder that was sent and whose later withdraw failed: it counts as accepted,
/// not as failed.
/// </para>
/// </summary>
public partial class NotificationLogService(
    BackendConfigurationPnDbContext dbContext,
    IEFormCoreService coreHelper,
    IBackendConfigurationLocalizationService localizationService,
    TimeProvider timeProvider,
    ILogger<NotificationLogService> logger) : INotificationLogService
{
    internal const string DefaultTimeZone = "Europe/Copenhagen";

    /// <summary>Days in a worker's strip (variant B), today included.</summary>
    internal const int DeviceStripDays = 14;

    /// <summary>Default range of index/summary when no FromUtc is given: 14 days, today included.</summary>
    internal const int DefaultRangeDays = 14;

    /// <summary>Upper bound on the summary's day series, so an open range cannot ask for years of empty days.</summary>
    internal const int MaxSeriesDays = 62;

    internal const int MaxPageSize = 500;

    public async Task<OperationDataResult<NotificationLogListModel>> Index(NotificationLogRequestModel request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var zone = ResolveZone(request.TimeZone);
            var now = Now();
            var (reminders, dispatches) = Sources(request);
            if (reminders != null)
            {
                reminders = InRange(reminders, request, now, zone);
                if (request.States is { Count: > 0 })
                {
                    var states = request.States;
                    reminders = reminders.Where(n => states.Contains(n.State));
                }
            }

            if (dispatches != null)
            {
                dispatches = DispatchesInStates(DispatchesInRange(dispatches, request, now, zone), request.States);
            }

            var total = await CountAsync(reminders, _ => true, cancellationToken).ConfigureAwait(false)
                        + await CountAsync(dispatches, _ => true, cancellationToken).ConfigureAwait(false);
            var keys = await PageKeysAsync(reminders, dispatches, request, cancellationToken).ConfigureAwait(false);

            var reminderRows = await ReminderRowsAsync(keys.Where(k => !k.IsDispatch).Select(k => k.Id).ToList(),
                cancellationToken).ConfigureAwait(false);
            var (dispatchRows, registrars) = await DispatchRowsAsync(
                keys.Where(k => k.IsDispatch).Select(k => k.Id).ToList(), zone, cancellationToken).ConfigureAwait(false);
            var all = reminderRows.Concat(dispatchRows).ToList();

            var workerNames = await WorkerNamesAsync(
                    all.Select(r => r.SdkSiteId).Concat(registrars.Select(r => r.SiteId)), cancellationToken)
                .ConfigureAwait(false);
            var propertyNames = await PropertyNamesAsync(all.Select(r => r.PropertyId), cancellationToken)
                .ConfigureAwait(false);
            foreach (var row in all)
            {
                row.WorkerName = workerNames.GetValueOrDefault(row.SdkSiteId);
                row.PropertyName = propertyNames.GetValueOrDefault(row.PropertyId);
            }

            // As TailBiteSiteNames.DisplayNamesAsync: the site's name, "#id" when it is unknown.
            foreach (var (subject, siteId) in registrars)
            {
                subject.RegisteredByName = workerNames.GetValueOrDefault(siteId) ?? $"#{siteId}";
            }

            await AttachDispatchesAsync(reminderRows, cancellationToken).ConfigureAwait(false);

            var reminderById = reminderRows.ToDictionary(r => r.Id);
            var dispatchById = dispatchRows.ToDictionary(r => r.Id);
            var rows = keys.Select(k => k.IsDispatch ? dispatchById.GetValueOrDefault(k.Id) : reminderById.GetValueOrDefault(k.Id))
                // A row deleted between the two reads (the 30-day purge) is left out of the page.
                .Where(r => r != null)
                .ToList();

            return new OperationDataResult<NotificationLogListModel>(true,
                new NotificationLogListModel { Total = total, Rows = rows });
        }
        catch (Exception e)
        {
            return Failure<NotificationLogListModel>(e, nameof(Index));
        }
    }

    /// <summary>
    /// KPI tiles and the day series, over both sources of the table. Uses the request's site, property, type and search
    /// filters; the state filter is
    /// ignored (the rate needs every outcome), and the time range applies to the "in range" counts and the series
    /// only - "today", "last 7 days" and "pending now" are about now, whatever range the table shows.
    /// </summary>
    public async Task<OperationDataResult<NotificationLogSummaryModel>> Summary(NotificationLogRequestModel request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var zone = ResolveZone(request.TimeZone);
            var now = Now();
            var today = LocalDate(now, zone);
            var todayStart = LocalMidnightUtc(today, zone);
            var weekStart = now.AddDays(-7);
            var (reminders, dispatches) = Sources(request);

            // A logged send counts as sent when Firebase accepted any device, else as failed, at its dispatch time.
            var summary = new NotificationLogSummaryModel
            {
                SentToday = await CountAsync(reminders, n => n.SentAtUtc >= todayStart, cancellationToken)
                                .ConfigureAwait(false)
                            + await CountAsync(dispatches, d => d.SuccessCount > 0 && d.DispatchedAtUtc >= todayStart,
                                cancellationToken).ConfigureAwait(false),
                SentLast7Days = await CountAsync(reminders, n => n.SentAtUtc >= weekStart, cancellationToken)
                                    .ConfigureAwait(false)
                                + await CountAsync(dispatches,
                                    d => d.SuccessCount > 0 && d.DispatchedAtUtc >= weekStart, cancellationToken)
                                    .ConfigureAwait(false),
                FailedToday = await CountAsync(reminders, n => n.State == TaskNotificationState.Failed
                                                               && n.SentAtUtc == null
                                                               && n.UpdatedAtUtc >= todayStart, cancellationToken)
                                  .ConfigureAwait(false)
                              + await CountAsync(dispatches,
                                  d => d.SuccessCount <= 0 && d.DispatchedAtUtc >= todayStart, cancellationToken)
                                  .ConfigureAwait(false),
                PendingNow = await CountAsync(reminders, n => n.State == TaskNotificationState.Pending
                                                              || n.State == TaskNotificationState.Sending,
                        cancellationToken)
                    .ConfigureAwait(false)
            };

            var hours = reminders == null
                ? []
                : await HourBucketsAsync(InRange(reminders, request, now, zone), cancellationToken)
                    .ConfigureAwait(false);
            if (dispatches != null)
            {
                hours.AddRange(await DispatchHourBucketsAsync(DispatchesInRange(dispatches, request, now, zone),
                    cancellationToken).ConfigureAwait(false));
            }

            var buckets = hours.Select(h => h.ToDay(zone)).ToList();

            summary.AcceptedInRange = buckets.Where(b => b.Sent).Sum(b => b.Count);
            summary.FailedInRange = buckets.Where(IsFailed).Sum(b => b.Count);
            summary.ExpiredInRange = buckets.Where(IsExpired).Sum(b => b.Count);
            summary.DecidedInRange = summary.AcceptedInRange + summary.FailedInRange + summary.ExpiredInRange;
            summary.AcceptedRate = summary.DecidedInRange == 0
                ? null
                : (double)summary.AcceptedInRange / summary.DecidedInRange;

            var byDay = buckets.ToLookup(b => b.Day);
            var (firstDay, lastDay) = SeriesDays(request, today, now, zone);
            for (var day = firstDay; day <= lastDay; day = day.AddDays(1))
            {
                summary.Days.Add(DayCounts<NotificationLogDayModel>(day, byDay[day]));
            }

            return new OperationDataResult<NotificationLogSummaryModel>(true, summary);
        }
        catch (Exception e)
        {
            return Failure<NotificationLogSummaryModel>(e, nameof(Summary));
        }
    }

    public async Task<OperationDataResult<NotificationLogStatusModel>> Status(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var now = Now();
            const string key = PushNotificationService.PushNotificationService.ServiceAccountConfigurationKey;
            // Presence only: the value is compared in SQL and never selected, so the key cannot reach a log or a
            // response through this method.
            var configured = await dbContext.PluginConfigurationValues.AsNoTracking()
                .AnyAsync(x => x.Name == key && x.Value != null && x.Value.Trim() != "", cancellationToken)
                .ConfigureAwait(false);

            var overdue = await dbContext.TaskNotifications.AsNoTracking()
                .Where(n => n.State == TaskNotificationState.Pending && n.SendAtUtc < now)
                .GroupBy(_ => 1)
                .Select(g => new { Count = g.Count(), Oldest = g.Min(n => n.SendAtUtc) })
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

            return new OperationDataResult<NotificationLogStatusModel>(true, new NotificationLogStatusModel
            {
                FirebaseConfigured = configured,
                OverduePendingCount = overdue?.Count ?? 0,
                OldestOverdueSendAtUtc = overdue == null ? null : AsUtc(overdue.Oldest)
            });
        }
        catch (Exception e)
        {
            return Failure<NotificationLogStatusModel>(e, nameof(Status));
        }
    }

    /// <summary>
    /// Variant B: every worker who has an eForm app install or a task reminder in the last
    /// <see cref="DeviceStripDays"/> local days, with their installs and one strip cell per local day.
    /// </summary>
    public async Task<OperationDataResult<NotificationLogDevicesModel>> Devices(string timeZone,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var zone = ResolveZone(timeZone);
            var today = LocalDate(Now(), zone);
            var firstDay = today.AddDays(-(DeviceStripDays - 1));
            var fromUtc = LocalMidnightUtc(firstDay, zone);
            var toUtc = LocalMidnightUtc(today.AddDays(1), zone);

            // No FcmToken in the projection: only whether one is registered.
            var devices = await dbContext.DeviceTokens.AsNoTracking()
                .Where(d => d.WorkflowState != Constants.WorkflowStates.Removed && d.AppId == DeviceAppIds.Eform)
                .OrderByDescending(d => d.LastSeenAt)
                .Select(d => new
                {
                    d.SdkSiteId,
                    Device = new NotificationLogDeviceModel
                    {
                        Platform = d.Platform,
                        DeviceModel = d.DeviceModel,
                        OsVersion = d.OsVersion,
                        AppVersion = d.AppVersion,
                        LastSeenAt = d.LastSeenAt,
                        TaskReminders = d.TaskReminders,
                        AppBadge = d.AppBadge,
                        HasPushToken = d.FcmToken != null && d.FcmToken != ""
                    }
                })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var hours = await dbContext.TaskNotifications.AsNoTracking()
                .Where(n => n.SendAtUtc >= fromUtc && n.SendAtUtc < toUtc)
                .GroupBy(n => new
                {
                    n.SdkSiteId, n.SendAtUtc.Date, n.SendAtUtc.Hour, n.State, Sent = n.SentAtUtc != null
                })
                .Select(g => new
                {
                    g.Key.SdkSiteId, g.Key.Date, g.Key.Hour, g.Key.State, g.Key.Sent, Count = g.Count()
                })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var buckets = hours
                .Select(h => (h.SdkSiteId, Bucket: new HourBucket(h.Date, h.Hour, h.State, h.Sent, h.Count).ToDay(zone)))
                .ToList();

            var siteIds = devices.Select(d => d.SdkSiteId).Concat(buckets.Select(b => b.SdkSiteId)).Distinct()
                .ToList();
            var names = await WorkerNamesAsync(siteIds, cancellationToken).ConfigureAwait(false);
            var devicesBySite = devices.ToLookup(d => d.SdkSiteId, d => d.Device);
            var bucketsBySite = buckets.ToLookup(b => b.SdkSiteId, b => b.Bucket);

            var workers = siteIds.Select(siteId =>
            {
                var worker = new NotificationLogWorkerModel
                {
                    SdkSiteId = siteId,
                    WorkerName = names.GetValueOrDefault(siteId),
                    Devices = devicesBySite[siteId].ToList()
                };
                worker.Devices.ForEach(d => d.LastSeenAt = AsUtc(d.LastSeenAt));
                var byDay = bucketsBySite[siteId].ToLookup(b => b.Day);
                for (var day = firstDay; day <= today; day = day.AddDays(1))
                {
                    var cell = DayCounts<NotificationLogWorkerDayModel>(day, byDay[day]);
                    cell.Pending = byDay[day].Where(b => b.State is TaskNotificationState.Pending
                        or TaskNotificationState.Sending).Sum(b => b.Count);
                    worker.Days.Add(cell);
                }

                return worker;
            });

            return new OperationDataResult<NotificationLogDevicesModel>(true, new NotificationLogDevicesModel
            {
                Workers = workers
                    .OrderBy(w => w.WorkerName ?? "", StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(w => w.SdkSiteId)
                    .ToList()
            });
        }
        catch (Exception e)
        {
            return Failure<NotificationLogDevicesModel>(e, nameof(Devices));
        }
    }

    /// <summary>
    /// The workers and properties that occur in the retained reminders and the listed sends of the last
    /// <see cref="OverviewOptionDays"/> days, for the filter dropdowns.
    /// </summary>
    public async Task<OperationDataResult<NotificationLogFilterOptionsModel>> FilterOptions(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var since = Now().AddDays(-OverviewOptionDays);
            var kinds = NotificationLogOverviewKinds.Dispatched.ToList();
            var sends = dbContext.NotificationDispatches.AsNoTracking()
                .Where(d => d.DispatchedAtUtc >= since && kinds.Contains(d.Kind));
            var siteIds = (await dbContext.TaskNotifications.AsNoTracking().Select(n => n.SdkSiteId).Distinct()
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Union(await sends.Select(d => d.SdkSiteId).Distinct()
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToList();
            var propertyIds = (await dbContext.TaskNotifications.AsNoTracking().Select(n => n.PropertyId).Distinct()
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .Union(await sends.Where(d => d.PropertyId != null).Select(d => d.PropertyId!.Value).Distinct()
                    .ToListAsync(cancellationToken).ConfigureAwait(false))
                .ToList();
            var workerNames = await WorkerNamesAsync(siteIds, cancellationToken).ConfigureAwait(false);
            var propertyNames = await PropertyNamesAsync(propertyIds, cancellationToken).ConfigureAwait(false);

            return new OperationDataResult<NotificationLogFilterOptionsModel>(true,
                new NotificationLogFilterOptionsModel
                {
                    Workers = Options(siteIds, workerNames),
                    Properties = Options(propertyIds, propertyNames)
                });
        }
        catch (Exception e)
        {
            return Failure<NotificationLogFilterOptionsModel>(e, nameof(FilterOptions));
        }
    }

    /// <summary>A count of rows in one UTC hour, as SQL groups them.</summary>
    private sealed record HourBucket(DateTime DateUtc, int Hour, TaskNotificationState State, bool Sent, int Count)
    {
        public DayBucket ToDay(TimeZoneInfo zone) =>
            new(LocalDate(AsUtc(DateUtc.Date.AddHours(Hour)), zone), State, Sent, Count);
    }

    /// <summary>A count of rows on one local day.</summary>
    private sealed record DayBucket(DateOnly Day, TaskNotificationState State, bool Sent, int Count);

    private static async Task<List<HourBucket>> HourBucketsAsync(IQueryable<TaskNotification> query,
        CancellationToken cancellationToken)
    {
        var hours = await query
            .GroupBy(n => new { n.SendAtUtc.Date, n.SendAtUtc.Hour, n.State, Sent = n.SentAtUtc != null })
            .Select(g => new { g.Key.Date, g.Key.Hour, g.Key.State, g.Key.Sent, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return hours.Select(h => new HourBucket(h.Date, h.Hour, h.State, h.Sent, h.Count)).ToList();
    }

    /// <summary>Failed without ever being sent (a Failed row with SentAtUtc is a failed withdraw).</summary>
    private static bool IsFailed(DayBucket b) => b.State == TaskNotificationState.Failed && !b.Sent;

    private static bool IsExpired(DayBucket b) => b.State == TaskNotificationState.Expired;

    /// <summary>The accepted / failed / expired counts of one local day.</summary>
    private static T DayCounts<T>(DateOnly day, IEnumerable<DayBucket> ofDay) where T : NotificationLogDayModel, new()
    {
        var list = ofDay.ToList();
        return new T
        {
            Day = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Sent = list.Where(b => b.Sent).Sum(b => b.Count),
            Failed = list.Where(IsFailed).Sum(b => b.Count),
            Expired = list.Where(IsExpired).Sum(b => b.Count)
        };
    }

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;

    /// <summary>The request's IANA zone; Europe/Copenhagen when it is missing or this host does not know it.</summary>
    internal static TimeZoneInfo ResolveZone(string timeZone)
    {
        if (!string.IsNullOrWhiteSpace(timeZone))
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(timeZone.Trim());
            }
            catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException)
            {
                // Fall through to the default: an unknown zone is a client quirk, not an error.
            }
        }

        return TimeZoneInfo.FindSystemTimeZoneById(DefaultTimeZone);
    }

    private static DateOnly LocalDate(DateTime utc, TimeZoneInfo zone) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(AsUtc(utc), zone));

    /// <summary>The UTC instant the local day starts (the first valid local time, if a DST gap swallows midnight).</summary>
    private static DateTime LocalMidnightUtc(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(30);
        }

        return TimeZoneInfo.ConvertTimeToUtc(local, zone);
    }

    /// <summary>The site, property and title filters - everything but the time range and the states.</summary>
    private IQueryable<TaskNotification> Filtered(NotificationLogRequestModel request)
    {
        var query = dbContext.TaskNotifications.AsNoTracking();
        if (request.SdkSiteIds is { Count: > 0 })
        {
            var siteIds = request.SdkSiteIds;
            query = query.Where(n => siteIds.Contains(n.SdkSiteId));
        }

        if (request.PropertyIds is { Count: > 0 })
        {
            var propertyIds = request.PropertyIds;
            query = query.Where(n => propertyIds.Contains(n.PropertyId));
        }

        if (!string.IsNullOrWhiteSpace(request.SearchText))
        {
            var text = request.SearchText.Trim();
            query = query.Where(n => n.Title.Contains(text));
        }

        return query;
    }

    private static IQueryable<TaskNotification> InRange(IQueryable<TaskNotification> query,
        NotificationLogRequestModel request, DateTime now, TimeZoneInfo zone)
    {
        var from = RangeStart(request, now, zone);
        query = query.Where(n => n.SendAtUtc >= from);
        if (request.ToUtc is { } toUtc)
        {
            var to = ToUtc(toUtc);
            query = query.Where(n => n.SendAtUtc < to);
        }

        return query;
    }

    private static DateTime RangeStart(NotificationLogRequestModel request, DateTime now, TimeZoneInfo zone) =>
        RangeStart(request.FromUtc, now, zone);

    private static DateTime RangeStart(DateTime? fromUtc, DateTime now, TimeZoneInfo zone) =>
        fromUtc is { } from
            ? ToUtc(from)
            : LocalMidnightUtc(LocalDate(now, zone).AddDays(-(DefaultRangeDays - 1)), zone);

    /// <summary>
    /// The local days of the series: the range's first day to its last (today when the range is open), at most
    /// <see cref="MaxSeriesDays"/> days ending at the last one.
    /// </summary>
    private static (DateOnly First, DateOnly Last) SeriesDays(NotificationLogRequestModel request, DateOnly today,
        DateTime now, TimeZoneInfo zone) =>
        SeriesDays(RangeStart(request, now, zone), request.ToUtc, today, zone, MaxSeriesDays);

    /// <summary>The local days from <paramref name="fromUtc"/> to <paramref name="toUtc"/> (exclusive; today when
    /// open), at most <paramref name="maxDays"/> days ending at the last one.</summary>
    private static (DateOnly First, DateOnly Last) SeriesDays(DateTime fromUtc, DateTime? toUtc, DateOnly today,
        TimeZoneInfo zone, int maxDays)
    {
        var first = LocalDate(fromUtc, zone);
        var last = toUtc is { } to ? LocalDate(ToUtc(to).AddTicks(-1), zone) : today;
        if (last < first)
        {
            last = first;
        }

        if (last.DayNumber - first.DayNumber >= maxDays)
        {
            first = last.AddDays(-(maxDays - 1));
        }

        return (first, last);
    }

    /// <summary>Sorts by <paramref name="key"/>, then by <paramref name="id"/>, so paging stays stable when many rows
    /// share a value.</summary>
    private static IQueryable<T> OrderWithId<T, TKey>(IQueryable<T> query, Expression<Func<T, TKey>> key,
        Expression<Func<T, long>> id, bool desc) =>
        desc
            ? query.OrderByDescending(key).ThenByDescending(id)
            : query.OrderBy(key).ThenBy(id);

    private async Task<Dictionary<int, string>> WorkerNamesAsync(IEnumerable<int> siteIds,
        CancellationToken cancellationToken)
    {
        var ids = siteIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var sdkDbContext = (await coreHelper.GetCore().ConfigureAwait(false)).DbContextHelper.GetDbContext();
        // Removed sites too: the log outlives a worker, and their name is still the useful label.
        return await sdkDbContext.Sites.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Name, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Dictionary<int, string>> PropertyNamesAsync(IEnumerable<int> propertyIds,
        CancellationToken cancellationToken)
    {
        var ids = propertyIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        return await dbContext.Properties.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.Name, cancellationToken).ConfigureAwait(false);
    }

    private static List<CommonDictionaryModel> Options(IEnumerable<int> ids, Dictionary<int, string> names) =>
        ids.Select(id => new CommonDictionaryModel { Id = id, Name = names.GetValueOrDefault(id) ?? $"#{id}" })
            .OrderBy(o => o.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>A request time as UTC: a Z or offset is honoured, a time without a zone is taken as UTC.</summary>
    private static DateTime ToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Local => value.ToUniversalTime(),
        DateTimeKind.Utc => value,
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static DateTime? AsUtc(DateTime? value) => value is { } v ? AsUtc(v) : null;

    private OperationDataResult<T> Failure<T>(Exception e, string operation)
    {
        SentrySdk.CaptureException(e);
        logger.LogError(e, "NotificationLog: {Operation} failed", operation);
        return new OperationDataResult<T>(false,
            $"{localizationService.GetString("ErrorWhileReadingNotificationLog")}: {e.Message}");
    }
}
