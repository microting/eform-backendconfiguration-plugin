using System;
using System.Collections.Generic;
using Microting.eFormApi.BasePn.Infrastructure.Models.Common;
using Microting.EformBackendConfigurationBase.Infrastructure.Enum;

namespace BackendConfiguration.Pn.Infrastructure.Models.NotificationLog;

/// <summary>
/// Filter of the notification log (phase 1: the TaskNotifications outbox, task reminders only). Times on the wire are
/// UTC; "day" means a day in <see cref="TimeZone"/>. The time range applies to <c>SendAtUtc</c>, the time the reminder
/// was due. An empty list means "all".
/// </summary>
public class NotificationLogRequestModel
{
    /// <summary>Inclusive lower bound on SendAtUtc. Defaults to local midnight 13 days ago (14 days with today).</summary>
    public DateTime? FromUtc { get; set; }

    /// <summary>Exclusive upper bound on SendAtUtc. Defaults to no upper bound.</summary>
    public DateTime? ToUtc { get; set; }

    public List<int> SdkSiteIds { get; set; } = [];

    public List<TaskNotificationState> States { get; set; } = [];

    public List<int> PropertyIds { get; set; } = [];

    /// <summary>Case-insensitive "title contains".</summary>
    public string SearchText { get; set; }

    /// <summary>One of <see cref="NotificationLogSortColumns"/>; anything else sorts by sendAtUtc.</summary>
    public string Sort { get; set; }

    public bool IsSortDsc { get; set; } = true;

    public int Offset { get; set; }

    /// <summary>Clamped to 1..500. Defaults to 25.</summary>
    public int PageSize { get; set; } = 25;

    /// <summary>
    /// The viewer's IANA time zone (the browser's), which defines "today" and the day buckets. Missing or unknown:
    /// Europe/Copenhagen.
    /// </summary>
    public string TimeZone { get; set; }
}

/// <summary>The columns the log can be sorted by (the JSON names the Angular grid uses).</summary>
public static class NotificationLogSortColumns
{
    public const string SendAtUtc = "sendAtUtc";
    public const string PlannedStartUtc = "plannedStartUtc";
    public const string SentAtUtc = "sentAtUtc";
    public const string CreatedAtUtc = "createdAtUtc";
    public const string State = "state";
    public const string Attempts = "attempts";
    public const string Title = "title";
}

public class NotificationLogListModel
{
    public int Total { get; set; }

    public List<NotificationLogRowModel> Rows { get; set; } = [];
}

/// <summary>One TaskNotification row. Never carries a device token.</summary>
public class NotificationLogRowModel
{
    public long Id { get; set; }

    public string Title { get; set; }

    public string Body { get; set; }

    public int SdkSiteId { get; set; }

    /// <summary>The SDK site's name; null when the site no longer exists.</summary>
    public string WorkerName { get; set; }

    public int PropertyId { get; set; }

    public string PropertyName { get; set; }

    public DateTime PlannedStartUtc { get; set; }

    public DateTime SendAtUtc { get; set; }

    public DateTime? SentAtUtc { get; set; }

    public DateTime? WithdrawnAtUtc { get; set; }

    public TaskNotificationState State { get; set; }

    public int Attempts { get; set; }

    /// <summary>An error code (e.g. an FCM error code), never message text or a token.</summary>
    public string LastError { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Last state change; the time a row became Failed, Expired or Cancelled.</summary>
    public DateTime UpdatedAtUtc { get; set; }

    /// <summary>
    /// What the row is, for the table's type column. Today every row is a
    /// <see cref="NotificationDispatchKind.TaskReminder"/> from the outbox; a follow-up adds rows of the other
    /// (non-silent) kinds.
    /// </summary>
    public NotificationDispatchKind Kind { get; set; } = NotificationDispatchKind.TaskReminder;

    /// <summary>
    /// The logged sends of this reminder (its reminder and its withdraw, a retry each), oldest first, with their
    /// failed and pruned devices. Empty for a reminder not sent yet, or sent before the send log existed.
    /// </summary>
    public List<NotificationLogDispatchModel> Dispatches { get; set; } = [];

    /// <summary>
    /// The devices the reminder would go to if it were sent now (eForm installs with task reminders on and a push
    /// token). Only for a Pending or Sending row without a logged reminder send; null otherwise.
    /// </summary>
    public int? TargetDeviceCount { get; set; }
}

/// <summary>One logged send of a task reminder: the send log's counters plus its device lines.</summary>
public class NotificationLogDispatchModel : NotificationSendLogDetailModel
{
    public long Id { get; set; }

    public DateTime DispatchedAtUtc { get; set; }

    /// <summary><see cref="NotificationDispatchKind.TaskReminder"/> or its withdraw.</summary>
    public NotificationDispatchKind Kind { get; set; }

    public int DeviceCount { get; set; }

    /// <summary>Devices Firebase accepted (not "delivered").</summary>
    public int SuccessCount { get; set; }

