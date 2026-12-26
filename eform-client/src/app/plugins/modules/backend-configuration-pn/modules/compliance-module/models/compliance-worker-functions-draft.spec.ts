import {describe, expect, it} from 'vitest';
import {
  copyWorkerDraftRow,
  parseWorkerDraft,
  pruneWorkerDraft,
  setWorkerDraftColumn,
  toggleWorkerDraftCell,
  workerDraftChanges,
  workerDraftTotals,
  workerDraftValue,
} from './compliance-worker-functions-draft';
import {WorkerFunctionsRow, matchesWorkerSearch} from './compliance-worker-functions.models';

function row(siteId: number, values: Partial<WorkerFunctionsRow> = {}): WorkerFunctionsRow {
  return {
    siteId, firstName: 'Mette', lastName: `Lund ${siteId}`, initials: 'MLU', employeeNo: `${1000 + siteId}`,
    roleId: 1, roleName: 'Medarbejder', tagIds: [], compliance: true, adhoc: false, archive: false, halebid: false,
    chemical: false, timeRegistration: false, locks: {}, ...values,
  };
}

describe('the worker functions draft (R12)', () => {
  it('keeps a changed cell and drops it again when it is back at the worker\'s value', () => {
    const a = row(1);
    const once = toggleWorkerDraftCell({}, a, 'adhoc');
    expect(once['1|adhoc']).toEqual({siteId: 1, fn: 'adhoc', value: true});
    expect(workerDraftValue(once, a, 'adhoc')).toBe(true);
    expect(toggleWorkerDraftCell(once, a, 'adhoc')).toEqual({});
  });

  it('never changes a locked cell', () => {
    const locked = row(1, {locks: {archive: 'Arkiv kræver en e-mail til login.'}});
    expect(toggleWorkerDraftCell({}, locked, 'archive')).toEqual({});
  });

  it('the column header sets every unlocked cell on, then off, and counts the locked ones it skipped', () => {
    const rows = [row(1), row(2, {chemical: true}), row(3, {locks: {chemical: 'Medarbejderen har ingen ejendom.'}})];
    const on = setWorkerDraftColumn({}, rows, 'chemical');
    expect(rows.map(r => workerDraftValue(on.draft, r, 'chemical'))).toEqual([true, true, false]);
    expect(on.skipped).toBe(1);
    const off = setWorkerDraftColumn(on.draft, rows, 'chemical');
    expect(rows.map(r => workerDraftValue(off.draft, r, 'chemical'))).toEqual([false, false, false]);
    expect(off.skipped).toBe(0);
  });

  it('copies a row onto every other shown row, except locked cells', () => {
    const source = row(1, {adhoc: true, archive: true});
    const other = row(2, {locks: {archive: 'Arkiv kræver en e-mail til login.'}});
    const result = copyWorkerDraftRow({}, [source, other], source);
    expect(workerDraftChanges(result.draft)).toEqual([{siteId: 2, fn: 'adhoc', value: true}]);
    expect(result.skipped).toBe(1);
  });

  it('prunes entries of a worker gone, of a cell now locked and of a cell already at its value', () => {
    const draft = {
      '1|adhoc': {siteId: 1, fn: 'adhoc' as const, value: true},
      '2|adhoc': {siteId: 2, fn: 'adhoc' as const, value: true},
      '3|adhoc': {siteId: 3, fn: 'adhoc' as const, value: true},
      '4|chemical': {siteId: 4, fn: 'chemical' as const, value: true},
    };
    const rows = [row(1), row(2, {adhoc: true}), row(3, {locks: {adhoc: 'Medarbejderen har ingen ejendom.'}})];
    expect(Object.keys(pruneWorkerDraft(draft, rows))).toEqual(['1|adhoc']);
  });

  it('counts plus, minus and workers, and lists the changes by worker in the column order', () => {
    const draft = {
      '2|chemical': {siteId: 2, fn: 'chemical' as const, value: false},
      '2|adhoc': {siteId: 2, fn: 'adhoc' as const, value: true},
      '1|archive': {siteId: 1, fn: 'archive' as const, value: true},
    };
    expect(workerDraftTotals(draft)).toEqual({plus: 2, minus: 1, workers: 2});
    expect(workerDraftChanges(draft).map(x => `${x.siteId}|${x.fn}`)).toEqual(['1|archive', '2|adhoc', '2|chemical']);
  });

  it('drops a stored draft that does not parse', () => {
    expect(parseWorkerDraft('nonsense')).toEqual({});
    expect(parseWorkerDraft({a: {siteId: 1, fn: 'eboard', value: true}})).toEqual({});
    expect(parseWorkerDraft({x: {siteId: 1, fn: 'adhoc', value: true}}))
      .toEqual({'1|adhoc': {siteId: 1, fn: 'adhoc', value: true}});
  });

  it('searches name, initials and employee number, ignoring case', () => {
    const r = row(5);
    expect(matchesWorkerSearch(r, 'lund 5')).toBe(true);
    expect(matchesWorkerSearch(r, 'mlu')).toBe(true);
    expect(matchesWorkerSearch(r, '1005')).toBe(true);
    expect(matchesWorkerSearch(r, 'Holm')).toBe(false);
  });
});
