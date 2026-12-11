import {describe, it, expect} from 'vitest';
import {
  adhocAssigneeText,
  adhocDeadlineChip,
  adhocEffectiveStatus,
  adhocEventText,
  adhocStatusChip,
  isVisibleAdhocEvent,
  radioKeyTarget,
  resolveAreaName,
  resolvePropertyName,
  resolveTagNames,
  resolveWorkerName,
  resolveWorkerNames,
} from './adhoc-display.util';
import {AdhocEventModel, AdhocMeModel, AdhocTaskModel, AdhocTaskStatus, AdhocWorkerModel} from '../../models';

/** A TranslateService stand-in: returns the key with its params, so the test reads what was asked for. */
const t = {
  instant: (key: string, params?: Record<string, string>) =>
    params ? `${key} ${Object.entries(params).map(([k, v]) => `${k}=${v}`).join('|')}` : key,
} as any;

function event(overrides: Partial<AdhocEventModel>): AdhocEventModel {
  return {
    id: 1,
    type: 3,
    actorKind: 0,
    actorSiteId: 7,
    actorUserId: null,
    actorName: 'Jane Doe',
    // 13:05 UTC = 14:05 in Copenhagen (CET) and 13:05 in London.
    occurredAt: '2027-01-15T13:05:00Z',
    channel: 0,
    addedSiteIds: [],
    removedSiteIds: [],
    addedGroupIds: [],
    removedGroupIds: [],
    comment: null,
    folderPath: null,
    synthesized: false,
    ...overrides,
  };
}

const viewer: AdhocMeModel = {
  actorKind: 1, siteId: null, userId: 99, name: 'John Doe', role: 'leader', propertyIds: [], timeZone: 'Europe/Copenhagen',
};

describe('adhocEventText', () => {
  it('renders Edited with the actor name and time in the tenant zone', () => {
    expect(adhocEventText(event({type: 3}), viewer, t)).toContain('AdhocEventEdited name=Jane Doe|at=15.01 14.05|time=14.05');
    expect(adhocEventText(event({type: 3}), {...viewer, timeZone: 'Europe/London'}, t)).toContain('time=13.05');
  });

  it('renders "dig" for the viewer', () => {
    expect(adhocEventText(event({actorUserId: 99, actorSiteId: null}), viewer, t)).toContain('name=AdhocYou');
    expect(adhocEventText(event({actorSiteId: 5}), {...viewer, siteId: 5}, t)).toContain('name=AdhocYou');
  });

  it('lists the recipients by name', () => {
    const text = adhocEventText(event({type: 4, addedSiteIds: [5, 6], addedGroupIds: [3]}), viewer, t,
      (id) => (id === 5 ? 'Mette Hansen' : ''));
    expect(text).toContain('list=Mette Hansen, 6, #3');
  });

  it('redispatched_withoutRemovedOrComment_hasNoSuffixes', () => {
    const text = adhocEventText(event({type: 5, addedSiteIds: [5]}), viewer, t, () => 'Jane Doe');
    expect(text).toContain('AdhocEventRedispatched');
    expect(text).not.toContain('AdhocEventRemovedSuffix');
    expect(text).not.toContain('AdhocEventWithComment');
  });

  it('redispatched_withRemovedAndComment_hasBoth', () => {
    const text = adhocEventText(event({type: 5, addedSiteIds: [5], removedSiteIds: [6], comment: 'Husk stigen'}),
      viewer, t, (id) => (id === 6 ? 'John Smith' : 'Jane Doe'));
    expect(text).toContain('AdhocEventRemovedSuffix removed=John Smith');
    expect(text.endsWith('AdhocEventWithComment')).toBe(true);
  });

  it('dispatched_groupsByName_viaResolver', () => {
    const text = adhocEventText(event({type: 4, addedSiteIds: [5], addedGroupIds: [3, 4]}), viewer, t,
      () => 'Jane Doe', (id) => (id === 3 ? 'Teknik' : ''));
    expect(text).toContain('list=Jane Doe, Teknik, #4');
  });

  it('redispatched_deadlineCleared_saysTheDeadlineWent', () => {
    const text = adhocEventText(event({type: 5, addedSiteIds: [5], comment: 'x', deadlineCleared: true}), viewer, t, () => 'Jane Doe');
    expect(text.endsWith('AdhocEventWithCommentAdhocEventDeadlineCleared')).toBe(true);
    expect(adhocEventText(event({type: 4, addedSiteIds: [5]}), viewer, t)).not.toContain('AdhocEventDeadlineCleared');
  });

  it('seen_showsTime', () => {
    expect(adhocEventText(event({type: 13}), viewer, t)).toContain('AdhocEventSeen name=Jane Doe|at=15.01 14.05|time=14.05');
  });

  it('skips photo events', () => {
    expect(isVisibleAdhocEvent(event({type: 15}))).toBe(false);
    expect(isVisibleAdhocEvent(event({type: 16}))).toBe(false);
    expect(isVisibleAdhocEvent(event({type: 12}))).toBe(false);
    expect(adhocEventText(event({type: 15}), viewer, t)).toBe('');
    expect(isVisibleAdhocEvent(event({type: 1}))).toBe(true);
  });
});

