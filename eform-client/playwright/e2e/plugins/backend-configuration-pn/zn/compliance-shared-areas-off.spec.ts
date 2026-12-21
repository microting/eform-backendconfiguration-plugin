import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, call, callOk, loginAs } from '../archive-api-helpers';
import { MODULE_API, STATUS_API, waitForSidebar } from './compliance-module.helpers';
import { PLANNING_URL, expectRedirectedToStartPage } from './compliance-control-sets.helpers';

/**
 * Shared areas ("Områder" with "Bruges i") of part 6a while the Compliance module is OFF (shard zn). This file never
 * sets the switch. It sorts before compliance-shared-areas.spec.ts, and the specs before it (compliance-sets) turn the
 * switch off in their teardown, so the setup asserts that the tenant starts off. The binding rule: nobody who does not
 * use the module sees a change, so the modules route answers 404 and "Områder" is nowhere to be opened.
 */

// Sign-in (up to a minute), the status read and the page's redirect with its start page: 5 minutes.
const OFF_TIMEOUT = 300000;

test.describe('Shared areas, switched off', () => {
  test.describe.configure({ timeout: OFF_TIMEOUT });

  test('with the module off, PUT shared-locations/<id>/modules answers 404 and the property page offers no "Områder"',
    async ({ page }) => {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      // Fail here, not in a later assertion, if the tenant is not the one this file is written for.
      const status = await callOk(page.request, 'GET', STATUS_API, token, 'reading the compliance module status');
      expect(status.model?.enabled, 'the module starts off on this tenant').toBe(false);

      // The filter answers before the area is looked up, so the id needs no area behind it.
      await call(page.request, 'PUT', `${MODULE_API}/shared-locations/1/modules`, token,
        'PUT compliance-module/shared-locations/1/modules while off', { data: { modules: [1] }, status: 404 });

      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      // "Områder" is opened from "Planlægning", which the guard sends to the start page while the module is off.
      await expectRedirectedToStartPage(page, PLANNING_URL);
    });
});
