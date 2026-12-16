import {AdhocTaskModel} from './adhoc-task.model';

/** Body for `POST {id}/dispatch` (spec §13.1, C# `AdhocDispatchModel`). */
export interface AdhocDispatchModel {
  siteIds: number[];
  groupIds: number[];
  /** yyyy-MM-dd in the tenant zone; null keeps the task's deadline. */
  deadlineDate: string | null;
  deadlineTimeMinutes: number | null;
  /** True removes the deadline ("Fjern frist" before Udsend); deadlineDate null alone keeps it. */
  clearDeadline?: boolean;
  /** Written as a comment when not blank. */
  comment: string | null;
  /** The task's `editVersion` when the edit started; a stale one answers `edit_conflict`. */
  expectedEditVersion: number;
  clientRequestId: string;
}

/** The i18n toast (J9): `key` is AdhocToastDispatched, AdhocToastDispatchedNoDeadline or AdhocToastRedispatched. */
export interface AdhocToastModel {
  key: string;
  title: string;
  /** Group names, then worker names, ", "-joined. */
  list: string;
  /** 'dd.MM.yyyy' or 'dd.MM.yyyy kl. HH.mm'; '' without a deadline. */
  deadline: string;
}

export interface AdhocDispatchResultModel {
  task: AdhocTaskModel;
  toast: AdhocToastModel;
}
