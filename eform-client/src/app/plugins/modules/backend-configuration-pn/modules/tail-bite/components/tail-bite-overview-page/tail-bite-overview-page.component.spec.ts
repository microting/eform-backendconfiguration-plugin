import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {ActivatedRoute, convertToParamMap} from '@angular/router';
import {BehaviorSubject, Subject, of, throwError} from 'rxjs';
import {TailBiteOverview} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteOverviewPageComponent} from './tail-bite-overview-page.component';

const model = (minor: number): TailBiteOverview => ({
  weeks: [{weekStart: '2026-11-30'}],
  kpis: {
    last7: {minor, severe: 0},
    per100Last7: {value: null, locationsWithCount: 0, locationsTotal: 1},
    openOutbreaks: {count: 0, withoutAssessment: 0},
    followUpsOverdue: {count: 0, oldestFollowUpDate: null},
  },
  heat: [{locationId: 2, parentId: 1, name: 'Stald A', depth: 1, weekly: [minor], total: minor, pigs: null}],
  weekly: [{weekStart: '2026-11-30', minor, severe: 0}],
  openOutbreaks: [],
});
const tree = {success: true, model: {propertyId: 3, treeVersion: 1, locations: [], actionTypes: []}};

describe('TailBiteOverviewPageComponent', () => {
  let getOverview: Mock;
  let getTree: Mock;
  let params: BehaviorSubject<ReturnType<typeof convertToParamMap>>;
  let component: TailBiteOverviewPageComponent;

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 2, 10, 0)); // Wednesday 2 December 2026
    getOverview = vi.fn().mockReturnValue(of({success: true, model: model(3)}));
    getTree = vi.fn().mockReturnValue(of(tree));
    params = new BehaviorSubject(convertToParamMap({propertyId: '3'}));
    TestBed.configureTestingModule({
      providers: [
        {provide: BackendConfigurationPnTailBiteService, useValue: {getOverview, getTree}},
        {provide: ActivatedRoute, useValue: {queryParamMap: params}},
      ],
    });
    component = TestBed.runInInjectionContext(() => new TailBiteOverviewPageComponent());
    component.ngOnInit();
  });

  afterEach(() => {
    component.ngOnDestroy();
    vi.useRealTimers();
  });

  it('loads the last 12 weeks of the property in the URL', () => {
    expect(component.weeks).toBe(12);
    expect(getOverview).toHaveBeenCalledWith(3, '2026-09-16');
    expect(getTree).toHaveBeenCalledWith(3);
    expect(component.heat.map((r) => r.total)).toEqual([3]);
    expect(component.total).toBe(3);
  });

  it('asks again for another period, and for another property', () => {
    component.setWeeks(52);
    expect(getOverview).toHaveBeenLastCalledWith(3, '2025-12-10');
    params.next(convertToParamMap({propertyId: '4'}));
    expect(getOverview).toHaveBeenLastCalledWith(4, '2025-12-10');
    component.setWeeks(52);
    expect(getOverview).toHaveBeenCalledTimes(3);
  });

  it('drops the answer of an older request', () => {
    const slow = new Subject<unknown>();
    getOverview.mockReturnValueOnce(slow);
    component.setWeeks(4);
    getOverview.mockReturnValueOnce(of({success: true, model: model(9)}));
    component.setWeeks(26);
    slow.next({success: true, model: model(1)});
    slow.complete();
    expect(component.overview?.kpis.last7.minor).toBe(9);
  });

  it('shows nothing after a refused or failed request', () => {
    getOverview.mockReturnValueOnce(of({success: false, message: 'Not found or no access.'}));
    component.setWeeks(4);
    expect(component.overview).toBeNull();
    expect(component.heat).toEqual([]);
    getOverview.mockReturnValueOnce(throwError(() => new Error('500')));
    component.setWeeks(26);
    expect(component.overview).toBeNull();
  });
});