describe('radioKeyTarget', () => {
  it('radioKeyTarget_cases', () => {
    expect(radioKeyTarget('ArrowRight', 0, 4)).toBe(1);
    expect(radioKeyTarget('ArrowDown', 3, 4)).toBe(0);
    expect(radioKeyTarget('ArrowLeft', 0, 4)).toBe(3);
    expect(radioKeyTarget('ArrowUp', 2, 4)).toBe(1);
    expect(radioKeyTarget('Home', 2, 4)).toBe(0);
    expect(radioKeyTarget('End', 0, 4)).toBe(3);
    expect(radioKeyTarget('Enter', 1, 4)).toBeNull();
    expect(radioKeyTarget('ArrowRight', 0, 0)).toBeNull();
  });
});

describe('name resolution', () => {
  const workers: AdhocWorkerModel[] = [
    {workerId: 100, displayName: 'Jane Doe', propertyIds: [1]},
    {workerId: 101, displayName: 'John Roe', propertyIds: [1]},
  ];

  it('resolves known ids and drops unknown ones', () => {
    expect(resolvePropertyName([{id: 1, name: 'Example Farm A/S'}], 1)).toBe('Example Farm A/S');
    expect(resolvePropertyName([{id: 1, name: 'Example Farm A/S'}], null)).toBe('');
    expect(resolveAreaName([{id: 10, propertyId: 1, name: 'Stald 1'}], 10)).toBe('Stald 1');
    expect(resolveWorkerName(workers, 999)).toBe('');
    expect(resolveWorkerNames(workers, [100, 999, 101])).toEqual(['Jane Doe', 'John Roe']);
    expect(resolveTagNames([{id: 5, name: 'Vedligehold', isUserTag: false}], [5, 6])).toEqual(['Vedligehold']);
  });
});

