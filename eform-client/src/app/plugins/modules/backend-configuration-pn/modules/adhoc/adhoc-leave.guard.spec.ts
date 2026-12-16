import {describe, expect, it, vi} from 'vitest';
// The real routes (imported to check their guards) reach ng-gallery, which throws under the Angular test builder.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {Component} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {Router, RouterOutlet, Routes, provideRouter} from '@angular/router';
import {RouterTestingHarness} from '@angular/router/testing';
import {AdhocLeaveService, adhocLeaveGuard} from './adhoc-leave.guard';
import {routes as adhocRoutes} from './adhoc.routing';

@Component({selector: 'app-test-page', imports: [RouterOutlet], template: '<router-outlet />'})
class PageStubComponent {}

@Component({selector: 'app-test-rules', template: 'Regler'})
class RulesStubComponent {}

/** The Adhoc route shape (adhoc.routing.ts) with stand-in components. */
const testRoutes: Routes = [
  {
    path: 'adhoc',
    component: PageStubComponent,
    canDeactivate: [adhocLeaveGuard],
    children: [
      {path: '', pathMatch: 'full', children: [], canDeactivate: [adhocLeaveGuard]},
      {path: 'rules', component: RulesStubComponent},
    ],
  },
  {path: 'elsewhere', component: RulesStubComponent},
];

/**
 * A page with unsaved panel work: each check waits until the test answers it (Kassér = true, Annullér = false).
 * As the real panel, Kassér drops the work, so a later check passes at once.
 */
function unsavedPage(service: AdhocLeaveService): {answer: (leave: boolean) => void; asked: () => number} {
  let resolveLast: (leave: boolean) => void = () => undefined;
  let count = 0;
  let discarded = false;
  service.register(() => {
    if (discarded) {
      return true;
    }
    count++;
    return new Promise<boolean>((resolve) => (resolveLast = (leave) => {
      discarded = leave;
      resolve(leave);
    }));
  });
  return {answer: (leave) => resolveLast(leave), asked: () => count};
}

describe('adhocLeaveGuard', () => {
  it('the list has its own empty-path child route with the guard, as has the page', () => {
    const page = adhocRoutes[0];
    expect(page.canDeactivate).toContain(adhocLeaveGuard);
    const list = page.children.find((r) => r.path === '' && !r.redirectTo);
    expect(list?.canDeactivate).toContain(adhocLeaveGuard);
  });

  it('nothing registered or nothing unsaved: navigation goes through', async () => {
    TestBed.configureTestingModule({providers: [provideRouter(testRoutes)]});
    const harness = await RouterTestingHarness.create('/adhoc');
    await harness.navigateByUrl('/adhoc/rules');
    expect(TestBed.inject(Router).url).toBe('/adhoc/rules');
    TestBed.inject(AdhocLeaveService).register(() => true);
    await harness.navigateByUrl('/adhoc');
    await harness.navigateByUrl('/adhoc/rules');
    expect(TestBed.inject(Router).url).toBe('/adhoc/rules');
  });

  it('list -> rules (back/forward swaps only the child route) with unsaved work asks; Annullér stays, Kassér leaves', async () => {
    TestBed.configureTestingModule({providers: [provideRouter(testRoutes)]});
    const harness = await RouterTestingHarness.create('/adhoc');
    const router = TestBed.inject(Router);
    const page = unsavedPage(TestBed.inject(AdhocLeaveService));

    const stay = router.navigateByUrl('/adhoc/rules');
    await vi.waitFor(() => expect(page.asked()).toBe(1));
    page.answer(false);
    expect(await stay).toBe(false);
    expect(router.url).toBe('/adhoc');

    const leave = router.navigateByUrl('/adhoc/rules');
    await vi.waitFor(() => expect(page.asked()).toBe(2));
    page.answer(true);
    expect(await leave).toBe(true);
    expect(router.url).toBe('/adhoc/rules');
    expect(harness.routeNativeElement?.textContent).toContain('Regler');
  });

  it('leaving the Adhoc page asks once', async () => {
    TestBed.configureTestingModule({providers: [provideRouter(testRoutes)]});
    await RouterTestingHarness.create('/adhoc');
    const router = TestBed.inject(Router);
    const page = unsavedPage(TestBed.inject(AdhocLeaveService));

    const away = router.navigateByUrl('/elsewhere');
    await vi.waitFor(() => expect(page.asked()).toBe(1));
    page.answer(true);
    expect(await away).toBe(true);
    expect(router.url).toBe('/elsewhere');
    // The list route and the page route share one question.
    expect(page.asked()).toBe(1);
  });

  it('unregister only drops its own check', () => {
    const service = new AdhocLeaveService();
    const mine = () => false;
    service.register(mine);
    service.unregister(() => true);
    expect(service.canLeave()).toBe(false);
    service.unregister(mine);
    expect(service.canLeave()).toBe(true);
  });
});
