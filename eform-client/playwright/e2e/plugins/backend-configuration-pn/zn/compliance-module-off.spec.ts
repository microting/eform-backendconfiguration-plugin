import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import {
  ENTRY_BEFORE_REPORT_ID,
  FOLDERS_API,
  MODULE_MENU_ID,
  MODULE_MENU_LABEL,
  REPORT_MENU_HREF,
  REPORT_MENU_ID,
  REPORT_MENU_LABEL,
  STATUS_API,
  TEMPLATES_API,
  TEMPLATES_URL,
  expectNotFound,
  isApi,
  myEformsLabelsViaApi,
  okBody,
  openMyEforms,
  sidebarEntries,
  waitForSidebar,
} from './compliance-module.helpers';

/**
 * What an administrator sees while the new Compliance module is OFF (shard zn). This file sorts before
 * compliance-module-templates.spec.ts, so it runs first in the shard, on a tenant that never had the module; it never
 * sets the switch. The binding rule: no existing tenant sees any change in what it already uses.
 */

// Each test signs in through the login page (up to a minute on a cold app, archive-api-helpers COLD_APP_TIMEOUT) and
// then makes at most three page calls (API_TIMEOUT / SLOW_API_TIMEOUT each): 3 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 180000;

/** "Mine eForms" as the API listed it before any test of this file ran. */
let myEformsBefore: string[] = [];

test.describe('The new Compliance module, switched off', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    // Fail here, not in a later assertion, if the tenant is not the one this file is written for.
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the module starts off on this tenant').toBe(false);
    myEformsBefore = await myEformsLabelsViaApi(request, token);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('the menu has no "Compliance (ny)"', async ({ page }) => {
    await expect(page.locator(`app-navigation #${MODULE_MENU_ID}`)).toHaveCount(0, { timeout: UI_TIMEOUT });
    const entries = await sidebarEntries(page);
    // By label and by link too: the entry cannot hide by lacking its id.
    expect(entries.filter(e => e.label === MODULE_MENU_LABEL), 'no sidebar entry is called "Compliance (ny)"')
      .toEqual([]);
    expect(entries.filter(e => (e.href ?? '').includes('/compliance-module')), 'no sidebar entry links to the module')
      .toEqual([]);
  });

  test('"Compliance" keeps its name, link and place', async ({ page }) => {
    const entries = await sidebarEntries(page);
    const reports = entries.filter(e => e.id === REPORT_MENU_ID);
    expect(reports, 'one "Compliance" entry, with its name and link').toEqual([
      { id: REPORT_MENU_ID, label: REPORT_MENU_LABEL, href: REPORT_MENU_HREF },
    ]);
    const index = entries.findIndex(e => e.id === REPORT_MENU_ID);
    expect(entries[index - 1]?.id, '"Compliance" comes right after the entry before it today')
      .toBe(ENTRY_BEFORE_REPORT_ID);
    expect(entries.map(e => e.label).filter(label => /compliance/i.test(label)), 'the sidebar has one Compliance entry')
      .toEqual([REPORT_MENU_LABEL]);
  });

  test('the new URL redirects to the start page', async ({ page }) => {
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);

    for (const path of [TEMPLATES_URL, `${TEMPLATES_URL}/1`]) {
      await leaveCurrentDocument(page);
      // complianceModuleGuard reads the switch on every navigation; off sends the user to '/'.
      const status = waitForApiResponse(page, `GET compliance-module/status from the guard for ${path}`,
        r => isApi(r, 'GET', STATUS_API), API_TIMEOUT);
      ignoreUnhandledRejections(status);
      await page.goto(`${BASE_URL}${path}`, { timeout: API_TIMEOUT });
      expect((await okBody(await status, 'the switch')).model?.enabled, 'the guard reads the switch off').toBe(false);
      await expect(page, `${path} redirects to the start page`).toHaveURL(`${BASE_URL}/`, { timeout: UI_TIMEOUT });
      await expect(page.locator('#mainPageEFormsTableBody'), 'the start page is Mine eForms')
        .toBeVisible({ timeout: API_TIMEOUT });
      await expect(page.locator('#complianceTemplatesWorkspace, #complianceEditorTitle')).toHaveCount(0, {
        timeout: UI_TIMEOUT,
      });
    }

    // Not even by API: ComplianceModuleFilter answers 404 while the module is off.
    await expectNotFound(page.request, token, TEMPLATES_API, 'GET compliance-module/templates while off');
    await expectNotFound(page.request, token, FOLDERS_API, 'GET compliance-module/folders while off');
  });

  test('"Mine eForms" shows the same rows', async ({ page }) => {
    const shown = await openMyEforms(page);
    expect(shown.length, 'Mine eForms has as many rows as the API listed before the spec').toBe(myEformsBefore.length);
    expect([...shown].sort(), 'Mine eForms shows the names the API listed before the spec')
      .toEqual([...myEformsBefore].sort());
  });
});
