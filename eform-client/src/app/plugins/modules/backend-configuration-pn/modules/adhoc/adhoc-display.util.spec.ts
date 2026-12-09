import {describe, it, expect} from 'vitest';
import {adhocEventText, isVisibleAdhocEvent, radioKeyTarget} from './adhoc-display.util';
import {AdhocEventModel, AdhocMeModel} from '../../models';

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
