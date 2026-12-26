import {describe, expect, it} from 'vitest';
import {WorkerListRow} from './compliance-workers.models';
import {
  MiljoeteamStatusModel,
  WorkerGroupOpenTasks,
  WorkerGroupRow,
  bannerHeading,
  coverageText,
  groupSubtitle,
  miljoeteamCandidates,
} from './compliance-worker-groups.models';

const member = (siteId: number, name: string) => ({siteId, name, initials: null, roleName: null});
const tasks = (...names: string[]): WorkerGroupOpenTasks => ({
  propertyId: 3, propertyName: 'Hedegård', count: 2, members: names.map((n, i) => member(i + 1, n)),
});
const group = (overrides: Partial<WorkerGroupRow>): WorkerGroupRow => ({
  tagId: 7, name: 'Foder', description: null, kind: 'normal', locked: false, members: [], openTasks: [], ...overrides,
});

describe('compliance worker groups models', () => {
  it('coverageText: nobody, only one, or the names', () => {
    expect(coverageText(tasks())).toEqual({key: 'Compliance groups: Nobody'});
    expect(coverageText(tasks('Mette Lund'))).toEqual(
      {key: 'Compliance groups: Only {{name}} – consider one more', params: {name: 'Mette Lund'}});
    expect(coverageText(tasks('Mette Lund', 'Ivan Petrenko'))).toEqual(
      {key: 'Compliance groups: {{names}}', params: {names: 'Mette Lund, Ivan Petrenko'}});
  });

  it('groupSubtitle: the single-cover warning wins, else the Ansvarsområde up to its first "." or ","', () => {
    expect(groupSubtitle(group({openTasks: [tasks('Mette Lund')], description: 'Fodring. Og mere'})))
      .toEqual({key: 'Compliance groups: Only one can solve the tasks on a property'});
    expect(groupSubtitle(group({description: 'Fodring, silo og vand'}))).toBe('Fodring');
    expect(groupSubtitle(group({description: ' Fodring '}))).toBe('Fodring');
    expect(groupSubtitle(group({description: '  '}))).toBeNull();
    expect(groupSubtitle(group({openTasks: [tasks('A', 'B'), tasks()]}))).toBeNull();
  });

  it('bannerHeading: one property or many', () => {
    const status = (n: number): MiljoeteamStatusModel => ({
      state: 'ok', tagId: 1, name: 'Miljøteam', propertyCount: 5,
      without: Array.from({length: n}, (_, i) => ({id: i, name: `P${i}`, city: null})),
    });
    expect(bannerHeading(status(1))).toEqual({key: 'Compliance groups: 1 property lacks a worker from Miljøteam'});
    expect(bannerHeading(status(3))).toEqual(
      {key: 'Compliance groups: {{count}} properties lack a worker from Miljøteam', params: {count: 3}});
  });

  it('miljoeteamCandidates: members of Miljøteam are left out; the rest split by access to the property', () => {
    const row = (siteId: number, tagIds: number[], propertyIds: number[]) => ({
      siteId, tags: tagIds.map(id => ({id, name: ''})), properties: propertyIds.map(id => ({id, name: '', city: null})),
    }) as unknown as WorkerListRow;
    const result = miljoeteamCandidates([row(1, [9], [3]), row(2, [], [3]), row(3, [7], [4])], 9, 3);
    expect(result.withAccess.map(r => r.siteId)).toEqual([2]);
    expect(result.others.map(r => r.siteId)).toEqual([3]);
  });
});
