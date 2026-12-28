import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { fillInDialog } from '../dialog-helpers';
import { UI_TIMEOUT } from '../wait-helpers';
import {
  MODULE_MENU_ID,
  MODULE_MENU_LABEL,
  STATUS_API,
  TEMPLATES_API,
  expectNotFound,
  setComplianceModule,
  sidebarEntries,
  waitForSidebar,
} from '../zn/compliance-module.helpers';
import {
  CREATE_REQUEST_KEYS,
  NEW_API_URLS,
  NEW_PAGE_PATHS,
  PROPERTIES_MENU_ID,
  PROPERTIES_MENU_LABEL,
  PROPERTIES_URL,
  PropertyInput,
  UPDATE_REQUEST_KEYS,
  expectDialogScreenshot,
  expectNoDataWhileOff,
  expectPropertiesPageScreenshot,
  expectRouteRefused,
  fillCreateDialog,
  openCreateDialog,
  openPropertiesPage,
  openRowDialog,
  sdkLanguageIds,
  submitDialog,
} from './compliance-ejendomme.helpers';

/**
 * Roadmap step N8 (phase 7a): the safety net before any new Ejendomme page of "Compliance (ny)" ships (shard zp).
 *
 *  1. Module off: no "Compliance (ny)" menu link, the new page routes are refused and the new API gives no data.
 *  2. The old Ejendomme page (list, create, edit, delete) with the module off and then on: every screenshot is compared
 *     with ONE committed baseline (zp/compliance-ejendomme-base.spec.ts-snapshots/), so the page looks the same in
 *     both states and as it does today; the create and update requests have today's shape.
 *
 * The shard's database is fresh, so the module starts off and the property list starts empty. This file sorts before
 * compliance-ejendomme-screenshots.spec.ts, which switches the module on. The tests are serial: the "on" half needs the
 * switch test before it.
 *
 * Do not loosen a baseline or a request shape to get green: a difference here is a change for existing customers.
 */

// Each test signs in through the login page (up to a minute and a half on a cold app) and then makes a few page
// calls (API_TIMEOUT each): 3 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 180000;
// The Ejendomme round trip: sign-in, the list, then create and delete through the SDK (SLOW_API_TIMEOUT each, with
// their list refreshes) and an update: 7 minutes.
const ROUND_TRIP_TIMEOUT = 420000;

const CREATED: PropertyInput = {
  cvr: '12345678',
  mainMailAddress: 'ejendom-n8@example.com',
  name: 'N8 Testejendom',
  chr: '12345',
  address: 'Testvej 1, 8000 Aarhus C',
};
const EDITED: PropertyInput = {
  ...CREATED,
  name: 'N8 Testejendom ændret',
  address: 'Testvej 2, 8000 Aarhus C',
};

/** The SDK ids of da, en-US and de-DE on this database. */
let languageIds: number[] = [];

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/**
 * The old page's sidebar link is there, with its link, whatever the module's state; while the module is on its name
 * is marked " (gammel)" (M2).
 */
async function expectPropertiesMenuLink(page: Page, moduleOn = false): Promise<void> {
  const entries = await sidebarEntries(page);
  const label = moduleOn ? `${PROPERTIES_MENU_LABEL} (gammel)` : PROPERTIES_MENU_LABEL;
  expect(entries.filter(e => e.id === PROPERTIES_MENU_ID), `one "${label}" entry, with its name and link`).toEqual([
    { id: PROPERTIES_MENU_ID, label, href: PROPERTIES_URL },
  ]);
}

/**
 * The old Ejendomme page against its baseline. While the module is on, the page title (read from the menu, M2) is
 * "Ejendomme (gammel)": the one intended difference. It is asserted, then the title text is set back to today's for
 * the comparison, so the rest of the page must still match the baseline pixel for pixel.
 */
async function expectOldPropertiesPage(page: Page, name: string, moduleOn: boolean): Promise<void> {
  if (!moduleOn) {
    await expectPropertiesPageScreenshot(page, name);
    return;
  }
  const title = page.locator('app-properties-container > mat-card h2');
  const marked = `${PROPERTIES_MENU_LABEL} (gammel)`;
  await expect(title, 'the old page is titled "(gammel)" while the module is on').toHaveText(marked, { timeout: UI_TIMEOUT });
  const setTitle = (text: string) => title.evaluate((el, t) => { el.textContent = t; }, text, { timeout: UI_TIMEOUT });
  await setTitle(PROPERTIES_MENU_LABEL);
  try {
    await expectPropertiesPageScreenshot(page, name);
  } finally {
    await setTitle(marked);
  }
}

/**
 * The old Ejendomme page end to end: the empty list, the empty and the filled create dialog, the row, the prefilled
 * edit dialog, the edited row, the delete dialog and the empty list again. Each screenshot is compared with the same
 * baseline in both module states; the create and update requests are compared with today's shape.
 */
