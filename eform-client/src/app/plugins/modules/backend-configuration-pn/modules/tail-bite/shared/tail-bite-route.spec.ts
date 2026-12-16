import {describe, it, expect} from 'vitest';
import {ActivatedRoute, UrlSegment, convertToParamMap} from '@angular/router';
import {BehaviorSubject} from 'rxjs';
import {
  TAIL_BITE_TABS,
  legacyTailBiteTarget,
  legacyTailBiteUrl,
  parseTailBiteUrl,
  propertyIdParam,
  visibleTailBiteTabs,
} from './tail-bite-route';

const base = '/plugins/backend-configuration-pn/tail-bite';

describe('tail-bite routes', () => {
  it.each([
    [`${base}/locations?propertyId=3`, 'locations', ['locations'], 3],
    [`${base}/overview?propertyId=3`, 'overview', ['overview'], 3],
    [`${base}/outbreaks/12?propertyId=3`, 'outbreaks', ['outbreaks', '12'], 3],
    [`${base}/action-types?x=1&propertyId=14#top`, 'action-types', ['action-types'], 14],
    [`${base}/rules`, 'rules', ['rules'], null],
    [`${base}/rules?propertyId=abc`, 'rules', ['rules'], null],
    [`${base}/rules?propertyId=0`, 'rules', ['rules'], null],
    [`${base}?propertyId=3`, null, [], 3],
    [base, null, [], null],
    [`${base}/rulesfoo?propertyId=3`, null, ['rulesfoo'], 3],
  ])('parses %s', (url, page, segments, propertyId) => {
    expect(parseTailBiteUrl(url)).toEqual({page, segments, propertyId});
  });

  it.each(TAIL_BITE_TABS.map((t) => t.path))('parses every page in the page list: %s', (page) => {
    expect(parseTailBiteUrl(`${base}/${page}?propertyId=5`)).toEqual({page, segments: [page], propertyId: 5});
  });

  it('lists the pages in the order of the Halebid menu children', () => {
    expect(TAIL_BITE_TABS.map((t) => t.path))
      .toEqual(['overview', 'outbreaks', 'registrations', 'locations', 'rules', 'action-types', 'reports']);
  });

  it('hides only the manager-only pages (overview, outbreaks, registrations, reports) from a caller who is not a tail-bite manager', () => {
    expect(visibleTailBiteTabs(true).map((t) => t.path)).toEqual(['overview', 'outbreaks', 'registrations', 'locations', 'rules', 'action-types', 'reports']);
    expect(visibleTailBiteTabs(false).map((t) => t.path)).toEqual(['locations', 'rules', 'action-types']);
  });

  it('emits each valid ?propertyId= once', () => {
    const params = new BehaviorSubject(convertToParamMap({propertyId: '3'}));
    const seen: number[] = [];
    propertyIdParam({queryParamMap: params} as unknown as ActivatedRoute).subscribe((id) => seen.push(id));
    params.next(convertToParamMap({propertyId: '3'}));
    params.next(convertToParamMap({propertyId: 'x'}));
    params.next(convertToParamMap({propertyId: '4'}));
    expect(seen).toEqual([3, 4]);
  });

  describe('old links (tail-bite/<propertyId>/...)', () => {
    const segments = (...paths: string[]) => paths.map((p) => new UrlSegment(p, {}));

    it('matches a path that starts with a property id, and nothing else', () => {
      expect(legacyTailBiteUrl(segments('7', 'rules'))).toEqual({consumed: segments('7', 'rules')});
      expect(legacyTailBiteUrl(segments('7'))).toEqual({consumed: segments('7')});
      expect(legacyTailBiteUrl(segments('rules'))).toBeNull();
      expect(legacyTailBiteUrl(segments('outbreaks', '12'))).toBeNull();
      expect(legacyTailBiteUrl(segments('7abc'))).toBeNull();
      expect(legacyTailBiteUrl([])).toBeNull();
    });

    it.each([
      [['7', 'rules'], [base, 'rules']],
      [['7', 'outbreaks', '12'], [base, 'outbreaks', '12']],
      [['7'], [base, 'overview']],
      [['7', 'nonsense'], [base, 'overview']],
    ])('sends %j to the same page with the property as ?propertyId=', (from, commands) => {
      expect(legacyTailBiteTarget(from, {x: '1'})).toEqual({commands, queryParams: {x: '1', propertyId: '7'}});
    });
  });
});
