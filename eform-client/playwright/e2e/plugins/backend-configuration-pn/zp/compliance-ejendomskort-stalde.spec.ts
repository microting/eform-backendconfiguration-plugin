import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { dialogReady, fillInDialog } from '../dialog-helpers';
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
 * Plan step EM-4 (EJD-steder B, shard zp): the property card's "Stalde og områder" is Skallen's one table, with
 * Område, Betegnelse, Kategori, Compliance and Halebid, "afviger", Afslut, and "Afsluttede (n)" as a fold-out under
 * it; the old "Redigér steder" mode is gone. Places are added and renamed in the table, and the slurry tanks live in
 * it with the Miljøtilsyn step 1 data (Åben / Lukket, alarm, Nedlæg with a reason, Genopret), written through the
 * tank matrix's calls so step 1 shows the same. Screenshots go to the zp artifact for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls and shared-area writes).
const BUDGET = {
  // Token, the switch (SDK-backed), one SDK-backed create and one area: 4 min.
  SETUP: 240000,
  // Sign-in, the card and its five reads, two writes with their rereads: 5 min.
  TABLE: 300000,
  // Sign-in, the card, a tank created and edited (three writes), step 1 and its read: 6 min.
  TANK: 360000,
  // Sign-in, the card, Nedlæg and Genopret (shared-area writes, controls closed): 5 min.
  CLOSE: 300000,
} as const;

const PROPERTIES_API = `${MODULE_API}/properties`;
const LOCATIONS_API = (id: number) => `${PROPERTIES_API}/${id}/locations`;
const CARD_API = (id: number) => `${PROPERTIES_API}/${id}/card`;
const TANKS_API = (id: number) => `${PROPERTIES_API}/${id}/tanks`;
const TANK_API = (id: string | number) => `${MODULE_API}/tanks/${id}`;
const SETUP_API = `${MODULE_API}/miljoetilsyn/setup`;
const CARD_PATH = (id: number) => `/plugins/${PLUGIN}/compliance-module/properties/${id}`;
const STEP1_PATH = `/plugins/${PLUGIN}/compliance-module/program/miljoetilsyn/setup`;

// This run's own names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const PROPERTY = { street: `Staldvej ${STAMP}`, zipCode: '7100', city: 'Vejle' };
const PROPERTY_NAME = `Staldgården EM4 ${STAMP}`;
const STABLE = `Løbestald EM4 ${STAMP}`;
const STABLE_RENAMED = `Løbestald øst EM4 ${STAMP}`;
const KIND_STABLE = 1;
const COMPLIANCE = 1;
const TAIL_BITE = 2;

let propertyId = 0;
let stableId = 0;
let tankId = '';

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/** Opens the card on "Stalde og områder" and waits for the tab's reads (areas, closed areas, tanks). */
async function openTab(page: Page) {
  await leaveCurrentDocument(page);
  const reads = [
    [LOCATIONS_API(propertyId), 'the open areas'],
    [`${CARD_API(propertyId)}/closed-areas`, 'the closed areas'],
    [SETUP_API, 'the tanks (Miljøtilsyn step 1)'],
  ].map(([pathname, what]) => {
    const wait = waitForApiResponse(page, `GET ${pathname} (${what})`, r => isApi(r, 'GET', pathname), API_TIMEOUT);
    ignoreUnhandledRejections(wait);
    return wait.then(r => okBody(r, what));
  });
  await page.goto(`${BASE_URL}${CARD_PATH(propertyId)}?tab=areas`, { timeout: API_TIMEOUT });
  await Promise.all(reads);
  await expect(page.locator('#compliancePropertyCardName')).toHaveText(PROPERTY_NAME, { timeout: UI_TIMEOUT });
  return page.locator('app-compliance-property-areas-tab');
}