async function ejendommeRoundTrip(page: Page, moduleOn = false): Promise<void> {
  await signIn(page);
  await expectPropertiesMenuLink(page, moduleOn);
  expect(await openPropertiesPage(page), 'the list starts empty on this shard').toEqual([]);
  await expectOldPropertiesPage(page, 'ejendomme-list-empty.png', moduleOn);

  // Create.
  await openCreateDialog(page);
  await expectDialogScreenshot(page, 'ejendomme-create-empty.png');
  await fillCreateDialog(page, CREATED);
  await expectDialogScreenshot(page, 'ejendomme-create-filled.png');
  const created = await submitDialog(page, '#propertyCreateSaveBtn', 'POST', 'creating the property');
  const createBody = created.request.postDataJSON();
  expect(Object.keys(createBody).sort(), 'the create request has today\'s keys').toEqual(CREATE_REQUEST_KEYS);
  expect(createBody, 'the create request has today\'s values').toEqual({
    ...CREATED,
    workorderEnable: false,
    tailBiteEnabled: false,
    // Typing a CVR number marks the property as a farm (onNameFilterChanged).
    isFarm: true,
    languagesIds: languageIds,
  });
  expect(created.rows, 'the list has the new property').toHaveLength(1);
  const row = created.rows[0];
  expect(row, 'the list returns the property as it was created').toMatchObject({
    ...CREATED,
    isFarm: true,
    workorderEnable: false,
    tailBiteEnabled: false,
    isWorkersAssigned: false,
  });
  expect((row.languages ?? []).map((l: any) => l.id).sort(), 'the property has the three languages')
    .toEqual([...languageIds].sort());
  await expectOldPropertiesPage(page, 'ejendomme-list-created.png', moduleOn);

  // Edit.
  await openRowDialog(page, CREATED.name, 'editPropertyBtn', '#editCVRNumber');
  for (const [field, value] of [
    ['#editCVRNumber', CREATED.cvr],
    ['#editMainMailAddress', CREATED.mainMailAddress],
    ['#editPropertyName', CREATED.name],
    ['#editCHRNumber', CREATED.chr],
    ['#editPropertyAddress', CREATED.address],
  ]) {
    await expect(page.locator(field), `${field} is prefilled`).toHaveValue(value, { timeout: UI_TIMEOUT });
  }
  await expectDialogScreenshot(page, 'ejendomme-edit-prefilled.png');
  await fillInDialog(page, page.locator('#editPropertyName'), EDITED.name);
  await fillInDialog(page, page.locator('#editPropertyAddress'), EDITED.address);
  const updated = await submitDialog(page, '#propertyEditSaveBtn', 'PUT', 'updating the property');
  const updateBody = updated.request.postDataJSON();
  expect(Object.keys(updateBody).sort(), 'the update request has today\'s keys').toEqual(UPDATE_REQUEST_KEYS);
  expect(updateBody, 'the update request is the listed row with the form on top').toEqual({
    ...row,
    ...EDITED,
    workorderEnable: false,
    tailBiteEnabled: false,
    isFarm: true,
    // The form turns a missing industry code into ''.
    industryCode: row.industryCode || '',
    languagesIds: row.languages.map((l: any) => l.id),
  });
  expect(updated.rows, 'the list still has one property').toHaveLength(1);
  expect(updated.rows[0], 'the list returns the edited property').toMatchObject({ ...EDITED, id: row.id });
  await expectOldPropertiesPage(page, 'ejendomme-list-edited.png', moduleOn);

  // Delete.
  await openRowDialog(page, EDITED.name, 'deletePropertyBtn', '#propertyDeleteCancelBtn');
  await expectDialogScreenshot(page, 'ejendomme-delete.png');
  const deleted = await submitDialog(page, '#propertyDeleteDeleteBtn', 'DELETE', 'deleting the property');
  expect(new URL(deleted.request.url()).searchParams.get('propertyId'), 'the delete request names the property')
    .toBe(String(row.id));
  expect(deleted.rows, 'the list is empty again').toEqual([]);
  await expectOldPropertiesPage(page, 'ejendomme-list-empty.png', moduleOn);
}

test.describe.serial('Ejendomme test base: the module off, then the old page in both states', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    // Fail here, not in a later assertion, if the tenant is not the one this file is written for.
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the module starts off on this shard').toBe(false);
    languageIds = await sdkLanguageIds(request, token);
  });

  test('off: the menu has no "Compliance (ny)"', async ({ page }) => {
    await signIn(page);
    await expect(page.locator(`app-navigation #${MODULE_MENU_ID}`)).toHaveCount(0, { timeout: UI_TIMEOUT });
    const entries = await sidebarEntries(page);
    // By label and by link too: the entry cannot hide by lacking its id.
    expect(entries.filter(e => e.label === MODULE_MENU_LABEL), 'no sidebar entry is called "Compliance (ny)"')
      .toEqual([]);
    expect(entries.filter(e => (e.href ?? '').includes('/compliance-module')), 'no sidebar entry links to the module')
      .toEqual([]);
    await expectPropertiesMenuLink(page);
  });

  test('off: the new Ejendomme routes are refused', async ({ page }) => {
    await signIn(page);
    for (const path of NEW_PAGE_PATHS) {
      await expectRouteRefused(page, path);
    }
  });

  test('off: the new Ejendomme API gives no data', async ({ request }) => {
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    // The control: an endpoint of the module that exists answers 404 from ComplianceModuleFilter.
    await expectNotFound(request, token, TEMPLATES_API, 'GET compliance-module/templates while off');
    for (const url of NEW_API_URLS) {
      await expectNoDataWhileOff(request, token, url);
    }
  });

  test('off: the old Ejendomme page looks and behaves as today', async ({ page }) => {
    test.setTimeout(ROUND_TRIP_TIMEOUT);
    await ejendommeRoundTrip(page);
  });

  test('switching the module on shows "Compliance (ny)"', async ({ page }) => {
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(page.request, token, true);
    // Without this the "on" test below would prove nothing.
    await signIn(page);
    await expect(page.locator(`app-navigation #${MODULE_MENU_ID}`), 'the module is on in the menu')
      .toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('on: the old Ejendomme page looks and behaves as with the module off', async ({ page }) => {
    test.setTimeout(ROUND_TRIP_TIMEOUT);
    await ejendommeRoundTrip(page, true);
  });
});
