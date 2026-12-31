/**
 * The run of a control (E2): "Start" on the control's row in Kontroller opens `program/run/:setId`, step 1
 * "Vælg ejendomme" and step 2 "Planlæg", then "Gem i Planlægning" saves the rollout with a plan per task, runs it
 * and opens Planlægning.
 */
import { Page, Response, expect } from '@playwright/test';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, isApi, okBody } from './compliance-module.helpers';
import { PLANNING_URL, PROGRAM_URL, ROLLOUTS_API, escapeRegExp, hasPath } from './compliance-control-sets.helpers';

export const COMPLIANCE_PROPERTIES_API = `${MODULE_API}/properties`;
export const ROLLOUT_PLAN_API = `${ROLLOUTS_API}/plan`;

export const RUN_TEXT = {
  step1: '1 Vælg ejendomme',
  step2: '2 Planlæg',
  noProperty: 'Vælg mindst én ejendom.',
  missingBoth: 'Sæt startdato og medarbejdergruppe på alle opgaver.',
  // A task whose group has no worker on 1 of the 2 chosen properties (the plan's "Har ikke adgang" line under the group).
  taskNoAccessOneOfTwo: 'Har ikke adgang til 1 af 2 ejendomme – tildeles dér i Planlægning',
  rerun: 'Kørslen er kørt før.',
};

export interface RunPageOpen {
  /** The set's rollout the page opened for a rerun, or null for the first run. */
  rollout: any | null;
}

/**
 * Clicks "Start" on the control's row in Program's Kontroller list and waits for the run page's reads: the properties, the
 * rollouts and, for a set that has one (`rerun`), its newest rollout.
 */
export async function openRunPage(page: Page, setId: number, rerun: boolean): Promise<RunPageOpen> {
  const properties = waitForApiResponse(page, 'GET compliance-module/properties on the run page',
    r => isApi(r, 'GET', COMPLIANCE_PROPERTIES_API), API_TIMEOUT);
  const rollouts = waitForApiResponse(page, 'GET compliance-module/rollouts on the run page',
    r => isApi(r, 'GET', ROLLOUTS_API), API_TIMEOUT);
  const rollout = rerun
    ? waitForApiResponse(page, 'GET compliance-module/rollouts/{id} for the set\'s rollout',
      r => hasPath(r, 'GET', new RegExp(`^${escapeRegExp(ROLLOUTS_API)}/\\d+$`)), API_TIMEOUT)
    : null;
  ignoreUnhandledRejections(properties, rollouts, ...(rollout ? [rollout] : []));
  await expect(page.locator(`#complianceControlStart-${setId}`)).toBeEnabled({ timeout: UI_TIMEOUT });
  await page.locator(`#complianceControlStart-${setId}`).click({ timeout: UI_TIMEOUT });
  await expect(page).toHaveURL(new RegExp(`${escapeRegExp(PROGRAM_URL)}/run/${setId}$`), { timeout: UI_TIMEOUT });
  await okBody(await properties, 'the properties');
  await okBody(await rollouts, 'the rollouts');
  const opened = rollout ? (await okBody(await rollout, 'the set\'s rollout')).model : null;
  await expect(page.locator('#complianceRunStep1')).toHaveText(RUN_TEXT.step1, { timeout: UI_TIMEOUT });
  return { rollout: opened };
}

/** Step 1's box of a property. */
export function runPropertyCheck(page: Page, propertyId: number) {
  return page.locator(`#complianceRunPropertiesTable #complianceRunProperty-${propertyId}`);
}

/** "Næste: Planlæg": waits for POST rollouts/plan and returns what it sent and answered. */
export async function nextToPlan(page: Page): Promise<{ sent: any; plan: any }> {
  const plan = waitForApiResponse(page, 'POST compliance-module/rollouts/plan', r => isApi(r, 'POST', ROLLOUT_PLAN_API),
    API_TIMEOUT);
  ignoreUnhandledRejections(plan);
  await page.locator('#complianceRunNextBtn').click({ timeout: UI_TIMEOUT });
  const answer = await plan;
  const body = await okBody(answer, 'the plan');
  await expect(page.locator('#complianceRunStep2')).toHaveAttribute('aria-current', 'step', { timeout: UI_TIMEOUT });
  return { sent: answer.request().postDataJSON(), plan: body.model };
}