    public int FailureCount { get; set; }

    public int PrunedCount { get; set; }

    public string ErrorCode { get; set; }

    public NotificationDispatchOutcome Outcome { get; set; }
}

public class NotificationLogSummaryModel
{
    /// <summary>Rows with SentAtUtc since local midnight (site/property/search filters apply).</summary>
    public int SentToday { get; set; }

    /// <summary>Rows with SentAtUtc in the last 7×24 hours (site/property/search filters apply).</summary>
    public int SentLast7Days { get; set; }

    /// <summary>Over the filtered range: rows that were sent (SentAtUtc set, whatever happened after).</summary>
    public int AcceptedInRange { get; set; }

    /// <summary>Over the filtered range: rows that failed without ever being sent.</summary>
    public int FailedInRange { get; set; }

    /// <summary>Over the filtered range: rows that expired (not sent before the planned start).</summary>
    public int ExpiredInRange { get; set; }

    /// <summary>Accepted + Failed + Expired over the range: the denominator of <see cref="AcceptedRate"/>.</summary>
    public int DecidedInRange { get; set; }

    /// <summary>Accepted / Decided over the range, 0..1; null when nothing was decided.</summary>
    public double? AcceptedRate { get; set; }

    /// <summary>Failed rows (never sent) whose last change was since local midnight.</summary>
    public int FailedToday { get; set; }

    /// <summary>Pending + Sending right now (site/property/search filters apply, not the time range).</summary>
    public int PendingNow { get; set; }

    /// <summary>One entry per local day of the range (bucketed by SendAtUtc), oldest first, gaps filled with zeros.</summary>
    public List<NotificationLogDayModel> Days { get; set; } = [];
}

public class NotificationLogDayModel
{
    /// <summary>The local date, <c>yyyy-MM-dd</c>.</summary>
    public string Day { get; set; }

    /// <summary>Sent (accepted by Firebase), including rows withdrawn afterwards.</summary>
    public int Sent { get; set; }

    /// <summary>Failed without ever being sent.</summary>
    public int Failed { get; set; }

    public int Expired { get; set; }
}

/// <summary>A day of a worker's strip: the day counts plus the reminders still waiting.</summary>
public class NotificationLogWorkerDayModel : NotificationLogDayModel
{
    /// <summary>Pending or Sending.</summary>
    public int Pending { get; set; }
}

/// <summary>
/// Health of task-reminder delivery. Says only WHETHER the Firebase key is configured: its value is a secret and is
/// never returned or logged.
/// </summary>
public class NotificationLogStatusModel
{
    public bool FirebaseConfigured { get; set; }

    /// <summary>Pending rows whose SendAtUtc has passed.</summary>
    public int OverduePendingCount { get; set; }

    public DateTime? OldestOverdueSendAtUtc { get; set; }
}

public class NotificationLogDevicesModel
{
    public List<NotificationLogWorkerModel> Workers { get; set; } = [];
}

public class NotificationLogWorkerModel
{
    public int SdkSiteId { get; set; }

    public string WorkerName { get; set; }

    public List<NotificationLogDeviceModel> Devices { get; set; } = [];

    /// <summary>One entry per local day, oldest first (bucketed by SendAtUtc).</summary>
    public List<NotificationLogWorkerDayModel> Days { get; set; } = [];
}

/// <summary>An installed eForm app. Deliberately has no FcmToken: only whether one is registered.</summary>
public class NotificationLogDeviceModel
{
    public string Platform { get; set; }

    public string DeviceModel { get; set; }

    public string OsVersion { get; set; }

    public string AppVersion { get; set; }

    public DateTime? LastSeenAt { get; set; }

    public bool TaskReminders { get; set; }

    public bool AppBadge { get; set; }

    /// <summary>False for an install that reported itself but never registered for push: it gets no push at all.</summary>
    public bool HasPushToken { get; set; }
}

public class NotificationLogFilterOptionsModel
{
    public List<CommonDictionaryModel> Workers { get; set; } = [];

    public List<CommonDictionaryModel> Properties { get; set; } = [];
}

// ------------------------------------------------------------------------------------------------ send log (phase 2)

/// <summary>
/// How a logged send went, derived from its counters (never stored). Pruned devices count as failed.
/// <list type="bullet">
/// <item><see cref="AllAccepted"/>: Firebase accepted every targeted device.</item>
/// <item><see cref="Partial"/>: some accepted, some not.</item>
/// <item><see cref="AllFailed"/>: devices were targeted and none was accepted.</item>
/// <item><see cref="NoDevices"/>: the worker had no usable device (DeviceCount 0).</item>
/// </list>
/// </summary>
public enum NotificationDispatchOutcome
{
    AllAccepted = 1,
    Partial = 2,
    AllFailed = 3,
    NoDevices = 4
}

/// <summary>
/// Filter of the send log (NotificationDispatches, every logged FCM send). Times on the wire are UTC; "day" means a
/// day in <see cref="TimeZone"/>. The range applies to DispatchedAtUtc and is capped at 366 days back (the
/// retention). An empty list means "all".
/// </summary>
public class NotificationSendLogRequestModel
{
    /// <summary>Inclusive lower bound on DispatchedAtUtc. Defaults to local midnight 13 days ago; never earlier
    /// than 366 days before now.</summary>
    public DateTime? FromUtc { get; set; }

