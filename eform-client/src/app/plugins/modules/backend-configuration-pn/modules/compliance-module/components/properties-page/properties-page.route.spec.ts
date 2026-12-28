import {describe, expect, it, vi} from 'vitest';
import {Route} from '@angular/router';
import {AuthGuard, IsAdminGuard} from 'src/app/common/guards';

// As backend-configuration-pn.routing.spec.ts: the routing table pulls in ng-gallery, which is not under test.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));

import {routes} from '../../../../backend-configuration-pn.routing';
import {complianceModuleGuard} from '../../compliance-module.guard';
import {CompliancePropertiesPageComponent} from './properties-page.component';

describe('"Ejendomme" route (R7)', () => {
  const children = (routes[0].children ?? []) as Route[];
  const index = (path: string) => children.findIndex(r => r.path === path);

  it('is a childless sibling of compliance-module, behind the module\'s guards, declared before it', async () => {
    const route = children[index('compliance-module/properties/overview')];

    expect(route).toBeDefined();
    expect(route.children).toBeUndefined();
    expect(route.canActivate).toEqual([AuthGuard, IsAdminGuard, complianceModuleGuard]);
    expect(await (route.loadComponent as () => Promise<unknown>)()).toBe(CompliancePropertiesPageComponent);
    expect(index('compliance-module/properties/overview')).toBeLessThan(index('compliance-module'));
    expect(index('compliance-module/properties/overview')).toBeLessThan(index('compliance-module/properties/:id'));
  });

  it('redirects the old address, and only that one, to the overview (M1: the menu link must not prefix Opsætning)', () => {
    const old = children[index('compliance-module/properties')];

    expect(old.redirectTo).toBe('compliance-module/properties/overview');
    expect(old.pathMatch).toBe('full');
  });
});
