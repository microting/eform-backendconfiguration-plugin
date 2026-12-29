import { test, expect, Page, Response } from '@playwright/test';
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
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';

/**
 * Roadmap step R7 (phase 7d): the new "Ejendomme" overview of Compliance (ny) and its Ny/Redigér dialog (shard zp).
 *
 * Setup switches the module on and makes three properties with this run's own numbers: two through the new API (one
 * named by its address, one with its own name and an owner) and one through the old endpoint, which has no structured
 * address. The tests then read the list, search, filter by postcode, create through the dialog and edit. Screenshots go
 * to playwright-results/compliance-ejendomme/ (the zp artifact) for the before/after comparison.
 *
 * The CVR prefill asks cvrapi.dk; CI must not depend on it, so the one test that shows the prefill answers the page's
 * own lookup call with a fixed owner (page.route). Every other lookup goes to the real endpoint, and the dialog saves
 * without its answer.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch (SLOW_API_TIMEOUT), the languages and three SDK-backed creates: 5 min.
  SETUP: 300000,
  // Sign-in and the page: 3 min.
  PAGE: 180000,
  // Sign-in, the page and two or three list calls: 4 min.
  FILTERS: 240000,
  // Sign-in, the page, the dialog with its languages, the create (SDK) and the list refresh: 5 min.
  SAVE: 300000,
} as const;

const PROPERTIES_API = `${MODULE_API}/properties`;
const OLD_PROPERTIES_API = `/api/${PLUGIN}/properties`;
const PROPERTIES_PATH = `/plugins/${PLUGIN}/compliance-module/properties`;

// This run's own numbers and names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const digits = (n: number) => Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
const OWNER = `Ejer R7 ${STAMP} ApS`;
const ADDRESS_NAMED = { street: `Hedevej ${STAMP}`, zipCode: '6600', city: 'Vejen', cvr: digits(8), chr: digits(6) };
const OWN_NAMED = { street: `Bakkevej ${STAMP}`, zipCode: '7400', city: 'Herning', name: `Bakkegård R7 ${STAMP}`,
  cvr: digits(8), chr: digits(6) };
const OLD_NAME = `Gammel R7 ${STAMP}`;
const CREATED = { street: `Skovvej ${STAMP}`, zipCode: '7200', city: 'Grindsted', cvr: digits(8) };

const line = (p: { street: string; zipCode: string; city: string }) => `${p.street}, ${p.zipCode} ${p.city}`;

function isList(r: Response): boolean {
  return isApi(r, 'GET', PROPERTIES_API);
}

/** Arms the wait for the page's list call; returns its model. Arm it before the action that sends it. */
function waitForList(page: Page, what: string): Promise<any> {
  const list = waitForApiResponse(page, `GET compliance-module/properties (${what})`, isList, API_TIMEOUT);
  ignoreUnhandledRejections(list);
  return list.then(async response => (await okBody(response, `the properties (${what})`)).model);
}

async function openPage(page: Page): Promise<any> {
  await leaveCurrentDocument(page);
  const list = waitForList(page, 'the page opens');
  await page.goto(`${BASE_URL}${PROPERTIES_PATH}`, { timeout: API_TIMEOUT });
  const model = await list;
  await expect(page.locator('#compliancePropertiesTitle')).toHaveText('Ejendomme', { timeout: UI_TIMEOUT });
  await expectRows(page, model.items.length);
  return model;
}

async function expectRows(page: Page, count: number): Promise<void> {
  await expect(page.locator('#compliancePropertiesTable tbody tr[data-property-id]'), `the table shows ${count} rows`)
    .toHaveCount(count, { timeout: UI_TIMEOUT });
}

function row(page: Page, id: number) {
  return page.locator(`#compliancePropertiesTable tbody tr[data-property-id="${id}"]`);
}

/** Types into the search box and waits for the debounced list call; returns its model. */
async function search(page: Page, text: string): Promise<any> {
  const list = waitForList(page, `search "${text}"`);
  await page.locator('#compliancePropertiesSearch').fill(text, { timeout: UI_TIMEOUT });
  const model = await list;
  await expectRows(page, model.items.length);
  return model;
}

async function openDialog(page: Page, button: string, title: string): Promise<void> {
  await page.locator(button).click({ timeout: UI_TIMEOUT });
  await dialogReady(page, page.locator('#compliancePropertyStreet'));
  await expect(page.locator('#compliancePropertyDialogTitle')).toHaveText(title, { timeout: UI_TIMEOUT });
}

