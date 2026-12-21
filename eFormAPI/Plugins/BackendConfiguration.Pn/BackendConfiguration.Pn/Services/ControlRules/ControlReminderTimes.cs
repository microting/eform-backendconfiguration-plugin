#nullable enable
using System;
using BackendConfiguration.Pn.Services.TaskReminders;

namespace BackendConfiguration.Pn.Services.ControlRules;

/// <summary>When a control reminder is sent: from 07:00 on its day, and no later than 20:00, in the property's zone.</summary>
internal static class ControlReminderTimes
{
    /// <summary>The local hour the reminder is sent from.</summary>
    private const double SendHour = 7;

    /// <summary>The local hour after which the reminder is not sent (the outbox's planned start).</summary>
    private const double LastHour = 20;

    /// <summary>07:00 and 20:00 on <paramref name="day"/> in <paramref name="zone"/>, as UTC (DST-safe).</summary>
    internal static (DateTime SendAtUtc, DateTime PlannedStartUtc) For(DateOnly day, TimeZoneInfo zone) =>
        (TaskReminderTime.ToUtc(day, SendHour, zone), TaskReminderTime.ToUtc(day, LastHour, zone));
}
