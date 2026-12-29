import { Locator, Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
import {
  API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, settleTransitions,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { createGroupsPropertyViaApi } from './compliance-grupper.helpers';
import { DEFAULT_ROLE_KEY, createWorkerViaApi, openWorkersPage, workerRoles } from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R12 (shard zp): "Medarbejdere › Opsætning", every active worker × the functions. Adhoc, Arkiv and Kemi
 * are a browser draft approved through N3's shared "Godkend og overfør"; the others are read only or not in this
 * version.
 *
 * Setup makes, through the API, a property and two workers with a random suffix: A on the property with a login e-mail,
 * B without an e-mail. Creating a worker needs a property, so B is then taken off it through the old assignment
 * endpoint (so B's Adhoc, Arkiv and Kemi are locked). The test opens Opsætning from
 * Medarbejdere, gives A Adhoc and Arkiv by cell and Kemi by the column header (B is skipped and the page says so),
 * reloads (the draft stays), approves, and reads the result back. It writes r12-funktioner, r12-funktioner-draft,
 * r12-approve-transfer and r12-approve-transfer-result into the zp screenshot folder.
 */

// Setup: token, switch (SDK-backed), property, two workers and B's unassignment (SDK-backed, 60 s each), roles: 5 min.
// Teardown: token and the switch: 2 min. The test: a sign-in (up to a minute and a half on a cold app), Medarbejdere
// (five pickers, 60 s each), three matrix loads and one apply of three SDK-backed saves (60 s each): 12 min.
const BUDGET = { SETUP: 300000, TEARDOWN: 120000, TEST: 720000 } as const;

const rand = generateRandmString(6);
const PROPERTY = `R12 Funktioner ${rand}`;
const WORKER_A = { firstName: 'Signe', lastName: `Funktion ${rand} A` };
const WORKER_B = { firstName: 'Tomasz', lastName: `Funktion ${rand} B` };

const FUNCTIONS_API = `${MODULE_API}/worker-functions`;
const SETUP_PATH = `/plugins/${PLUGIN}/compliance-module/workers/setup`;
/** Old-page assignment save: the listed properties replace the worker's (SDK-backed). */
const ASSIGNMENT_API = `/api/${PLUGIN}/properties/assignment`;

/** R12's own CHR, so no other zp spec's property collides with it. */
const R12_CHR = '54351';
/** R12's own mobile range (6681xxxx), so no other zp spec collides with it; A and B differ by one. */
const PHONE = 66810000 + Math.floor(Math.random() * 9000);

let siteA = 0;
let siteB = 0;

/** Arms the wait for the page's matrix read; returns its model. Arm it before the action that sends it. */
function waitForFunctions(page: Page, what: string): Promise<any> {
  const response = waitForApiResponse(page, `GET compliance-module/worker-functions (${what})`,
    (r: Response) => isApi(r, 'GET', FUNCTIONS_API), API_TIMEOUT);
  ignoreUnhandledRejections(response);
  return response.then(async r => (await okBody(r, `the functions (${what})`)).model);
}

function cell(page: Page, siteId: number, fn: string): Locator {
  return page.locator(`#complianceWorkerFunctionsRow-${siteId} .worker-function-cell[data-fn="${fn}"]`);
}

function tick(page: Page, siteId: number, fn: string): Locator {
  return cell(page, siteId, fn).locator('input.worker-function-tick');
}

/** Narrows the matrix to this spec's two workers (the search is in the page). */
async function narrow(page: Page): Promise<void> {
  await page.locator('#complianceWorkerFunctionsSearch').fill(rand, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceWorkerFunctionsMatrix .worker-function-row'), 'the search finds A and B')
    .toHaveCount(2, { timeout: UI_TIMEOUT });
}

/** Opens Opsætning by URL (a reload of the tab) and narrows it. */
async function reopen(page: Page, what: string): Promise<any> {
  await leaveCurrentDocument(page);
  const loaded = waitForFunctions(page, what);
  await page.goto(`${BASE_URL}${SETUP_PATH}`, { timeout: API_TIMEOUT });
  const model = await loaded;
  await narrow(page);
  return model;
}

test.describe('Medarbejdere › Opsætning (R12), draft and Godkend og overfør', () => {
  test.describe.configure({ mode: 'serial', timeout: BUDGET.TEST });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    const propertyId = await createGroupsPropertyViaApi(request, token, PROPERTY, R12_CHR);
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    const base = { employeeNo: '', languageCode: 'da', roleId, hireDate: '2026-02-01', referencePeriodMonths: 4 as const,
      tagIds: [] };
    siteA = await createWorkerViaApi(request, token, {
      ...WORKER_A, ...base, phoneNumber: `${PHONE}`, email: `r12-${rand.toLowerCase()}@example.com`, propertyIds: [propertyId],
    });
    siteB = await createWorkerViaApi(request, token, {
      ...WORKER_B, ...base, phoneNumber: `${PHONE + 1}`, email: '', propertyIds: [propertyId],
    });
    await callOk(request, 'PUT', ASSIGNMENT_API, token, `taking ${WORKER_B.lastName} off the property`, {
      data: { siteId: siteB, assignments: [], timeRegistrationEnabled: false, taskManagementEnabled: false },
      timeout: SLOW_API_TIMEOUT,
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // Leave the module as the setup found it for the shard: on.
    await setComplianceModule(request, await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD), true);
  });

  test('drafts Adhoc, Arkiv and Kemi, skips locked cells, keeps the draft over a reload, then applies it', async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await openWorkersPage(page);

    // Opsætning is in the menu (Medarbejdere ▸ Opsætning, P2), no longer a button on Medarbejdere: open it by URL.
    const model = await reopen(page, 'opening Opsætning');
    expect(model.draftScope, 'the matrix names whose draft it is').toMatch(/^[0-9a-f]{16}$/);
    await expect(page.locator('#complianceWorkerFunctionsTitle')).toHaveText('Opsætning medarbejdere', { timeout: UI_TIMEOUT });
    await narrow(page);
    const rowB = model.rows.find((r: any) => r.siteId === siteB);
    expect(rowB.locks, 'B has no property and no login e-mail').toEqual({
      adhoc: 'Medarbejderen har ingen ejendom.', archive: 'Arkiv kræver en e-mail til login.',
      chemical: 'Medarbejderen har ingen ejendom.',
    });

    // Read only and not in this version.
    await expect(tick(page, siteA, 'compliance')).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(tick(page, siteA, 'compliance')).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(tick(page, siteA, 'timeRegistration')).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerFunctionsUnavailable-eboard')).toHaveText('kommer senere', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerFunctionsUnavailable-messages'))
      .toHaveText('Ikke en del af denne version', { timeout: UI_TIMEOUT });
    await expect(tick(page, siteB, 'archive'), 'a locked cell').toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarEmpty')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r12-funktioner');

    // A: Adhoc and Arkiv by cell; Kemi by the column header, which skips B's locked cell.
    await tick(page, siteA, 'adhoc').click({ timeout: UI_TIMEOUT });
    await tick(page, siteA, 'archive').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerFunctionsColumn-chemical').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerFunctionsSkipped')).toHaveText('1 celler er låst og ikke ændret.',
      { timeout: UI_TIMEOUT });
    for (const fn of ['adhoc', 'archive', 'chemical']) {
      await expect(cell(page, siteA, fn), `A gets ${fn}`).toHaveAttribute('data-change', 'add', { timeout: UI_TIMEOUT });
    }
    await expect(cell(page, siteB, 'chemical')).not.toHaveAttribute('data-change', /.+/, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarTotals')).toContainText('+3 · −0 på 1 medarbejdere',
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r12-funktioner-draft');

    // A reload of the tab keeps the draft (sessionStorage).
    await reopen(page, 'a reload');
    await expect(tick(page, siteA, 'chemical'), 'the draft survives a reload').toBeChecked({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarTotals')).toContainText('+3 · −0', { timeout: UI_TIMEOUT });

    // Godkend og overfør: the shared dialog, the title and the changes in two columns (Skallen).
    await page.locator('#complianceDraftBarApprove').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceApproveTransferTitle')).toHaveText('Godkend og overfør til medarbejderne',
      { timeout: UI_TIMEOUT });
    const group = page.locator('#complianceApproveTransferDiff .approve-transfer-group');
    await expect(group).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(group.locator('.approve-transfer-group-title')).toHaveText(`${WORKER_A.firstName} ${WORKER_A.lastName}`,
      { timeout: UI_TIMEOUT });
    await expect(group.locator(':scope > span')).toHaveText('+ Adhoc · + Arkiv · + Kemi', { timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceApproveTransferApprove'));
    await settleTransitions(page);
    const title = await group.locator('.approve-transfer-group-title').boundingBox();
    const changes = await group.locator(':scope > span').boundingBox();
    expect(title && changes && changes.x - (title.x + title.width), 'a gap between the name and the changes')
      .toBeGreaterThanOrEqual(8);
    expect(title!.width, 'the name column is at least 200 px wide').toBeGreaterThanOrEqual(200);
    await captureNewPage(page, 'r12-approve-transfer');

    // Three SDK-backed saves in one call.
    const applied = waitForApiResponse(page, 'PUT compliance-module/worker-functions (Godkend og overfør)',
      (r: Response) => isApi(r, 'PUT', FUNCTIONS_API), 3 * SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(applied);
    await page.locator('#complianceApproveTransferApprove').click({ timeout: UI_TIMEOUT });
    const result = (await okBody(await applied, 'the apply')).model;
    expect(result.refused, 'nothing refused').toEqual([]);
    expect(result.applied).toBe(3);
    await expect(page.locator('#complianceApproveTransferSummary')).toHaveText('Overført: 3 ændringer på 1 medarbejdere.',
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r12-approve-transfer-result');

    const reloaded = waitForFunctions(page, 'after Godkend og overfør');
    await page.locator('#complianceApproveTransferClose').click({ timeout: UI_TIMEOUT });
    const after = await reloaded;
    const rowA = after.rows.find((r: any) => r.siteId === siteA);
    expect([rowA.adhoc, rowA.archive, rowA.chemical], 'A has the three functions').toEqual([true, true, true]);
    for (const fn of ['adhoc', 'archive', 'chemical']) {
      await expect(tick(page, siteA, fn)).toBeChecked({ timeout: UI_TIMEOUT });
      await expect(cell(page, siteA, fn)).not.toHaveAttribute('data-change', /.+/, { timeout: UI_TIMEOUT });
    }
    await expect(page.locator('#complianceDraftBarEmpty'), 'the draft is cleared').toBeVisible({ timeout: UI_TIMEOUT });
  });

  // MM-5: runs after the apply above (A has Adhoc, Arkiv and Kemi); it drafts one cell and undoes it again.
  test('MM-5: "INI · rolle" in mono, placeholder filters, the shared bar and the copy icon on row hover', async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await reopen(page, 'opening Opsætning for MM-5');
    const sub = page.locator(`#complianceWorkerFunctionsRow-${siteA} .worker-function-sub`);
    await expect(sub, 'initials and the default role').toHaveText(/^\s*\S+ · Medarbejder\s*$/, { timeout: UI_TIMEOUT });
    expect(await sub.evaluate(e => getComputedStyle(e).fontFamily), 'the sub-line is monospace').toMatch(/mono/i);
    await expect(page.locator('#complianceWorkerFunctionsFilters label'), 'placeholders, no labels').toHaveCount(0);
    await expect(page.locator('#complianceWorkerFunctionsRole option').first()).toHaveText('Rolle: alle');
    await expect(page.locator('#complianceWorkerFunctionsGroup option').first()).toHaveText('Gruppe: alle');

    await tick(page, siteA, 'adhoc').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarTotals'))
      .toHaveText(/\+0 · −1 på 1 medarbejdere · kladde, ikke overført endnu/, { timeout: UI_TIMEOUT });

    const copy = page.locator(`#complianceWorkerFunctionsCopy-${siteA}`);
    // The tick just clicked keeps focus in the row, and :focus-within also shows the icon.
    await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
    await page.mouse.move(0, 0);
    await expect(copy).toHaveCSS('opacity', '0', { timeout: UI_TIMEOUT });
    await expect(copy).toHaveCSS('border-top-width', '0px');
    await page.locator(`#complianceWorkerFunctionsRow-${siteA}`).hover({ timeout: UI_TIMEOUT });
    await expect(copy).toHaveCSS('opacity', '1', { timeout: UI_TIMEOUT });

    await page.setViewportSize({ width: 1440, height: 420 });
    const bar = page.locator('app-compliance-draft-bar');
    await expect(bar).toHaveCSS('position', 'sticky', { timeout: UI_TIMEOUT });
    const barBottom = async () => {
      const box = await bar.boundingBox();
      return box ? Math.round(box.y + box.height) : -1;
    };
    // The bar's normal place is below the window (the page is taller than 420 px), so only sticky keeps it in view.
    await expect.poll(async () => {
      const box = await page.locator('#complianceWorkerFunctionsPage').boundingBox();
      return box ? Math.round(box.y + box.height) : -1;
    }, { message: 'the page is taller than the window', timeout: UI_TIMEOUT }).toBeGreaterThan(440);
    await expect.poll(barBottom, { message: 'the bar sits on the bottom of the window', timeout: UI_TIMEOUT })
      .toBeLessThanOrEqual(420);
    await expect.poll(barBottom, { timeout: UI_TIMEOUT }).toBeGreaterThan(300);
    await page.setViewportSize({ width: 1440, height: 900 });
    await captureNewPage(page, 'mm5-funktioner-draft');

    await page.locator('#complianceDraftBarUndo').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarEmpty')).toBeVisible({ timeout: UI_TIMEOUT });
  });
});
