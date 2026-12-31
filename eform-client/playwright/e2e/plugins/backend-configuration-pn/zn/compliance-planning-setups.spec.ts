import { Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import {
  API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse,
} from '../wait-helpers';
import { isApi, okBody, setComplianceModule, waitForSidebar } from './compliance-module.helpers';
import {
  MILJOETILSYN, PLANNING_API, PLANNING_URL, ROLLOUTS_API, SETS_API, STATE_CLOSED, STATE_RUNNING, captureState,
  escapeRegExp, hasPath, openProgram, planningOf, propertyIdByName, runPlanningAction, seedPropertiesAndWorkers, today, workerGroupByName,
} from './compliance-control-sets.helpers';

/**
 * "Planlægning" as Skallen's list of saved setups, switched ON (shard zn): the Miljøtilsyn setup is listed with
 * Navn | Ejendomme | Opgaver | Planlagt | Kører | Gemt; a row folds out its property cards, a card opens the property's
 * task cards, where "Start N planlagte" starts the planned controls; Program's "Nulstil kørsel" asks first; and deleting the setup (the same
 * action as "Nulstil kørsel", decision E0-reset A) closes the running controls, keeping their history, and removes
 * the setup from the list.
 *
 * Setup turns the switch on, seeds two properties, each with a worker in a group of its own, and saves and runs the
 * Miljøtilsyn control on both through the API (one group per property). The tests build on each other (listed, then
 * started, then deleted), so they run serially. Teardown turns the switch off. The file sorts after both switched-off
 * specs of the shard (compliance-control-sets-off, compliance-module-off), which need a tenant that never had the
 * module, and the setup it makes is deleted by its last test, so the specs after it see no setup of it.
 */

// Every wait is bounded on its own (wait-helpers.ts); each budget is the worst single wait plus the rest of the work.
const BUDGET = {
  // The switch (SLOW_API_TIMEOUT), a cold sign-in (a minute), two properties, two groups and two workers through the
  // pages (SDK-backed, SLOW_API_TIMEOUT each), the rollout, its run and two property runs (each SDK-backed, up to
  // 2 x SLOW_API_TIMEOUT): 12 minutes.
  SETUP: 720000,
  // The switch off (SLOW_API_TIMEOUT): 2 minutes.
  TEARDOWN: 120000,
  // Sign-in (a minute), the list, and at most one action with its reread (SLOW_API_TIMEOUT): 4 minutes.
  TEST: 240000,
  // Sign-in (a minute), and on each of two properties the page, one start (SLOW_API_TIMEOUT) with its reread and the
  // setups list: 8 minutes.
  START: 480000,
} as const;

const rand = generateRandmString(6);
const newProperty = (name: string) => ({
  name, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
});
const property1 = newProperty(`KS Opsætning A ${rand}`);
const property2 = newProperty(`KS Opsætning B ${rand}`);
const group1 = `KS-ops-a-${rand}`;
const group2 = `KS-ops-b-${rand}`;
const worker = (letter: string) => ({
  name: `KSo${letter}${rand}`, surname: 'Medarbejder', language: 'Dansk',
  workerEmail: `ks-o${letter}-${rand.toLowerCase()}@example.com`,
});

const SETUPS_API = `${PLANNING_API}/setups`;

/** The Danish UI texts the spec reads (i18n/da.ts). */
const TEXT = {
  title: 'Egenkontrol',
  headers: ['Navn', 'Ejendomme', 'Opgaver', 'Planlagt', 'Kører', 'Gemt'],
  pick: 'Vælg din ejendom for at se og planlægge opgaverne.',
  startPlanned: (n: number) => `Start ${n} planlagte`,
  deleteTitle: `Slet "${MILJOETILSYN}"?`,
  deleted: `Opsætningen "${MILJOETILSYN}" er slettet i Planlægning.`,
  resetTitle: `Nulstil kørsel af "${MILJOETILSYN}"?`,
};

let p1 = 0;
let p2 = 0;
let rolloutId = 0;
/** The controls its run made on each (new) property: one per Miljøtilsyn task on the property itself. */
let miljoetilsynSetId = 0;
let perProperty = 0;

function seeded(): void {
  expect(p1 * p2 * rolloutId * perProperty * miljoetilsynSetId, 'the setup saved and ran the Miljøtilsyn setup').toBeGreaterThan(0);
}

function setupRow(page: Page) {
  return page.locator(`#compliancePlanningSetupsTable tbody tr[data-rollout-id="${rolloutId}"]`);
}

/** Opens "Planlægning" by URL (the list) and returns its read of the setups. */
async function openSetups(page: Page): Promise<any[]> {
  await leaveCurrentDocument(page);
  const setups = waitForSetups(page, 'on Planlægning');
  await page.goto(`${BASE_URL}${PLANNING_URL}`, { timeout: API_TIMEOUT });
  const list = (await okBody(await setups, 'the setups')).model ?? [];
  await expect(page.locator('#compliancePlanningTitle')).toHaveText(TEXT.title, { timeout: UI_TIMEOUT });
  return list;
}

function waitForSetups(page: Page, what: string): Promise<Response> {
  const response = waitForApiResponse(page, `GET compliance-module/planning/setups ${what}`,
    r => isApi(r, 'GET', SETUPS_API), API_TIMEOUT);
  ignoreUnhandledRejections(response);
  return response;
}

test.describe.serial('"Planlægning": the saved setups, switched on', () => {
  test.describe.configure({ timeout: BUDGET.TEST });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, [property1, property2], [
        { property: property1.name, group: group1, worker: worker('a') },
        { property: property2.name, group: group2, worker: worker('b') },
      ]);
      p1 = await propertyIdByName(page.request, token, property1.name);
      p2 = await propertyIdByName(page.request, token, property2.name);
      const g1 = (await workerGroupByName(page.request, token, group1, p1)).id;
      const g2 = (await workerGroupByName(page.request, token, group2, p2)).id;

      const sets = (await callOk(page.request, 'GET', SETS_API, token, 'listing the controls')).model ?? [];
      const miljoetilsyn = sets.find((s: any) => s.isLocked && s.name === MILJOETILSYN);
      expect(miljoetilsyn, 'the switch published Microting\'s Miljøtilsyn').toBeTruthy();
      miljoetilsynSetId = miljoetilsyn.id;
      // Saved without a plan per task, as before E2: each property with its own group, so both are planned.
      rolloutId = (await callOk(page.request, 'POST', ROLLOUTS_API, token, 'saving the Miljøtilsyn setup', {
        data: {
          id: 0, controlSetId: miljoetilsyn.id, name: MILJOETILSYN, defaultStartDate: today(), defaultWorkerTagId: g1,
          startHour: 7, duration: 1,
          properties: [{ propertyId: p1, workerTagId: g1 }, { propertyId: p2, workerTagId: g2 }],
        },
      })).model;
      const run = (await callOk(page.request, 'POST', `${ROLLOUTS_API}/${rolloutId}/runs`, token, 'starting the run'))
        .model;
      for (const propertyId of [p1, p2]) {
        const result = (await callOk(page.request, 'POST',
          `${ROLLOUTS_API}/${rolloutId}/runs/${run.runId}/properties/${propertyId}`, token,
          `running property ${propertyId}`, { timeout: SLOW_API_TIMEOUT * 2 })).model;
        expect(result.new, `the run made controls on property ${propertyId}`).toBeGreaterThan(0);
        expect(result.failed, `no control failed on property ${propertyId}`).toBe(0);
        if (perProperty) {
          expect(result.new, 'both properties get the same controls').toBe(perProperty);
        }
        perProperty = result.new;
      }
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, false);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('the list shows the Miljøtilsyn setup first, with its properties, tasks, status and Senest gemt', async ({ page }) => {
    seeded();
    const setups = await openSetups(page);

    expect(setups[0]?.rolloutId, 'Miljøtilsyn står altid øverst').toBe(rolloutId);
    expect(setups[0], 'the setup as the server counts it').toMatchObject({
      name: MILJOETILSYN, isMiljoetilsyn: true, taskCount: 2 * perProperty, notStartedCount: 2 * perProperty,
      plannedCount: 2 * perProperty, runningCount: 0,
      runCount: 1,
    });
    // The live controls on both properties, not the control's task rows; each property's card counts its own.
    expect(setups[0].properties.map((x: any) => x.taskCount), 'the controls on each property').toEqual(
      [perProperty, perProperty]);
    for (const [i, header] of TEXT.headers.entries()) {
      await expect(page.locator('#compliancePlanningSetupsTable thead th').nth(i)).toHaveText(header,
        { timeout: UI_TIMEOUT });
    }
    const row = setupRow(page);
    await expect(row.locator('.planning-setup-name')).toHaveText(MILJOETILSYN, { timeout: UI_TIMEOUT });
    await expect(row.locator('.planning-setup-lock')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(row.locator('.planning-setup-properties')).toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(row.locator('.planning-setup-tasks')).toHaveText(String(2 * perProperty), { timeout: UI_TIMEOUT });
    await expect(row.locator('.planning-setup-planned')).toContainText('Alle', { timeout: UI_TIMEOUT });
    await expect(row.locator('.planning-setup-running')).toHaveText('0', { timeout: UI_TIMEOUT });
    await expect(row.locator('.planning-setup-running [data-state="running"]'), 'nothing runs yet').toHaveCount(0,
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePlanningStartPlannedBtn'), 'Skallen starts on the property page').toHaveCount(0,
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePlanningSetupsTable input[type="checkbox"]'), 'no row checkboxes').toHaveCount(0,
      { timeout: UI_TIMEOUT });
    await captureState(page, '10-planning-setups');
  });

  test('a row folds its property cards out; a card opens the property\'s task cards, and "← Planlægning" goes back', async ({ page }) => {
    seeded();
    await openSetups(page);
    await page.locator(`#compliancePlanningSetupOpen-${rolloutId}`).click({ timeout: UI_TIMEOUT });
    await expect(page.locator('.planning-setup-pick')).toHaveText(TEXT.pick, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#compliancePlanningSetupProperty-${rolloutId}-${p2}`)).toContainText(property2.name,
      { timeout: UI_TIMEOUT });
    await captureState(page, '10a-planning-setup-cards');
    const planning = waitForApiResponse(page, 'GET compliance-module/planning of the setup',
      r => isApi(r, 'GET', PLANNING_API) && new URL(r.url()).searchParams.get('rolloutId') === String(rolloutId),
      API_TIMEOUT);
    ignoreUnhandledRejections(planning);
    await page.locator(`#compliancePlanningSetupProperty-${rolloutId}-${p1}`).click({ timeout: UI_TIMEOUT });
    const controls = (await okBody(await planning, 'the setup\'s controls')).model.controls;
    expect(controls, 'the setup\'s controls on the property').toHaveLength(perProperty);
    await expect(page).toHaveURL(new RegExp(`${escapeRegExp(PLANNING_URL)}\\?.*rolloutId=${rolloutId}`),
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePlanningSetupName')).toHaveText(MILJOETILSYN, { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePlanningPropertyName')).toHaveText(property1.name, { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePlanningTasks .planning-task-card[data-link-id]')).toHaveCount(perProperty,
      { timeout: UI_TIMEOUT });
    // Skallen's property page has no property select, no "Områder" and no bulk table.
    await expect(page.locator('#compliancePlanningProperty, #compliancePlanningLocationsBtn, #compliancePlanningTable'))
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureState(page, '11-planning-setup-open');

    const back = waitForSetups(page, 'after "← Planlægning"');
    await page.locator('#compliancePlanningBackToSetups').click({ timeout: UI_TIMEOUT });
    await okBody(await back, 'the setups again');
    await expect(setupRow(page)).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('"Start N planlagte" on each property starts the setup\'s planned controls', async ({ page }) => {
    test.setTimeout(BUDGET.START);
    seeded();
    for (const propertyId of [p1, p2]) {
      const opened = waitForApiResponse(page, `GET compliance-module/planning of the setup on ${propertyId}`,
        r => isApi(r, 'GET', PLANNING_API) && new URL(r.url()).searchParams.get('rolloutId') === String(rolloutId)
          && new URL(r.url()).searchParams.get('propertyId') === String(propertyId), API_TIMEOUT);
      ignoreUnhandledRejections(opened);
      await leaveCurrentDocument(page);
      await page.goto(`${BASE_URL}${PLANNING_URL}?rolloutId=${rolloutId}&propertyId=${propertyId}`, { timeout: API_TIMEOUT });
      await okBody(await opened, `the setup's controls on ${propertyId}`);
      const startAll = page.locator('#compliancePlanningStartPlannedBtn');
      await expect(startAll).toContainText(TEXT.startPlanned(perProperty), { timeout: UI_TIMEOUT });
      await expect(page.locator('#compliancePlanningPlannedChip')).toHaveText('Alle planlagt', { timeout: UI_TIMEOUT });
      const after = await runPlanningAction(page, propertyId, async () => {
        await startAll.click({ timeout: UI_TIMEOUT });
      }, `starting the planned controls on ${propertyId}`);
      expect(after.controls.map(c => c.state), `every control runs on property ${propertyId}`)
        .toEqual(Array(perProperty).fill(STATE_RUNNING));
      await expect(startAll).toBeDisabled({ timeout: UI_TIMEOUT });
    }
    await captureState(page, '12-planning-setups-started');

    await openSetups(page);
    await expect(setupRow(page).locator('.planning-setup-running [data-state="running"]')).toHaveText(
      String(2 * perProperty), { timeout: UI_TIMEOUT });
    await expect(setupRow(page).locator('.planning-setup-running [data-state="paused"]')).toHaveCount(0,
      { timeout: UI_TIMEOUT });
  });

  test('Program: "Nulstil kørsel" of Miljøtilsyn is on while its setup exists, asks first, and Annuller keeps it', async ({
    page,
  }) => {
    seeded();
    await openProgram(page);
    const reset = page.locator(`#complianceControlList #complianceControlReset-${miljoetilsynSetId}`);
    await expect(reset).toBeEnabled({ timeout: UI_TIMEOUT });
    await reset.click({ timeout: UI_TIMEOUT });
    const confirm = page.locator('#complianceControlResetConfirm');
    await expect(confirm.locator('.confirm-title')).toHaveText(TEXT.resetTitle, { timeout: UI_TIMEOUT });
    await captureState(page, '13a-program-reset-confirm');
    await page.locator('#complianceControlResetCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(confirm).toBeHidden({ timeout: UI_TIMEOUT });

    // Annuller sent nothing: the setup is still listed.
    const setups = await openSetups(page);
    expect(setups.map((x: any) => x.rolloutId), 'the setup stays').toContain(rolloutId);
  });

  test('deleting the setup asks first, closes its running controls with their history and takes it off the list', async ({
    page,
  }) => {
    seeded();
    await openSetups(page);
    await page.locator(`#compliancePlanningSetupDelete-${rolloutId}`).click({ timeout: UI_TIMEOUT });
    const confirm = page.locator('#compliancePlanningSetupDeleteConfirm');
    await expect(confirm.locator('.confirm-title')).toHaveText(TEXT.deleteTitle, { timeout: UI_TIMEOUT });
    await captureState(page, '13-planning-setup-delete-confirm');

    const reset = waitForApiResponse(page, `POST compliance-module/rollouts/${rolloutId}/reset`,
      r => hasPath(r, 'POST', new RegExp(`^${escapeRegExp(ROLLOUTS_API)}/${rolloutId}/reset$`)), SLOW_API_TIMEOUT * 2);
    const reread = waitForSetups(page, 'after the delete');
    ignoreUnhandledRejections(reset, reread);
    await page.locator('#compliancePlanningSetupDeleteConfirmBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await reset, 'deleting the setup');
    const after = (await okBody(await reread, 'the setups after the delete')).model ?? [];
    expect(after.map((s: any) => s.rolloutId), 'the setup is gone').not.toContain(rolloutId);
    await expect(page.locator('#compliancePlanningSetupsNotice')).toHaveText(TEXT.deleted, { timeout: UI_TIMEOUT });
    await expect(setupRow(page)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureState(page, '14-planning-setup-deleted');

    // Decision E0-reset A: the running controls are closed, not deleted; their task and rounds stay.
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    for (const propertyId of [p1, p2]) {
      expect((await planningOf(page.request, token, propertyId)).controls.map(c => c.state),
        `every control on property ${propertyId} is closed and kept`).toEqual(Array(perProperty).fill(STATE_CLOSED));
    }

    // With no setup left, Program has nothing to reset.
    await openProgram(page);
    await expect(page.locator(`#complianceControlList #complianceControlReset-${miljoetilsynSetId}`)).toBeDisabled(
      { timeout: UI_TIMEOUT });
  });
});
