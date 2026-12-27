import {
  WRITABLE_WORKER_FUNCTIONS,
  WorkerFunctionChange,
  WorkerFunctionsRow,
  WritableWorkerFunction,
} from './compliance-worker-functions.models';

/**
 * The draft of "Medarbejdere › Opsætning" (R12), pure: one entry per changed cell, keyed "siteId|fn". An entry is
 * always the opposite of what the worker has now; one back at the current value is dropped. A locked cell (the shared
 * save would refuse it) is never changed by a click, the column header or the row copy.
 */
export type WorkerFunctionsDraft = Record<string, WorkerFunctionChange>;

export interface WorkerFunctionsDraftResult {
  draft: WorkerFunctionsDraft;
  /** Locked cells a bulk action would have changed. */
  skipped: number;
}

export function workerDraftKey(siteId: number, fn: WritableWorkerFunction): string {
  return `${siteId}|${fn}`;
}

export function isWorkerCellLocked(row: WorkerFunctionsRow, fn: WritableWorkerFunction): boolean {
  return !!row.locks?.[fn];
}

/** What the cell shows: the draft's value, else the worker's. */
export function workerDraftValue(draft: WorkerFunctionsDraft, row: WorkerFunctionsRow, fn: WritableWorkerFunction)
  : boolean {
  return draft[workerDraftKey(row.siteId, fn)]?.value ?? row[fn];
}

/** Sets one cell; the draft is copied, never changed in place. A locked cell is left as it is. */
export function setWorkerDraftCell(draft: WorkerFunctionsDraft, row: WorkerFunctionsRow, fn: WritableWorkerFunction,
  value: boolean): WorkerFunctionsDraft {
  if (isWorkerCellLocked(row, fn)) {
    return draft;
  }
  const key = workerDraftKey(row.siteId, fn);
  const next = {...draft};
  if (value === row[fn]) {
    delete next[key];
  } else {
    next[key] = {siteId: row.siteId, fn, value};
  }
  return next;
}

export function toggleWorkerDraftCell(draft: WorkerFunctionsDraft, row: WorkerFunctionsRow,
  fn: WritableWorkerFunction): WorkerFunctionsDraft {
  return setWorkerDraftCell(draft, row, fn, !workerDraftValue(draft, row, fn));
}

/**
 * The column header (Skallen, N3): when every shown, unlocked cell is on, each is set off; otherwise each one that is
 * off is set on. Locked cells that would have changed are counted.
 */
export function setWorkerDraftColumn(draft: WorkerFunctionsDraft, rows: WorkerFunctionsRow[],
  fn: WritableWorkerFunction): WorkerFunctionsDraftResult {
  const open = rows.filter(row => !isWorkerCellLocked(row, fn));
  const target = !open.every(row => workerDraftValue(draft, row, fn));
  let next = draft;
  let skipped = 0;
  for (const row of rows) {
    if (isWorkerCellLocked(row, fn)) {
      skipped += workerDraftValue(draft, row, fn) === target ? 0 : 1;
    } else {
      next = setWorkerDraftCell(next, row, fn, target);
    }
  }
  return {draft: next, skipped};
}

/** "Kopiér række": the source row's writable values onto every other shown row, locked cells left as they are. */
export function copyWorkerDraftRow(draft: WorkerFunctionsDraft, rows: WorkerFunctionsRow[],
  source: WorkerFunctionsRow): WorkerFunctionsDraftResult {
  let next = draft;
  let skipped = 0;
  for (const row of rows) {
    if (row.siteId === source.siteId) {
      continue;
    }
    for (const fn of WRITABLE_WORKER_FUNCTIONS) {
      const target = workerDraftValue(draft, source, fn);
      if (isWorkerCellLocked(row, fn)) {
        skipped += workerDraftValue(draft, row, fn) === target ? 0 : 1;
      } else {
        next = setWorkerDraftCell(next, row, fn, target);
      }
    }
  }
  return {draft: next, skipped};
}

/**
 * The draft against a fresh read: an entry is kept only while its worker is listed, its cell is not locked and its
 * value still differs from what the worker has.
 */
export function pruneWorkerDraft(draft: WorkerFunctionsDraft, rows: WorkerFunctionsRow[]): WorkerFunctionsDraft {
  const bySite = new Map(rows.map(row => [row.siteId, row]));
  const next: WorkerFunctionsDraft = {};
  for (const [key, entry] of Object.entries(draft)) {
    const row = bySite.get(entry.siteId);
    if (row && !isWorkerCellLocked(row, entry.fn) && row[entry.fn] !== entry.value) {
      next[key] = entry;
    }
  }
  return next;
}

/** "+n · −m i kladden på k medarbejdere". */
export function workerDraftTotals(draft: WorkerFunctionsDraft): {plus: number; minus: number; workers: number} {
  const entries = Object.values(draft);
  return {
    plus: entries.filter(x => x.value).length,
    minus: entries.filter(x => !x.value).length,
    workers: new Set(entries.map(x => x.siteId)).size,
  };
}

/** The PUT's changes, by worker, then in the column order. */
export function workerDraftChanges(draft: WorkerFunctionsDraft): WorkerFunctionChange[] {
  return Object.values(draft).sort((a, b) => a.siteId - b.siteId
    || WRITABLE_WORKER_FUNCTIONS.indexOf(a.fn) - WRITABLE_WORKER_FUNCTIONS.indexOf(b.fn));
}

/** A stored draft, or an empty one when it does not parse. */
export function parseWorkerDraft(stored: unknown): WorkerFunctionsDraft {
  if (!stored || typeof stored !== 'object' || Array.isArray(stored)) {
    return {};
  }
  const draft: WorkerFunctionsDraft = {};
  for (const e of Object.values(stored as Record<string, unknown>)) {
    if (!isWorkerChange(e)) {
      return {};
    }
    draft[workerDraftKey(e.siteId, e.fn)] = {siteId: e.siteId, fn: e.fn, value: e.value};
  }
  return draft;
}

function isWorkerChange(x: unknown): x is WorkerFunctionChange {
  const e = x as Partial<WorkerFunctionChange> | null;
  return !!e && Number.isInteger(e.siteId) && typeof e.value === 'boolean'
    && WRITABLE_WORKER_FUNCTIONS.includes(e.fn as WritableWorkerFunction);
}
