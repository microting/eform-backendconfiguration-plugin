import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, call, callOk, loginAs } from '../archive-api-helpers';
import { MODULE_API, STATUS_API, waitForSidebar } from './compliance-module.helpers';
import { PLANNING_URL, expectRedirectedToStartPage } from './compliance-control-sets.helpers';

/**
 * The customer's area types ("Områder" › "Typer") while the Compliance module is OFF (shard zn). This file never sets
 * the switch. It sorts after compliance-sets.spec.ts, whose teardown turns the switch off, and before
 * compliance-shared-area-types.spec.ts, so the setup asserts that the tenant starts off. The binding rule: nobody who
 * does not use the module sees a change, so the area-types routes answer 404 and neither "Planlægning" nor the
 * "Områder" page behind its button can be opened.
 */

// Every wait is bounded on its own (a cold sign-in by a minute, each call and page by API_TIMEOUT), so a hang is named
// by its wait. Typical work: a token, three calls, a sign-in and two redirects, well under a minute; 3 minutes leaves
// room for a cold app.
const OFF_TIMEOUT = 180000;

const AREAS_URL = '/plugins/backend-configuration-pn/compliance-module/areas';

test.describe('Area types, switched off', () => {
  test.describe.configure({ timeout: OFF_TIMEOUT });

  test('with the module off, GET area-types and PUT shared-locations/<id>/type answer 404 and Planlægning is not reachable',
    async ({ page }) => {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      // Fail here, not in a later assertion, if the tenant is not the one this file is written for.
      const status = await callOk(page.request, 'GET', STATUS_API, token, 'reading the compliance module status');
      expect(status.model?.enabled, 'the module starts off on this tenant').toBe(false);

      await call(page.request, 'GET', `${MODULE_API}/area-types`, token,
        'GET compliance-module/area-types while off', { status: 404 });
      // The filter answers before the area is looked up, so the id needs no area behind it.
      await call(page.request, 'PUT', `${MODULE_API}/shared-locations/1/type`, token,
        'PUT compliance-module/shared-locations/1/type while off', { data: { areaTypeId: null }, status: 404 });

      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      // "Områder" is opened from "Planlægning"; the guard sends both URLs to the start page while the module is off.
      for (const path of [PLANNING_URL, `${AREAS_URL}?tab=types`]) {
        await expectRedirectedToStartPage(page, path);
      }
    });
});
