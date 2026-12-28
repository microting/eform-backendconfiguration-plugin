import { test, expect, Locator, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { exactText } from '../compliance-history-fixture';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * Correction plan step P3 (shard zp): Ejendomme › Oversigt without the "Opsætning" button (it is in the menu) and with
 * the readiness chips, Ejendomme › Områder with only the customer-wide list of area types (GAP-omraader A), and the
 * places of one property edited on its card ("Stalde og områder" › "Redigér steder"). An old link to the former
 * "Steder på ejendommen" view goes on to the card. Screenshots go to playwright-results/compliance-ejendomme/ (the zp
 * artifact) for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch (SLOW_API_TIMEOUT) and one SDK-backed create: 3 min.
  SETUP: 180000,
  // Sign-in, the page and its reads: 3 min.
  PAGE: 180000,
  // Sign-in, the card and its reads, a place created and read again: 4 min.
  PLACES: 240000,
} as const;

const PROPERTIES_API = `${MODULE_API}/properties`;
const AREA_TYPES_API = `${MODULE_API}/area-types`;
const MODULE_PATH = `/plugins/${PLUGIN}/compliance-module`;
const PROPERTIES_PATH = `${MODULE_PATH}/properties`;
const AREAS_PATH = `${MODULE_PATH}/areas`;
const CARD_PATH = (id: number) => `${PROPERTIES_PATH}/${id}`;
const LOCATIONS_API = (id: number) => `${PROPERTIES_API}/${id}/locations`;

const STAMP = `${Date.now()}`.slice(-6);
const digits = (n: number) => Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
const PROPERTY = { street: `Stedvej ${STAMP}`, zipCode: '7100', city: 'Vejle', cvr: digits(8), chr: digits(6) };
const PROPERTY_NAME = `Stedgården P3 ${STAMP}`;
const PLACE = `Kalvehytte P3 ${STAMP}`;

let propertyId = 0;