describe('list cells', () => {
  function row(overrides: Partial<AdhocTaskModel>): AdhocTaskModel {
    return {executionRule: 0, assignedWorkerIds: [], completed: false, archived: false, ...overrides} as AdhocTaskModel;
  }

  it('statusChip_eachStatus', () => {
    const chip = (status: AdhocTaskStatus | undefined, completed = false, archived = false) =>
      adhocStatusChip({status, completed, archived});
    expect(chip(AdhocTaskStatus.ToDistribute)).toEqual({cssClass: 'status-chip status-chip--afventer', labelKey: 'To distribute'});
    expect(chip(AdhocTaskStatus.New)).toEqual({cssClass: 'status-chip status-chip--afventer', labelKey: 'New'});
    expect(chip(AdhocTaskStatus.InProgress)).toEqual({cssClass: 'status-chip status-chip--info', labelKey: 'In progress'});
    expect(chip(AdhocTaskStatus.Done, true)).toEqual({cssClass: 'status-chip status-chip--aktiv', labelKey: 'Finished'});
    expect(chip(AdhocTaskStatus.Archived, true, true)).toEqual({cssClass: 'status-chip status-chip--neutral', labelKey: 'Archived task'});
    // Legacy rows without a status: the flags decide.
    expect(chip(undefined, false, true).labelKey).toBe('Archived task');
    expect(chip(AdhocTaskStatus.Unspecified, true).labelKey).toBe('Finished');
    expect(chip(undefined).labelKey).toBe('New');
  });

  it('effectiveStatus_readsLegacyFlags', () => {
    expect(adhocEffectiveStatus({status: AdhocTaskStatus.InProgress, completed: false, archived: false})).toBe(AdhocTaskStatus.InProgress);
    expect(adhocEffectiveStatus({status: undefined, completed: true, archived: false})).toBe(AdhocTaskStatus.Done);
    expect(adhocEffectiveStatus({status: AdhocTaskStatus.Unspecified, completed: false, archived: false})).toBe(AdhocTaskStatus.New);
  });

  it('deadlineChip_eachState', () => {
    expect(adhocDeadlineChip(row({deadlineState: 'none'}))).toEqual({cssClass: 'helper-text', labelKey: 'Not set'});
    expect(adhocDeadlineChip(row({}))).toEqual({cssClass: 'helper-text', labelKey: 'Not set'});
    expect(adhocDeadlineChip(row({deadlineState: 'done', deadlineDate: '2026-12-01'})))
      .toEqual({cssClass: 'status-chip status-chip--aktiv', labelKey: 'Finished'});
    expect(adhocDeadlineChip(row({deadlineState: 'overdue', deadlineDate: '2026-12-05'})))
      .toEqual({cssClass: 'badge badge-error', labelKey: 'Overdue', suffix: '05.12'});
    expect(adhocDeadlineChip(row({deadlineState: 'yesterday', deadlineDate: '2026-12-08'})))
      .toEqual({cssClass: 'badge badge-error', labelKey: 'Yesterday'});
    expect(adhocDeadlineChip(row({deadlineState: 'today', deadlineDate: '2026-12-09'})))
      .toEqual({cssClass: 'status-chip status-chip--neutral', labelKey: 'Today'});
    expect(adhocDeadlineChip(row({deadlineState: 'future', deadlineDate: '2026-12-24'})))
      .toEqual({cssClass: 'status-chip status-chip--neutral', suffix: '24.12'});
  });

  it('deadlineChip_snarest_isRedUntilDone', () => {
    expect(adhocDeadlineChip(row({asap: true, deadlineState: 'none'})))
      .toEqual({cssClass: 'badge badge-error', labelKey: 'AdhocAsap'});
    expect(adhocDeadlineChip(row({asap: true, deadlineState: 'done'})))
      .toEqual({cssClass: 'status-chip status-chip--aktiv', labelKey: 'Finished'});
    expect(adhocDeadlineChip(row({asap: false, deadlineState: 'none'})))
      .toEqual({cssClass: 'helper-text', labelKey: 'Not set'});
  });

  it('deadlineChip_appendsTheTime', () => {
    expect(adhocDeadlineChip(row({deadlineState: 'overdue', deadlineDate: '2026-12-05', deadlineTimeMinutes: 14 * 60 + 5})).suffix)
      .toBe('05.12 14.05');
    expect(adhocDeadlineChip(row({deadlineState: 'today', deadlineDate: '2026-12-09', deadlineTimeMinutes: 0})).suffix).toBe('00.00');
  });

  it('deadlineChip_dayIsNotShiftedByTheBrowserZone', () => {
    // A date-only string parsed by Date would land on the 31st west of UTC; the chip never builds a Date.
    expect(adhocDeadlineChip(row({deadlineState: 'future', deadlineDate: '2027-01-01'})).suffix).toBe('01.01');
  });

  it('assigneeText_groupsThenPeople_everyone_none', () => {
    const workers: AdhocWorkerModel[] = [{workerId: 100, displayName: 'Jane Doe', propertyIds: [1]}];
    expect(adhocAssigneeText(row({groupNames: ['Teknik'], assigneeNames: ['Søren Ærø']}), workers)).toBe('Teknik, Søren Ærø');
    expect(adhocAssigneeText(row({assignedWorkerIds: [100]}), workers)).toBe('Jane Doe');
    expect(adhocAssigneeText(row({executionRule: 1}), workers, 'Alle')).toBe('Alle');
    expect(adhocAssigneeText(row({executionRule: 1, assigneeNames: ['Jane Doe']}), workers, 'Alle')).toBe('Jane Doe');
    expect(adhocAssigneeText(row({}), workers)).toBe('');
  });
});
