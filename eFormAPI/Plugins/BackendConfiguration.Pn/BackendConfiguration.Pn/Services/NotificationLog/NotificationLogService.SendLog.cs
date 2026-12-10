using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using Microsoft.EntityFrameworkCore;
using Microting.eFormApi.BasePn.Infrastructure.Models.API;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;

namespace BackendConfiguration.Pn.Services.NotificationLog;

/// <summary>
/// Phase 2 of the notification dashboard: the send log (NotificationDispatches with their device failures, and the
/// per-day SilentPushDailyCounts), written by every FCM sender and kept a year. Read-only, like phase 1.
/// <para>
/// The log stores counters and error codes, never a title, body or token: a row's title is read from its
/// TaskNotifications row by a left join while that row still exists (30 days). "Accepted" means Firebase took the
/// message, never that it reached the phone.
/// </para>
/// </summary>
public partial class NotificationLogService
{
    /// <summary>The send log is kept a year; a period never reaches further back than this.</summary>
    internal const int MaxSendLogDays = 366;

    public async Task<OperationDataResult<NotificationSendLogListModel>> SendLog(
        NotificationSendLogRequestModel request, CancellationToken cancellationToken = default)
    {
        try
        {
            var query = DispatchesFiltered(request, Now(), ResolveZone(request.TimeZone));
            var total = await query.CountAsync(cancellationToken).ConfigureAwait(false);

            // Left join: a dispatch keeps its row after the reminder it sent is purged; its title is then null.
            var joined =
                from d in query
                join n in dbContext.TaskNotifications.AsNoTracking() on d.TaskNotificationId equals (long?)n.Id
                    into reminders
                from n in reminders.DefaultIfEmpty()
                select new { Dispatch = d, Title = n == null ? null : n.Title };

            var page = await OrderWithId(joined, x => x.Dispatch.DispatchedAtUtc, x => x.Dispatch.Id,
                    request.IsSortDsc)
                .Skip(Math.Max(0, request.Offset))
                .Take(Math.Clamp(request.PageSize, 1, MaxPageSize))
                .Select(x => new NotificationSendLogRowModel
                {
                    Id = x.Dispatch.Id,
                    DispatchedAtUtc = x.Dispatch.DispatchedAtUtc,
                    Kind = x.Dispatch.Kind,
                    AppId = x.Dispatch.AppId,
                    SdkSiteId = x.Dispatch.SdkSiteId,
                    PropertyId = x.Dispatch.PropertyId,
                    PlannedStartUtc = x.Dispatch.PlannedStartUtc,
                    TaskNotificationId = x.Dispatch.TaskNotificationId,
                    Title = x.Title,
                    DeviceCount = x.Dispatch.DeviceCount,
                    SuccessCount = x.Dispatch.SuccessCount,
                    FailureCount = x.Dispatch.FailureCount,
                    PrunedCount = x.Dispatch.PrunedCount,
                    ErrorCode = x.Dispatch.ErrorCode
                })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var workerNames = await WorkerNamesAsync(page.Select(r => r.SdkSiteId), cancellationToken)
                .ConfigureAwait(false);
            var propertyNames = await PropertyNamesAsync(
                page.Where(r => r.PropertyId != null).Select(r => r.PropertyId!.Value), cancellationToken)
                .ConfigureAwait(false);
            foreach (var row in page)
            {
                row.WorkerName = workerNames.GetValueOrDefault(row.SdkSiteId);
                row.PropertyName = row.PropertyId is { } propertyId ? propertyNames.GetValueOrDefault(propertyId) : null;
                row.DispatchedAtUtc = AsUtc(row.DispatchedAtUtc);
                row.PlannedStartUtc = AsUtc(row.PlannedStartUtc);
                row.Outcome = OutcomeOf(row.DeviceCount, row.SuccessCount);
            }

            return new OperationDataResult<NotificationSendLogListModel>(true,
                new NotificationSendLogListModel { Total = total, Rows = page });
        }
        catch (Exception e)
        {
            return Failure<NotificationSendLogListModel>(e, nameof(SendLog));
        }
    }

