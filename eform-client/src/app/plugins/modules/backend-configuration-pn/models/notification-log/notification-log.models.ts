import {CommonDictionaryModel} from 'src/app/common/models';

/**
 * Notification dashboard, phase 1 (task reminders from the TaskNotifications outbox). Every time on the wire is an
 * ISO UTC string with a `Z`; the page converts to local time only for display. A "day" is a local date
 * (`yyyy-MM-dd`) in the zone the request names (the browser's).
 */

/** TaskNotificationState in Microting.EformBackendConfigurationBase; the numbers are persisted there. */
export enum NotificationState {
  Pending = 1,
  Sending = 2,
  Sent = 3,
  WithdrawPending = 4,
  Withdrawing = 5,
  Withdrawn = 6,
  Cancelled = 7,
  Expired = 8,
  Failed = 9,
}

export interface NotificationLogRequestModel {
  fromUtc: string | null;
  toUtc: string | null;
  sdkSiteIds: number[];
  states: NotificationState[];
  propertyIds: number[];
  /** The row types: TaskReminder and/or the listed send kinds (see OVERVIEW_KINDS); empty or missing means all. */
  kinds?: NotificationDispatchKind[];
  /** Title contains; a send also matches on its body. */
  searchText: string | null;
  sort: string | null;
  isSortDsc: boolean;
  offset: number;
  pageSize: number;
  /** The browser's IANA zone; it defines "today" and the day buckets (server default: Europe/Copenhagen). */
  timeZone: string;
}

/**
 * One overview row: a task reminder (kind TaskReminder, `id` is the TaskNotification's) or a logged send of another
 * visible kind (`id` is the NotificationDispatch's). The id spaces overlap, so a row is identified by kind and id
 * (rowKey). A send row is shaped like a reminder: planned/sent at its dispatch time, Sent or Failed, one attempt, and
 * `dispatches` holds the send itself.
 */
export interface NotificationLogRowModel {
  id: number;
  title: string;
  body: string;
  sdkSiteId: number;
  workerName: string | null;
  propertyId: number;
  propertyName: string | null;
  plannedStartUtc: string;
  sendAtUtc: string;
  sentAtUtc: string | null;
  withdrawnAtUtc: string | null;
  state: NotificationState;
  attempts: number;
  lastError: string | null;
  createdAtUtc: string;
  updatedAtUtc: string;
  /** TaskReminder for an outbox row (also when missing), else the send's kind. */
  kind?: NotificationDispatchKind;
  /** A send row's subject as it is now; null for a reminder, and for a send whose subject is gone or unknown. */
  subject?: NotificationLogSubjectModel | null;
  /** The reminder's logged sends (reminder, withdraw, retries), oldest first; empty when none was logged. */
  dispatches?: NotificationLogDispatchModel[];
  /** Devices a waiting reminder would go to now (Pending/Sending without a logged send); null otherwise. */
  targetDeviceCount?: number | null;
}

/** What a send row is about, read when the page is shown. Only the fields of the row's kind are set. */
export interface NotificationLogSubjectModel {
  /** Tail-bite outbreak: the pen's path below the root ("Stald A › Sti 14"); null when the pen is unknown. */
  locationPath: string | null;
  /** Tail-bite outbreak: who made the registration that opened it. */
  registeredByName: string | null;
  /** Tail-bite outbreak: when that registration was made (UTC). */
  registeredAtUtc: string | null;
  /** Adhoc reminder: the day it is about (deadline or visible-from), yyyy-MM-dd. */
  planDayKey: string | null;
  /** Adhoc reminder: days before today (in the request's zone): 0 today, 1 yesterday, negative ahead. */
  dueDaysAgo: number | null;
}

/** One logged send of a task reminder: the send-log counters and its failed/pruned device lines. */
export interface NotificationLogDispatchModel extends NotificationSendLogDetailModel {
  id: number;
  dispatchedAtUtc: string;
  kind: NotificationDispatchKind;
  deviceCount: number;
  successCount: number;
  failureCount: number;
  prunedCount: number;
  errorCode: string | null;
  outcome: NotificationDispatchOutcome;
}

export interface NotificationLogListModel {
  total: number;
  rows: NotificationLogRowModel[];
}

export interface NotificationLogDayModel {
  /** Local date, yyyy-MM-dd. */
  day: string;
  sent: number;
  failed: number;
  expired: number;
}

