import {describe, it, expect, vi} from 'vitest';
// The component graph reaches host eform-cases -> ng-gallery, which throws under the Angular test builder.
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));
import {routes} from './adhoc.routing';
import {AdhocContainerComponent, AdhocRulesComponent} from './components';

describe('Adhoc routes', () => {
  const children = routes[0].children;

  it('rules is a child route of the container', () => {
    expect(routes[0].component).toBe(AdhocContainerComponent);
    expect(children.find((r) => r.path === 'rules').component).toBe(AdhocRulesComponent);
  });

  it('historyPath_redirectsToTheList', () => {
    const history = children.find((r) => r.path === 'history');
    expect(history.component).toBeUndefined();
    expect(history.redirectTo).toBe('');
    expect(history.pathMatch).toBe('full');
  });
});
