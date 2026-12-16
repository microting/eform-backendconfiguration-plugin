import {describe, it, expect, vi} from 'vitest';
import {Route} from '@angular/router';
import {AuthGuard, IsAdminGuard, PermissionGuard} from 'src/app/common/guards';

// The plugin components barrel re-exports BackendConfigurationCaseModule, which pulls in the host's
// eform-cases components (element-picture -> ng-gallery). ng-gallery's partially compiled bundle throws
// "Cannot access 'GalleryItemComponent' before initialization" when the Angular test builder loads it
// unlinked, and the gallery is not under test, so stub it (vi.mock on package specifiers works here).
vi.mock('ng-gallery', () => ({Gallery: class {}, GalleryModule: class {}, ImageItem: class {}, GALLERY_CONFIG: 'GALLERY_CONFIG'}));
vi.mock('ng-gallery/lightbox', () => ({Lightbox: class {}, LightboxModule: class {}}));

import {routes} from './backend-configuration-pn.routing';

// Depth-first lookup by path. Indices shift whenever a route is added, so the
// route under test is always located by its `path`, never by position.
function findRoute(routeList: Route[], path: string): Route | undefined {
  for (const route of routeList ?? []) {
    if (route.path === path) {
      return route;
    }
    const match = findRoute(route.children ?? [], path);
    if (match) {
      return match;
    }
  }
  return undefined;
}

