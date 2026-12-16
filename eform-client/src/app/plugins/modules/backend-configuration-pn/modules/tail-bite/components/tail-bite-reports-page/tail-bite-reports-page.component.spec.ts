import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {ActivatedRoute, convertToParamMap} from '@angular/router';
import {BehaviorSubject, of, throwError} from 'rxjs';
import {TailBiteFactor, TailBiteFactorReport} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteReportsPageComponent, toFactorRows} from './tail-bite-reports-page.component';

const report = (assessed: number, ...factors: [TailBiteFactor, number][]): TailBiteFactorReport => ({
  from: '2025-09-30T22:00:00Z', to: '2026-10-01T07:00:00Z', outbreaks: assessed + 1, assessed, notAssessed: 1,
  factors: factors.map(([factor, yes]) => ({factor, yes})),
});

describe('toFactorRows', () => {
  it('keeps the server order and names each row by its factor', () => {
    const rows = toFactorRows(report(4, [TailBiteFactor.Feed, 3], [TailBiteFactor.ActivityMaterial, 1], [TailBiteFactor.Water, 0]));
    expect(rows).toEqual([
      {key: 'Feed', label: 'Feed and feeding', yes: 3, percent: 75},
      {key: 'ActivityMaterial', label: 'Rooting and activity material', yes: 1, percent: 25},
      {key: 'Water', label: 'Water supply', yes: 0, percent: 0},
    ]);
  });

  it('draws empty bars when no outbreak is assessed', () => {
    expect(toFactorRows(report(0, [TailBiteFactor.Health, 0]))[0].percent).toBe(0);
  });
});

describe('TailBiteReportsPageComponent', () => {
  let getFactorReport: Mock;
  let params: BehaviorSubject<ReturnType<typeof convertToParamMap>>;
  let component: TailBiteReportsPageComponent;

  beforeEach(() => {
    getFactorReport = vi.fn().mockReturnValue(of({success: true, model: report(1, [TailBiteFactor.Feed, 1])}));
    params = new BehaviorSubject(convertToParamMap({propertyId: '3'}));
    TestBed.configureTestingModule({
      providers: [
        {provide: BackendConfigurationPnTailBiteService, useValue: {getFactorReport}},
        {provide: ActivatedRoute, useValue: {queryParamMap: params}},
      ],
    });
    component = TestBed.runInInjectionContext(() => new TailBiteReportsPageComponent());
    component.ngOnInit();
  });

  afterEach(() => component.ngOnDestroy());

  it('loads the last 12 months of the property in the URL', () => {
    expect(getFactorReport).toHaveBeenCalledWith(3, 12);
    expect(component.factorRows.map((r) => [r.key, r.yes])).toEqual([['Feed', 1]]);
  });

  it('asks again for another period, and for another property', () => {
    component.setMonths(24);
    expect(getFactorReport).toHaveBeenLastCalledWith(3, 24);
    params.next(convertToParamMap({propertyId: '4'}));
    expect(getFactorReport).toHaveBeenLastCalledWith(4, 24);
    component.setMonths(24);
    expect(getFactorReport).toHaveBeenCalledTimes(3);
  });

  it('links the authority report to the property in the URL', () => {
    expect(component.propertyId).toBe(3);
    params.next(convertToParamMap({propertyId: '4'}));
    expect(component.propertyId).toBe(4);
  });

  it('shows nothing after a refused or failed request', () => {
    getFactorReport.mockReturnValueOnce(of({success: false, message: 'Not found or no access.'}));
    component.setMonths(6);
    expect(component.report).toBeNull();
    expect(component.factorRows).toEqual([]);
    getFactorReport.mockReturnValueOnce(throwError(() => new Error('500')));
    component.setMonths(24);
    expect(component.report).toBeNull();
  });
});
