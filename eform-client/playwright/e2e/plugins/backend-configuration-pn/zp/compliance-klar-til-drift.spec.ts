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
 * Roadmap step N5 (phase 8d): "Klar til drift" on the property card and the tag in the overview (shard zp).
 *
 * Setup makes, through the API, a property with an address and nothing else, so it meets none of the five items.
 * The card's box is open and offers every item's button; "Ret stamdata" fills CHR and CVR, after which the box and
 * the overview both say 1 of 5. Screenshots go to the shard's artifact for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch (SDK-backed) and one SDK-backed create: 4 min.
  SETUP: 240000,
  // Sign-in and the overview (one read): 3 min.
  OVERVIEW: 180000,
  // Sign-in, the card (six reads), the dialog's save (SDK-backed) and its reloads, then the overview: 6 min.
  CARD: 360000,
} as const;

const PROPERTIES_API = `${MODULE_API}/properties`;
const PROPERTIES_PATH = `/plugins/${PLUGIN}/compliance-module/properties`;
const CARD_PATH = (id: number) => `${PROPERTIES_PATH}/${id}`;
const READINESS_API = (id: number) => `${PROPERTIES_API}/${id}/readiness`;

// This run's own numbers and names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const digits = (n: number) => Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
const PROPERTY = { street: `Klarvej ${STAMP}`, zipCode: '7100', city: 'Vejle', chr: digits(6), cvr: digits(8) };
const NAME = `${PROPERTY.street}, ${PROPERTY.zipCode} ${PROPERTY.city}`;
const KEYS = ['masterData', 'areas', 'workers', 'miljoeteam', 'controls'];

let propertyId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/** Arms the wait for the card's readiness read; returns its model. Arm it before the action that sends it. */
function waitForReadiness(page: Page, what: string): Promise<any> {
  const read = waitForApiResponse(page, `GET ${READINESS_API(propertyId)} (${what})`,
    r => isApi(r, 'GET', READINESS_API(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(read);
  return read.then(async response => (await okBody(response, `the readiness (${what})`)).model);
}

/** The overview filtered to this run's property; returns its row. */
async function openOverviewRow(page: Page) {
  await leaveCurrentDocument(page);
  const list = waitForApiResponse(page, 'GET compliance-module/properties (the page opens)',
    r => isApi(r, 'GET', PROPERTIES_API), API_TIMEOUT);
  ignoreUnhandledRejections(list);
  await page.goto(`${BASE_URL}${PROPERTIES_PATH}`, { timeout: API_TIMEOUT });
  await okBody(await list, 'the properties');
  const searched = waitForApiResponse(page, `GET compliance-module/properties (search ${STAMP})`,
    r => isApi(r, 'GET', PROPERTIES_API) && new URL(r.url()).searchParams.get('search') === PROPERTY.street,
    API_TIMEOUT);
  ignoreUnhandledRejections(searched);
  await page.locator('#compliancePropertiesSearch').fill(PROPERTY.street, { timeout: UI_TIMEOUT });
  await okBody(await searched, `the properties matching ${PROPERTY.street}`);
  const row = page.locator(`#compliancePropertiesTable tbody tr[data-property-id="${propertyId}"]`);
  await expect(row, 'the run\'s property is listed').toHaveCount(1, { timeout: UI_TIMEOUT });
  return row;
}

async function openCard(page: Page): Promise<any> {
  await leaveCurrentDocument(page);
  const readiness = waitForReadiness(page, 'the card opens');
  await page.goto(`${BASE_URL}${CARD_PATH(propertyId)}`, { timeout: API_TIMEOUT });
  const model = await readiness;
  await expect(page.locator('#compliancePropertyCardName')).toHaveText(NAME, { timeout: UI_TIMEOUT });
  return model;
}

test.describe.serial('Klar til drift (Compliance (ny), N5)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    const created = await callOk(request, 'POST', PROPERTIES_API, token, 'creating the bare property', {
      data: { street: PROPERTY.street, zipCode: PROPERTY.zipCode, city: PROPERTY.city, name: NAME, chr: null,
        cvr: null, ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    propertyId = created.model.id;
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('the overview tags a bare property "0 af 5"', async ({ page }) => {
    test.setTimeout(BUDGET.OVERVIEW);
    const row = await openOverviewRow(page);

    await expect(row.locator('.compliancePropertyReady')).toHaveText('0 af 5', { timeout: UI_TIMEOUT });
    await expect(row.locator('.compliancePropertyName')).toHaveText(NAME, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'n5-01-overview-tag');
  });

  test('the card lists every missing item with its button; "Ret stamdata" makes it 1 af 5', async ({ page }) => {
    test.setTimeout(BUDGET.CARD);
    const before = await openCard(page);
    expect(before.items.map((x: any) => x.key), 'five items, the eBoard item hidden').toEqual(KEYS);
    expect(before.readyCount).toBe(0);

    const box = page.locator('#compliancePropertyCardReadiness #compliancePropertyReadinessBox');
    await expect(box.locator('#compliancePropertyReadinessTitle')).toHaveText('Klar til drift: 0 af 5', {
      timeout: UI_TIMEOUT,
    });
    await expect(box.locator('#compliancePropertyReadinessToggle')).toHaveAttribute('aria-expanded', 'true', {
      timeout: UI_TIMEOUT,
    });
    await expect(box.locator('[id^="compliancePropertyReadinessAction-"]')).toHaveText([
      'Ret stamdata', 'Sæt op i Opsætning ejendomme', 'Giv adgang', 'Vælg fra Miljøteam', 'Sæt op i Egenkontrol',
    ], { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'n5-02-card-0-of-5');

    // Ejer is prefilled from the CVR register on typing; answer it here so the run does not depend on the register.
    await page.route(`**${MODULE_API}/cvr-lookup/${PROPERTY.cvr}`, route => route.fulfill({
      status: 200, contentType: 'application/json',
      body: JSON.stringify({ success: true, message: '', model: { ownerName: null } }),
    }));
    await box.locator('#compliancePropertyReadinessAction-masterData').click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#compliancePropertyStreet'));
    await expect(page.locator('#compliancePropertyDialogTitle')).toHaveText('Redigér ejendom', { timeout: UI_TIMEOUT });
    await fillInDialog(page, page.locator('#compliancePropertyChr'), PROPERTY.chr);
    await fillInDialog(page, page.locator('#compliancePropertyCvr'), PROPERTY.cvr);

    const saved = waitForApiResponse(page, `PUT compliance-module/properties/${propertyId} (Ret stamdata)`,
      r => isApi(r, 'PUT', `${PROPERTIES_API}/${propertyId}`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(saved);
    const reread = waitForReadiness(page, 'after Ret stamdata');
    await page.locator('#compliancePropertySaveBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await saved, 'Ret stamdata');
    const after = await reread;
    expect(after.items.find((x: any) => x.key === 'masterData')?.ok, 'Stamdata is done').toBe(true);
    await expect(page.locator('mat-dialog-container'), 'no dialog is open after the save').toHaveCount(0, {
      timeout: UI_TIMEOUT,
    });
    await expect(box.locator('#compliancePropertyReadinessTitle')).toHaveText('Klar til drift: 1 af 5', {
      timeout: UI_TIMEOUT,
    });
    await expect(box.locator('#compliancePropertyReadinessAction-masterData')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'n5-03-card-1-of-5');

    const row = await openOverviewRow(page);
    await expect(row.locator('.compliancePropertyReady')).toHaveText('1 af 5', { timeout: UI_TIMEOUT });
  });
});
