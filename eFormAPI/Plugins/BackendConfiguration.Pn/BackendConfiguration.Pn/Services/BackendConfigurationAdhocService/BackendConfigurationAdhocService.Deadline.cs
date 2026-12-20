#nullable enable

namespace BackendConfiguration.Pn.Services.BackendConfigurationAdhocService;

using System;
using System.Threading.Tasks;
using Infrastructure.Models.Adhoc;
using Microting.EformBackendConfigurationBase.Infrastructure.Data.Entities;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;
using Microting.EformBackendConfigurationBase.Infrastructure.Helpers;

/// <summary>
/// Deadlines in the tenant zone (spec §8, decision H1). DeadlineDate + DeadlineTimeMinutes are tenant-local wall
/// clock; the legacy Deadline column keeps what old clients read and echo.
/// </summary>
public partial class BackendConfigurationAdhocService
{
    private const int MinutesPerDay = 24 * 60;

    private TimeZoneInfo? _tenantZone;

    private TimeProvider Clock => timeProvider ?? TimeProvider.System;

    /// <summary>The tenant zone, read once per service instance (scoped = once per request).</summary>
    private async Task<TimeZoneInfo> TenantZoneAsync() =>
        _tenantZone ??= await AdhocTimeZone.ResolveAsync(dbContext);

    /// <summary>The three deadline columns: the legacy Timestamp, the tenant-local date and the optional time.</summary>
    private readonly record struct DeadlineColumns(DateTime? Deadline, DateOnly? Date, int? Minutes)
    {
        /// <summary>A different date or time: the deadline reminder is due again.</summary>
        public bool MovesFrom(DeadlineColumns stored) => Date != stored.Date || Minutes != stored.Minutes;
    }

    /// <summary>
    /// The row's deadline as it reads (H1): a legacy row that only has Deadline gets its date through
    /// <see cref="AdhocDeadline.FromLegacy"/>, so it compares (and copies) like a row written after S3.
    /// </summary>
    private async Task<DeadlineColumns> StoredDeadlineAsync(AdhocTaskEntity task)
    {
        var date = task.DeadlineDate;
        if (date == null && task.Deadline.HasValue)
        {
            date = AdhocDeadline.FromLegacy(task.Deadline.Value, await TenantZoneAsync());
        }

        return new DeadlineColumns(task.Deadline, date, task.DeadlineTimeMinutes);
    }

    /// <summary>
    /// The deadline columns for a write (H1). A write with DeadlineDate stores it (and the time) and derives the legacy
    /// Deadline as local midnight in UTC. A write with only the legacy Deadline stores it as sent - old clients expect
    /// their exact echo - and derives DeadlineDate through <see cref="AdhocDeadline.FromLegacy"/>. When that value is
    /// the one already stored (an old client, or a web save, echoing it back), the stored deadline is kept as it reads.
    /// </summary>
    /// <exception cref="ArgumentException">DeadlineTimeMinutes outside 0..1439.</exception>
    private async Task<DeadlineColumns> ResolveDeadlineAsync(AdhocTaskCreateModel model, AdhocTaskEntity? existing)
    {
        if (model.DeadlineTimeMinutes is < 0 or >= MinutesPerDay)
        {
            throw new ArgumentException("deadlineTimeMinutes must be 0..1439 minutes from midnight.",
                nameof(model.DeadlineTimeMinutes));
        }

        var zone = await TenantZoneAsync();
        if (model.DeadlineDate is { } date)
        {
            return DeadlineForDate(date, model.DeadlineTimeMinutes, zone);
        }

        if (model.Deadline is not { } deadline)
        {
            return default;
        }

        if (existing != null && existing.Deadline == deadline)
        {
            return await StoredDeadlineAsync(existing);
        }

        return new DeadlineColumns(deadline, AdhocDeadline.FromLegacy(deadline, zone), null);
    }

    /// <summary>The columns of a write with a DeadlineDate (H1): the legacy Deadline is local midnight in UTC.</summary>
    private static DeadlineColumns DeadlineForDate(DateOnly date, int? minutes, TimeZoneInfo zone) =>
        new(AdhocDeadline.LegacyDeadlineUtc(date, zone), date, minutes);

    private static void ApplyDeadline(AdhocTaskEntity task, DeadlineColumns deadline)
    {
        task.Deadline = deadline.Deadline;
        task.DeadlineDate = deadline.Date;
        task.DeadlineTimeMinutes = deadline.Minutes;
    }

    /// <summary>The read side of H1: the date (legacy rows through FromLegacy), the legacy Timestamp and the chip.</summary>
    private async Task MapDeadlineAsync(AdhocTaskEntity task, AdhocTaskModel model)
    {
        var zone = await TenantZoneAsync();
        var date = task.DeadlineDate ?? (task.Deadline.HasValue ? AdhocDeadline.FromLegacy(task.Deadline.Value, zone) : null);
        model.DeadlineDate = date;
        model.DeadlineTimeMinutes = task.DeadlineTimeMinutes;
        model.Deadline = task.Deadline ?? (date.HasValue ? AdhocDeadline.LegacyDeadlineUtc(date.Value, zone) : null);

        var done = model.Status is AdhocTaskStatus.Done or AdhocTaskStatus.Archived;
        model.DeadlineState = AdhocDeadline
            .State(date, task.DeadlineTimeMinutes, done, Clock.GetUtcNow().UtcDateTime, zone)
            .ToString()
            .ToLowerInvariant();
        model.Asap = AdhocFollowUp.IsAsap(task);
    }
}
