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
  searchText: string | null;
  sort: string | null;
  isSortDsc: boolean;
  offset: number;
  pageSize: number;
  /** The browser's IANA zone; it defines "today" and the day buckets (server default: Europe/Copenhagen). */
  timeZone: string;
}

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
