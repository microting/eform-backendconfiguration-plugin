/**
 * Mirrors the canonical C# read/write models in
 * BackendConfiguration.Pn/Infrastructure/Models/Adhoc/AdhocTaskModel.cs
 * (M3-B2, extended M5-P2/P3) - field names/shapes are the contract; do not
 * invent fields the C# side doesn't have. Since M6 the model carries the
 * creator's and comment authors' names (createdByName, authorName); other
 * display names are still resolved client-side from the reference-data
 * endpoints (getProperties/getAreas/getWorkers/getTags).
 */
/** Mirrors AdhocTaskStatus (base, persisted ints). */
export enum AdhocTaskStatus {
  Unspecified = 0,
  ToDistribute = 1,
  New = 2,
  InProgress = 3,
  Done = 4,
  Archived = 5,
}

/** Mirrors AdhocTaskSource: where a task came from. */
export enum AdhocTaskSource {
  Unknown = 0,
  App = 1,
  Web = 2,
  Legacy = 3,
  Control = 4,
}

/** Mirrors AdhocActorKind: who did something. */
export enum AdhocActorKind {
  Worker = 0,
  User = 1,
  System = 2,
}

export interface AdhocTaskModel {
  id: number;
  createdByWorkerId: number;
  createdAt: string;

  title: string;
  description: string;
  urgent: boolean;

  propertyId: number;
  areaId: number | null;

  tagIds: number[];
  photos: AdhocTaskPhotoModel[];

  visibleFrom: string | null;
  deadline: string | null;

  visibleReminder: boolean;
  deadlineReminder: boolean;

  /** 0 = none, 1 = weekdays (mirrors AdhocTaskEntity.DeadlineReminderRepeat). */
  deadlineReminderRepeat: number;

  /** Minutes from midnight. */
  visibleReminderTimeMinutes: number;
  deadlineReminderTimeMinutes: number;

  /** 0 = assignedOnly, 1 = everyone (mirrors AdhocTaskEntity.ExecutionRule). */
  executionRule: number;

  assignedWorkerIds: number[];
  assignmentLog: AdhocAssignmentLogModel[];

  completed: boolean;
  completedByWorkerId: number | null;
  completedAt: string | null;

  archived: boolean;
  archivedAt: string | null;

  comments: AdhocCommentModel[];

  // --- M6 (spec §17.1). Optional here so fixtures built before M6 stay valid; the server always sends them.
  // createdByName is filled from S1; status/events/seenBy/deadlineState/folderPath/groupIds from later slices. ---
  status?: AdhocTaskStatus;
  editVersion?: number;
  /** Display name of the creator (a site name or a web user's full name); '' for legacy rows without a site. */
  createdByName?: string;
  createdByKind?: AdhocActorKind;
  completedByName?: string | null;
  groupIds?: number[];
  events?: AdhocEventModel[];
  seenBy?: AdhocSeenModel[];
  /** yyyy-MM-dd in the tenant zone. */
  deadlineDate?: string | null;
  deadlineTimeMinutes?: number | null;
  folderId?: number | null;
  folderPath?: string | null;
  source?: AdhocTaskSource;
  /** The inspection a follow-up came from (source Control). */
  sourceRef?: string | null;
  updatedAt?: string;
  commentCount?: number;
  assigneeNames?: string[];
  groupNames?: string[];
  /** 'none' | 'overdue' | 'yesterday' | 'today' | 'future' | 'done'. */
  deadlineState?: string;
  /** "Snarest" (phase 6): an open follow-up from an inspection without a deadline. */
  asap?: boolean;
}

/** One row of a task's timeline (spec §14). */
export interface AdhocEventModel {
  id: number;
  type: number;
  actorKind: AdhocActorKind;
  actorSiteId: number | null;
  actorUserId: number | null;
  actorName: string;
  occurredAt: string;
  channel: number;
  addedSiteIds: number[];
  removedSiteIds: number[];
  addedGroupIds: number[];
  removedGroupIds: number[];
  comment: string | null;
  folderPath: string | null;
  synthesized: boolean;
  /** A dispatch that removed the deadline ("Fjern frist" before Udsend). */
  deadlineCleared?: boolean;
}

export interface AdhocSeenModel {
  name: string;
  at: string;
}

/**
 * A photo attached to a task. `id` is the owning `AdhocTaskPhoto` row's PK
 * (what GET/DELETE photos/{id} addresses), not the underlying SDK
 * UploadedData id.
 */
export interface AdhocTaskPhotoModel {
  id: number;
  contentType: string;
}

export interface AdhocCommentModel {
  authorWorkerId: number;
  createdAt: string;
  text: string;
  /** M6: the real author; authorWorkerId is 0 for a web user without a site. */
  authorName?: string;
  authorKind?: AdhocActorKind;
  authorUserId?: number | null;
}

export interface AdhocAssignmentLogModel {
  changedByWorkerId: number;
  changedAt: string;
  fromWorkerIds: number[];
  toWorkerIds: number[];
}

/** Body for `POST {id}/completed`. */
export interface AdhocSetCompletedModel {
  completed: boolean;
  completedByWorkerId?: number | null;
}

/** Body for `POST {id}/comments`. */
export interface AdhocCommentCreateModel {
  text: string;
}

/** Body for `POST {id}/copy` (M5/P3). */
export interface AdhocCopyTaskModel {
  includeComments: boolean;
}