describe('BackendConfigurationPnRouting', () => {
  it('exposes the plugin routes with a single root route', () => {
    const rootRoute = findRoute(routes, '');

    expect(routes.length).toBe(1);
    expect(rootRoute).toBeDefined();
    expect(rootRoute.children?.length).toBeGreaterThan(0);
  });

  describe('adhoc-tasks route', () => {
    // Ad-hoc tasks are intentionally open to every user of this plugin
    // (spec 2026-08-24-adhoc-tasks-unrestricted-access-design). The
    // adhoc_enable claim was never granted to non-admin roles and is enforced
    // nowhere server-side, so PermissionGuard silently cancelled navigation
    // for exactly the users the page is for. AuthGuard is the deliberate
    // "open to any logged-in user" marker shared with calendar, compliances
    // and property-workers. This spec is the fast guard against
    // PermissionGuard being reinstated; the e2e suite added with the same
    // change (playwright .../z/adhoc-nonadmin-access.spec.ts) would fail
    // too, but only in CI and only end-to-end.
    it('is registered as a child of the plugin root route', () => {
      const route = findRoute(routes, 'adhoc-tasks');

      expect(route).toBeDefined();
      expect(route.loadChildren).toBeDefined();
    });

    it('is guarded by AuthGuard only — open to any logged-in plugin user', () => {
      const route = findRoute(routes, 'adhoc-tasks');

      // Exact array, not `toContain`: `[AuthGuard, IsAdminGuard]` contains
      // AuthGuard too, and IsAdminGuard would re-close the page to exactly
      // the users it was opened for — and it is already imported by this
      // routing table and used by other plugin routes, so it is one word
      // away.
      expect(route.canActivate).toEqual([AuthGuard]);
    });

    it('does not use PermissionGuard', () => {
      const route = findRoute(routes, 'adhoc-tasks');

      expect(route.canActivate).not.toContain(PermissionGuard);
    });

    it('declares no requiredPermission', () => {
      const route = findRoute(routes, 'adhoc-tasks');

      expect(route.data?.['requiredPermission']).toBeUndefined();
    });
  });

  describe('compliance-report route', () => {
    // The standalone Compliance page (#1160/#1163). Two things this spec
    // pins, both of which are one word away from regressing:
    //
    //  1. It is a sibling of 'compliances', not a child. compliance.routing.ts
    //     declares ':propertyId' first, so a literal segment moved under that
    //     subtree would silently render CompliancesContainerComponent with a
    //     garbage propertyId instead of 404-ing.
    //  2. AuthGuard only. Decision 6 in #1160 opens the page to every
    //     authenticated plugin user; the calendar view mode it replaces is
    //     hidden behind four client-side admin guards, and re-adding
    //     IsAdminGuard/PermissionGuard here would quietly restore that.
    // `findRoute` is a depth-first search over the WHOLE tree, so it proves
    // only that a route with this path exists SOMEWHERE. Placement is the
    // thing under test here, so these two assertions inspect the plugin root's
    // own `children` array directly instead.
    it('is a DIRECT child of the plugin root route', () => {
      const rootRoute = findRoute(routes, '');
      const directChildren = rootRoute.children ?? [];

      const route = directChildren.filter((r) => r.path === 'compliance-report');

      // Exactly one, and at depth 1 — not three levels down, which the
      // recursive lookup would also have accepted.
      expect(route.length).toBe(1);
      expect(route[0].loadChildren).toBeDefined();
    });

    it('is a SIBLING of the compliances route, not nested under it', () => {
      const rootRoute = findRoute(routes, '');
      const directChildren = rootRoute.children ?? [];
      const compliances = directChildren.find((r) => r.path === 'compliances');

      expect(compliances).toBeDefined();
      // The old form of this test searched `compliances.children ?? []`.
      // `compliances` is a `loadChildren` route, so `.children` is ALWAYS
      // undefined and the search ran over an empty array — it could not fail.
      // Assert the two facts that can: `compliances` declares no eager child
      // table at all, and `compliance-report` sits beside it at the same level.
      expect(compliances.children).toBeUndefined();
      expect(directChildren.some((r) => r.path === 'compliance-report')).toBe(true);
    });

    it('is guarded by AuthGuard only — open to any logged-in plugin user', () => {
      const route = findRoute(routes, 'compliance-report');

      // Exact array, not `toContain`: `[AuthGuard, IsAdminGuard]` contains
      // AuthGuard too.
      expect(route.canActivate).toEqual([AuthGuard]);
    });

    it('does not use PermissionGuard', () => {
      const route = findRoute(routes, 'compliance-report');

      expect(route.canActivate).not.toContain(PermissionGuard);
    });

    it('declares no requiredPermission', () => {
      const route = findRoute(routes, 'compliance-report');

      expect(route.data?.['requiredPermission']).toBeUndefined();
    });
  });

  describe('chemicals route', () => {
    // Kemi web screens W1-W6 (flutter-chemistry Plan E). Open to every plugin
    // user like adhoc-tasks: the root route enforces
    // backend_configuration_plugin_access and ChemicalsController enforces the
    // same policy server-side (plus the first-user gate until GA).
    it('is a DIRECT child of the plugin root route', () => {
      const directChildren = findRoute(routes, '').children ?? [];
      const route = directChildren.filter((r) => r.path === 'chemicals');

      expect(route.length).toBe(1);
      expect(route[0].loadChildren).toBeDefined();
    });

    it('is guarded by AuthGuard only', () => {
      expect(findRoute(routes, 'chemicals').canActivate).toEqual([AuthGuard]);
    });

    it('declares no requiredPermission', () => {
      expect(findRoute(routes, 'chemicals').data?.['requiredPermission']).toBeUndefined();
    });
  });

  it('keeps the plugin-wide access gate on the root route', () => {
    // Out of scope for 2026-08-24: opening the parent would change access to
    // every page in the plugin, not just ad-hoc tasks.
    const rootRoute = findRoute(routes, '');

    expect(rootRoute).toBeDefined();
    expect(rootRoute.canActivate?.length).toBe(1);
    expect(rootRoute.data?.['requiredPermission']).toBe(
      'backend_configuration_plugin_access'
    );
  });

  describe('tail-bite route', () => {
    // Halebid web admin (spec 2026-10-04-halebid-app-design, sub-project 3). Open to every logged-in plugin user;
    // every tail-bite endpoint checks worker/manager access per property server-side (spec §7.1).
    it('is a lazy direct child of the plugin root route', () => {
      const rootRoute = findRoute(routes, '');
      const route = (rootRoute.children ?? []).filter((r) => r.path === 'tail-bite');

      expect(route.length).toBe(1);
      expect(route[0].loadChildren).toBeDefined();
    });

    it('is guarded by AuthGuard only', () => {
      expect(findRoute(routes, 'tail-bite').canActivate).toEqual([AuthGuard]);
    });
  });

  describe('notifications route', () => {
    // Notification dashboard, phase 1: every worker's reminders and devices, so admin only. The API
    // (NotificationLogController) is admin-only as well; this guard only keeps non-admins off a page that
    // would show them nothing but refusals.
    it('is a lazy direct child of the plugin root route', () => {
      const rootRoute = findRoute(routes, '');
      const route = (rootRoute.children ?? []).filter((r) => r.path === 'notifications');

      expect(route.length).toBe(1);
      expect(route[0].loadChildren).toBeDefined();
    });

    it('is guarded by IsAdminGuard', () => {
      expect(findRoute(routes, 'notifications').canActivate).toEqual([IsAdminGuard]);
    });
  });
});
