import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { UI_TIMEOUT } from '../wait-helpers';
import { STATUS_API, sidebarEntries, waitForSidebar } from '../zn/compliance-module.helpers';
import { expectRedirectedToStartPage } from '../zn/compliance-control-sets.helpers';
import { FORM_API, RENDER_API, REPORTS_URL, SAVED_API, rawCall } from './compliance-reports.helpers';

/**
 * Part 4c of the Compliance module while it is OFF (shard zo): there is no way into "Rapporter" (no sidebar entry, no
 * tab, its URL redirects) and every reports route answers a bare 404 (ComplianceModuleFilter).
 *
 * This file never sets the switch. It sorts before compliance-reports.spec.ts (which turns the switch on and off
 * again) and runs first in the shard's fresh database, where the module starts off; the setup reads the switch and
 * fails at once, naming the cause, if anything turned it on. The positive control that the same routes exist with the
 * switch on is compliance-reports.spec.ts itself, which uses each of them.
 */

// Sign-in (up to a minute), the guard's redirect (the switch read and the start page, about a minute), the switch
// read, and seven API calls of up to SLOW_API_TIMEOUT each (one soffice-free 404 each, normally milliseconds): 10 min.
const OFF_TIMEOUT = 600000;

let token = '';

test.describe('The Rapporter tab, switched off', () => {
  test.describe.configure({ timeout: OFF_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(OFF_TIMEOUT);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the module is off in the shard\'s fresh database (this spec never sets the switch; '
      + 'an earlier spec of shard zo left it on)').toBe(false);
  });

  test('no "Rapporter" tab, /compliance-module/reports redirects, and every reports route answers 404',
    async ({ page }) => {
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      const entries = await sidebarEntries(page);
      expect(entries.filter(e => (e.href ?? '').includes('/compliance-module')), 'no sidebar entry links to the module')
        .toEqual([]);

      // The guard reads the switch and sends the user to the start page, where none of the module's tabs is shown.
      await expectRedirectedToStartPage(page, REPORTS_URL);
      // Follows from the redirect (the start page shows no module tab at all); the redirect and the sidebar above are
      // the evidence, this only names the tab the test is about.
      await expect(page.locator('#complianceModuleTab-reports'), 'no "Rapporter" tab').toHaveCount(0,
        { timeout: UI_TIMEOUT });

      // A body each route would take while on, so the 404 cannot be a binding refusal.
      const spec = {
        setId: 1, propertyIds: null, controlFolderId: null, excludedTemplateIds: [], periodKind: 1, periodYear: null,
        periodFrom: null, periodTo: null, dateFormat: 1, tableLayout: 1, orientation: 2, content: 31,
      };
      const routes: [('GET' | 'POST' | 'PUT' | 'DELETE'), string, unknown][] = [
        ['GET', FORM_API, undefined],
        ['GET', `${FORM_API}?setId=1`, undefined],
        ['POST', RENDER_API, spec],
        ['GET', SAVED_API, undefined],
        ['POST', SAVED_API, { ...spec, name: 'Off', archiveFolderId: 1, autoUpdate: true }],
        ['PUT', `${SAVED_API}/1/auto-update`, { on: true }],
        ['DELETE', `${SAVED_API}/1`, undefined],
      ];
      for (const [method, url, data] of routes) {
        expect(await rawCall(page.request, method, url, token, data), `${method} ${url} while off`)
          .toEqual({ status: 404, text: '' });
      }
    });
});