    /// <summary>One send's failed and pruned devices (snapshots, never the token). The counts are on the send's row.</summary>
    public async Task<OperationDataResult<NotificationSendLogDetailModel>> SendLogDetail(long id,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var failureCount = await dbContext.NotificationDispatches.AsNoTracking()
                .Where(d => d.Id == id)
                .Select(d => (int?)d.FailureCount)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (failureCount == null)
            {
                return new OperationDataResult<NotificationSendLogDetailModel>(false,
                    localizationService.GetString("NotificationDispatchNotFound"));
            }

            var detail = new NotificationSendLogDetailModel
            {
                Failures = await dbContext.NotificationDispatchDeviceFailures.AsNoTracking()
                    .Where(f => f.NotificationDispatchId == id)
                    .OrderBy(f => f.Id)
                    .Select(f => new NotificationSendLogFailureModel
                    {
                        DeviceTokenId = f.DeviceTokenId,
                        Platform = f.Platform,
                        AppVersion = f.AppVersion,
                        DeviceModel = f.DeviceModel,
                        OsVersion = f.OsVersion,
                        ErrorCode = f.ErrorCode,
                        Pruned = f.Pruned
                    })
                    .ToListAsync(cancellationToken).ConfigureAwait(false)
            };
            // A device row that is only a prune (no Firebase failure first) is not one of the FailureCount.
            var answered = detail.Failures.Count(f => !(f.Pruned && f.ErrorCode == PrunedOnlyErrorCode));
            detail.UnansweredCount = Math.Max(0, failureCount.Value - answered);

            return new OperationDataResult<NotificationSendLogDetailModel>(true, detail);
        }
        catch (Exception e)
        {
            return Failure<NotificationSendLogDetailModel>(e, nameof(SendLogDetail));
        }
    }

    /// <summary>
    /// Silent calendar pushes per day over the request's period, for the worker filter. Kind, outcome and paging do
    /// not apply. The counts are kept per UTC day, so a day of the series is the UTC day with the same date.
    /// </summary>
    public async Task<OperationDataResult<NotificationSilentSummaryModel>> SilentSummary(
        NotificationSendLogRequestModel request, CancellationToken cancellationToken = default)
    {
        try
        {
            var zone = ResolveZone(request.TimeZone);
            var now = Now();
            var (first, last) = SeriesDays(SendLogRangeStart(request, now, zone), request.ToUtc, LocalDate(now, zone),
                zone, MaxSendLogDays);

            var query = dbContext.SilentPushDailyCounts.AsNoTracking()
                .Where(c => c.DayUtc >= first && c.DayUtc <= last);
            if (request.SdkSiteIds is { Count: > 0 })
            {
                var siteIds = request.SdkSiteIds;
                query = query.Where(c => siteIds.Contains(c.SdkSiteId));
            }

            var days = await query
                .GroupBy(c => c.DayUtc)
                .Select(g => new
                {
                    Day = g.Key,
                    Dispatches = g.Sum(c => c.DispatchCount),
                    Devices = g.Sum(c => c.DeviceCount),
                    Accepted = g.Sum(c => c.SuccessCount),
                    Failed = g.Sum(c => c.FailureCount),
                    Pruned = g.Sum(c => c.PrunedCount)
                })
                .ToListAsync(cancellationToken).ConfigureAwait(false);

            var summary = new NotificationSilentSummaryModel
            {
                Dispatches = days.Sum(d => d.Dispatches),
                Devices = days.Sum(d => d.Devices),
                Accepted = days.Sum(d => d.Accepted),
                Failed = days.Sum(d => d.Failed),
                Pruned = days.Sum(d => d.Pruned)
            };
            var byDay = days.ToDictionary(d => d.Day);
            for (var day = first; day <= last; day = day.AddDays(1))
            {
                var counts = byDay.GetValueOrDefault(day);
                summary.Days.Add(new NotificationSilentDayModel
                {
                    Day = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    Dispatches = counts?.Dispatches ?? 0,
                    Accepted = counts?.Accepted ?? 0,
                    Failed = counts?.Failed ?? 0
                });
            }

            return new OperationDataResult<NotificationSilentSummaryModel>(true, summary);
        }
        catch (Exception e)
        {
            return Failure<NotificationSilentSummaryModel>(e, nameof(SilentSummary));
        }
    }

    /// <summary>The workers that occur in the send log (last <see cref="MaxSendLogDays"/> days), for its filter.</summary>
    public async Task<OperationDataResult<NotificationLogFilterOptionsModel>> SendLogFilterOptions(
        CancellationToken cancellationToken = default)
    {
        try
        {
            var since = Now().AddDays(-MaxSendLogDays);
            var sinceDay = DateOnly.FromDateTime(since);
            var siteIds = await dbContext.NotificationDispatches.AsNoTracking()
                .Where(d => d.DispatchedAtUtc >= since)
                .Select(d => d.SdkSiteId)
                .Union(dbContext.SilentPushDailyCounts.AsNoTracking()
                    .Where(c => c.DayUtc >= sinceDay)
                    .Select(c => c.SdkSiteId))
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            var names = await WorkerNamesAsync(siteIds, cancellationToken).ConfigureAwait(false);

            return new OperationDataResult<NotificationLogFilterOptionsModel>(true,
                new NotificationLogFilterOptionsModel { Workers = Options(siteIds.Distinct(), names) });
        }
        catch (Exception e)
        {
            return Failure<NotificationLogFilterOptionsModel>(e, nameof(SendLogFilterOptions));
        }
    }

    /// <summary>The code NotificationDispatchBuilder stores for a device that was pruned without failing first.</summary>
    private const string PrunedOnlyErrorCode = "pruned";

    /// <summary>Accepted by every device, by some, by none, or no device to send to. Pruned devices are failures.</summary>
    internal static NotificationDispatchOutcome OutcomeOf(int deviceCount, int successCount) =>
        (deviceCount, successCount) switch
        {
            ( <= 0, _) => NotificationDispatchOutcome.NoDevices,
            var (devices, accepted) when accepted >= devices => NotificationDispatchOutcome.AllAccepted,
            (_, <= 0) => NotificationDispatchOutcome.AllFailed,
            _ => NotificationDispatchOutcome.Partial
        };

    /// <summary>The period start, never more than <see cref="MaxSendLogDays"/> before now.</summary>
    private static DateTime SendLogRangeStart(NotificationSendLogRequestModel request, DateTime now,
        TimeZoneInfo zone)
    {
        var from = RangeStart(request.FromUtc, now, zone);
        var floor = now.AddDays(-MaxSendLogDays);
        return from < floor ? floor : from;
    }

    /// <summary>Every filter of the send log: period (capped), worker, kind and outcome.</summary>
    private IQueryable<NotificationDispatch> DispatchesFiltered(NotificationSendLogRequestModel request,
        DateTime now, TimeZoneInfo zone)
    {
        var from = SendLogRangeStart(request, now, zone);
        var query = dbContext.NotificationDispatches.AsNoTracking().Where(d => d.DispatchedAtUtc >= from);
        if (request.ToUtc is { } toUtc)
        {
            var to = ToUtc(toUtc);
            query = query.Where(d => d.DispatchedAtUtc < to);
        }

        if (request.SdkSiteIds is { Count: > 0 })
        {
            var siteIds = request.SdkSiteIds;
            query = query.Where(d => siteIds.Contains(d.SdkSiteId));
        }

        if (request.Kinds is { Count: > 0 })
        {
            var kinds = request.Kinds;
            query = query.Where(d => kinds.Contains(d.Kind));
        }

        if (request.Outcomes is { Count: > 0 })
        {
            query = query.Where(OutcomeIn(request.Outcomes));
        }

        return query;
    }

    /// <summary><see cref="OutcomeOf"/> as SQL: the rows whose outcome is one of <paramref name="outcomes"/>.</summary>
    private static Expression<Func<NotificationDispatch, bool>> OutcomeIn(
        ICollection<NotificationDispatchOutcome> outcomes)
    {
        var noDevices = outcomes.Contains(NotificationDispatchOutcome.NoDevices);
        var allAccepted = outcomes.Contains(NotificationDispatchOutcome.AllAccepted);
        var allFailed = outcomes.Contains(NotificationDispatchOutcome.AllFailed);
        var partial = outcomes.Contains(NotificationDispatchOutcome.Partial);
        return d => (noDevices && d.DeviceCount <= 0)
                    || (allAccepted && d.DeviceCount > 0 && d.SuccessCount >= d.DeviceCount)
                    || (allFailed && d.DeviceCount > 0 && d.SuccessCount <= 0)
                    || (partial && d.SuccessCount > 0 && d.SuccessCount < d.DeviceCount);
    }
}
