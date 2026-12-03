import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {NavigationEnd, Router} from '@angular/router';
import {Subject, of, throwError} from 'rxjs';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteLastProperty} from '../../shared/tail-bite-last-property';
import {TailBiteOpenCountService} from '../../shared/tail-bite-open-count';
import {TailBiteShellComponent} from './tail-bite-shell.component';

describe('TailBiteShellComponent', () => {
  const base = '/plugins/backend-configuration-pn/tail-bite';
  let router: {url: string; events: Subject<unknown>; navigate: Mock};
  let getMyProperties: Mock;
  let getOpenOutbreakCount: Mock;
  let component: TailBiteShellComponent;

  const create = (url: string) => {
    router = {url, events: new Subject(), navigate: vi.fn()};
    TestBed.configureTestingModule({
      providers: [
        {provide: Router, useValue: router},
        {provide: BackendConfigurationPnTailBiteService, useValue: {getMyProperties, getOpenOutbreakCount}},
      ],
    });
    component = TestBed.runInInjectionContext(() => new TailBiteShellComponent());
    component.ngOnInit();
  };

  const openCount = () => TestBed.inject(TailBiteOpenCountService);

  const navigateTo = (url: string) => {
    router.url = url;
    router.events.next(new NavigationEnd(1, url, url));
  };

  beforeEach(() => {
    // The caller's properties: the server returns only enabled ones where the caller is a worker (not 2 here);
    // the caller is a tail-bite manager of 1 and a plain worker on 3.
    getMyProperties = vi.fn().mockReturnValue(of({success: true, model: [
      {propertyId: 1, name: 'Ejendom Nord', enabled: true, isManager: true},
      {propertyId: 3, name: 'Ejendom Vest', enabled: true, isManager: false},
    ]}));
    getOpenOutbreakCount = vi.fn().mockReturnValue(of({success: true, model: {open: 2, withoutAssessment: 1}}));
  });

  afterEach(() => component.ngOnDestroy());

  it('takes the page and the property from the URL, titles the page, and follows later navigations', () => {
    create(`${base}/rules?propertyId=3`);
    expect(component.properties!.map((p) => p.propertyId)).toEqual([1, 3]);
    expect(component.propertyId).toBe(3);
    expect(component.page!.label).toBe('Outbreak rules');
    expect(router.navigate).not.toHaveBeenCalled();
    navigateTo(`${base}/locations?propertyId=1`);
    expect(component.propertyId).toBe(1);
    expect(component.page!.label).toBe('Locations and QR');
  });

  it('gives a page without a property (a menu click) the first property, keeping the page', () => {
    create(`${base}/overview`);
    expect(router.navigate).toHaveBeenCalledWith([base, 'overview'],
      {queryParams: {propertyId: 1}, queryParamsHandling: 'merge', replaceUrl: true});
    // No page while the property is written to the URL.
    expect(component.propertyId).toBeNull();
  });

  it('gives a menu click the property shown last, not the first', () => {
    create(`${base}/rules?propertyId=3`);
    navigateTo(`${base}/action-types`);
    expect(router.navigate).toHaveBeenCalledWith([base, 'action-types'],
      {queryParams: {propertyId: 3}, queryParamsHandling: 'merge', replaceUrl: true});
  });

  it('remembers the property shown', () => {
    create(`${base}/rules?propertyId=3`);
    expect(TestBed.inject(TailBiteLastProperty).propertyId).toBe(3);
  });

  it('replaces a property the caller cannot open (switched off, unknown, #1477) and keeps the page and its outbreak', () => {
    create(`${base}/outbreaks/12?propertyId=2`);
    expect(router.navigate).toHaveBeenCalledWith([base, 'outbreaks', '12'],
      {queryParams: {propertyId: 1}, queryParamsHandling: 'merge', replaceUrl: true});
  });

  it('leaves an outbreak page of an offered property alone', () => {
    create(`${base}/outbreaks/12?propertyId=1`);
    expect(router.navigate).not.toHaveBeenCalled();
    expect(component.propertyId).toBe(1);
    expect(component.page!.path).toBe('outbreaks');
  });

  it.each(['overview', 'outbreaks', 'outbreaks/12', 'registrations', 'reports'])('sends a plain worker from %s to Locations', (rest) => {
    create(`${base}/${rest}?propertyId=3`);
    expect(router.navigate).toHaveBeenCalledWith([base, 'locations'], {queryParams: {propertyId: 3}, replaceUrl: true});
    // No page under the hidden page while the redirect runs: it would only call endpoints that refuse the caller.
    expect(component.propertyId).toBeNull();
  });

  it('switches property on the same page, and from an outbreak to the new property\'s list', () => {
    create(`${base}/locations?propertyId=3`);
    component.select(1);
    expect(router.navigate).toHaveBeenLastCalledWith([base, 'locations'], {queryParams: {propertyId: 1}});
    navigateTo(`${base}/outbreaks/12?propertyId=1`);
    component.select(3);
    expect(router.navigate).toHaveBeenLastCalledWith([base, 'locations'], {queryParams: {propertyId: 3}});
  });

  it('switches from a manager-only page to a property the caller only works on, onto Locations', () => {
    create(`${base}/outbreaks?propertyId=1`);
    component.select(3);
    expect(router.navigate).toHaveBeenLastCalledWith([base, 'locations'], {queryParams: {propertyId: 3}});
  });

  it('ignores a pick of the property shown', () => {
    create(`${base}/rules?propertyId=3`);
    component.select(3);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('shows the empty state when the properties cannot be loaded', () => {
    getMyProperties.mockReturnValue(throwError(() => new Error('500')));
    create(`${base}/rules?propertyId=3`);
    expect(component.properties).toEqual([]);
    expect(component.propertyId).toBeNull();
  });

  it('shows only the empty state when the call is refused', () => {
    getMyProperties.mockReturnValue(of({success: false, message: 'x'}));
    create(`${base}/overview`);
    expect(component.properties).toEqual([]);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('shows only the empty state when the URL names a property but the caller has none', () => {
    getMyProperties.mockReturnValue(of({success: true, model: []}));
    create(`${base}/rules?propertyId=2`);
    expect(component.propertyId).toBeNull();
    expect(router.navigate).not.toHaveBeenCalled();
  });

  describe('open-outbreak chip in the Outbreaks title', () => {
    it('shows the open count on the Outbreaks pages of a property the caller manages', () => {
      create(`${base}/outbreaks?propertyId=1`);
      expect(getOpenOutbreakCount).toHaveBeenCalledWith(1);
      expect(component.openOutbreaks).toBe(2);
    });

    it('does not ask for the count on the other pages', () => {
      create(`${base}/locations?propertyId=1`);
      expect(getOpenOutbreakCount).not.toHaveBeenCalled();
    });

    it.each([
      ['the count is 0', () => of({success: true, model: {open: 0, withoutAssessment: 0}})],
      ['the call is refused', () => of({success: false, message: 'Not found or no access.'})],
      ['the call fails', () => throwError(() => new Error('500'))],
    ])('clears a shown count when %s', (_case, answer) => {
      create(`${base}/outbreaks?propertyId=1`);
      expect(component.openOutbreaks).toBe(2);
      getOpenOutbreakCount.mockReturnValue(answer());
      navigateTo(`${base}/outbreaks/12?propertyId=1`);
      expect(component.openOutbreaks).toBe(0);
    });

    it('refreshes on every navigation between the Outbreaks pages, so closing an outbreak updates it', () => {
      create(`${base}/outbreaks/12?propertyId=1`);
      expect(component.openOutbreaks).toBe(2);
      getOpenOutbreakCount.mockReturnValue(of({success: true, model: {open: 1, withoutAssessment: 0}}));
      navigateTo(`${base}/outbreaks?propertyId=1`);
      expect(getOpenOutbreakCount).toHaveBeenCalledTimes(2);
      expect(component.openOutbreaks).toBe(1);
    });

    it('drops a stale answer for the previous property, and does not show it while the new one loads', () => {
      getMyProperties.mockReturnValue(of({success: true, model: [
        {propertyId: 1, name: 'Ejendom Nord', enabled: true, isManager: true},
        {propertyId: 4, name: 'Ejendom Syd', enabled: true, isManager: true},
      ]}));
      const answers: Record<number, Subject<unknown>> = {1: new Subject(), 4: new Subject()};
      getOpenOutbreakCount.mockImplementation((id: number) => answers[id]);
      create(`${base}/outbreaks?propertyId=1`);
      navigateTo(`${base}/outbreaks?propertyId=4`);
      expect(component.openOutbreaks).toBe(0);
      answers[4].next({success: true, model: {open: 5, withoutAssessment: 5}});
      answers[1].next({success: true, model: {open: 9, withoutAssessment: 0}});
      expect(component.openOutbreaks).toBe(5);
    });

    it('reloads the count when a page signals a change, without a navigation', () => {
      create(`${base}/outbreaks/12?propertyId=1`);
      expect(component.openOutbreaks).toBe(2);
      getOpenOutbreakCount.mockReturnValue(of({success: true, model: {open: 0, withoutAssessment: 0}}));
      openCount().refresh();
      expect(getOpenOutbreakCount).toHaveBeenCalledTimes(2);
      expect(getOpenOutbreakCount).toHaveBeenLastCalledWith(1);
      expect(component.openOutbreaks).toBe(0);
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('drops the answer a signalled reload has replaced', () => {
      const answers = [new Subject<unknown>(), new Subject<unknown>()];
      create(`${base}/outbreaks/12?propertyId=1`);
      getOpenOutbreakCount.mockReturnValueOnce(answers[0]).mockReturnValueOnce(answers[1]);
      openCount().refresh();
      openCount().refresh();
      answers[1].next({success: true, model: {open: 1, withoutAssessment: 0}});
      answers[0].next({success: true, model: {open: 7, withoutAssessment: 0}});
      expect(component.openOutbreaks).toBe(1);
    });

    it('ignores a signal on a property where the caller is not a manager, on another page, and after the shell is gone', () => {
      create(`${base}/rules?propertyId=3`);
      openCount().refresh();
      navigateTo(`${base}/registrations?propertyId=1`);
      openCount().refresh();
      expect(getOpenOutbreakCount).not.toHaveBeenCalled();
      component.ngOnDestroy();
      openCount().refresh();
      expect(getOpenOutbreakCount).not.toHaveBeenCalled();
    });

    it('keeps the current count on the same property until the refreshed one arrives', () => {
      create(`${base}/outbreaks?propertyId=1`);
      const refresh = new Subject<unknown>();
      getOpenOutbreakCount.mockReturnValue(refresh);
      navigateTo(`${base}/outbreaks/12?propertyId=1`);
      expect(component.openOutbreaks).toBe(2);
      refresh.next({success: true, model: {open: 3, withoutAssessment: 0}});
      expect(component.openOutbreaks).toBe(3);
    });
  });
});
