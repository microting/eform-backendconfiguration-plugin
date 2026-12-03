import {describe, it, expect} from 'vitest';
import {ActivatedRoute, convertToParamMap} from '@angular/router';
import {BehaviorSubject} from 'rxjs';
import {TAIL_BITE_TABS, parseTailBiteUrl, propertyIdParam, visibleTailBiteTabs} from './tail-bite-route';

describe('tail-bite routes', () => {
  it.each([
    ['/plugins/backend-configuration-pn/tail-bite/3/locations', 3, 'locations'],
    ['/plugins/backend-configuration-pn/tail-bite/3/overview', 3, 'overview'],
    ['/plugins/backend-configuration-pn/tail-bite/3/outbreaks/12', 3, 'outbreaks'],
    ['/plugins/backend-configuration-pn/tail-bite/14/action-types?x=1', 14, 'action-types'],
    ['/plugins/backend-configuration-pn/tail-bite/14', 14, null],
    ['/plugins/backend-configuration-pn/tail-bite', null, null],
    ['/plugins/backend-configuration-pn/tail-bite/3/rulesfoo', 3, null],
    ['/plugins/backend-configuration-pn/tail-bite/3abc', null, null],
  ])('parses %s', (url, propertyId, tab) => {
    expect(parseTailBiteUrl(url)).toEqual({propertyId, tab});
  });

  it.each(TAIL_BITE_TABS.map((t) => t.path))('parses every tab in the tab list: %s', (tab) => {
    expect(parseTailBiteUrl(`/plugins/backend-configuration-pn/tail-bite/5/${tab}`)).toEqual({propertyId: 5, tab});
  });

  it('keeps the tab ids the Playwright page object and the e2e tests select by', () => {
    expect(TAIL_BITE_TABS.map((t) => [t.path, t.id])).toEqual([
      ['overview', 'tailBiteTabOverview'],
      ['outbreaks', 'tailBiteTabOutbreaks'],
      ['registrations', 'tailBiteTabRegistrations'],
      ['locations', 'tailBiteTabLocations'],
      ['rules', 'tailBiteTabRules'],
      ['action-types', 'tailBiteTabActionTypes'],
      ['reports', 'tailBiteTabReports'],
    ]);
  });

  it('hides only the manager-only tabs (overview, outbreaks, registrations, reports) from a caller who is not a tail-bite manager', () => {
    expect(visibleTailBiteTabs(true).map((t) => t.path)).toEqual(['overview', 'outbreaks', 'registrations', 'locations', 'rules', 'action-types', 'reports']);
    expect(visibleTailBiteTabs(false).map((t) => t.path)).toEqual(['locations', 'rules', 'action-types']);
  });

  it('emits each valid property id once', () => {
    const params = new BehaviorSubject(convertToParamMap({propertyId: '3'}));
    const seen: number[] = [];
    propertyIdParam({paramMap: params} as unknown as ActivatedRoute).subscribe((id) => seen.push(id));
    params.next(convertToParamMap({propertyId: '3'}));
    params.next(convertToParamMap({propertyId: 'x'}));
    params.next(convertToParamMap({propertyId: '4'}));
    expect(seen).toEqual([3, 4]);
  });
});
