/**
 * Mirrors C# `AdhocTaskCreateModel` - the fields a client submits on
 * `CreateTask`/`UpdateTask`, i.e. everything on `AdhocTaskModel` except the
 * server-stamped fields (id, createdBy, createdAt, completedBy, completedAt,
 * archivedAt, assignmentLog, comments).
 */
export interface AdhocTaskCreateModel {
  title: string;
  description: string;
  urgent: boolean;

  propertyId: number;
  areaId: number | null;

  tagIds: number[];

  /**
   * Ids of already-uploaded `AdhocTaskPhoto` rows to keep attached. On
   * create this is always effectively empty (a photo can only be uploaded,
   * via `uploadPhoto`, against an existing task id). On update this is the
   * reconciliation set: any existing photo row for the task whose id is
   * missing from this list is soft-deleted server-side, if the caller uploaded it.
   * `null` = leave the photos alone (the drawer removes photos explicitly with `removePhoto`).
   */
  photoIds: number[] | null;

  visibleFrom: string | null;
  deadline: string | null;

  visibleReminder: boolean;
  deadlineReminder: boolean;
  deadlineReminderRepeat: number;
  visibleReminderTimeMinutes: number;
  deadlineReminderTimeMinutes: number;

  executionRule: number;
  /** `null` on update = leave the assignees alone. */
  assignedWorkerIds: number[] | null;

  // --- M6 (spec §17.1); applied by the server from their slice. ---
  clientRequestId?: string | null;
  groupIds?: number[];
  /** yyyy-MM-dd in the tenant zone. */
  deadlineDate?: string | null;
  deadlineTimeMinutes?: number | null;
  folderId?: number | null;
  skipPhotoReconcile?: boolean;
  skipAssigneeReconcile?: boolean;
  /** The task's `editVersion` when the edit started, 0 included (a fresh task is at 0); a stale one answers `edit_conflict`. */
  expectedEditVersion?: number;
}
