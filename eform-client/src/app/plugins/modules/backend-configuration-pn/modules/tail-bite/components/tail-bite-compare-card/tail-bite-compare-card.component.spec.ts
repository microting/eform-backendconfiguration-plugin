import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of, throwError} from 'rxjs';
import {TailBiteCompareReport} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteCompareCardComponent} from './tail-bite-compare-card.component';

const report: TailBiteCompareReport = {
  weeks: ['2026-09-06T22:00:00Z'],
  properties: [{
    propertyId: 3, name: 'Eksempelgården I/S', bitten: 10, severe: 4, shareSevere: 0.4, per100PerWeek: null, per100Missing: true,
    outbreaks: 2, medianDaysToClose: 3,
  }],
};

describe('TailBiteCompareCardComponent', () => {
  let getCompareReport: Mock;
  let component: TailBiteCompareCardComponent;

  beforeEach(() => {
    getCompareReport = vi.fn().mockReturnValue(of({success: true, model: report}));
    TestBed.configureTestingModule({
      providers: [{provide: BackendConfigurationPnTailBiteService, useValue: {getCompareReport}}],
    });
    component = TestBed.runInInjectionContext(() => new TailBiteCompareCardComponent());
    component.ngOnInit();
  });

  afterEach(() => component.ngOnDestroy());

  it('loads the last 12 weeks', () => {
    expect(getCompareReport).toHaveBeenCalledWith(12);
    expect(component.report).toBe(report);
  });

  it('asks again only for another period', () => {
    component.setWeeks(52);
    expect(getCompareReport).toHaveBeenLastCalledWith(52);
    component.setWeeks(52);
    expect(getCompareReport).toHaveBeenCalledTimes(2);
  });

  it('offers 4, 12, 26 and 52 weeks', () => {
    expect(component.periods.map((p) => p.weeks)).toEqual([4, 12, 26, 52]);
  });

  it('shows nothing after a refused or failed request', () => {
    getCompareReport.mockReturnValueOnce(of({success: false, message: 'Not found or no access.'}));
    component.setWeeks(4);
    expect(component.report).toBeNull();
    getCompareReport.mockReturnValueOnce(throwError(() => new Error('500')));
    component.setWeeks(26);
    expect(component.report).toBeNull();
  });
});
