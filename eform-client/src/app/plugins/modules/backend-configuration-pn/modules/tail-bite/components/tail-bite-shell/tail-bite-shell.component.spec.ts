import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {NavigationEnd, Router} from '@angular/router';
import {Subject, of, throwError} from 'rxjs';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteOpenCountService} from '../../shared/tail-bite-open-count';
import {TailBiteShellComponent} from './tail-bite-shell.component';

describe('TailBiteShellComponent', () => {
  const base = '/plugins/backend-configuration-pn/tail-bite';
  let router: {url: string; events: Subject<unknown>; navigate: Mock; navigateByUrl: Mock};
  let getMyProperties: Mock;
  let getOpenOutbreakCount: Mock;
  let component: TailBiteShellComponent;

  const create = (url: string) => {
    router = {url, events: new Subject(), navigate: vi.fn(), navigateByUrl: vi.fn()};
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

  it('offers the caller\'s properties and opens the first one from the bare URL, a manager on the overview', () => {
    create(base);
    expect(component.properties!.map((p) => p.propertyId)).toEqual([1, 3]);
    expect(router.navigate).toHaveBeenCalledWith([base, 1, 'overview'], {replaceUrl: true});
  });

  it('takes the property from the URL and follows later navigations', () => {
    create(`${base}/3/rules`);
    expect(component.propertyId).toBe(3);
    expect(router.navigate).not.toHaveBeenCalled();
    router.url = `${base}/1/rules`;
    router.events.next(new NavigationEnd(1, router.url, router.url));
    expect(component.propertyId).toBe(1);
  });

  it('switches property on the same tab, and from an outbreak page to the new list', () => {
    create(`${base}/3/locations`);
    component.select(1);
    expect(router.navigate).toHaveBeenLastCalledWith([base, 1, 'locations']);
    router.url = `${base}/3/outbreaks/12`;
    component.select(1);
    expect(router.navigate).toHaveBeenLastCalledWith([base, 1, 'outbreaks']);
  });

  it('redirects a property the caller cannot open to the first one, keeping the tab', () => {
    create(`${base}/2/rules`);
    expect(router.navigateByUrl).toHaveBeenCalledWith(`${base}/1/rules`, {replaceUrl: true});
  });

  it('redirects an unknown property keeping the rest of the path, the query and the fragment', () => {
    create(`${base}/9/locations?x=1#top`);
    expect(router.navigateByUrl).toHaveBeenCalledWith(`${base}/1/locations?x=1#top`, {replaceUrl: true});
  });

  it('redirects an outbreak page of a property that is not offered (switched off, #1477)', () => {
    create(`${base}/2/outbreaks/12`);
    expect(router.navigateByUrl).toHaveBeenCalledWith(`${base}/1/outbreaks/12`, {replaceUrl: true});
  });

  it('leaves an outbreak page of an offered property alone', () => {
    create(`${base}/1/outbreaks/12`);
    expect(router.navigateByUrl).not.toHaveBeenCalled();
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('offers every tab on a property the caller manages, and only the worker tabs elsewhere', () => {
    const workerTabs = ['tailBiteTabLocations', 'tailBiteTabRules', 'tailBiteTabActionTypes'];
    create(`${base}/1/locations`);
    expect(component.links.map((l) => l.id)).toEqual(['tailBiteTabOverview', 'tailBiteTabOutbreaks', 'tailBiteTabRegistrations', ...workerTabs, 'tailBiteTabReports']);
    router.url = `${base}/3/locations`;
    router.events.next(new NavigationEnd(1, router.url, router.url));
    expect(component.links.map((l) => l.id)).toEqual(workerTabs);
  });

  it.each(['overview', 'outbreaks', 'outbreaks/12', 'registrations', 'reports'])('sends a plain worker from %s to the first tab they can open', (rest) => {
    create(`${base}/3/${rest}`);
    expect(router.navigate).toHaveBeenCalledWith([base, 3, 'locations'], {replaceUrl: true});
    // No page under the hidden tab while the redirect runs: it would only call endpoints that refuse the caller.
    expect(component.propertyId).toBeNull();
  });

  it('opens a plain worker\'s only property from the bare URL on the first tab they can open', () => {
    getMyProperties.mockReturnValue(of({success: true, model: [{propertyId: 3, name: 'Ejendom Vest', enabled: true, isManager: false}]}));
    create(base);
    expect(router.navigate).toHaveBeenCalledWith([base, 3, 'locations'], {replaceUrl: true});
  });

  it('switches from a manager-only tab to a property the caller only works on, onto its first tab', () => {
    create(`${base}/1/outbreaks`);
    component.select(3);
    expect(router.navigate).toHaveBeenLastCalledWith([base, 3, 'locations']);
  });

  it('shows the empty state when the properties cannot be loaded', () => {
    getMyProperties.mockReturnValue(throwError(() => new Error('500')));
    create(`${base}/3/rules`);
    expect(component.properties).toEqual([]);
    expect(component.propertyId).toBeNull();
  });

  it('shows the empty state when the call is refused', () => {
    getMyProperties.mockReturnValue(of({success: false, message: 'x'}));
    create(base);
    expect(component.properties).toEqual([]);
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('shows only the empty state when the URL names a property but the caller has none', () => {
    getMyProperties.mockReturnValue(of({success: true, model: []}));
    create(`${base}/2/rules`);
    expect(component.propertyId).toBeNull();
    expect(router.navigate).not.toHaveBeenCalled();
  });

  describe('open-outbreaks badge', () => {
    it('shows the open count on a property the caller manages', () => {
      create(`${base}/1/locations`);
      expect(getOpenOutbreakCount).toHaveBeenCalledWith(1);
      expect(component.openOutbreaks).toBe(2);
    });

    it('never asks for the count on a property the caller only works on (the tab and its badge are hidden)', () => {
      create(`${base}/3/locations`);
      expect(getOpenOutbreakCount).not.toHaveBeenCalled();
      expect(component.openOutbreaks).toBe(0);
    });

    it('clears the badge when switching from a managed property to one the caller only works on', () => {
      create(`${base}/1/locations`);
      navigateTo(`${base}/3/locations`);
      expect(getOpenOutbreakCount).toHaveBeenCalledTimes(1);
      expect(component.openOutbreaks).toBe(0);
    });

    it.each([
      ['the count is 0', () => of({success: true, model: {open: 0, withoutAssessment: 0}})],
      ['the call is refused', () => of({success: false, message: 'Not found or no access.'})],
      ['the call fails', () => throwError(() => new Error('500'))],
    ])('clears a shown badge when %s', (_case, answer) => {
      create(`${base}/1/locations`);
      expect(component.openOutbreaks).toBe(2);
      getOpenOutbreakCount.mockReturnValue(answer());
      navigateTo(`${base}/1/rules`);
      expect(component.openOutbreaks).toBe(0);
    });

    it('refreshes on every navigation, so closing an outbreak updates it', () => {
      create(`${base}/1/outbreaks/12`);
      expect(component.openOutbreaks).toBe(2);
      getOpenOutbreakCount.mockReturnValue(of({success: true, model: {open: 1, withoutAssessment: 0}}));
      navigateTo(`${base}/1/outbreaks`);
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
      create(`${base}/1/locations`);
      navigateTo(`${base}/4/locations`);
      expect(component.openOutbreaks).toBe(0);
      answers[4].next({success: true, model: {open: 5, withoutAssessment: 5}});
      answers[1].next({success: true, model: {open: 9, withoutAssessment: 0}});
      expect(component.openOutbreaks).toBe(5);
    });

    it('reloads the count when a page signals a change, without a navigation', () => {
      create(`${base}/1/outbreaks/12`);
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
      create(`${base}/1/outbreaks/12`);
      getOpenOutbreakCount.mockReturnValueOnce(answers[0]).mockReturnValueOnce(answers[1]);
      openCount().refresh();
      openCount().refresh();
      answers[1].next({success: true, model: {open: 1, withoutAssessment: 0}});
      answers[0].next({success: true, model: {open: 7, withoutAssessment: 0}});
      expect(component.openOutbreaks).toBe(1);
    });

    it('ignores a signal on a property where the caller is not a manager, and after the shell is gone', () => {
      create(`${base}/3/locations`);
      openCount().refresh();
      expect(getOpenOutbreakCount).not.toHaveBeenCalled();
      component.ngOnDestroy();
      openCount().refresh();
      expect(getOpenOutbreakCount).not.toHaveBeenCalled();
    });

    it('keeps the current count on the same property until the refreshed one arrives', () => {
      create(`${base}/1/locations`);
      const refresh = new Subject<unknown>();
      getOpenOutbreakCount.mockReturnValue(refresh);
      navigateTo(`${base}/1/rules`);
      expect(component.openOutbreaks).toBe(2);
      refresh.next({success: true, model: {open: 3, withoutAssessment: 0}});
      expect(component.openOutbreaks).toBe(3);
    });
  });
});
