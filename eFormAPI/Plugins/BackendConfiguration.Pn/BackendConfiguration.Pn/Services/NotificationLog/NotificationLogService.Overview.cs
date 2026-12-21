using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;
using BackendConfiguration.Pn.Services.TailBite;
using Microsoft.EntityFrameworkCore;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Services.NotificationLog;

/// <summary>
/// The overview table's two sources: task reminders (TaskNotifications) and the logged sends of the other visible kinds
/// (NotificationDispatches of <see cref="NotificationLogOverviewKinds.Dispatched"/>). Both are filtered in SQL, then
/// paged together with one UNION ALL of (source, id, sort value), so the database returns one page of keys whatever
/// the offset; the page's rows are then read by id, a query per source, and every name and subject is batch-loaded
/// for the page (never per row).
/// </summary>
public partial class NotificationLogService
{
    /// <summary>The filter options list the senders and properties of sends this recent (the longest period is 30 days).</summary>
    internal const int OverviewOptionDays = 31;

    /// <summary>One row of either source as the union pages it. A class with settable members: EF Core can only
    /// combine member-initialised projections of the same type in a set operation.</summary>
    private sealed class RowKey<TSort>
    {
        public bool IsDispatch { get; init; }

        public long Id { get; init; }

        public TSort Sort { get; init; }
    }

    private readonly record struct PageKey(bool IsDispatch, long Id);

    /// <summary>
    /// The two sources after the site, property, type and search filters (not the period or states); a source is
    /// null when the type filter leaves it out.
    /// </summary>
    private (IQueryable<TaskNotification> Reminders, IQueryable<NotificationDispatch> Dispatches) Sources(
        NotificationLogRequestModel request)
    {
        var kinds = request.Kinds ?? [];
        var reminders = kinds.Count == 0 || kinds.Contains(NotificationDispatchKind.TaskReminder)
            ? Filtered(request)
            : null;
        var dispatchKinds = NotificationLogOverviewKinds.Dispatched
            .Where(k => kinds.Count == 0 || kinds.Contains(k))
            .ToList();
        if (dispatchKinds.Count == 0)
        {
            return (reminders, null);
        }

        var dispatches = ToSites(
            dbContext.NotificationDispatches.AsNoTracking().Where(d => dispatchKinds.Contains(d.Kind)),
            request.SdkSiteIds);

        if (request.PropertyIds is { Count: > 0 })
        {
            var propertyIds = request.PropertyIds.Select(id => (int?)id).ToList();
            dispatches = dispatches.Where(d => propertyIds.Contains(d.PropertyId));
        }

        if (!string.IsNullOrWhiteSpace(request.SearchText))
        {
            var text = request.SearchText.Trim();
            dispatches = dispatches.Where(d => d.Title.Contains(text) || d.Body.Contains(text));
        }

        return (reminders, dispatches);
    }

    /// <summary>The sends of the request's period (DispatchedAtUtc, as a reminder's SendAtUtc).</summary>
    private static IQueryable<NotificationDispatch> DispatchesInRange(IQueryable<NotificationDispatch> query,
        NotificationLogRequestModel request, DateTime now, TimeZoneInfo zone) =>
        DispatchedBetween(query, RangeStart(request, now, zone), request.ToUtc);

    /// <summary>
    /// The sends whose row state (Sent when Firebase accepted any device, else Failed) is one of
    /// <paramref name="states"/>; null when the states hold neither, so no send can match.
    /// </summary>
    private static IQueryable<NotificationDispatch> DispatchesInStates(IQueryable<NotificationDispatch> query,
        ICollection<TaskNotificationState> states)
    {
        if (states is not { Count: > 0 })
        {
            return query;
        }

        var accepted = states.Contains(TaskNotificationState.Sent);
        var failed = states.Contains(TaskNotificationState.Failed);
        return (accepted, failed) switch
        {
            (true, true) => query,
            (true, false) => query.Where(d => d.SuccessCount > 0),
            (false, true) => query.Where(d => d.SuccessCount <= 0),
            _ => null
        };
    }

