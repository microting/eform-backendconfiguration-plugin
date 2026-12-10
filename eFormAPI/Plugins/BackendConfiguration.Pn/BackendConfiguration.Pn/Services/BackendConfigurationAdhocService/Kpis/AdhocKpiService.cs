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

    /// <summary>53 weeks: a longer period is refused (the web asks for 8).</summary>
    internal const int MaxWindowDays = 371;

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

        if (lastDay.DayNumber - firstDay.DayNumber > MaxWindowDays)
        {
            throw new ArgumentException($"The period may span at most {MaxWindowDays} days (53 weeks).", nameof(from));
        }

        var window = new Window(firstDay, lastDay, AdhocDeadline.LegacyDeadlineUtc(firstDay, zone),
            AdhocDeadline.LegacyDeadlineUtc(lastDay.AddDays(1), zone), now, zone);
        var counts = await CountModernAsync(properties, window);
        if (!await AdhocSettings.IsLegacyMigratedAsync(db))
        {
            counts = await AddLegacyAsync(counts, properties, window);
        }

        return new AdhocKpisModel(counts.Open, counts.UrgentOpen, counts.OverdueOpen, counts.DoneInPeriod,
            counts.DoneLast7Days, counts.OnTimeRate, StatusOf(counts.Open, counts.UrgentOpen));
    }

    /// <summary>The period in tenant days and as the UTC instants [Start, End).</summary>
    private sealed record Window(DateOnly FirstDay, DateOnly LastDay, DateTime Start, DateTime End, DateTime Now,
        TimeZoneInfo Zone)
    {
        public DateTime WeekAgo => Now.AddDays(-7);
    }

    private sealed record Counts(int Open, int UrgentOpen, int OverdueOpen, int DoneInPeriod, int DoneLast7Days,
        IReadOnlyList<AdhocKpiWeek> OnTimeRate);

    /// <summary>D1-D4 over the Adhoc tasks.</summary>
    private async Task<Counts> CountModernAsync(IReadOnlyCollection<int>? properties, Window w)
    {
        var tasks = db.AdhocTasks.AsNoTracking().Where(t => t.WorkflowState != Constants.WorkflowStates.Removed);
        if (properties != null)
        {
            tasks = tasks.Where(t => properties.Contains(t.PropertyId));
        }

        var open = tasks.Where(t => t.Status == AdhocTaskStatus.New || t.Status == AdhocTaskStatus.InProgress);
        var openDeadlines = await open.Where(t => t.DeadlineDate != null || t.Deadline != null)
            .Select(t => new { t.DeadlineDate, t.Deadline, t.DeadlineTimeMinutes })
            .ToListAsync();
        var overdueOpen = openDeadlines.Count(t => AdhocDeadline.IsOverdue(
            AdhocLocalTime.EffectiveDate(t.DeadlineDate, t.Deadline, w.Zone), t.DeadlineTimeMinutes, w.Now, w.Zone));

        var done = tasks.Where(t => t.Status == AdhocTaskStatus.Done && t.CompletedAt != null);
        var doneInWindow = done.Where(t => t.CompletedAt >= w.Start && t.CompletedAt < w.End);
        var withDeadline = await doneInWindow.Where(t => t.DeadlineDate != null || t.Deadline != null)
            .Select(t => new { CompletedAt = t.CompletedAt!.Value, t.DeadlineDate, t.Deadline, t.DeadlineTimeMinutes })
            .ToListAsync();
        var onTimeRate = Weeks(w.FirstDay, w.LastDay, withDeadline.Select(t =>
        {
            var deadline = AdhocLocalTime.EffectiveDate(t.DeadlineDate, t.Deadline, w.Zone)!.Value;
            return (Completed: AdhocDeadline.Today(t.CompletedAt, w.Zone),
                OnTime: t.CompletedAt <= AdhocDeadline.EffectiveUtc(deadline, t.DeadlineTimeMinutes, w.Zone));
        }));

        return new Counts(await open.CountAsync(), await open.CountAsync(t => t.Urgent), overdueOpen,
            await doneInWindow.CountAsync(), await done.CountAsync(t => t.CompletedAt >= w.WeekAgo), onTimeRate);
    }

    /// <summary>Adds the legacy leading WorkorderCases (never overdue, never in the on-time weeks).</summary>
    private async Task<Counts> AddLegacyAsync(Counts counts, IReadOnlyCollection<int>? properties, Window w)
    {
        var legacy = AdhocLegacyTasks.Leading(db).AsNoTracking();
        if (properties != null)
        {
            legacy = legacy.Where(x => properties.Contains(x.PropertyWorker.PropertyId));
        }

        var open = legacy.Where(x =>
            x.CaseStatusesEnum != CaseStatusesEnum.NewTask && x.CaseStatusesEnum != CaseStatusesEnum.Completed);
        var done = legacy.Where(x => x.CaseStatusesEnum == CaseStatusesEnum.Completed);
        return counts with
        {
            Open = counts.Open + await open.CountAsync(),
            UrgentOpen = counts.UrgentOpen + await open.CountAsync(x => x.Priority == "1"),
            DoneInPeriod = counts.DoneInPeriod + await done.CountAsync(x => x.UpdatedAt >= w.Start && x.UpdatedAt < w.End),
            DoneLast7Days = counts.DoneLast7Days + await done.CountAsync(x => x.UpdatedAt >= w.WeekAgo),
        };
    }

    private static string StatusOf(int open, int urgentOpen)
    {
        if (urgentOpen > 0)
        {
            return RequiresAction;
        }

        return open > 0 ? FollowUp : Ok;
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
