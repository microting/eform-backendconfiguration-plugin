import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { OverviewRow, loadOverview, twelveMonthsAgoIso } from '../compliance-history-fixture';
import { SLOW_API_TIMEOUT } from '../wait-helpers';
import { setComplianceModule, sidebarEntries, waitForSidebar } from './compliance-module.helpers';
import { expectRedirectedToStartPage, today } from './compliance-control-sets.helpers';
import {
  CONTROL_STATUS_API,
  STATUS_URL,
  StatusSetRow,
  officeRegistrationApi,
  rawAnswer,
} from './compliance-status.helpers';

/**
 * Part 4 of the Compliance module while it is OFF (shard zn). The binding rule: no existing tenant sees any change in
 * what it already uses, so there is no way into the "Status" tab (no sidebar entry, its URL redirects), its API answers
 * 404 (and answers 200 for the same URLs with the switch briefly on, so the 404 is the switch and not a missing
 * route), and the Compliance page shows the numbers the API listed before the tests.
 *
 * The setup sets the switch off itself, so this file does not depend on what an earlier spec of the shard left. The
 * module's tabs exist only on the module's own pages, which are not reachable while it is off; the redirect is the
 * evidence for them. A property is seeded (a fresh CI database has none), so the Compliance page has a row to compare.
 */

// One budget for the setup and every test, the largest of them: sign-in up to a minute, then the setup's property
// dialog and list refresh (about 2 min), a switch call (SLOW_API_TIMEOUT) and its read-back, and the overview
// (SLOW_API_TIMEOUT); or the first test's switch on and off (two of each) and eight API calls (each up to
// SLOW_API_TIMEOUT): 7 minutes.
const OFF_TIMEOUT = 420000;

const rand = generateRandmString(6);
const property = {
  name: `KS Status av ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
};

const OVERVIEW_API = '/api/backend-configuration-pn/compliance-report/overview';

function pick(rows: OverviewRow[]) {
  return rows
    .map(r => ({
      propertyId: r.propertyId, total: r.total, done: r.done, overdue: r.overdue, dueTotal: r.dueTotal,
      dueDone: r.dueDone, compliancePct: r.compliancePct,
    }))
    .sort((a, b) => a.propertyId - b.propertyId);
}

let token = '';
/** The Compliance page's "Oversigt" over twelve months, as the API lists it before the tests. */
let overviewBefore: ReturnType<typeof pick> = [];

test.describe('The Status tab, switched off', () => {
  test.describe.configure({ timeout: OFF_TIMEOUT });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(OFF_TIMEOUT);
    const page = await browser.newPage();
    try {
      token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      // Off, whatever an earlier spec left (setComplianceModule reads the switch back).
      await setComplianceModule(page.request, token, false);

      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      const properties = new BackendConfigurationPropertiesPage(page);
      await properties.goToProperties();
      await properties.createProperty(property);

      const body = await callOk(page.request, 'POST', OVERVIEW_API, token, 'reading the compliance overview', {
        data: { propertyId: null, boardIds: [], tagIds: [], siteIds: [], dateFrom: twelveMonthsAgoIso(), dateTo: today() },
        timeout: SLOW_API_TIMEOUT,
      });
      overviewBefore = pick(body.model?.rows ?? []);
      expect(overviewBefore.length, 'the overview lists the seeded property').toBeGreaterThan(0);
    } finally {
      await page.close();
    }
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('no way into "Status": no sidebar entry, the URL redirects, the API answers 404 and only because it is off',
    async ({ page }) => {
      const entries = await sidebarEntries(page);
      expect(entries.filter(e => (e.href ?? '').includes('/compliance-module')), 'no sidebar entry links to the module')
        .toEqual([]);
      // The guard reads the switch and sends the user to the start page (and shows none of the module's tabs).
      await expectRedirectedToStartPage(page, STATUS_URL);

      const period = `from=${today()}&to=${today()}`;
      const listUrl = `${CONTROL_STATUS_API}?${period}`;

      // Positive control: with the switch briefly on, the same list URL and the first set's URL answer 200, so the 404
      // below comes from the switch and not from a route that is not there. Turned off again whatever happens.
      let setUrl = '';
      try {
        await setComplianceModule(page.request, token, true);
        const on = await rawAnswer(page.request, 'GET', listUrl, token);
        expect(on.status, 'the list answers while the module is on').toBe(200);
        const sets: StatusSetRow[] = JSON.parse(on.text).model ?? [];
        expect(sets.length, 'the module has its locked set while on').toBeGreaterThan(0);
        setUrl = `${CONTROL_STATUS_API}/sets/${sets[0].setId}?${period}`;
        expect((await rawAnswer(page.request, 'GET', setUrl, token)).status, 'the set answers while the module is on')
          .toBe(200);
      } finally {
        await setComplianceModule(page.request, token, false);
      }

      // Off: ComplianceModuleFilter answers a bare 404 for every part 4 route, with no body.
      const urls: [string, string][] = [
        [listUrl, 'GET compliance-module/control-status'],
        [setUrl, 'GET compliance-module/control-status/sets/{id}'],
        [`${CONTROL_STATUS_API}/controls/1/rounds?${period}`, 'GET compliance-module/control-status/controls/{id}/rounds'],
        [officeRegistrationApi(1), 'GET compliance-module/control-status/rounds/{id}/office-registration'],
      ];
      for (const [url, what] of urls) {
        expect(await rawAnswer(page.request, 'GET', url, token), `${what} while off`).toEqual({ status: 404, text: '' });
      }
      expect(await rawAnswer(page.request, 'POST', officeRegistrationApi(1), token,
        { siteId: 1, doneDate: today(), note: null, answers: [] }),
      'POST compliance-module/control-status/rounds/{id}/office-registration while off').toEqual({ status: 404, text: '' });
    });

  test('the Compliance page shows the same numbers as read via API before the spec', async ({ page }) => {
    // The page's own call over the same twelve months; loadOverview also checks that the table has one row per row.
    const shown = await loadOverview(page);
    expect(pick(shown), 'Oversigt shows the numbers the API listed before the spec').toEqual(overviewBefore);
  });
});