/** Opens the property card on "Stalde og områder" › "Redigér steder" by URL; returns the places tree once read. */
async function openCardPlaces(page: Page, path: string): Promise<Locator> {
  await leaveCurrentDocument(page);
  const tree = waitForApiResponse(page, `GET the places of ${PROPERTY_NAME}`,
    r => isApi(r, 'GET', LOCATIONS_API(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(tree);
  await page.goto(`${BASE_URL}${path}`, { timeout: API_TIMEOUT });
  await okBody(await tree, 'the places');
  await expect(page).toHaveURL(new RegExp(`${CARD_PATH(propertyId)}\\?.*places=edit`), { timeout: UI_TIMEOUT });
  await expect(page.locator('#compliancePropertyCardName')).toHaveText(PROPERTY_NAME, { timeout: UI_TIMEOUT });
  await expect(page.locator('#compliancePropertyCardEditPlacesToggle')).toHaveAttribute('aria-pressed', 'true',
    { timeout: UI_TIMEOUT });
  return page.locator('#compliancePropertyCardTabPanel app-compliance-locations-tree');
}

test.describe.serial('Compliance (ny) › Ejendomme and Områder (P3)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    const created = await callOk(request, 'POST', PROPERTIES_API, token, 'creating the property', {
      data: { ...PROPERTY, name: PROPERTY_NAME, ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    propertyId = created.model.id;
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('Ejendomme › Oversigt has no Opsætning button and shows the readiness chip in Skallen wording',
    async ({ page }) => {
      test.setTimeout(BUDGET.PAGE);
      await leaveCurrentDocument(page);
      const list = waitForApiResponse(page, 'GET compliance-module/properties', r => isApi(r, 'GET', PROPERTIES_API),
        API_TIMEOUT);
      ignoreUnhandledRejections(list);
      await page.goto(`${BASE_URL}${PROPERTIES_PATH}`, { timeout: API_TIMEOUT });
      await okBody(await list, 'the properties');

      await expect(page.locator('#compliancePropertiesCreate')).toBeVisible({ timeout: UI_TIMEOUT });
      await expect(page.locator('#compliancePropertiesSetupLink'), 'Opsætning is in the menu now').toHaveCount(0,
        { timeout: UI_TIMEOUT });
      const chip = page.locator(`#compliancePropertiesTable tr[data-property-id="${propertyId}"] .compliancePropertyReady`);
      await expect(chip, 'a new property is not ready yet').toHaveText(/^\s*\d+ af \d+\s*$/, { timeout: UI_TIMEOUT });
      await expect(chip).toHaveClass(/\bbadge-warning\b/, { timeout: UI_TIMEOUT });
      await captureNewPage(page, 'p3-01-ejendomme-oversigt');
    });

  test('Ejendomme › Områder shows only the customer-wide list of area types', async ({ page }) => {
    test.setTimeout(BUDGET.PAGE);
    await leaveCurrentDocument(page);
    const types = waitForApiResponse(page, 'GET compliance-module/area-types', r => isApi(r, 'GET', AREA_TYPES_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(types);
    await page.goto(`${BASE_URL}${AREAS_PATH}`, { timeout: API_TIMEOUT });
    await okBody(await types, 'the area types');

    await expect(page.locator('#complianceAreasTitle')).toHaveText('Områder', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaTypesPanel')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreasProperty'), 'no property picker').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreasTabs'), 'no Typer / Steder tabs').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('app-compliance-locations-tree'), 'no places tree').toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'p3-02-omraader');
  });

  test('an old "Steder på ejendommen" link opens the property card with its places tree', async ({ page }) => {
    test.setTimeout(BUDGET.PAGE);
    const tree = await openCardPlaces(page, `${AREAS_PATH}?propertyId=${propertyId}&tab=places`);
    await expect(tree.locator('#complianceLocationNewBtn')).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('the property card adds a place in "Redigér steder" and lists it under "Stalde og områder"', async ({ page }) => {
    test.setTimeout(BUDGET.PLACES);
    const tree = await openCardPlaces(page, `${CARD_PATH(propertyId)}?tab=areas&places=edit`);

    await tree.locator('#complianceLocationNewBtn').click({ timeout: UI_TIMEOUT });
    // No type is chosen yet, so the kind is free.
    const kind = tree.locator('#complianceLocationKind');
    await expect(kind).toBeEnabled({ timeout: UI_TIMEOUT });
    await kind.selectOption({ label: 'Stald' }, { timeout: UI_TIMEOUT });
    const name = tree.locator('#complianceLocationName');
    await name.fill(PLACE, { timeout: UI_TIMEOUT });
    await expect(name).toHaveValue(PLACE, { timeout: UI_TIMEOUT });
    const create = waitForApiResponse(page, `POST the place ${PLACE}`,
      r => isApi(r, 'POST', LOCATIONS_API(propertyId)), API_TIMEOUT);
    const reread = waitForApiResponse(page, 'GET the places after the add',
      r => isApi(r, 'GET', LOCATIONS_API(propertyId)), API_TIMEOUT);
    ignoreUnhandledRejections(create, reread);
    await tree.locator('#complianceLocationSaveBtn').click({ timeout: UI_TIMEOUT });
    const placeId = (await okBody(await create, `adding ${PLACE}`)).model;
    await okBody(await reread, 'the places after the add');
    await expect(tree.locator(`#complianceLocationsTable tr[data-location-id="${placeId}"] .location-name`))
      .toHaveText(exactText(PLACE), { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'p3-03-ejendomskort-rediger-steder');

    // "Tilbage til områderne": the card's own list shows the new place.
    await page.locator('#compliancePropertyCardEditPlacesToggle').click({ timeout: UI_TIMEOUT });
    await expect(page).not.toHaveURL(/places=edit/, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#compliancePropertyCardAreasTable tr[data-location-id="${placeId}"] .location-name`))
      .toHaveText(exactText(PLACE), { timeout: UI_TIMEOUT });
  });
});