export interface NotificationLogSummaryModel {
  sentToday: number;
  sentLast7Days: number;
  acceptedInRange: number;
  failedInRange: number;
  expiredInRange: number;
  /** accepted + failed + expired in the range: the rate's denominator. */
  decidedInRange: number;
  /** 0..1, null when nothing in the range was sent, failed or expired. */
  acceptedRate: number | null;
  failedToday: number;
  pendingNow: number;
  days: NotificationLogDayModel[];
}

/** Whether the Firebase key is set: never the key itself. */
export interface NotificationLogStatusModel {
  firebaseConfigured: boolean;
  overduePendingCount: number;
  oldestOverdueSendAtUtc: string | null;
}

/** An eForm app install. Carries no FCM token, only whether one is registered. */
export interface NotificationLogDeviceModel {
  platform: string | null;
  deviceModel: string | null;
  osVersion: string | null;
  appVersion: string | null;
  lastSeenAt: string | null;
  taskReminders: boolean;
  appBadge: boolean;
  hasPushToken: boolean;
}

export interface NotificationLogWorkerDayModel extends NotificationLogDayModel {
  pending: number;
}

export interface NotificationLogWorkerModel {
  sdkSiteId: number;
  workerName: string | null;
  devices: NotificationLogDeviceModel[];
  days: NotificationLogWorkerDayModel[];
}

export interface NotificationLogDevicesModel {
  workers: NotificationLogWorkerModel[];
}

export interface NotificationLogFilterOptionsModel {
  workers: CommonDictionaryModel[];
  properties: CommonDictionaryModel[];
}

// ---------------------------------------------------------------------------------------------- send log (phase 2)

/** NotificationDispatchKind in Microting.EformBackendConfigurationBase; the numbers are persisted there. */
export enum NotificationDispatchKind {
  TaskReminder = 1,
  TaskReminderWithdraw = 2,
  CalendarChangeSilent = 3,
  TailBiteOutbreak = 4,
  AdhocReminder = 5,
  TailBiteDailyReminder = 6,
  ChemicalAlert = 7,
  ChemicalAlertSummary = 8,
}

/** Derived by the server from a send's counters; pruned devices count as failed. */
export enum NotificationDispatchOutcome {
  AllAccepted = 1,
  Partial = 2,
  AllFailed = 3,
  NoDevices = 4,
}

export interface NotificationSendLogRequestModel {
  fromUtc: string | null;
  toUtc: string | null;
  sdkSiteIds: number[];
  kinds: NotificationDispatchKind[];
  outcomes: NotificationDispatchOutcome[];
  /** Only `dispatchedAtUtc`. */
  sort: string | null;
  isSortDsc: boolean;
  offset: number;
  pageSize: number;
  timeZone: string;
}

/** One logged send to one worker's devices. The log stores no text: `title` is null once the reminder row is gone. */
export interface NotificationSendLogRowModel {
  id: number;
  dispatchedAtUtc: string;
  kind: NotificationDispatchKind;
  appId: string;
  sdkSiteId: number;
  workerName: string | null;
  propertyId: number | null;
  propertyName: string | null;
  plannedStartUtc: string | null;
  taskNotificationId: number | null;
  title: string | null;
  deviceCount: number;
  successCount: number;
  failureCount: number;
  prunedCount: number;
  errorCode: string | null;
  outcome: NotificationDispatchOutcome;
}

export interface NotificationSendLogListModel {
  total: number;
  rows: NotificationSendLogRowModel[];
}

/** A device Firebase rejected or the send pruned, as it was at send time. Never the FCM token. */
export interface NotificationSendLogFailureModel {
  deviceTokenId: number;
  platform: string | null;
  appVersion: string | null;
  deviceModel: string | null;
  osVersion: string | null;
  errorCode: string;
  pruned: boolean;
}

/** A send's device lines; the counts and the send's error code are on its row. */
export interface NotificationSendLogDetailModel {
  /** Failed without a device row (the whole call failed). */
  unansweredCount: number;
  failures: NotificationSendLogFailureModel[];
}

export interface NotificationSilentDayModel {
  /** yyyy-MM-dd; silent pushes are counted per UTC day. */
  day: string;
  dispatches: number;
  accepted: number;
  failed: number;
}

export interface NotificationSilentSummaryModel {
  dispatches: number;
  devices: number;
  accepted: number;
  failed: number;
  pruned: number;
  days: NotificationSilentDayModel[];
}
