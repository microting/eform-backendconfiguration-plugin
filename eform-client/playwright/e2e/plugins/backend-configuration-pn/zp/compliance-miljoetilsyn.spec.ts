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
import { MODULE_API, PLUGIN, STATUS_API, VANDSYSTEM, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * Plan step E3: "Egenkontrol › Program › Miljøtilsyn", the property list and step 1 (shard zp).
 *
 * Setup makes, through the API, a property of this run's own. Start on Program's Miljøtilsyn row opens the list,
 * which shows it "Ikke opsat"; ticking it and "Opsæt valgte" opens step 1, where Vandsystem (Kontrolplan of
 * Microting's locked set) is ticked and a slurry tank is added, named and given an alarm. "Gem trin 1" goes back to
 * the list, which then counts both and says "Opsat".
 * "Nedlæg" closes the tank with a reason and "Genopret" brings it back. Screenshots go to the shard's artifact.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch (SDK-backed) and one SDK-backed create: 4 min.
  SETUP: 240000,
  // Sign-in, Program and its Start, the list, step 1 (two reads), the tank create and the save (shared-area writes), the list again: 6 min.
  STEP1: 360000,
  // Sign-in, step 1, Nedlæg and Genopret (shared-area writes, controls closed): 5 min.
  CLOSE: 300000,
} as const;

const LIST_API = `${MODULE_API}/miljoetilsyn/properties`;
const SETUP_API = `${MODULE_API}/miljoetilsyn/setup`;
const SETS_API = `${MODULE_API}/sets`;
const PROGRAM_PATH = `/plugins/${PLUGIN}/compliance-module/program`;
const LIST_PATH = `${PROGRAM_PATH}/miljoetilsyn`;
const SETUP_PATH = `${LIST_PATH}/setup`;

// This run's own names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const PROPERTY = { street: `Gyllevej ${STAMP}`, zipCode: '6740', city: 'Bramming' };
const NAME = `${PROPERTY.street}, ${PROPERTY.zipCode} ${PROPERTY.city}`;
const TANK = `Beholder ${STAMP}`;

let propertyId = 0;
let miljoetilsynSetId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/**
 * The list searched for this run's property; returns its row. `fromProgram` opens it as the admin does, by Start on
 * the Miljøtilsyn row of Program's Kontroller list.
 */
async function openListRow(page: Page, fromProgram = false) {
  await leaveCurrentDocument(page);
  const list = waitForApiResponse(page, 'GET miljoetilsyn/properties (the list opens)',
    r => isApi(r, 'GET', LIST_API), API_TIMEOUT);
  ignoreUnhandledRejections(list);
  if (fromProgram) {
    const sets = waitForApiResponse(page, 'GET compliance-module/sets (Program opens)',
      r => isApi(r, 'GET', SETS_API), API_TIMEOUT);
    ignoreUnhandledRejections(sets);
    await page.goto(`${BASE_URL}${PROGRAM_PATH}`, { timeout: API_TIMEOUT });
    await okBody(await sets, 'the controls');
    await page.locator(`#complianceControlStart-${miljoetilsynSetId}`).click({ timeout: UI_TIMEOUT });
    await expect(page).toHaveURL(new RegExp(`${LIST_PATH}$`), { timeout: UI_TIMEOUT });
  } else {
    await page.goto(`${BASE_URL}${LIST_PATH}`, { timeout: API_TIMEOUT });
  }
  const model = (await okBody(await list, 'the Miljøtilsyn list')).model;
  expect(model.setPublished, 'Microting\'s Miljøtilsyn set is published').toBe(true);
  await expect(page.locator('#complianceMiljoetilsynTitle')).toHaveText('Miljøtilsyn', { timeout: UI_TIMEOUT });
  await page.locator('#complianceMiljoetilsynSearch').fill(PROPERTY.street, { timeout: UI_TIMEOUT });
  const row = page.locator(`#complianceMiljoetilsynTable tbody tr[data-property-id="${propertyId}"]`);
  await expect(row, 'the run\'s property is listed').toHaveCount(1, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceMiljoetilsynTable tbody tr'), 'the search leaves only it').toHaveCount(1, {
    timeout: UI_TIMEOUT,
  });
  return row;
}