    /// <summary>One page of row keys of both sources, sorted by the request's column (then id, then source).</summary>
    private static Task<List<PageKey>> PageKeysAsync(IQueryable<TaskNotification> reminders,
        IQueryable<NotificationDispatch> dispatches, NotificationLogRequestModel request,
        CancellationToken cancellationToken) =>
        request.Sort switch
        {
            NotificationLogSortColumns.PlannedStartUtc => PageKeysAsync(reminders, n => n.PlannedStartUtc,
                dispatches, d => d.PlannedStartUtc ?? d.DispatchedAtUtc, request, cancellationToken),
            NotificationLogSortColumns.SentAtUtc => PageKeysAsync(reminders, n => n.SentAtUtc,
                dispatches, d => (DateTime?)d.DispatchedAtUtc, request, cancellationToken),
            NotificationLogSortColumns.CreatedAtUtc => PageKeysAsync(reminders, n => n.CreatedAtUtc,
                dispatches, d => d.DispatchedAtUtc, request, cancellationToken),
            NotificationLogSortColumns.State => PageKeysAsync(reminders, n => (int)n.State,
                dispatches, d => d.SuccessCount > 0 ? (int)TaskNotificationState.Sent : (int)TaskNotificationState.Failed,
                request, cancellationToken),
            NotificationLogSortColumns.Attempts => PageKeysAsync(reminders, n => n.Attempts,
                dispatches, d => 1, request, cancellationToken),
            NotificationLogSortColumns.Title => PageKeysAsync(reminders, n => n.Title,
                dispatches, d => d.Title, request, cancellationToken),
            _ => PageKeysAsync(reminders, n => n.SendAtUtc,
                dispatches, d => d.PlannedStartUtc ?? d.DispatchedAtUtc, request, cancellationToken)
        };

