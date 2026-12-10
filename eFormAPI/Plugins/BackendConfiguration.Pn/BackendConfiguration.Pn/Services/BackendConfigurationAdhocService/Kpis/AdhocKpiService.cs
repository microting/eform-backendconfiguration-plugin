#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService.Kpis;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Access;
using Infrastructure.Models.Adhoc;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Constants;
using Microting.EformBackendConfigurationBase.Infrastructure.Data;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>
/// The Adhoc key figures D1-D4 (spec §16) in the tenant zone. Adhoc: open = New|InProgress, overdue by the task's
/// effective deadline, done = Done with CompletedAt in the window, on time = CompletedAt at or before the effective
/// deadline. Until <see cref="AdhocSettings.LegacyMigratedName"/> is set, the legacy leading WorkorderCases count too:
/// open = neither NewTask nor Completed, urgent = Priority "1", never overdue, done = Completed with UpdatedAt in the
/// window, never in the on-time weeks.
/// </summary>
public sealed class AdhocKpiService(
    BackendConfigurationPnDbContext db,
    IAdhocAccessResolver accessResolver,
    TimeProvider? timeProvider = null) : IAdhocKpiService
{
    public const string RequiresAction = "requiresAction";
    public const string FollowUp = "followUp";
    public const string Ok = "ok";

    private const int DefaultWeeks = 8;

    private TimeProvider Clock => timeProvider ?? TimeProvider.System;

    public async Task<AdhocKpisModel> GetKpis(AdhocActor actor, DateOnly? from, DateOnly? to, int? propertyId)
    {
        var access = await accessResolver.ResolveAsync(actor);
        AdhocPolicy.Require(AdhocOperation.ReadKpis, access, null, propertyId);
        var scope = access.LeaderScopePropertyIds;
        if (propertyId is { } requested && scope != null && !scope.Contains(requested))
        {
            throw new AdhocTaskUnauthorizedException($"Not a leader on property {requested}.");
        }

        IReadOnlyCollection<int>? properties = propertyId is { } one ? [one] : scope?.ToList();

        var zone = await AdhocTimeZone.ResolveAsync(db);
        var now = Clock.GetUtcNow().UtcDateTime;
        var lastDay = to ?? AdhocDeadline.Today(now, zone);
        var firstDay = from ?? MondayOf(lastDay).AddDays(-7 * (DefaultWeeks - 1));
        if (firstDay > lastDay)
        {
            throw new ArgumentException("from must not be after to.", nameof(from));
        }

        var windowStart = AdhocDeadline.LegacyDeadlineUtc(firstDay, zone);
        var windowEnd = AdhocDeadline.LegacyDeadlineUtc(lastDay.AddDays(1), zone);
        var weekAgo = now.AddDays(-7);

        var tasks = db.AdhocTasks.AsNoTracking().Where(t => t.WorkflowState != Constants.WorkflowStates.Removed);
        if (properties != null)
        {
            tasks = tasks.Where(t => properties.Contains(t.PropertyId));
        }

        var open = tasks.Where(t => t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.InProgress);
        var openCount = await open.CountAsync();
        var urgentOpen = await open.CountAsync(t => t.Urgent);
        var openDeadlines = await open.Where(t => t.DeadlineDate != null || t.Deadline != null)
            .Select(t => new { t.DeadlineDate, t.Deadline, t.DeadlineTimeMinutes })
            .ToListAsync();
        var overdueOpen = openDeadlines.Count(t =>
            AdhocDeadline.IsOverdue(t.DeadlineDate ?? AdhocDeadline.FromLegacy(t.Deadline!.Value, zone),
                t.DeadlineTimeMinutes, now, zone));

        var done = tasks.Where(t => t.Status == AdhocTaskStatus.Done && t.CompletedAt != null);
        var doneInWindow = done.Where(t => t.CompletedAt >= windowStart && t.CompletedAt < windowEnd);
        var doneInPeriod = await doneInWindow.CountAsync();
        var doneLast7Days = await done.CountAsync(t => t.CompletedAt >= weekAgo);
        var withDeadline = await doneInWindow.Where(t => t.DeadlineDate != null || t.Deadline != null)
            .Select(t => new { CompletedAt = t.CompletedAt!.Value, t.DeadlineDate, t.Deadline, t.DeadlineTimeMinutes })
            .ToListAsync();
        var onTimeRate = Weeks(firstDay, lastDay, withDeadline.Select(t =>
        {
            var deadline = t.DeadlineDate ?? AdhocDeadline.FromLegacy(t.Deadline!.Value, zone);
            return (Completed: AdhocDeadline.Today(t.CompletedAt, zone),
                OnTime: t.CompletedAt <= AdhocDeadline.EffectiveUtc(deadline, t.DeadlineTimeMinutes, zone));
        }));

        if (!await AdhocSettings.IsLegacyMigratedAsync(db))
        {
            var legacy = AdhocLegacyTasks.Leading(db).AsNoTracking();
            if (properties != null)
            {
                legacy = legacy.Where(x => properties.Contains(x.PropertyWorker.PropertyId));
            }

            var legacyOpen = legacy.Where(x =>
                x.CaseStatusesEnum != CaseStatusesEnum.NewTask && x.CaseStatusesEnum != CaseStatusesEnum.Completed);
            openCount += await legacyOpen.CountAsync();
            urgentOpen += await legacyOpen.CountAsync(x => x.Priority == "1");
            var legacyDone = legacy.Where(x => x.CaseStatusesEnum == CaseStatusesEnum.Completed);
            doneInPeriod += await legacyDone.CountAsync(x => x.UpdatedAt >= windowStart && x.UpdatedAt < windowEnd);
            doneLast7Days += await legacyDone.CountAsync(x => x.UpdatedAt >= weekAgo);
        }

        var status = urgentOpen > 0 ? RequiresAction : openCount > 0 ? FollowUp : Ok;
        return new AdhocKpisModel(openCount, urgentOpen, overdueOpen, doneInPeriod, doneLast7Days, onTimeRate, status);
    }

    private static DateOnly MondayOf(DateOnly day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));

    /// <summary>Every ISO week touching [first, last], ascending, with the done-with-deadline tasks counted in.</summary>
    private static List<AdhocKpiWeek> Weeks(DateOnly first, DateOnly last,
        IEnumerable<(DateOnly Completed, bool OnTime)> doneWithDeadline)
    {
        var byWeek = doneWithDeadline
            .GroupBy(d => MondayOf(d.Completed))
            .ToDictionary(g => g.Key, g => (Total: g.Count(), OnTime: g.Count(d => d.OnTime)));
        var weeks = new List<AdhocKpiWeek>();
        for (var monday = MondayOf(first); monday <= last; monday = monday.AddDays(7))
        {
            var date = monday.ToDateTime(TimeOnly.MinValue);
            var (total, onTime) = byWeek.GetValueOrDefault(monday);
            weeks.Add(new AdhocKpiWeek(ISOWeek.GetYear(date), ISOWeek.GetWeekOfYear(date), total, onTime));
        }

        return weeks;
    }
}
