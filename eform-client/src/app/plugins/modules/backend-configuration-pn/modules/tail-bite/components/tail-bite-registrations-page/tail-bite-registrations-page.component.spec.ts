import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {Overlay} from '@angular/cdk/overlay';
import {TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, convertToParamMap} from '@angular/router';
import {TranslateService} from '@ngx-translate/core';
import {BehaviorSubject, EMPTY, Subject, of, throwError} from 'rxjs';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteRegistrationsPageComponent} from './tail-bite-registrations-page.component';

describe('TailBiteRegistrationsPageComponent', () => {
  const tree = {propertyId: 3, treeVersion: 1, actionTypes: [], locations: [
    {id: 1, parentId: null, name: 'Ejendom', depth: 0, sortOrder: 0, qrCode: 'a', removed: false},
    {id: 2, parentId: 1, name: 'Stald A', depth: 1, sortOrder: 0, qrCode: 'b', removed: false},
  ]};
  const item = {
    registrationId: 9, effectiveAt: '2026-10-01T06:12:00Z', siteId: 7, siteName: 'Mette Holm', comment: null,
    pens: [{locationId: 2, minor: 1, severe: 0}], actionTypeIds: [], photoCount: 0, cancelled: false, cancelReason: null,
    imported: false, legacyRawText: null, outbreakIds: [5],
  };
  const page = (items: unknown[], total = items.length) => of({success: true, model: {total, items, actionTypes: [], photos: []}});
  let service: {getRegistrations: Mock; getTree: Mock; getPhotoBlob: Mock};
  let params: BehaviorSubject<ReturnType<typeof convertToParamMap>>;
  let component: TailBiteRegistrationsPageComponent;

  beforeEach(() => {
    service = {
      getRegistrations: vi.fn().mockReturnValue(page([item], 120)),
      getTree: vi.fn().mockReturnValue(of({success: true, model: tree})),
      getPhotoBlob: vi.fn(),
    };
    params = new BehaviorSubject(convertToParamMap({propertyId: '3'}));
    TestBed.configureTestingModule({
      providers: [
        {provide: BackendConfigurationPnTailBiteService, useValue: service},
        {provide: ActivatedRoute, useValue: {paramMap: params}},
        {provide: MatDialog, useValue: {}},
        {provide: Overlay, useValue: {}},
        {provide: TranslateService, useValue: {instant: (key: string) => key}},
      ],
    });
    component = TestBed.runInInjectionContext(() => new TailBiteRegistrationsPageComponent());
    component.ngOnInit();
  });

  afterEach(() => component.ngOnDestroy());

  const lastQuery = () => service.getRegistrations.mock.lastCall![1];

  it('loads the last 30 days of the property in the URL, first page, without cancelled ones', () => {
    expect(service.getRegistrations.mock.lastCall![0]).toBe(3);
    const query = lastQuery();
    expect(query).toEqual(expect.objectContaining({locationId: null, includeCancelled: false, page: 1, pageSize: 50}));
    expect(query.from).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    const days = (Date.parse(query.to) - Date.parse(query.from)) / 86400000;
    expect(Math.round(days)).toBe(29);
    expect(component.rows).toEqual([expect.objectContaining({registrationId: 9, location: 'Stald A', minor: 1, outbreakIds: [5]})]);
    expect(component.total).toBe(120);
    expect(component.loaded).toBe(true);
  });

  it('sends a changed filter from the first page, and the period as calendar days', () => {
    component.pageChanged({pageIndex: 1, pageSize: 50, length: 120});
    expect(lastQuery().page).toBe(2);
    component.setFilter({locationId: 2, showCancelled: true, from: new Date(2026, 8, 1), to: new Date(2026, 8, 30)});
    expect(lastQuery()).toEqual(expect.objectContaining({
      from: '2026-09-01', to: '2026-09-30', locationId: 2, includeCancelled: true, page: 1,
    }));
  });

  it('does not send a period that ends before it starts', () => {
    const calls = service.getRegistrations.mock.calls.length;
    component.setFilter({from: new Date(2026, 8, 30), to: new Date(2026, 8, 1)});
    expect(service.getRegistrations.mock.calls.length).toBe(calls);
  });

  it('keeps the rows and puts the filter back when a filtered load is refused, fails or completes empty (404)', () => {
    for (const answer of [of({success: false, message: 'Not found or no access.'}), throwError(() => new Error('offline')), EMPTY]) {
      service.getRegistrations.mockReturnValueOnce(answer);
      component.setFilter({locationId: 2});
      expect(component.rows).toHaveLength(1);
      expect(component.filter.locationId).toBeNull();
    }
  });

  it('drops an older answer that arrives after a newer request', () => {
    const slow = new Subject<unknown>();
    service.getRegistrations.mockReturnValueOnce(slow).mockReturnValueOnce(page([]));
    component.setFilter({showCancelled: true});
    component.setFilter({showCancelled: false});
    expect(component.rows).toEqual([]);
    slow.next({success: true, model: {total: 1, items: [item], actionTypes: [], photos: []}});
    slow.complete();
    expect(component.rows).toEqual([]);
  });

  it('starts empty with the default filter when the property changes', () => {
    component.setFilter({locationId: 2});
    service.getRegistrations.mockReturnValue(new Subject());
    params.next(convertToParamMap({propertyId: '4'}));
    expect(component.rows).toEqual([]);
    expect(component.loaded).toBe(false);
    expect(component.filter.locationId).toBeNull();
    expect(service.getRegistrations.mock.lastCall![0]).toBe(4);
  });
});
