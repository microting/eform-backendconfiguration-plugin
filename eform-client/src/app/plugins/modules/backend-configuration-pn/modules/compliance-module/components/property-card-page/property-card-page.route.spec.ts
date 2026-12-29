import {describe, expect, it, vi} from 'vitest';
import {Route} from '@angular/router';

// As backend-configuration-pn.routing.spec.ts: the routing table pulls in ng-gallery, which is not under test.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));

import {routes} from '../../../../backend-configuration-pn.routing';

describe('property card route', () => {
  const children = (routes[0].children ?? []) as Route[];
  const route = (path: string) => children.find(r => r.path === path);

  it('has the host menu mark Ejendomme › Oversigt, whose link is under the plugin root', () => {
    expect(route('compliance-module/properties/:id')?.data?.['menuLink'])
      .toBe('/plugins/backend-configuration-pn/compliance-module/properties/overview');
    expect(route('compliance-module/properties/overview')).toBeDefined();
  });
});