/** Runs `act` and waits for its write and the table's reread of the areas after it. */
async function write(page: Page, what: string, method: string, pathname: string, act: () => Promise<void>) {
  const call = waitForApiResponse(page, `${method} ${pathname} (${what})`, r => isApi(r, method, pathname),
    SLOW_API_TIMEOUT);
  const reread = waitForApiResponse(page, `GET the areas after ${what}`,
    r => isApi(r, 'GET', LOCATIONS_API(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(call, reread);
  await act();
  const body = await okBody(await call, what);
  await okBody(await reread, `the areas after ${what}`);
  return body;
}

test.describe.serial('Ejendomskort › Stalde og områder (Compliance (ny), EM-4)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    const created = await callOk(request, 'POST', PROPERTIES_API, token, 'creating the property', {
      data: { ...PROPERTY, name: PROPERTY_NAME, chr: null, cvr: null, ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    propertyId = created.model.id;
    stableId = (await callOk(request, 'POST', LOCATIONS_API(propertyId), token, `creating ${STABLE}`, {
      data: { parentId: null, kind: KIND_STABLE, name: STABLE, modules: [COMPLIANCE] },
    })).model;
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('the tab is Skallen\'s table, without "Redigér steder"; Betegnelse renames an area', async ({ page }) => {
    test.setTimeout(BUDGET.TABLE);
    const tab = await openTab(page);

    await expect(tab.locator('#compliancePropertyCardAreasTable thead th'))
      .toHaveText(['', 'Område', 'Betegnelse', 'Kategori', 'Compliance', 'Halebid', '', ''], { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardEditPlacesToggle'), 'no "Redigér steder"').toHaveCount(0,
      { timeout: UI_TIMEOUT });
    const row = tab.locator(`#compliancePropertyCardAreasTable tbody tr[data-location-id="${stableId}"]`);
    await expect(row.locator('.location-name')).toHaveValue(STABLE, { timeout: UI_TIMEOUT });
    await expect(row.locator('.location-kind')).toHaveText('Stald', { timeout: UI_TIMEOUT });
    await expect(row.locator(`#compliancePropertyAreasModule-${stableId}-${COMPLIANCE}`)).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(tab.locator('#compliancePropertyCardClosedToggle'), 'the fold-out is under the table')
      .toHaveText('Afsluttede (0)', { timeout: UI_TIMEOUT });
    await expect(tab.locator('#compliancePropertyAreasClosed')).not.toHaveAttribute('open', '', { timeout: UI_TIMEOUT });

    // A ticked row shows the bulk bar.
    await row.locator(`#compliancePropertyCardSelect-${stableId}`).check({ timeout: UI_TIMEOUT });
    await expect(tab.locator('#compliancePropertyCardSelectedCount')).toContainText('1 valgt', { timeout: UI_TIMEOUT });
    await expect(tab.locator(`#compliancePropertyCardAddModule-${TAIL_BITE}`)).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em4-01-stalde-og-omraader');
    await row.locator(`#compliancePropertyCardSelect-${stableId}`).uncheck({ timeout: UI_TIMEOUT });

    const name = row.locator('.location-name');
    await name.fill(STABLE_RENAMED, { timeout: UI_TIMEOUT });
    await write(page, `renaming ${STABLE}`, 'PUT', `${MODULE_API}/locations/${stableId}`,
      () => name.press('Enter', { timeout: UI_TIMEOUT }));
    await expect(row.locator('.location-name')).toHaveValue(STABLE_RENAMED, { timeout: UI_TIMEOUT });
  });

  test('"+ Tilføj gyllebeholder" adds a tank; its type and alarm are what Miljøtilsyn step 1 shows', async ({ page }) => {
    test.setTimeout(BUDGET.TANK);
    const tab = await openTab(page);

    const created = await write(page, 'adding a tank', 'POST', TANKS_API(propertyId),
      () => tab.locator('#compliancePropertyAreasAddTankBtn').click({ timeout: UI_TIMEOUT }));
    tankId = String(created.model);
    const row = tab.locator(`#compliancePropertyCardAreasTable tbody tr[data-location-id="${tankId}"]`);
    await expect(row.locator('.location-name')).toHaveValue('Gyllebeholder 1', { timeout: UI_TIMEOUT });
    await expect(row.locator('.location-kind')).toContainText('Udendørs', { timeout: UI_TIMEOUT });
    const type = row.locator(`#compliancePropertyAreasTankType-${tankId}`);
    await expect(type.locator('option:checked')).toHaveText('Åben', { timeout: UI_TIMEOUT });

    await write(page, 'the tank closed (Lukket)', 'PUT', TANK_API(tankId),
      () => type.selectOption({ label: 'Lukket' }, { timeout: UI_TIMEOUT }).then(() => undefined));
    const alarm = row.locator(`#compliancePropertyAreasTankAlarm-${tankId}`);
    await write(page, 'the tank alarm', 'PUT', TANK_API(tankId), () => alarm.check({ timeout: UI_TIMEOUT }));
    await expect(alarm).toBeChecked({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em4-02-gyllebeholder');

    // Miljøtilsyn step 1 (E3) reads the same tank with the same data.
    await leaveCurrentDocument(page);
    const setup = waitForApiResponse(page, 'GET miljoetilsyn/setup (step 1 opens)', r => isApi(r, 'GET', SETUP_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(setup);
    await page.goto(`${BASE_URL}${STEP1_PATH}?propertyIds=${propertyId}`, { timeout: API_TIMEOUT });
    await okBody(await setup, 'step 1');
    const matrixRow = page.locator(`.complianceMiljoetilsynProperty[data-property-id="${propertyId}"] ` +
      `.complianceMiljoetilsynTank[data-tank-id="${tankId}"]`);
    await expect(matrixRow.locator('.complianceMiljoetilsynTankName')).toHaveValue('Gyllebeholder 1', { timeout: UI_TIMEOUT });
    await expect(matrixRow.locator('.complianceMiljoetilsynTankType option:checked')).toHaveText('Lukket', { timeout: UI_TIMEOUT });
    await expect(matrixRow.locator('.complianceMiljoetilsynTankAlarm')).toBeChecked({ timeout: UI_TIMEOUT });
  });

  test('"Afslut" on a tank is Nedlæg with a reason; Afsluttede shows it and Genåbn is Genopret', async ({ page }) => {
    expect(tankId, 'the test before made the tank').not.toBe('');
    test.setTimeout(BUDGET.CLOSE);
    const tab = await openTab(page);

    await tab.locator(`#compliancePropertyCardClose-${tankId}`).click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceTankCloseReason'));
    await expect(page.locator('#complianceTankCloseTitle')).toHaveText('Nedlæg Gyllebeholder 1?', { timeout: UI_TIMEOUT });
    await fillInDialog(page, page.locator('#complianceTankCloseReason'), 'Revet ned');
    await write(page, 'Nedlæg', 'PUT', `${TANK_API(tankId)}/close`,
      () => page.locator('#complianceTankCloseConfirm').click({ timeout: UI_TIMEOUT }));
    await expect(page.locator('mat-dialog-container'), 'the dialog is closed').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(tab.locator(`#compliancePropertyCardAreasTable tbody tr[data-location-id="${tankId}"]`),
      'the tank leaves the open rows').toHaveCount(0, { timeout: UI_TIMEOUT });

    const toggle = tab.locator('#compliancePropertyCardClosedToggle');
    await expect(toggle).toHaveText('Afsluttede (1)', { timeout: UI_TIMEOUT });
    await toggle.click({ timeout: UI_TIMEOUT });
    const closedRow = tab.locator(`#compliancePropertyCardClosedTable tbody tr[data-location-id="${tankId}"]`);
    await expect(closedRow).toContainText('Revet ned', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em4-03-afsluttede');

    await write(page, 'Genopret', 'PUT', `${TANK_API(tankId)}/reopen`,
      () => closedRow.locator(`#compliancePropertyCardReopen-${tankId}`).click({ timeout: UI_TIMEOUT }));
    await expect(tab.locator(`#compliancePropertyCardAreasTable tbody tr[data-location-id="${tankId}"]`),
      'the tank is back').toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(toggle).toHaveText('Afsluttede (0)', { timeout: UI_TIMEOUT });
  });
});
