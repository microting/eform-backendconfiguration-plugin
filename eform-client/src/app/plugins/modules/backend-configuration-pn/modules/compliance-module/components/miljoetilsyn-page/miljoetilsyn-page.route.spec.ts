import {describe, expect, it, vi} from 'vitest';
import {Route} from '@angular/router';
import {AuthGuard, IsAdminGuard} from 'src/app/common/guards';

// As backend-configuration-pn.routing.spec.ts: the routing table pulls in ng-gallery, which is not under test.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));

import {routes} from '../../../../backend-configuration-pn.routing';
import {complianceModuleGuard} from '../../compliance-module.guard';
import {ComplianceMiljoetilsynSetupPageComponent} from '../miljoetilsyn-setup-page/miljoetilsyn-setup-page.component';
import {ComplianceMiljoetilsynPageComponent, MILJOETILSYN_SETUP_URL, MILJOETILSYN_URL} from './miljoetilsyn-page.component';

describe('"Miljøtilsyn" routes (E3)', () => {
  const children = (routes[0].children ?? []) as Route[];
  const index = (path: string) => children.findIndex(r => r.path === path);

  it.each([
    ['compliance-module/program/miljoetilsyn', ComplianceMiljoetilsynPageComponent],
    ['compliance-module/program/miljoetilsyn/setup', ComplianceMiljoetilsynSetupPageComponent],
  ])('%s is a childless sibling of compliance-module, behind the module\'s guards, declared before it', async (path, page) => {
    const route = children[index(path)];

    expect(route).toBeDefined();
    expect(route.children).toBeUndefined();
    expect(route.canActivate).toEqual([AuthGuard, IsAdminGuard, complianceModuleGuard]);
    expect(await (route.loadComponent as () => Promise<unknown>)()).toBe(page);
    expect(index(path)).toBeLessThan(index('compliance-module'));
  });

  it('the pages navigate to the addresses of those routes', () => {
    expect(MILJOETILSYN_URL).toBe('/plugins/backend-configuration-pn/compliance-module/program/miljoetilsyn');
    expect(MILJOETILSYN_SETUP_URL).toBe(`${MILJOETILSYN_URL}/setup`);
  });
});
