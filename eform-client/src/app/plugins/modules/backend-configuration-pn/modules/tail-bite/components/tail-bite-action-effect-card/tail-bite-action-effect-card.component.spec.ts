import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {ActivatedRoute, convertToParamMap} from '@angular/router';
import {BehaviorSubject, of, throwError} from 'rxjs';
import {TailBiteActionEffectReport} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteActionEffectCardComponent} from './tail-bite-action-effect-card.component';

const report: TailBiteActionEffectReport = {
  from: '2025-09-30T22:00:00Z', to: '2026-10-01T07:00:00Z',
  actions: [{actionTypeId: 5, name: 'Halm', deleted: false, used: 3, medianDays: 4, noNewBites: 1}],
};

describe('TailBiteActionEffectCardComponent', () => {
  let getActionEffectReport: Mock;
  let params: BehaviorSubject<ReturnType<typeof convertToParamMap>>;
  let component: TailBiteActionEffectCardComponent;

  beforeEach(() => {
    getActionEffectReport = vi.fn().mockReturnValue(of({success: true, model: report}));
    params = new BehaviorSubject(convertToParamMap({propertyId: '3'}));
    TestBed.configureTestingModule({
      providers: [
        {provide: BackendConfigurationPnTailBiteService, useValue: {getActionEffectReport}},
        {provide: ActivatedRoute, useValue: {queryParamMap: params}},
      ],
    });
    component = TestBed.runInInjectionContext(() => new TailBiteActionEffectCardComponent());
    component.ngOnInit();
  });

  afterEach(() => component.ngOnDestroy());

  it('loads the last 12 months of the property in the URL', () => {
    expect(getActionEffectReport).toHaveBeenCalledWith(3, 12);
    expect(component.report).toBe(report);
  });

  it('asks again for another period, and for another property', () => {
    component.setMonths(6);
    expect(getActionEffectReport).toHaveBeenLastCalledWith(3, 6);
    params.next(convertToParamMap({propertyId: '4'}));
    expect(getActionEffectReport).toHaveBeenLastCalledWith(4, 6);
    component.setMonths(6);
    expect(getActionEffectReport).toHaveBeenCalledTimes(3);
  });

  it('shows nothing after a refused or failed request', () => {
    getActionEffectReport.mockReturnValueOnce(of({success: false, message: 'Not found or no access.'}));
    component.setMonths(6);
    expect(component.report).toBeNull();
    getActionEffectReport.mockReturnValueOnce(throwError(() => new Error('500')));
    component.setMonths(24);
    expect(component.report).toBeNull();
  });
});