/**
 * Step 2's bulk rows: "Startdato på alle" + "Sæt på alle", then "Medarbejdergruppe på alle" + "Sæt på alle" fill every
 * task. `groupLabel` is the task option's whole text, "<group> (n af M)"; the bulk list shows the group's name alone.
 */
export async function planAllTasks(page: Page, date: string, groupLabel: string): Promise<void> {
  const bulkDate = page.locator('#complianceRunBulkRow #complianceRunBulkDate');
  await bulkDate.fill(date, { timeout: UI_TIMEOUT });
  await expect(bulkDate).toHaveValue(date, { timeout: UI_TIMEOUT });
  await page.locator('#complianceRunSetDateAllBtn').click({ timeout: UI_TIMEOUT });
  await page.locator('#complianceRunBulkRow #complianceRunBulkGroup')
    .selectOption({ label: groupLabel.replace(/ \(\d+ af \d+\)$/, '') }, { timeout: UI_TIMEOUT });
  await page.locator('#complianceRunSetGroupAllBtn').click({ timeout: UI_TIMEOUT });
  await expectAllTaskDates(page, date);
}

/** Every task of step 2 has the start date. */
export async function expectAllTaskDates(page: Page, date: string): Promise<void> {
  const dates = page.locator('#complianceRunTasksTable .complianceRunTaskDate');
  const count = await dates.count();
  expect(count, 'step 2 lists tasks').toBeGreaterThan(0);
  for (let i = 0; i < count; i++) {
    await expect(dates.nth(i), `task ${i}'s start date`).toHaveValue(date, { timeout: UI_TIMEOUT });
  }
}

export interface SavedRun {
  /** The rollout as the page sent it (POST or PUT). */
  sent: any;
  rolloutId: number;
  /** The property requests' answers, in the order of `propertyIds`. */
  results: any[];
}

/**
 * "Gem i Planlægning": the rollout is created (`rolloutId` 0) or updated, a run starts, each property is run, and with
 * nothing failed the page opens Planlægning.
 */
export async function saveInPlanning(page: Page, rolloutId: number, propertyIds: number[]): Promise<SavedRun> {
  const save = rolloutId
    ? waitForApiResponse(page, `PUT compliance-module/rollouts/${rolloutId}`,
      r => isApi(r, 'PUT', `${ROLLOUTS_API}/${rolloutId}`), SLOW_API_TIMEOUT)
    : waitForApiResponse(page, 'POST compliance-module/rollouts', r => isApi(r, 'POST', ROLLOUTS_API), SLOW_API_TIMEOUT);
  const run = waitForApiResponse(page, 'POST compliance-module/rollouts/{id}/runs',
    r => hasPath(r, 'POST', new RegExp(`^${escapeRegExp(ROLLOUTS_API)}/\\d+/runs$`)), SLOW_API_TIMEOUT);
  const properties: Promise<Response>[] = propertyIds.map(id => waitForApiResponse(page,
    `POST rollouts/{id}/runs/{runId}/properties/${id}`,
    r => hasPath(r, 'POST', new RegExp(`^${escapeRegExp(ROLLOUTS_API)}/\\d+/runs/\\d+/properties/${id}$`)),
    SLOW_API_TIMEOUT * 2));
  ignoreUnhandledRejections(save, run, ...properties);
  await page.locator('#complianceRunSaveBtn').click({ timeout: UI_TIMEOUT });
  const saved = await save;
  const savedBody = await okBody(saved, 'saving the rollout');
  const id = rolloutId || savedBody.model;
  expect(id, 'the rollout id').toBeGreaterThan(0);
  const started = (await okBody(await run, 'starting the run')).model;
  expect([...started.propertyIds].sort(), 'the run covers the chosen properties').toEqual([...propertyIds].sort());
  const results = [];
  for (const [i, answer] of (await Promise.all(properties)).entries()) {
    results.push((await okBody(answer, `running property ${propertyIds[i]}`)).model);
  }
  await expect(page, 'a run without failures opens Planlægning').toHaveURL(new RegExp(escapeRegExp(PLANNING_URL)),
    { timeout: UI_TIMEOUT });
  return { sent: saved.request().postDataJSON(), rolloutId: id, results };
}