    /// <summary>Exclusive upper bound on DispatchedAtUtc. Defaults to no upper bound.</summary>
    public DateTime? ToUtc { get; set; }

    public List<int> SdkSiteIds { get; set; } = [];

    public List<NotificationDispatchKind> Kinds { get; set; } = [];

    public List<NotificationDispatchOutcome> Outcomes { get; set; } = [];

    /// <summary>Only <see cref="NotificationSendLogSortColumns.DispatchedAtUtc"/>; anything else sorts by it too.</summary>
    public string Sort { get; set; }

    public bool IsSortDsc { get; set; } = true;

    public int Offset { get; set; }

    /// <summary>Clamped to 1..500. Defaults to 25.</summary>
    public int PageSize { get; set; } = 25;

    /// <summary>The viewer's IANA zone (the browser's); Europe/Copenhagen when missing or unknown.</summary>
    public string TimeZone { get; set; }
}

public static class NotificationSendLogSortColumns
{
    public const string DispatchedAtUtc = "dispatchedAtUtc";
}

public class NotificationSendLogListModel
{
    public int Total { get; set; }

    public List<NotificationSendLogRowModel> Rows { get; set; } = [];
}

/// <summary>
/// One logged send to one worker's devices. Counters and error codes only: the log stores no title or body, so
/// <see cref="Title"/> comes from the TaskNotifications row while it still exists (30 days) and is null otherwise.
/// </summary>
public class NotificationSendLogRowModel
{
    public long Id { get; set; }

    public DateTime DispatchedAtUtc { get; set; }

    public NotificationDispatchKind Kind { get; set; }

    /// <summary>The app (Firebase project) the send targeted, e.g. <c>eform</c>.</summary>
    public string AppId { get; set; }

    public int SdkSiteId { get; set; }

    /// <summary>The SDK site's name; null when the site no longer exists.</summary>
    public string WorkerName { get; set; }

    public int? PropertyId { get; set; }

    public string PropertyName { get; set; }

    public DateTime? PlannedStartUtc { get; set; }

    public long? TaskNotificationId { get; set; }

    /// <summary>The task reminder's title; null when the send has no reminder row or it has been purged.</summary>
    public string Title { get; set; }

    public int DeviceCount { get; set; }

    /// <summary>Devices Firebase accepted (not "delivered").</summary>
    public int SuccessCount { get; set; }

    public int FailureCount { get; set; }

    public int PrunedCount { get; set; }

    /// <summary>The send's first error code; never a token or message text.</summary>
    public string ErrorCode { get; set; }

    public NotificationDispatchOutcome Outcome { get; set; }
}

/// <summary>
/// A send's device lines: one per failed or pruned device. The counts and the send's error code are on its
/// <see cref="NotificationSendLogRowModel"/>.
/// </summary>
public class NotificationSendLogDetailModel
{
    /// <summary>
    /// Failed devices without a device row: a whole call failed (timeout, missing key) and Firebase answered for no
    /// single token. <c>FailureCount</c> minus the failed device rows, never below 0.
    /// </summary>
    public int UnansweredCount { get; set; }

    public List<NotificationSendLogFailureModel> Failures { get; set; } = [];
}

/// <summary>A device Firebase rejected or the send pruned, as it was at send time. Never the FCM token.</summary>
public class NotificationSendLogFailureModel
{
    public int DeviceTokenId { get; set; }

    public string Platform { get; set; }

    public string AppVersion { get; set; }

    public string DeviceModel { get; set; }

    public string OsVersion { get; set; }

    public string ErrorCode { get; set; }

    public bool Pruned { get; set; }
}

/// <summary>
/// Silent calendar pushes over the period. They are counted per UTC day (never one row per send), so each day of
/// <see cref="Days"/> is a UTC day, labelled with the local days of the period (they differ by the zone's offset at
/// midnight).
/// </summary>
public class NotificationSilentSummaryModel
{
    public int Dispatches { get; set; }

    public int Devices { get; set; }

    public int Accepted { get; set; }

    public int Failed { get; set; }

    public int Pruned { get; set; }

    /// <summary>One entry per day of the period, oldest first, gaps filled with zeros.</summary>
    public List<NotificationSilentDayModel> Days { get; set; } = [];
}

public class NotificationSilentDayModel
{
    /// <summary><c>yyyy-MM-dd</c>.</summary>
    public string Day { get; set; }

    public int Dispatches { get; set; }

    public int Accepted { get; set; }

    public int Failed { get; set; }
}
