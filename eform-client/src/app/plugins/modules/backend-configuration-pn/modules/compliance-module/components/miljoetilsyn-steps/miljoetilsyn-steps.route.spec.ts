import {describe, expect, it, vi} from 'vitest';
import {Route} from '@angular/router';
import {AuthGuard, IsAdminGuard} from 'src/app/common/guards';

// As backend-configuration-pn.routing.spec.ts: the routing table pulls in ng-gallery, which is not under test.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));

import {routes} from '../../../../backend-configuration-pn.routing';
import {complianceModuleGuard} from '../../compliance-module.guard';
import {MILJOETILSYN_SETUP_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {ComplianceMiljoetilsynSectionsPageComponent} from '../miljoetilsyn-sections-page/miljoetilsyn-sections-page.component';
import {ComplianceMiljoetilsynTemplatesPageComponent} from '../miljoetilsyn-templates-page/miljoetilsyn-templates-page.component';
import {MILJOETILSYN_SECTIONS_URL, MILJOETILSYN_TEMPLATES_URL} from './miljoetilsyn-steps.component';

describe('Miljøtilsyn steps 2 and 3 routes (E4)', () => {
  const children = (routes[0].children ?? []) as Route[];
  const index = (path: string) => children.findIndex(r => r.path === path);

  it.each([
    ['compliance-module/program/miljoetilsyn/setup/sections', ComplianceMiljoetilsynSectionsPageComponent],
    ['compliance-module/program/miljoetilsyn/setup/templates', ComplianceMiljoetilsynTemplatesPageComponent],
  ])('%s is a childless sibling of compliance-module, behind the module\'s guards, declared before it', async (path, page) => {
    const route = children[index(path)];

    expect(route).toBeDefined();
    expect(route.children).toBeUndefined();
    expect(route.canActivate).toEqual([AuthGuard, IsAdminGuard, complianceModuleGuard]);
    expect(await (route.loadComponent as () => Promise<unknown>)()).toBe(page);
    expect(index(path)).toBeLessThan(index('compliance-module'));
  });

  it('the steps navigate to the addresses of those routes', () => {
    expect(MILJOETILSYN_SECTIONS_URL).toBe(`${MILJOETILSYN_SETUP_URL}/sections`);
    expect(MILJOETILSYN_TEMPLATES_URL).toBe(`${MILJOETILSYN_SETUP_URL}/templates`);
  });
});
