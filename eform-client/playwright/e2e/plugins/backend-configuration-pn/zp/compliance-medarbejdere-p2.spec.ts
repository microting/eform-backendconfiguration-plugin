import { Page, expect, test } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { UI_TIMEOUT } from '../wait-helpers';
import { MODULE_API, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { ENSURE_API, createGroupsPropertyViaApi } from './compliance-grupper.helpers';
import {
  WORKERS_API,
  openCreateDialog,
  openWorkersPage,
  submitAndReload,
  waitForWorkersList,
  workerRow,
  workerRows,
} from './compliance-medarbejdere.helpers';

/**
 * Correction plan step P2 (shard zp): Medarbejdere ▸ Oversigt and "Opret medarbejder" as in Skallen.
 *
 * - The Miljøteam rule is an amber card with the properties as chips, or a green line when it holds. The shard's
 *   tenant has properties from every spec, so both states are given to the page by answering the Miljøteam ensure
 *   from the test (page.route); the page's own rendering is what is checked, with screenshots for the comparison.
 * - Opret offers Dansk (da), Engelsk (en) and Ukrainsk (uk), starts at Medarbejder and 4 måneder, and saves Ukrainsk as
 *   "uk-UA"; the list shows "Ukrainsk UK" (not the raw code) and the Sprog filter finds the worker on the server.
 *
 * Screenshots go with captureNewPage to playwright-results/compliance-ejendomme/ (the folder the PR workflow uploads).
 * The worker's names differ from every other Medarbejdere spec, so their initials stay as they expect.
 */

// Sign-in (up to a minute and a half on a cold app), the page with its pickers and one dialog or filter: 4 minutes.
const TEST_TIMEOUT = 240000;
// Token, the switch (SDK-backed) and a property (SDK-backed): 5 minutes.
const SETUP_TIMEOUT = 300000;
// Sign-in, the page, the dialog, the create (SDK) and its list refresh, then one filtered list: 6 minutes.
const CREATE_TIMEOUT = 360000;

const PROPERTY_NAME = 'P2 Medarbejdere ejendom';
// Own CHR: the old create refuses a second live property with the same CVR + CHR pair.
const PROPERTY_CHR = '54371';
const WORKER = { firstName: 'Olena', lastName: 'Kovalenko', phone: '52102030', hireDate: '01-12-2026' };

let token = '';
let propertyId = 0;
/**
 * The group the dialog puts the property under: its town, or "Uden by". Read back, because the old create does not
 * always fill the town from the address (R11's property made the same way shows none on the CI screenshots).
 */
let propertyTown = '';

/** Answers the page's Miljøteam ensure with `without` (empty: the rule holds), so the card's state is known. */
async function answerMiljoeteam(page: Page, without: { id: number; name: string; city: string | null }[]): Promise<void> {
  const groups = await callOk(page.request, 'GET', `${MODULE_API}/worker-groups`, token, 'reading Miljøteam\'s tag');
  const tagId = (groups.model?.groups ?? []).find((g: any) => g.kind === 'miljoeteam')?.tagId ?? 1;
  await page.route(`**${ENSURE_API}`, route => route.fulfill({
    status: 200,
    contentType: 'application/json',
    body: JSON.stringify({
      success: true, message: '', model: { state: 'ok', tagId, name: 'Miljøteam', propertyCount: 3, without },
    }),
  }));
}

/** The CSS background colour of an element, as the browser computes it. */
function background(page: Page, selector: string): Promise<string> {
  return page.locator(selector).evaluate(el => getComputedStyle(el).backgroundColor);
}

/**
 * True for an amber/orange hue: red above green above blue, with green well clear of blue (a red has green and blue
 * about equal). The alpha of a translucent background does not change the hue.
 */
function isAmber(rgb: string): boolean {
  const [r, g, b] = (rgb.match(/\d+(\.\d+)?/g) ?? []).map(Number);
  return r > g && g > b && g - b > 0.3 * (r - b);
}

test.describe('Medarbejdere (P2): the Miljøteam card, the filters and Opret', () => {
  test.describe.configure({ mode: 'serial', timeout: TEST_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    propertyId = await createGroupsPropertyViaApi(request, token, PROPERTY_NAME, PROPERTY_CHR);
    const overview = await callOk(request, 'GET', `${MODULE_API}/properties`, token, 'reading the property\'s town');
    propertyTown = (overview.model?.items ?? []).find((p: { id: number; city: string | null }) => p.id === propertyId)?.city?.trim() || 'Uden by';
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('the rule is broken: an amber card with the properties as chips and one Tildel', async ({ page }) => {
    await answerMiljoeteam(page, [
      { id: propertyId, name: PROPERTY_NAME, city: 'Grindsted' },
      { id: propertyId + 100000, name: 'Lerhøjgaard I/S', city: null },
    ]);
    await openWorkersPage(page);

    const card = page.locator('#complianceMiljoeteamBanner');
    await expect(card).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(card).toHaveClass(/alert--warning/, { timeout: UI_TIMEOUT });
    await expect(card.locator('.body-text > b')).toHaveText('2 ejendomme mangler en medarbejder fra Miljøteam', {
      timeout: UI_TIMEOUT,
    });
    expect(isAmber(await background(page, '#complianceMiljoeteamBanner')), 'the card is amber, not red').toBe(true);
    const chip = page.locator(`#complianceMiljoeteamAssign-${propertyId}`);
    await expect(chip).toContainText(`${PROPERTY_NAME} · Grindsted`, { timeout: UI_TIMEOUT });
    expect(isAmber(await background(page, `#complianceMiljoeteamAssign-${propertyId}`)), 'the chip is amber').toBe(true);
    await expect(card.locator('[id^="complianceMiljoeteamAssign-"]')).toHaveCount(2, { timeout: UI_TIMEOUT });
    await expect(card.locator('.btn-primary'), 'no filled blue Tildel per row').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoeteamAssignFirst')).toHaveText('Tildel', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-p2-miljoeteam-mangler');
  });

  test('the rule holds: the green "Reglen er overholdt" line', async ({ page }) => {
    await answerMiljoeteam(page, []);
    await openWorkersPage(page);

    await expect(page.locator('#complianceMiljoeteamBanner')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoeteamCovered')).toContainText('Miljøteam er på alle 3 ejendomme', {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'medarbejdere-p2-miljoeteam-overholdt');
  });

  test('the header has no Opsætning; the filters carry their names and Nulstil waits for a filter', async ({ page }) => {
    await openWorkersPage(page);

    await expect(page.locator('#complianceWorkersSetupLink')).toHaveCount(0, { timeout: UI_TIMEOUT });
    for (const [id, label] of [['Role', 'Rolle: alle'], ['Group', 'Gruppe: alle'], ['Property', 'Ejendom: alle'],
      ['Language', 'Sprog: alle']]) {
      await expect(page.locator(`#complianceWorkers${id} option:checked`)).toHaveText(label, { timeout: UI_TIMEOUT });
    }
    // René, 30.12.2026 (MED-reset): Nulstil is shown only while a search or a filter is set, as Skallen.
    await expect(page.locator('#complianceWorkersReset')).toHaveCount(0, { timeout: UI_TIMEOUT });
    // MED-buttons: "Opret medarbejder" carries Skallen's "+" icon in front of the unchanged label.
    const create = page.locator('#complianceWorkersCreate');
    await expect(create.locator('mat-icon')).toHaveText('add', { timeout: UI_TIMEOUT });
    await expect(create).toContainText('Opret medarbejder', { timeout: UI_TIMEOUT });
  });

  test('Opret with Ukrainsk saves uk-UA; the list shows "Ukrainsk UK" and Sprog finds the worker', async ({ page }) => {
    test.setTimeout(CREATE_TIMEOUT);
    await openWorkersPage(page);
    await openCreateDialog(page);

    const language = page.locator('#complianceWorkerLanguage');
    // The three app languages come first; any other active language of the tenant (de on CI) follows them.
    await expect(language.locator('option:nth-child(-n+3)')).toHaveText(['Dansk (da)', 'Engelsk (en)', 'Ukrainsk (uk)'], {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceWorkerRole option:checked')).toHaveText('Medarbejder', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPeriod-4')).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPeriod-12')).not.toBeChecked({ timeout: UI_TIMEOUT });

    await fillInDialog(page, page.locator('#complianceWorkerPropertySearch'), PROPERTY_NAME);
    await expect(page.locator('.complianceWorkerPropertyTown b')).toHaveText([propertyTown], { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-p2-opret');

    await fillInDialog(page, page.locator('#complianceWorkerFirstName'), WORKER.firstName);
    await fillInDialog(page, page.locator('#complianceWorkerLastName'), WORKER.lastName);
    await fillInDialog(page, page.locator('#complianceWorkerPhone'), WORKER.phone);
    await fillInDialog(page, page.locator('#complianceWorkerHireDate'), WORKER.hireDate);
    await language.selectOption('uk-UA', { timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerPropertySelectShown').click({ timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceWorkerProperty-${propertyId}`)).toBeChecked({ timeout: UI_TIMEOUT });

    const { body } = await submitAndReload(page, '#complianceWorkerSaveBtn', 'POST', WORKERS_API, 'active',
      'creating the Ukrainian worker');
    const siteId = body.model?.siteId;
    expect(siteId, 'the create answers the site id').toBeGreaterThan(0);
    const row = (await workerRows(page.request, token, 'active')).find(r => r.siteId === siteId);
    expect(row?.languageCode, 'the worker is saved with the SDK code').toBe('uk-UA');
    expect(row?.referencePeriodMonths, '4 måneder by default').toBe(4);
    // René, 30.12.2026: the Sprog cell shows only the code.
    await expect(workerRow(page, siteId).locator('.complianceWorkerLanguageCode')).toHaveText('UK', {
      timeout: UI_TIMEOUT,
    });

    const filtered = waitForWorkersList(page, 'active', 'the Sprog filter Ukrainsk');
    await page.locator('#complianceWorkersLanguage').selectOption({ label: 'Ukrainsk' }, { timeout: UI_TIMEOUT });
    const rows = await filtered;
    expect(rows.map(r => r.siteId), 'Sprog finds the worker').toContain(siteId);
    expect(rows.every(r => r.languageCode === 'uk-UA'), 'and only Ukrainian workers').toBe(true);
    await expect(page.locator('#complianceWorkersReset')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-p2-sprog');
  });
});