/** Step 1 for this run's property, straight from its address; returns the property's block. */
async function openStep1(page: Page) {
  await leaveCurrentDocument(page);
  const setup = waitForApiResponse(page, 'GET miljoetilsyn/setup (step 1 opens)',
    r => isApi(r, 'GET', SETUP_API), API_TIMEOUT);
  ignoreUnhandledRejections(setup);
  await page.goto(`${BASE_URL}${SETUP_PATH}?propertyIds=${propertyId}`, { timeout: API_TIMEOUT });
  await okBody(await setup, 'step 1');
  await expect(page.locator('#complianceMiljoetilsynSetupTitle')).toHaveText(`Miljøtilsyn · ${NAME}`, {
    timeout: UI_TIMEOUT,
  });
  return page.locator(`.complianceMiljoetilsynProperty[data-property-id="${propertyId}"]`);
}

test.describe.serial('Miljøtilsyn list and step 1 (Compliance (ny), E3)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    const created = await callOk(request, 'POST', `${MODULE_API}/properties`, token, 'creating the property', {
      data: { street: PROPERTY.street, zipCode: PROPERTY.zipCode, city: PROPERTY.city, name: NAME, chr: null,
        cvr: null, ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    propertyId = created.model.id;
    const sets = await callOk(request, 'GET', SETS_API, token, 'reading the controls');
    miljoetilsynSetId = (sets.model as any[]).find(x => x.kind === 'miljoetilsyn')?.id ?? 0;
    expect(miljoetilsynSetId, 'Microting\'s Miljøtilsyn is listed').toBeGreaterThan(0);
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('the list says "Ikke opsat"; step 1 ticks Vandsystem and adds a tank; the list then says "Opsat"', async ({ page }) => {
    test.setTimeout(BUDGET.STEP1);
    let row = await openListRow(page, true);
    await expect(row.locator('.complianceMiljoetilsynStatus')).toHaveText('Ikke opsat', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynSetUpSelected')).toBeDisabled({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e3-01-list');

    await row.locator('.complianceMiljoetilsynSelect').check({ timeout: UI_TIMEOUT });
    const setup = waitForApiResponse(page, 'GET miljoetilsyn/setup (Opsæt valgte)',
      r => isApi(r, 'GET', SETUP_API) && new URL(r.url()).searchParams.get('propertyIds') === `${propertyId}`,
      API_TIMEOUT);
    ignoreUnhandledRejections(setup);
    await page.locator('#complianceMiljoetilsynSetUpSelected').click({ timeout: UI_TIMEOUT });
    await okBody(await setup, 'step 1');
    await expect(page).toHaveURL(new RegExp(`${SETUP_PATH}\\?propertyIds=${propertyId}$`), { timeout: UI_TIMEOUT });

    const block = page.locator(`.complianceMiljoetilsynProperty[data-property-id="${propertyId}"]`);
    const kontrolplan = block.locator('.complianceMiljoetilsynGroup', { hasText: 'Kontrolplan' });
    await expect(kontrolplan, 'Kontrolplan is a group').toHaveCount(1, { timeout: UI_TIMEOUT });
    const vandsystem = kontrolplan.locator('label', { hasText: VANDSYSTEM.name }).locator('input');
    await expect(vandsystem).not.toBeChecked({ timeout: UI_TIMEOUT });
    await expect(block.locator('.complianceMiljoetilsynNoTanks')).toHaveText('Ingen gyllebeholdere endnu', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceMiljoetilsynStep2')).toBeDisabled({ timeout: UI_TIMEOUT });
    await vandsystem.check({ timeout: UI_TIMEOUT });

    const created = waitForApiResponse(page, `POST properties/${propertyId}/tanks (Tilføj beholder)`,
      r => isApi(r, 'POST', `${MODULE_API}/properties/${propertyId}/tanks`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(created);
    await block.locator(`#complianceMiljoetilsynAddTank-${propertyId}`).click({ timeout: UI_TIMEOUT });
    await okBody(await created, 'Tilføj beholder');
    const tank = block.locator('.complianceMiljoetilsynTank');
    await expect(tank).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(tank.locator('.complianceMiljoetilsynTankName')).toHaveValue('Gyllebeholder 1', { timeout: UI_TIMEOUT });
    await tank.locator('.complianceMiljoetilsynTankName').fill(TANK, { timeout: UI_TIMEOUT });
    await tank.locator('.complianceMiljoetilsynTankAlarm').check({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e3-02-step1');

    const saved = waitForApiResponse(page, 'PUT miljoetilsyn/setup (Gem trin 1)',
      r => isApi(r, 'PUT', SETUP_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(saved);
    const list = waitForApiResponse(page, 'GET miljoetilsyn/properties (after Gem trin 1)',
      r => isApi(r, 'GET', LIST_API), API_TIMEOUT);
    ignoreUnhandledRejections(list);
    await page.locator('#complianceMiljoetilsynSetupSave').click({ timeout: UI_TIMEOUT });
    await okBody(await saved, 'Gem trin 1');
    await okBody(await list, 'the list after Gem trin 1');
    await expect(page).toHaveURL(new RegExp(`${LIST_PATH}$`), { timeout: UI_TIMEOUT });

    row = await openListRow(page);
    await expect(row.locator('.complianceMiljoetilsynStatus')).toHaveText('Opsat', { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceMiljoetilsynControlPlan')).toHaveText('1', { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceMiljoetilsynTanks')).toHaveText('1', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e3-03-list-set-up');

    const again = await openStep1(page);
    await expect(again.locator('.complianceMiljoetilsynGroup', { hasText: 'Kontrolplan' })
      .locator('label', { hasText: VANDSYSTEM.name }).locator('input')).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(again.locator('.complianceMiljoetilsynTankName')).toHaveValue(TANK, { timeout: UI_TIMEOUT });
    await expect(again.locator('.complianceMiljoetilsynTankAlarm')).toBeChecked({ timeout: UI_TIMEOUT });
  });

  test('"Nedlæg" closes the tank with a reason; "Genopret" brings it back', async ({ page }) => {
    test.setTimeout(BUDGET.CLOSE);
    const block = await openStep1(page);
    const tank = block.locator('.complianceMiljoetilsynTank');
    await expect(tank).toHaveCount(1, { timeout: UI_TIMEOUT });
    const tankId = await tank.getAttribute('data-tank-id', { timeout: UI_TIMEOUT });

    await tank.locator('.complianceMiljoetilsynTankCloseBtn').click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceTankCloseReason'));
    await expect(page.locator('#complianceTankCloseTitle')).toHaveText(`Nedlæg ${TANK}?`, { timeout: UI_TIMEOUT });
    await fillInDialog(page, page.locator('#complianceTankCloseReason'), 'Revet ned');
    const closed = waitForApiResponse(page, `PUT tanks/${tankId}/close (Nedlæg)`,
      r => isApi(r, 'PUT', `${MODULE_API}/tanks/${tankId}/close`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(closed);
    await page.locator('#complianceTankCloseConfirm').click({ timeout: UI_TIMEOUT });
    await okBody(await closed, 'Nedlæg');
    await expect(page.locator('mat-dialog-container'), 'the dialog is closed').toHaveCount(0, { timeout: UI_TIMEOUT });
    const closedRow = block.locator(`.complianceMiljoetilsynClosedTank[data-tank-id="${tankId}"]`);
    await expect(closedRow).toContainText('Revet ned', { timeout: UI_TIMEOUT });
    await expect(block.locator('.complianceMiljoetilsynTank')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e3-04-step1-closed-tank');

    const reopened = waitForApiResponse(page, `PUT tanks/${tankId}/reopen (Genopret)`,
      r => isApi(r, 'PUT', `${MODULE_API}/tanks/${tankId}/reopen`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(reopened);
    await closedRow.locator('.complianceMiljoetilsynTankReopenBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await reopened, 'Genopret');
    await expect(block.locator(`.complianceMiljoetilsynTank[data-tank-id="${tankId}"]`)).toHaveCount(1, {
      timeout: UI_TIMEOUT,
    });
    await expect(block.locator('.complianceMiljoetilsynClosedTank')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