/** Saves the dialog and waits for its call (SDK-backed) and the list refresh; the dialog must have closed. */
async function save(page: Page, method: 'POST' | 'PUT', what: string): Promise<{ body: any; model: any }> {
  const sent = waitForApiResponse(page, `${method} compliance-module/properties (${what})`,
    r => r.request().method() === method && new URL(r.url()).pathname.startsWith(PROPERTIES_API), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(sent);
  const list = waitForList(page, `the refresh after ${what}`);
  await page.locator('#compliancePropertySaveBtn').click({ timeout: UI_TIMEOUT });
  const body = await okBody(await sent, what);
  const model = await list;
  await expect(page.locator('mat-dialog-container'), `no dialog is open after ${what}`).toHaveCount(0, {
    timeout: UI_TIMEOUT,
  });
  return { body, model };
}

const ids: Record<'addressNamed' | 'ownNamed' | 'old', number> = { addressNamed: 0, ownNamed: 0, old: 0 };

test.describe.serial('Compliance (ny) › Ejendomme (R7)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }

    const created = await callOk(request, 'POST', PROPERTIES_API, token, 'creating the address-named property', {
      data: { ...ADDRESS_NAMED, name: line(ADDRESS_NAMED), ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    ids.addressNamed = created.model.id;
    const own = await callOk(request, 'POST', PROPERTIES_API, token, 'creating the own-named property', {
      data: { ...OWN_NAMED, ownerName: OWNER, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    ids.ownNamed = own.model.id;
    await callOk(request, 'POST', OLD_PROPERTIES_API, token, 'creating a property on the old endpoint', {
      data: {
        address: `Gammelvej ${STAMP}, Grindsted`, chr: digits(5), cvr: digits(8), isFarm: true,
        languagesIds: await sdkLanguageIds(request, token), mainMailAddress: 'ejendomme-r7@example.com',
        name: OLD_NAME, tailBiteEnabled: false, workorderEnable: false,
      },
      timeout: SLOW_API_TIMEOUT,
    });
    const list = await callOk(request, 'GET', `${PROPERTIES_API}?search=${encodeURIComponent(OLD_NAME)}`, token,
      'finding the old property');
    ids.old = list.model.items.find((x: any) => x.name === OLD_NAME).id;
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('the overview shows the columns, "–" for what an old property lacks, and "Viser x af y"', async ({ page }) => {
    test.setTimeout(BUDGET.PAGE);
    const model = await openPage(page);

    await expect(page.locator('#complianceModuleTabs'), 'no module tabs: Ejendomme is a menu entry').toHaveCount(0);
    await expect(page.locator('#compliancePropertiesShowing'))
      .toHaveText(`Viser ${model.items.length} af ${model.total} ejendomme`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertiesTable thead th')).toHaveText(
      // Ejendom carries the sort arrow (EM-1); the icon's ligature is part of its text.
      [/^\s*Ejendom\s+arrow_upward\s*$/, 'Postnr. og by', 'Områder', 'CHR-nr.', 'CVR-nr.', 'Ejer (organisation)', ''],
      { timeout: UI_TIMEOUT });

    const addressNamed = row(page, ids.addressNamed);
    await expect(addressNamed.locator('.compliancePropertyName')).toHaveText(line(ADDRESS_NAMED), { timeout: UI_TIMEOUT });
    await expect(addressNamed.locator('.compliancePropertyAddress'), 'no address under a name that is the address')
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(addressNamed.locator('.compliancePropertyZipCity')).toHaveText('6600 Vejen', { timeout: UI_TIMEOUT });
    await expect(addressNamed.locator('.compliancePropertyAreas')).toHaveText('+ Tilføj områder', { timeout: UI_TIMEOUT });
    await expect(addressNamed.locator('.compliancePropertyOwner')).toHaveText('–', { timeout: UI_TIMEOUT });

    const ownNamed = row(page, ids.ownNamed);
    await expect(ownNamed.locator('.compliancePropertyAddress')).toHaveText(line(OWN_NAMED), { timeout: UI_TIMEOUT });
    await expect(ownNamed.locator('.compliancePropertyChr')).toHaveText(OWN_NAMED.chr, { timeout: UI_TIMEOUT });
    await expect(ownNamed.locator('.compliancePropertyCvr')).toHaveText(OWN_NAMED.cvr, { timeout: UI_TIMEOUT });
    await expect(ownNamed.locator('.compliancePropertyOwner')).toHaveText(OWNER, { timeout: UI_TIMEOUT });

    await expect(row(page, ids.old).locator('.compliancePropertyZipCity'), 'an old property has no postcode')
      .toHaveText('–', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r7-01-ejendomme-overview');
  });

  test('+ Tilføj områder opens the area matrix (R5) with the Ejendomme tab marked', async ({ page }) => {
    test.setTimeout(BUDGET.PAGE);
    await openPage(page);
    const matrix = waitForApiResponse(page, 'GET compliance-module/area-matrix (Opsætning)',
      r => isApi(r, 'GET', `${MODULE_API}/area-matrix`), API_TIMEOUT);
    ignoreUnhandledRejections(matrix);
    // P3: the header's Opsætning button is gone (Ejendomme ▸ Opsætning is in the menu); the row link still opens it.
    await expect(page.locator('#compliancePropertiesSetupLink')).toHaveCount(0);
    await row(page, ids.addressNamed).locator('.compliancePropertyAreas a').click({ timeout: UI_TIMEOUT });
    await okBody(await matrix, 'the area matrix');
    await expect(page).toHaveURL(`${BASE_URL}${PROPERTIES_PATH}/setup`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceModuleTabs'), 'no module tabs: Ejendomme is a menu entry').toHaveCount(0);
  });

  test('search finds the owner, the CVR and the address; the postcode filter keeps its list', async ({ page }) => {
    test.setTimeout(BUDGET.FILTERS);
    const all = await openPage(page);

    const byOwner = await search(page, OWNER.toUpperCase());
    expect(byOwner.items.map((x: any) => x.id)).toEqual([ids.ownNamed]);
    await expect(page.locator('#compliancePropertiesShowing'))
      .toHaveText(`Viser 1 af ${all.total} ejendomme`, { timeout: UI_TIMEOUT });
    expect((await search(page, ADDRESS_NAMED.cvr)).items.map((x: any) => x.id)).toEqual([ids.addressNamed]);

    const none = await search(page, `ingen-${STAMP}`);
    expect(none.items).toEqual([]);
    await expect(page.locator('#compliancePropertiesEmpty')).toHaveText('Ingen ejendomme matcher.', { timeout: UI_TIMEOUT });

    await search(page, STAMP);
    const zip = page.locator('#compliancePropertiesZip');
    const herning = zip.locator('option', { hasText: '7400 Herning' });
    await expect(herning).toHaveCount(1, { timeout: UI_TIMEOUT });
    const filtered = waitForList(page, 'postcode 7400');
    await zip.selectOption({ label: (await herning.textContent())!.trim() }, { timeout: UI_TIMEOUT });
    const model = await filtered;
    expect(model.items.map((x: any) => x.id)).toEqual([ids.ownNamed]);
    await expectRows(page, 1);
    await captureNewPage(page, 'r7-02-ejendomme-filtered');
  });

  test('Ny ejendom: the town follows the postcode, the name follows the address, Ejer comes from CVR', async ({ page }) => {
    test.setTimeout(BUDGET.SAVE);
    await page.route(`**${MODULE_API}/cvr-lookup/${CREATED.cvr}`, route => route.fulfill({
      status: 200, contentType: 'application/json',
      body: JSON.stringify({ success: true, message: '', model: { ownerName: OWNER } }),
    }));
    await openPage(page);
    const languages = waitForApiResponse(page, 'GET settings/languages (Ny ejendom)',
      r => isApi(r, 'GET', '/api/settings/languages'), API_TIMEOUT);
    ignoreUnhandledRejections(languages);
    await openDialog(page, '#compliancePropertiesCreate', 'Ny ejendom');
    await okBody(await languages, 'the languages of Ny ejendom');
    await captureNewPage(page, 'r7-03-ny-ejendom-empty');

    await fillInDialog(page, page.locator('#compliancePropertyStreet'), CREATED.street);
    await fillInDialog(page, page.locator('#compliancePropertyZipCode'), CREATED.zipCode);
    await expect(page.locator('#compliancePropertyCity')).toHaveValue('Grindsted', { timeout: UI_TIMEOUT });
    // EM-2 (EJD-name C): Navn stays empty and shows the address it stands for.
    await expect(page.locator('#compliancePropertyName')).toHaveValue('', { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyName')).toHaveAttribute('placeholder', line(CREATED), {
      timeout: UI_TIMEOUT,
    });
    await fillInDialog(page, page.locator('#compliancePropertyCvr'), CREATED.cvr);
    await expect(page.locator('#compliancePropertyOwner')).toHaveValue(OWNER, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r7-04-ny-ejendom-filled');

    const { body, model } = await save(page, 'POST', 'Ny ejendom');
    const createdRow = row(page, body.model.id);
    await expect(createdRow.locator('.compliancePropertyName')).toHaveText(line(CREATED), { timeout: UI_TIMEOUT });
    await expect(createdRow.locator('.compliancePropertyChr')).toHaveText('–', { timeout: UI_TIMEOUT });
    await expect(createdRow.locator('.compliancePropertyOwner')).toHaveText(OWNER, { timeout: UI_TIMEOUT });
    expect(model.items.some((x: any) => x.id === body.model.id)).toBe(true);
  });

  test('Ny ejendom refuses missing fields in the dialog and a taken CHR+CVR pair from the server', async ({ page }) => {
    test.setTimeout(BUDGET.SAVE);
    await openPage(page);
    await openDialog(page, '#compliancePropertiesCreate', 'Ny ejendom');
    await fillInDialog(page, page.locator('#compliancePropertyZipCode'), '66');
    await page.locator('#compliancePropertySaveBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyStreetError')).toHaveText('Skriv vej og nr.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyZipCodeError')).toHaveText('Fire cifre.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCityError')).toHaveText('Skriv byen.', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r7-05-ny-ejendom-errors');

    await fillInDialog(page, page.locator('#compliancePropertyStreet'), `Dubletvej ${STAMP}`);
    await fillInDialog(page, page.locator('#compliancePropertyZipCode'), '6600');
    await fillInDialog(page, page.locator('#compliancePropertyCvr'), OWN_NAMED.cvr);
    await fillInDialog(page, page.locator('#compliancePropertyChr'), OWN_NAMED.chr);
    const refused = waitForApiResponse(page, 'POST compliance-module/properties (a taken pair)',
      r => isApi(r, 'POST', PROPERTIES_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(refused);
    await page.locator('#compliancePropertySaveBtn').click({ timeout: UI_TIMEOUT });
    const body = await (await refused).json();
    expect(body.success, 'the server refuses the taken pair').toBe(false);
    await expect(page.locator('#compliancePropertyDialogError')).not.toBeEmpty({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container'), 'the dialog stays open').toHaveCount(1, { timeout: UI_TIMEOUT });
  });

  test('Redigér: a new property\'s name follows its address; an old one keeps its name', async ({ page }) => {
    test.setTimeout(BUDGET.SAVE);
    await openPage(page);
    // By its CVR, which the rename keeps: the list refresh after the save is filtered by the same text.
    await search(page, ADDRESS_NAMED.cvr);
    await openDialog(page, '#compliancePropertyEdit-0', 'Redigér ejendom');
    await expect(page.locator('#compliancePropertyDialogNote'))
      .toHaveText('Medarbejdere med adgang til ejendommen beholder adgangen.', { timeout: UI_TIMEOUT });
    const moved = { ...ADDRESS_NAMED, street: `Hedevej ${STAMP}A` };
    await fillInDialog(page, page.locator('#compliancePropertyStreet'), moved.street);
    // EM-2 (EJD-name C): a name that is the address opens empty, so it follows the new address.
    await expect(page.locator('#compliancePropertyName')).toHaveValue('', { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyName')).toHaveAttribute('placeholder', line(moved), {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'r7-06-rediger-ejendom');
    await save(page, 'PUT', 'Redigér ejendom');
    await expect(row(page, ids.addressNamed).locator('.compliancePropertyName'))
      .toHaveText(line(moved), { timeout: UI_TIMEOUT });

    await search(page, OLD_NAME);
    await openDialog(page, '#compliancePropertyEdit-0', 'Redigér ejendom');
    await expect(page.locator('#compliancePropertyStreet')).toHaveValue(`Gammelvej ${STAMP}, Grindsted`, {
      timeout: UI_TIMEOUT,
    });
    await fillInDialog(page, page.locator('#compliancePropertyStreet'), `Gammelvej ${STAMP}`);
    await fillInDialog(page, page.locator('#compliancePropertyZipCode'), '7200');
    await expect(page.locator('#compliancePropertyName')).toHaveValue(OLD_NAME, { timeout: UI_TIMEOUT });
    await save(page, 'PUT', 'Redigér of an old property');
    await expect(row(page, ids.old).locator('.compliancePropertyZipCity')).toHaveText('7200 Grindsted', {
      timeout: UI_TIMEOUT,
    });
  });
});
