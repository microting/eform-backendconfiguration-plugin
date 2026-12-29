import { test, expect, Page, Response } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, call, callOk, loginAs } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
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
 * EM-2: "Ny ejendom" / "Redigér ejendom" with an optional Navn (EJD-name C) and "Slet ejendom" (EJD-delete A), shard zp.
 *
 * Setup switches the module on and makes two properties with an empty Navn and this run's own streets: one used by
 * nothing, and one with an area on it (Compliance (ny) › Områder). The free one is deleted through the dialog's
 * inline confirm; the used one shows the button off with the reason, and the server refuses its delete too.
 * Screenshots go to playwright-results/compliance-ejendomme/ (the zp artifact) for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch (SLOW_API_TIMEOUT), two SDK-backed creates and one area: 4 min.
  SETUP: 240000,
  // Sign-in, the page, a search, the dialog with its usage, the delete (SDK) and the list refresh: 5 min.
  DELETE: 300000,
} as const;

const PROPERTIES_API = `${MODULE_API}/properties`;
const PROPERTIES_PATH = `/plugins/${PLUGIN}/compliance-module/properties`;
const COMPLIANCE_MODULE = 1;
const STABLE_KIND = 1;

// This run's own streets: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const FREE = { street: `Slettevej ${STAMP}`, zipCode: '6600', city: 'Vejen' };
const USED = { street: `Brugtvej ${STAMP}`, zipCode: '7400', city: 'Herning' };
const line = (p: { street: string; zipCode: string; city: string }) => `${p.street}, ${p.zipCode} ${p.city}`;

const ids = { free: 0, used: 0 };

function isList(r: Response): boolean {
  return isApi(r, 'GET', PROPERTIES_API);
}

function row(page: Page, id: number) {
  return page.locator(`#compliancePropertiesTable tbody tr[data-property-id="${id}"]`);
}

/** Opens the overview filtered to `text` (the debounced search call is awaited). */
async function openFiltered(page: Page, text: string): Promise<void> {
  await leaveCurrentDocument(page);
  const first = waitForApiResponse(page, 'GET compliance-module/properties (the page opens)', isList, API_TIMEOUT);
  ignoreUnhandledRejections(first);
  await page.goto(`${BASE_URL}${PROPERTIES_PATH}`, { timeout: API_TIMEOUT });
  await okBody(await first, 'the properties');
  const searched = waitForApiResponse(page, `GET compliance-module/properties (search "${text}")`, isList, API_TIMEOUT);
  ignoreUnhandledRejections(searched);
  await page.locator('#compliancePropertiesSearch').fill(text, { timeout: UI_TIMEOUT });
  await okBody(await searched, `the properties matching "${text}"`);
  await expect(page.locator('#compliancePropertiesTable tbody tr[data-property-id]')).toHaveCount(1, {
    timeout: UI_TIMEOUT,
  });
}

/** Opens "Redigér ejendom" on the one row shown and waits for the usage the delete button reads. */
async function openEdit(page: Page, id: number): Promise<any> {
  const usagePath = `${PROPERTIES_API}/${id}/usage`;
  const usage = waitForApiResponse(page, `GET ${usagePath}`, r => isApi(r, 'GET', usagePath), API_TIMEOUT);
  ignoreUnhandledRejections(usage);
  await page.locator('#compliancePropertyEdit-0').click({ timeout: UI_TIMEOUT });
  await dialogReady(page, page.locator('#compliancePropertyStreet'));
  await expect(page.locator('#compliancePropertyDialogTitle')).toHaveText('Redigér ejendom', { timeout: UI_TIMEOUT });
  return (await okBody(await usage, 'the property\'s usage')).model;
}

test.describe.serial('Compliance (ny) › Ejendomme: Navn and Slet ejendom (EM-2)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    const create = async (p: typeof FREE, what: string): Promise<number> =>
      (await callOk(request, 'POST', PROPERTIES_API, token, what, {
        data: { ...p, name: '', chr: null, cvr: null, ownerName: null, languageIds: [] },
        timeout: SLOW_API_TIMEOUT,
      })).model.id;
    ids.free = await create(FREE, 'creating the free property');
    ids.used = await create(USED, 'creating the used property');
    await callOk(request, 'POST', `${PROPERTIES_API}/${ids.used}/locations`, token, 'an area on the used property', {
      data: { parentId: null, kind: STABLE_KIND, name: `Stald ${STAMP}`, modules: [COMPLIANCE_MODULE] },
    });
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('an empty Navn shows the address; an unused property is deleted after the inline confirm', async ({ page }) => {
    test.setTimeout(BUDGET.DELETE);
    await openFiltered(page, FREE.street);
    await expect(row(page, ids.free).locator('.compliancePropertyName')).toHaveText(line(FREE), { timeout: UI_TIMEOUT });

    const usage = await openEdit(page, ids.free);
    expect(usage.items, 'nothing uses the new property').toEqual([]);
    await expect(page.locator('#compliancePropertyName')).toHaveValue('', { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyName')).toHaveAttribute('placeholder', line(FREE), {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#compliancePropertyDeleteBtn')).toBeEnabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyDeleteBlocked')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em2-01-rediger-ejendom');

    await page.locator('#compliancePropertyDeleteBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyDeleteConfirm')).toContainText(`Slet ${line(FREE)}?`, {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'em2-02-slet-ejendom-confirm');

    const deletePath = `${PROPERTIES_API}/${ids.free}`;
    const deleted = waitForApiResponse(page, `DELETE ${deletePath}`, r => isApi(r, 'DELETE', deletePath),
      SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(deleted);
    const refreshed = waitForApiResponse(page, 'GET compliance-module/properties (after the delete)', isList,
      API_TIMEOUT);
    ignoreUnhandledRejections(refreshed);
    await page.locator('#compliancePropertyDeleteConfirmBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await deleted, 'the delete');
    await okBody(await refreshed, 'the list after the delete');
    await expect(page.locator('mat-dialog-container'), 'the dialog closes').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(row(page, ids.free), 'the deleted property is gone from the list').toHaveCount(0, {
      timeout: UI_TIMEOUT,
    });
  });

  test('a used property: Slet ejendom is off with the reason, and the server refuses it', async ({ page, request }) => {
    test.setTimeout(BUDGET.DELETE);
    await openFiltered(page, USED.street);
    const usage = await openEdit(page, ids.used);
    expect(usage.items).toEqual([{ key: 'areas', count: 1 }]);
    await expect(page.locator('#compliancePropertyDeleteBtn')).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyDeleteBlocked'))
      .toHaveText('Ejendommen er i brug og kan ikke slettes: Områder og steder (1).', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em2-03-slet-ejendom-blocked');

    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const refused = await call(request, 'DELETE', `${PROPERTIES_API}/${ids.used}`, token, 'deleting the used property',
      { timeout: SLOW_API_TIMEOUT });
    expect(refused.success, 'the server refuses a used property').toBe(false);
    const still = await callOk(request, 'GET', `${PROPERTIES_API}?search=${encodeURIComponent(USED.street)}`, token,
      'the used property is still listed');
    expect(still.model.items.map((x: any) => x.id)).toEqual([ids.used]);
  });
});