    private static async Task<List<PageKey>> PageKeysAsync<TSort>(
        IQueryable<TaskNotification> reminders, Expression<Func<TaskNotification, TSort>> reminderSort,
        IQueryable<NotificationDispatch> dispatches, Expression<Func<NotificationDispatch, TSort>> dispatchSort,
        NotificationLogRequestModel request, CancellationToken cancellationToken)
    {
        var reminderKeys = reminders?.Select(KeyOf(reminderSort, isDispatch: false));
        var dispatchKeys = dispatches?.Select(KeyOf(dispatchSort, isDispatch: true));
        var keys = reminderKeys == null ? dispatchKeys
            : dispatchKeys == null ? reminderKeys
            : reminderKeys.Concat(dispatchKeys);
        if (keys == null)
        {
            return [];
        }

        var sorted = request.IsSortDsc
            ? keys.OrderByDescending(k => k.Sort).ThenByDescending(k => k.Id).ThenBy(k => k.IsDispatch)
            : keys.OrderBy(k => k.Sort).ThenBy(k => k.Id).ThenBy(k => k.IsDispatch);
        return await sorted
            .Skip(Math.Max(0, request.Offset))
            .Take(Math.Clamp(request.PageSize, 1, MaxPageSize))
            .Select(k => new PageKey(k.IsDispatch, k.Id))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>row => new RowKey { IsDispatch = isDispatch, Id = row.Id, Sort = sort(row) }</c>.</summary>
    private static Expression<Func<T, RowKey<TSort>>> KeyOf<T, TSort>(Expression<Func<T, TSort>> sort,
        bool isDispatch)
    {
        var row = sort.Parameters[0];
        var type = typeof(RowKey<TSort>);
        var body = Expression.MemberInit(Expression.New(type),
            Expression.Bind(type.GetProperty(nameof(RowKey<TSort>.IsDispatch))!, Expression.Constant(isDispatch)),
            Expression.Bind(type.GetProperty(nameof(RowKey<TSort>.Id))!, Expression.Property(row, "Id")),
            Expression.Bind(type.GetProperty(nameof(RowKey<TSort>.Sort))!, sort.Body));
        return Expression.Lambda<Func<T, RowKey<TSort>>>(body, row);
    }

    /// <summary>The task-reminder rows with these ids (names and dispatches are attached by the caller).</summary>
    private async Task<List<NotificationLogRowModel>> ReminderRowsAsync(List<long> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return [];
        }

        var rows = await dbContext.TaskNotifications.AsNoTracking()
            .Where(n => ids.Contains(n.Id))
            .Select(n => new NotificationLogRowModel
            {
                Id = n.Id,
                Title = n.Title,
                Body = n.Body,
                SdkSiteId = n.SdkSiteId,
                PropertyId = n.PropertyId,
                PlannedStartUtc = n.PlannedStartUtc,
                SendAtUtc = n.SendAtUtc,
                SentAtUtc = n.SentAtUtc,
                WithdrawnAtUtc = n.WithdrawnAtUtc,
                State = n.State,
                Attempts = n.Attempts,
                LastError = n.LastError,
                CreatedAtUtc = n.CreatedAtUtc,
                UpdatedAtUtc = n.UpdatedAtUtc
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in rows)
        {
            // datetime(6) stores no kind; mark every time as UTC so it serialises with a Z.
            row.PlannedStartUtc = AsUtc(row.PlannedStartUtc);
            row.SendAtUtc = AsUtc(row.SendAtUtc);
            row.SentAtUtc = AsUtc(row.SentAtUtc);
            row.WithdrawnAtUtc = AsUtc(row.WithdrawnAtUtc);
            row.CreatedAtUtc = AsUtc(row.CreatedAtUtc);
            row.UpdatedAtUtc = AsUtc(row.UpdatedAtUtc);
        }

        return rows;
    }

    /// <summary>A send row's subject that still needs the name of the worker who registered the outbreak.</summary>
    private readonly record struct PendingRegistrar(NotificationLogSubjectModel Subject, int SiteId);

    /// <summary>
    /// The send rows with these ids, each shaped like a reminder row (see <see cref="NotificationLogRowModel"/>), with
    /// its device lines and its subject as it is now. Three queries for the sends and their device lines, and three
    /// more for the tail-bite outbreaks on the page, if any. Worker names are left to the caller, together with the
    /// outbreak registrars it gets back.
    /// </summary>
    private async Task<(List<NotificationLogRowModel> Rows, List<PendingRegistrar> Registrars)> DispatchRowsAsync(
        List<long> ids, TimeZoneInfo zone, CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
        {
            return ([], []);
        }

        var sends = await dbContext.NotificationDispatches.AsNoTracking()
            .Where(d => ids.Contains(d.Id))
            .Select(d => new
            {
                d.Id, d.Kind, d.Title, d.Body, d.SdkSiteId, d.PropertyId, d.PlannedStartUtc, d.DispatchedAtUtc,
                d.PlanDayKey, d.SubjectType, d.SubjectId, d.DeviceCount, d.SuccessCount, d.FailureCount, d.PrunedCount,
                d.ErrorCode
            })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var failures = await DeviceFailuresAsync(ids, cancellationToken).ConfigureAwait(false);
        var outbreaks = await OutbreakSubjectsAsync(
            sends.Where(s => s.SubjectType == NotificationDispatchSubjectType.TailBiteOutbreak && s.SubjectId != null)
                .Select(s => s.SubjectId!.Value), cancellationToken).ConfigureAwait(false);
        var today = LocalDate(Now(), zone);

        var registrars = new List<PendingRegistrar>();
        var rows = sends.Select(d =>
        {
            var dispatchedAt = AsUtc(d.DispatchedAtUtc);
            var planned = AsUtc(d.PlannedStartUtc ?? d.DispatchedAtUtc);
            var accepted = d.SuccessCount > 0;
            var send = new NotificationLogDispatchModel
            {
                Id = d.Id,
                DispatchedAtUtc = d.DispatchedAtUtc,
                Kind = d.Kind,
                DeviceCount = d.DeviceCount,
                SuccessCount = d.SuccessCount,
                FailureCount = d.FailureCount,
                PrunedCount = d.PrunedCount,
                ErrorCode = d.ErrorCode
            };
            FinishDispatch(send, failures);

            NotificationLogSubjectModel subject = null;
            if (d.SubjectType == NotificationDispatchSubjectType.TailBiteOutbreak && d.SubjectId is { } outbreakId
                && outbreaks.TryGetValue(outbreakId, out var outbreak))
            {
                subject = new NotificationLogSubjectModel
                {
                    LocationPath = outbreak.LocationPath, RegisteredAtUtc = outbreak.RegisteredAtUtc
                };
                if (outbreak.RegisteredBySiteId is { } siteId)
                {
                    registrars.Add(new PendingRegistrar(subject, siteId));
                }
            }
            else if (d.Kind == NotificationDispatchKind.AdhocReminder
                     && DateOnly.TryParseExact(d.PlanDayKey, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                         DateTimeStyles.None, out var day))
            {
                subject = new NotificationLogSubjectModel
                {
                    PlanDayKey = d.PlanDayKey, DueDaysAgo = today.DayNumber - day.DayNumber
                };
            }

            return new NotificationLogRowModel
            {
                Id = d.Id,
                Kind = d.Kind,
                Title = d.Title,
                Body = d.Body,
                SdkSiteId = d.SdkSiteId,
                PropertyId = d.PropertyId ?? 0,
                PlannedStartUtc = planned,
                SendAtUtc = planned,
                SentAtUtc = dispatchedAt,
                CreatedAtUtc = dispatchedAt,
                UpdatedAtUtc = dispatchedAt,
                State = accepted ? TaskNotificationState.Sent : TaskNotificationState.Failed,
                Attempts = 1,
                LastError = accepted ? null : d.ErrorCode,
                Subject = subject,
                Dispatches = [send]
            };
        }).ToList();

        return (rows, registrars);
    }

    /// <summary>What an outbreak alert row shows about its outbreak; null parts are unknown.</summary>
    internal sealed record OutbreakSubject(string LocationPath, int? RegisteredBySiteId, DateTime? RegisteredAtUtc);

    /// <summary>
    /// The outbreaks with these ids, removed ones too (the log is history): the pen's path (removed locations
    /// included; null when the pen is unknown) and the registration that opened the outbreak. An id that is gone is
    /// missing from the result. Three queries, whatever the number of outbreaks.
    /// </summary>
    internal async Task<Dictionary<int, OutbreakSubject>> OutbreakSubjectsAsync(IEnumerable<int> outbreakIds,
        CancellationToken cancellationToken)
    {
        var ids = outbreakIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return [];
        }

        var outbreaks = await dbContext.TailBiteOutbreaks.AsNoTracking()
            .Where(o => ids.Contains(o.Id))
            .Select(o => new { o.Id, o.PropertyId, LocationId = o.PropertyLocationId, o.OpenedByRegistrationId })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var propertyIds = outbreaks.Select(o => o.PropertyId).Distinct().ToList();
        var locations = await TailBiteAreas.Query(dbContext)
            .Where(l => propertyIds.Contains(l.PropertyId))
            .Select(l => new { l.Id, l.ParentId, l.Name })
            .ToDictionaryAsync(l => l.Id, l => (l.ParentId, l.Name), cancellationToken).ConfigureAwait(false);
        var registrationIds = outbreaks.Select(o => o.OpenedByRegistrationId).Distinct().ToList();
        var registrations = await dbContext.TailBiteRegistrations.AsNoTracking()
            .Where(r => registrationIds.Contains(r.Id))
            .Select(r => new { r.Id, r.SiteId, r.RegisteredAt })
            .ToDictionaryAsync(r => r.Id, cancellationToken).ConfigureAwait(false);

        return outbreaks.ToDictionary(o => o.Id, o =>
        {
            var path = locations.ContainsKey(o.LocationId)
                ? TailBiteComplianceReportService.LocationPath(locations, o.LocationId)
                : null;
            var registration = registrations.GetValueOrDefault(o.OpenedByRegistrationId);
            return new OutbreakSubject(path, registration?.SiteId, AsUtc(registration?.RegisteredAt));
        });
    }

    /// <summary>Accepted (any device) and failed sends of the period per UTC hour, as the reminder buckets.</summary>
    private static async Task<List<HourBucket>> DispatchHourBucketsAsync(IQueryable<NotificationDispatch> query,
        CancellationToken cancellationToken)
    {
        var hours = await query
            .GroupBy(d => new { d.DispatchedAtUtc.Date, d.DispatchedAtUtc.Hour, Sent = d.SuccessCount > 0 })
            .Select(g => new { g.Key.Date, g.Key.Hour, g.Key.Sent, Count = g.Count() })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return hours.Select(h => new HourBucket(h.Date, h.Hour,
            h.Sent ? TaskNotificationState.Sent : TaskNotificationState.Failed, h.Sent, h.Count)).ToList();
    }

    /// <summary>The count of <paramref name="query"/> matching <paramref name="predicate"/>; 0 for a left-out source.</summary>
    private static async Task<int> CountAsync<T>(IQueryable<T> query, Expression<Func<T, bool>> predicate,
        CancellationToken cancellationToken) =>
        query == null ? 0 : await query.CountAsync(predicate, cancellationToken).ConfigureAwait(false);
}
