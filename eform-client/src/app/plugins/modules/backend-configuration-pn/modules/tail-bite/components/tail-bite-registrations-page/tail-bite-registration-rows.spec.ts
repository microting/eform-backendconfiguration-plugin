import {describe, it, expect} from 'vitest';
import {TailBiteLocationNode, TailBiteRegistrationList, TailBiteRegistrationListItem} from '../../../../models';
import {registrationGallery, registrationRows} from './tail-bite-registration-rows';

const item = (over: Partial<TailBiteRegistrationListItem> = {}): TailBiteRegistrationListItem => ({
  registrationId: 1, effectiveAt: '2026-10-01T06:12:00Z', siteId: 7, siteName: 'Mette Holm', comment: null,
  pens: [{locationId: 3, minor: 2, severe: 1}], actionTypeIds: [], photoCount: 0, cancelled: false, cancelReason: null,
  imported: false, legacyRawText: null, outbreakIds: [], ...over,
});

const list = (items: TailBiteRegistrationListItem[], over: Partial<TailBiteRegistrationList> = {}): TailBiteRegistrationList =>
  ({total: items.length, items, actionTypes: [], photos: [], ...over});

describe('registrationRows', () => {
  const nodes: TailBiteLocationNode[] = [
    {id: 1, parentId: null, name: 'Ejendom', depth: 0, sortOrder: 0, qrCode: 'a', removed: false},
    {id: 2, parentId: 1, name: 'Stald A', depth: 1, sortOrder: 0, qrCode: 'b', removed: false},
    {id: 3, parentId: 2, name: 'Sti 301', depth: 2, sortOrder: 0, qrCode: 'c', removed: false},
    {id: 4, parentId: 2, name: 'Sti 302', depth: 2, sortOrder: 1, qrCode: 'd', removed: true},
  ];

  it('joins the pens as paths and sums their counts', () => {
    const [row] = registrationRows(list([item({pens: [{locationId: 3, minor: 2, severe: 1}, {locationId: 4, minor: 1, severe: 0}]})]),
      nodes, [], 'Deleted location');
    expect(row.location).toBe('Stald A › Sti 301, Stald A › Sti 302');
    expect([row.minor, row.severe]).toEqual([3, 1]);
    expect(row.effectiveAt!.toISOString()).toBe('2026-10-01T06:12:00.000Z');
  });

  it('names unknown locations and deleted action types, and shows unknown counts for an imported registration', () => {
    const [row] = registrationRows(list([item({pens: [{locationId: 99, minor: 0, severe: 0}], actionTypeIds: [5, 6, 7], imported: true})],
      {actionTypes: [{id: 6, name: 'Kæder'}]}), nodes, [{id: 5, name: 'Halm'}], 'Deleted location');
    expect(row.location).toBe('Deleted location');
    expect(row.actions).toBe('Halm, Kæder, #7');
    expect([row.minor, row.severe]).toEqual([null, null]);
    expect(row.imported).toBe(true);
  });

  it('gives each registration its photos, none to a cancelled one, and lists them for the viewer', () => {
    const rows = registrationRows(list([item(), item({registrationId: 2, cancelled: true})], {
      photos: [{photoUuid: 'a', registrationId: 1}, {photoUuid: 'b', registrationId: 1}, {photoUuid: 'c', registrationId: 2}],
    }), nodes, [], 'Deleted location');
    expect(rows.map((r) => r.photos)).toEqual([['a', 'b'], []]);
    expect(registrationGallery(rows).map((g) => [g.uuid, g.pens])).toEqual([['a', 'Stald A › Sti 301'], ['b', 'Stald A › Sti 301']]);
  });
});
