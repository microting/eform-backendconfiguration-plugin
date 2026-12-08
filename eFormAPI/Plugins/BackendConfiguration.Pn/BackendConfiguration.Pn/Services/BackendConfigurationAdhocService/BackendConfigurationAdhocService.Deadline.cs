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

    /// <summary>
    /// The three deadline columns for a write (H1). A write with DeadlineDate stores it (and the time) and derives the
    /// legacy Deadline as local midnight in UTC. A write with only the legacy Deadline stores it as sent - old clients
    /// expect their exact echo - and derives DeadlineDate through <see cref="AdhocDeadline.FromLegacy"/>. When the
    /// legacy value is the one already stored (an old client echoing it back), the stored date and time are kept.
    /// </summary>
    /// <exception cref="ArgumentException">DeadlineTimeMinutes outside 0..1439.</exception>
    private async Task<(DateTime? Deadline, DateOnly? Date, int? Minutes)> ResolveDeadlineAsync(
        AdhocTaskCreateModel model, AdhocTaskEntity? existing)
    {
        if (model.DeadlineTimeMinutes is < 0 or >= MinutesPerDay)
        {
            throw new ArgumentException("deadlineTimeMinutes must be 0..1439 minutes from midnight.",
                nameof(model.DeadlineTimeMinutes));
        }

        var zone = await TenantZoneAsync();
        if (model.DeadlineDate.HasValue)
        {
            var date = model.DeadlineDate.Value;
            return (AdhocDeadline.LegacyDeadlineUtc(date, zone), date, model.DeadlineTimeMinutes);
        }

        if (!model.Deadline.HasValue)
        {
            return (null, null, null);
        }

        if (existing is { DeadlineDate: not null } && existing.Deadline == model.Deadline)
        {
            return (existing.Deadline, existing.DeadlineDate, existing.DeadlineTimeMinutes);
        }

        return (model.Deadline, AdhocDeadline.FromLegacy(model.Deadline.Value, zone), null);
    }

    /// <summary>Writes the deadline columns; a moved deadline gets a fresh deadline reminder.</summary>
    private static void ApplyDeadline(AdhocTaskEntity task, (DateTime? Deadline, DateOnly? Date, int? Minutes) deadline)
    {
        if (task.DeadlineDate != deadline.Date || task.DeadlineTimeMinutes != deadline.Minutes)
        {
            task.LastDeadlineReminderSentAt = null;
        }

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
    }
}
