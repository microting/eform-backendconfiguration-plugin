import {describe, it, expect} from 'vitest';
import {Component} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {ActivatedRoute, ActivatedRouteSnapshot, Router, RouterOutlet, Routes, provideRouter} from '@angular/router';
import {RouterTestingHarness} from '@angular/router/testing';
import {firstValueFrom, of} from 'rxjs';
import {propertyIdParam} from './shared/tail-bite-route';
import {routes} from './tail-bite.routing';

describe('TailBiteRouting', () => {
  const base = '/plugins/backend-configuration-pn/tail-bite';
  const shellRoute = () => routes.find((r) => r.path === '')!;

  it('gives every page its own path under the shell, the bare URL opening the overview', () => {
    expect(shellRoute().children!.map((r) => r.path))
      .toEqual(['', 'overview', 'outbreaks', 'outbreaks/:id', 'registrations', 'locations', 'rules', 'action-types', 'reports']);
    expect(shellRoute().children![0].redirectTo).toBe('overview');
  });

  it('loads each page on demand', async () => {
    for (const page of shellRoute().children!.filter((r) => r.path !== '')) {
      expect(page.loadComponent).toBeDefined();
      expect(await (page.loadComponent as () => Promise<unknown>)()).toBeDefined();
    }
  });

  describe('in the router', () => {
    @Component({template: '<router-outlet></router-outlet>', imports: [RouterOutlet]})
    class ShellStub {}
    @Component({template: ''})
    class PageStub {}

    /** The real table under the plugin path, with the shell and the pages (which inject server-facing services) stubbed. */
    const setUp = async () => {
      const stubbed: Routes = routes.map((r) => r.path === ''
        ? {...r, component: ShellStub, children: r.children!.map((page) => (page.loadComponent ? {...page, loadComponent: () => PageStub} : page))}
        : r);
      TestBed.configureTestingModule({providers: [provideRouter([{path: base.slice(1), children: stubbed}])]});
      return RouterTestingHarness.create();
    };

    const leaf = () => {
      let snapshot = TestBed.inject(ActivatedRoute).snapshot as ActivatedRouteSnapshot;
      while (snapshot.firstChild) {
        snapshot = snapshot.firstChild;
      }
      return snapshot;
    };

    it('opens a page with its ?propertyId=, which the page reads', async () => {
      const harness = await setUp();
      await harness.navigateByUrl(`${base}/rules?propertyId=7`);
      expect(leaf().routeConfig!.path).toBe('rules');
      const route = {queryParamMap: of(leaf().queryParamMap)} as unknown as ActivatedRoute;
      expect(await firstValueFrom(propertyIdParam(route))).toBe(7);
    });

    it('redirects the bare URL to the overview, keeping ?propertyId=', async () => {
      const harness = await setUp();
      await harness.navigateByUrl(`${base}?propertyId=7`);
      expect(TestBed.inject(Router).url).toBe(`${base}/overview?propertyId=7`);
    });

    it.each([
      [`${base}/7`, `${base}/overview?propertyId=7`],
      [`${base}/7/rules`, `${base}/rules?propertyId=7`],
      [`${base}/7/outbreaks/12?x=1`, `${base}/outbreaks/12?x=1&propertyId=7`],
    ])('redirects the old link %s to %s', async (from, to) => {
      const harness = await setUp();
      await harness.navigateByUrl(from);
      expect(TestBed.inject(Router).url).toBe(to);
    });
  });
});
