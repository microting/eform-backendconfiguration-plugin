import {describe, expect, it, vi} from 'vitest';
import {Route} from '@angular/router';
import {AuthGuard, IsAdminGuard} from 'src/app/common/guards';

// As backend-configuration-pn.routing.spec.ts: the routing table pulls in ng-gallery, which is not under test.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));

import {routes} from '../../../../backend-configuration-pn.routing';
import {complianceModuleGuard} from '../../compliance-module.guard';
import {ComplianceWorkersPageComponent} from './workers-page.component';

describe('"Medarbejdere › Oversigt" route (M1)', () => {
  const children = (routes[0].children ?? []) as Route[];
  const index = (path: string) => children.findIndex(r => r.path === path);

  it('is workers/overview, behind the module\'s guards, declared before compliance-module', async () => {
    const route = children[index('compliance-module/workers/overview')];

    expect(route).toBeDefined();
    expect(route.canActivate).toEqual([AuthGuard, IsAdminGuard, complianceModuleGuard]);
    expect(await (route.loadComponent as () => Promise<unknown>)()).toBe(ComplianceWorkersPageComponent);
    expect(index('compliance-module/workers/overview')).toBeLessThan(index('compliance-module'));
  });

  it('redirects the old address, and only that one, so the menu link does not prefix Opsætning', () => {
    const old = children[index('compliance-module/workers')];

    expect(old.redirectTo).toBe('compliance-module/workers/overview');
    expect(old.pathMatch).toBe('full');
    expect(index('compliance-module/workers/setup')).toBeGreaterThan(-1);
  });
});
