import { Locator, Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, loginAs } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
import {
  API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { createGroupsPropertyViaApi, openGroupsPage } from './compliance-grupper.helpers';
import {
  DEFAULT_ROLE_KEY, createWorkerViaApi, openCreateDialog, openWorkersPage, workerRoles, workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * The Skallen look of every Medarbejdere screen (shard zp): Oversigt, Opsætning, Grupper and the Opret and Importér
 * dialogs, checked with getComputedStyle against Skallen's adm/medarbejdere.html and adm/opsmed.html, and written as
 * mmstyle-* screenshots into the zp folder for the before/after comparison.
 *
 * Setup makes, through the API, a property and two workers with a random suffix: A with a login e-mail, B without one
 * (so B's Arkiv cell is locked on Opsætning). Nothing is saved by the tests: the dialogs are opened and cancelled.
 */

// Setup: token, the switch (SDK-backed), a property and two workers (SDK-backed, 60 s each), the roles: 5 minutes.
// Each test: a sign-in (up to a minute and a half on a cold app), one page with its pickers (60 s each), a dialog:
// 4 minutes.
const BUDGET = { SETUP: 300000, TEST: 240000 } as const;

const rand = generateRandmString(6);
const PROPERTY = `Skallen stil ${rand}`;
const WORKER_A = { firstName: 'Agnes', lastName: `Stil ${rand} A` };
const WORKER_B = { firstName: 'Bogdan', lastName: `Stil ${rand} B` };
/** This spec's own CHR and mobile range (6688xxxx), so no other zp spec collides with them. */
const STYLE_CHR = '54381';
const PHONE = 66880000 + Math.floor(Math.random() * 9000);

const FUNCTIONS_API = `${MODULE_API}/worker-functions`;
const SETUP_PATH = `/plugins/${PLUGIN}/compliance-module/workers/setup`;

let siteA = 0;
let siteB = 0;

/** The theme colour a CSS value resolves to on this page, e.g. "var(--md-primary)" → "rgb(11, 87, 208)". */
async function themeColor(page: Page, value: string): Promise<string> {
  return page.evaluate(v => {
    const probe = document.createElement('div');
    probe.style.color = v;
    document.body.appendChild(probe);
    const color = getComputedStyle(probe).color;
    probe.remove();
    return color;
  }, value);
}

async function css(locator: Locator, property: string): Promise<string> {
  return locator.evaluate((el, p) => getComputedStyle(el).getPropertyValue(p), property);
}

/** Skallen: column headers 700; the matrix's function names 600. */
async function expectSentenceCaseHeader(header: Locator, primary: string, weight: '600' | '700'): Promise<void> {
  expect(await css(header, 'text-transform'), 'the header is in sentence case').toBe('none');
  expect(await css(header, 'letter-spacing'), 'no letter spacing').toMatch(/^(normal|0px)$/);
  expect(await css(header, 'font-weight'), 'the header weight').toBe(weight);
  expect(await css(header, 'border-bottom-color'), 'a primary line under the header').toBe(primary);
  expect(await css(header, 'border-bottom-width')).toBe('2px');
}

/** Opens Opsætning by URL, waits for its matrix and narrows it to this spec's two workers. */
async function openSetup(page: Page): Promise<void> {
  await leaveCurrentDocument(page);
  const loaded = waitForApiResponse(page, 'GET compliance-module/worker-functions (Opsætning opens)',
    (r: Response) => isApi(r, 'GET', FUNCTIONS_API), API_TIMEOUT);
  ignoreUnhandledRejections(loaded);
  await page.goto(`${BASE_URL}${SETUP_PATH}`, { timeout: API_TIMEOUT });
  await okBody(await loaded, 'the functions matrix');
  await page.locator('#complianceWorkerFunctionsSearch').fill(rand, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceWorkerFunctionsMatrix .worker-function-row'), 'the search finds A and B')
    .toHaveCount(2, { timeout: UI_TIMEOUT });
}

test.describe('Medarbejdere in the Skallen look', () => {
  test.describe.configure({ timeout: BUDGET.TEST });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    const propertyId = await createGroupsPropertyViaApi(request, token, PROPERTY, STYLE_CHR);
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    const base = { employeeNo: '', languageCode: 'da', roleId, hireDate: '2026-02-01', referencePeriodMonths: 4 as const,
      tagIds: [], propertyIds: [propertyId] };
    siteA = await createWorkerViaApi(request, token, {
      ...WORKER_A, ...base, phoneNumber: `${PHONE}`, email: `stil-${rand.toLowerCase()}@example.com`,
    });
    siteB = await createWorkerViaApi(request, token, { ...WORKER_B, ...base, phoneNumber: `${PHONE + 1}`, email: '' });
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('Opsætning: a bordered grid, sentence-case headers, blue ticks and "Name INI · Rolle" on one line', async ({ page }) => {
    await openSetup(page);
    const primary = await themeColor(page, 'var(--md-primary)');
    const pageTone = await themeColor(page, 'var(--bg)');

    await expectSentenceCaseHeader(page.locator('#complianceWorkerFunctionsColumn-adhoc'), primary, '600');
    expect(await css(page.locator('#complianceWorkerFunctionsColumn-adhoc'), 'border-right-width'), 'the grid lines')
      .toBe('1px');

    // A's Compliance tick is given (it is on by default): blue, 17 px, drawn by the theme.
    const tickA = page.locator(`#complianceWorkerFunctionsRow-${siteA} [data-fn="compliance"] input.worker-function-tick`);
    await expect(tickA).toBeChecked({ timeout: UI_TIMEOUT });
    expect(await css(tickA, 'appearance'), 'the theme draws the tick').toBe('none');
    expect(await css(tickA, 'width')).toBe('17px');
    expect(await css(tickA, 'height')).toBe('17px');
    expect(await css(tickA, 'background-color'), 'a given function is blue').toBe(primary);

    // B has no login e-mail, so Arkiv is locked: the same tick, paler, not the browser's grey box.
    const lockedB = page.locator(`#complianceWorkerFunctionsRow-${siteB} [data-fn="archive"] input.worker-function-tick`);
    await expect(lockedB).toBeDisabled({ timeout: UI_TIMEOUT });
    expect(await css(lockedB, 'appearance')).toBe('none');
    expect(await css(lockedB, 'opacity'), 'a locked tick is paler').toBe('0.45');

    // "Name INI · Rolle" on one line: the sub-line sits beside the name, not under it.
    const name = page.locator(`#complianceWorkerFunctionsRow-${siteA} .worker-function-name`);
    const sub = page.locator(`#complianceWorkerFunctionsRow-${siteA} .worker-function-sub`);
    const [nameBox, subBox] = [await name.boundingBox(), await sub.boundingBox()];
    expect(nameBox && subBox, 'the name and the sub-line are shown').toBeTruthy();
    expect(Math.abs(nameBox!.y + nameBox!.height - (subBox!.y + subBox!.height)), 'one line').toBeLessThan(6);
    expect(subBox!.x, 'the sub-line follows the name').toBeGreaterThan(nameBox!.x + nameBox!.width - 1);

    // A function that is not in this version is one shaded block in the grid.
    const off = page.locator('#complianceWorkerFunctionsUnavailable-eboard');
    await expect(off).toBeVisible({ timeout: UI_TIMEOUT });
    expect(await css(off, 'background-color'), 'the page tone').toBe(pageTone);
    expect(await css(off, 'border-right-width')).toBe('1px');

    // The frame has a height cap, so it scrolls inside itself and its horizontal bar stays in view.
    const frame = page.locator('#complianceWorkerFunctionsMatrix');
    expect(await css(frame, 'max-height'), 'the frame scrolls inside itself').not.toBe('none');

    // René, 30.12.2026 (MED-legend): Skallen's legend under the grid, the copy icon inline, and no separate
    // "uden eget valg" line above the grid.
    const legend = page.locator('#complianceWorkerFunctionsLegend');
    await expect(legend.locator('mat-icon')).toHaveText('content_copy', { timeout: UI_TIMEOUT });
    expect(await css(legend.locator('mat-icon'), 'font-size'), "Skallen's 15px copy icon").toBe('15px');
    await expect(legend).toHaveText('Blå = gives adgang · Rød = fjernes. Klik på en funktion i toppen for at give/fjerne '
      + 'den for alle viste medarbejdere; content_copy ved en medarbejder kopierer rækken til alle viste. Uden eget valg '
      + 'har medarbejderen rollens standard.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceRoleRightsStandardsHint')).toHaveCount(0, { timeout: UI_TIMEOUT });

    await captureNewPage(page, 'mmstyle-opsaetning');
  });

  test('Oversigt: sentence-case headers, blue ticks, only the language code, icons over "n af m"', async ({ page }) => {
    await openWorkersPage(page);
    const primary = await themeColor(page, 'var(--md-primary)');
    await expectSentenceCaseHeader(page.locator('#complianceWorkersTable thead th').first(), primary, '700');

    const select = workerRow(page, siteA).locator('input.complianceWorkerSelect');
    expect(await css(select, 'appearance')).toBe('none');
    expect(await css(select, 'width'), "the shared tick's size").toBe('18px');
    await select.check({ timeout: UI_TIMEOUT });
    // The tick fades to blue (0.12 s): wait for the end state.
    await expect(select, 'a chosen worker is blue').toHaveCSS('background-color', primary, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkersBulkBar')).toHaveClass(/compliance-bulk-bar--active/, { timeout: UI_TIMEOUT });

    // René, 30.12.2026: Sprog shows only the code ("DA"), not "Dansk DA"; the name is for screen readers.
    const language = workerRow(page, siteA).locator('.complianceWorkerLanguage');
    const code = language.locator('.complianceWorkerLanguageCode');
    await expect(code, 'the visible code').toHaveText('DA', { timeout: UI_TIMEOUT });
    // The only other text is the screen-reader name, clipped to 1 px.
    const name = language.locator('.complianceWorkerLanguageName');
    expect((await name.boundingBox())?.width ?? 0, 'the name is not visible').toBeLessThanOrEqual(1);
    expect(await css(code, 'border-top-width'), 'the code is a bordered badge').toBe('1px');
    expect(await css(code, 'text-transform')).toBe('uppercase');
    await expect(name).toHaveText('Dansk', { timeout: UI_TIMEOUT });

    // Funktioner: the icons on one line, "n af m" under them.
    const icons = workerRow(page, siteA).locator('.compliance-fn-icons');
    const fnText = workerRow(page, siteA).locator('.complianceWorkerFunctionsText');
    const [iconsBox, textBox] = [await icons.boundingBox(), await fnText.boundingBox()];
    expect(iconsBox && textBox, 'the icons and the text are shown').toBeTruthy();
    expect(textBox!.y, 'the text is under the icons').toBeGreaterThanOrEqual(iconsBox!.y + iconsBox!.height - 1);
    expect(await css(icons.locator('mat-icon').first(), 'width'), 'Skallen icon size').toBe('16px');

    await select.uncheck({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'mmstyle-oversigt');
  });

  test('Opret and Importér: bold labels and section heads, the import steps as Skallen', async ({ page }) => {
    await openWorkersPage(page);
    await openCreateDialog(page);
    const label = page.locator('#complianceWorkerDialog label[for="complianceWorkerFirstName"]');
    expect(await css(label, 'font-weight'), 'Skallen labels are bold').toBe('700');
    const contact = page.locator('#complianceWorkerDialog .compliance-dialog-section').nth(1);
    expect(await css(contact, 'font-weight'), 'section heads are semi-bold').toBe('600');
    expect(await css(contact, 'border-top-width'), 'a line over each section').toBe('1px');
    const tick = page.locator('#complianceWorkerDialog input.compliance-tick').first();
    expect(await css(tick, 'appearance'), 'the property ticks are the shared tick').toBe('none');
    await captureNewPage(page, 'mmstyle-opret');
    await page.locator('#complianceWorkerCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });

    await page.locator('#complianceWorkersImport').click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceWorkerImportDrop'));
    const primary = await themeColor(page, 'var(--md-primary)');
    const current = page.locator('.complianceWorkerImportStep[aria-current="step"]');
    expect(await css(current, 'background-color'), 'the current step is blue').toBe(primary);
    expect(await css(current, 'border-top-left-radius'), 'square-ish steps').toBe('4px');
    const drop = page.locator('#complianceWorkerImportDrop');
    expect(await css(drop, 'border-top-color'), 'a pale dashed line').toBe(await themeColor(page, 'var(--md-surface-variant)'));
    await captureNewPage(page, 'mmstyle-import');
    await page.locator('mat-dialog-container button.btn-cancel').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('Grupper: framed panels and a framed member list with round initials', async ({ page }) => {
    await openGroupsPage(page);
    const list = page.locator('#complianceWorkerGroupsList');
    expect(await css(list, 'border-top-width'), 'the group list is framed').toBe('1px');
    expect(await css(page.locator('#complianceWorkerGroupDetail'), 'border-top-width'), 'the detail is framed').toBe('1px');
    await captureNewPage(page, 'mmstyle-grupper');
  });
});
