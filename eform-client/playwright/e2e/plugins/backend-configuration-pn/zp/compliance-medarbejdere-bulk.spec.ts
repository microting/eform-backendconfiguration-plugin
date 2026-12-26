import { test, expect, APIRequestContext, Page, Response } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import {
  CALENDAR_BOARDS_API,
  CALENDAR_TASKS_API,
  REPEAT_WEEK,
  eformIdByLabel,
  today,
} from '../zn/compliance-control-sets.helpers';
import { isApi, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { GROUPS_API, createGroupsPropertyViaApi, workerTagIds } from './compliance-grupper.helpers';
import {
  DEFAULT_ROLE_KEY,
  WORKERS_API,
  createWorkerViaApi,
  openWorkersPage,
  submitAndReload,
  workerRoles,
  workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R13 (phase 8f): bulk "Tildel ejendom", "Tildel gruppe" and "Tildel sprog" on "Medarbejdere" in
 * Compliance (ny), end to end (shard zp). Workers are chosen with the row boxes; the bar opens one dialog per kind.
 * "Tildel gruppe · Erstat" taking a group with an open calendar task off its last member shows R10's "Vælg, hvem der
 * overtager" in place of the form, and "Overtag og gem" moves first, then saves.
 *
 * Setup switches the module on and makes, through the API, two properties, two groups (one with a weekly calendar task
 * on the first property) and three workers. The tests build on each other, so they run serially. They write bulk-bar,
 * bulk-ejendom, bulk-gruppe, bulk-takeover and bulk-sprog into the zp screenshot folder for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, two properties, two groups, one calendar task and three workers (SDK-backed, 60 s each) and
  // the roles: 11 min.
  SETUP: 660000,
  // Token and the switch: 2 min.
  TEARDOWN: 120000,
  // Sign-in, the page (five pickers, 60 s each), the refused call, the saving call (SDK-backed moves and saves for two
  // workers, 60 s each), the list refresh and two API reads: 10 min.
  TEST: 600000,
} as const;

const PROPERTY_A = 'R13 Tildel Bakkevej';
const PROPERTY_B = 'R13 Tildel Søvej';
const GROUP_TASK = 'R13 Foder';
const GROUP_OTHER = 'R13 Gylle';

let token = '';
let propertyA = 0;
let propertyB = 0;
let groupTask = 0;
let groupOther = 0;
let last = 0;
let second = 0;
let successor = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

async function createGroup(request: APIRequestContext, name: string): Promise<number> {
  const body = await callOk(request, 'POST', GROUPS_API, token, `creating the group ${name}`, {
    data: { name, description: '' },
    timeout: SLOW_API_TIMEOUT,
  });
  expect(body.model?.tagId, `the group ${name} is made`).toBeGreaterThan(0);
  return body.model.tagId;
}

/** A weekly calendar task from today on the property's first calendar, assigned to a group only. */
async function groupCalendarTask(request: APIRequestContext, propertyId: number, title: string, eformId: number,
  tagId: number): Promise<void> {
  const boards = (await callOk(request, 'GET', `${CALENDAR_BOARDS_API}/${propertyId}`, token,
    `reading the calendars of ${propertyId}`)).model ?? [];
  expect(boards.length, `property ${propertyId} has a calendar`).toBeGreaterThan(0);
  await callOk(request, 'POST', CALENDAR_TASKS_API, token, `creating the group task ${title}`, {
    data: {
      propertyId, translates: [{ name: title, description: '', languageId: 1 }], eformId, startDate: today(),
      repeatType: REPEAT_WEEK, repeatEvery: 1, status: 1, sites: [], workerTagIds: [tagId], tagIds: [],
      complianceEnabled: false, startHour: 9, duration: 1, boardId: boards[0].id, color: boards[0].color,
      descriptionHtml: '',
    },
    timeout: SLOW_API_TIMEOUT,
  });
}

/** Ticks the rows' boxes; the bar then says "‹n› valgt". */
async function choose(page: Page, ...siteIds: number[]): Promise<void> {
  for (const siteId of siteIds) {
    await workerRow(page, siteId).locator('.complianceWorkerSelect').check({ timeout: UI_TIMEOUT });
  }
  await expect(page.locator('#complianceWorkersBulkText')).toHaveText(`${siteIds.length} valgt`, { timeout: UI_TIMEOUT });
}

async function openBulk(page: Page, button: string, title: string): Promise<void> {
  await page.locator(button).click({ timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceWorkerBulkTitle')).toHaveText(title, { timeout: UI_TIMEOUT });
}

function isBulk(r: Response, kind: string): boolean {
  return isApi(r, 'POST', `${WORKERS_API}/bulk/${kind}`);
}

function rowOf(rows: any[], siteId: number): any {
  const row = rows.find(r => r.siteId === siteId);
  expect(row, `worker ${siteId} is listed`).toBeTruthy();
  return row;
}

test.describe('Medarbejdere bulk Tildel (Compliance (ny))', () => {
  test.describe.configure({ mode: 'serial', timeout: BUDGET.TEST });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    propertyA = await createGroupsPropertyViaApi(request, token, PROPERTY_A, '54341');
    propertyB = await createGroupsPropertyViaApi(request, token, PROPERTY_B, '54342');
    groupTask = await createGroup(request, GROUP_TASK);
    groupOther = await createGroup(request, GROUP_OTHER);
    const eformId = await eformIdByLabel(request, token, 'Kvittering');
    await groupCalendarTask(request, propertyA, 'R13 Fodring', eformId, groupTask);

    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    const base = { email: '', languageCode: 'da', roleId, hireDate: '2026-02-01', referencePeriodMonths: 12 as const };
    last = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Bent', lastName: 'Holm', employeeNo: '7101', phoneNumber: '66780011',
      propertyIds: [propertyA], tagIds: [groupTask],
    });
    second = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Lise', lastName: 'Krog', employeeNo: '7102', phoneNumber: '66780012',
      propertyIds: [propertyB], tagIds: [],
    });
    successor = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Tine', lastName: 'Lund', employeeNo: '7103', phoneNumber: '66780013',
      propertyIds: [propertyB], tagIds: [],
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // Leave the module as the setup found it for the shard: on.
    await setComplianceModule(request, await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD), true);
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('Tildel ejendom · Tilføj adgang gives every chosen worker the property', async ({ page }) => {
    await openWorkersPage(page);
    await expect(page.locator('#complianceWorkersBulkText'))
      .toHaveText('Vælg medarbejdere for at tildele ejendom, gruppe eller sprog', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkersBulkProperties')).toBeDisabled({ timeout: UI_TIMEOUT });
    await choose(page, second, successor);
    await captureNewPage(page, 'bulk-bar');

    await openBulk(page, '#complianceWorkersBulkProperties', 'Tildel ejendom til 2 medarbejdere');
    await expect(page.locator('#complianceWorkerBulkMode-add')).toBeChecked({ timeout: UI_TIMEOUT });
    await page.locator(`#complianceWorkerBulkOption-${propertyA}`).check({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'bulk-ejendom');

    const { body, rows } = await submitAndReload(page, '#complianceWorkerBulkSaveBtn', 'POST',
      `${WORKERS_API}/bulk/properties`, 'active', 'Tildel ejendom');
    expect(body.model.results.map((r: any) => [r.siteId, r.success]), 'both changed')
      .toEqual([[second, true], [successor, true]].sort((a, b) => (a[0] as number) - (b[0] as number)));
    for (const siteId of [second, successor]) {
      expect(rowOf(rows, siteId).properties.map((p: any) => p.id), `worker ${siteId} has both properties`)
        .toEqual(expect.arrayContaining([propertyA, propertyB]));
    }
    await expect(page.locator('#complianceWorkersMessage'))
      .toHaveText(`2 medarbejdere har fået adgang til ${PROPERTY_A}.`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkersBulkText'), 'the choice is cleared')
      .toHaveText('Vælg medarbejdere for at tildele ejendom, gruppe eller sprog', { timeout: UI_TIMEOUT });
  });

  test('Tildel gruppe · Erstat taking a group with a task off its last member asks who takes over', async ({ page }) => {
    await openWorkersPage(page);
    await choose(page, last);
    await openBulk(page, '#complianceWorkersBulkGroups', 'Tildel grupper til 1 medarbejdere');
    await page.locator('#complianceWorkerBulkMode-replace').check({ timeout: UI_TIMEOUT });
    await page.locator(`#complianceWorkerBulkOption-${groupOther}`).check({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerBulkModes'), 'no "(hold bevares)"').not.toContainText('hold bevares', {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'bulk-gruppe');

    const refused = waitForApiResponse(page, 'POST workers/bulk/groups (answered with the gaps)',
      r => isBulk(r, 'groups'), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(refused);
    await page.locator('#complianceWorkerBulkSaveBtn').click({ timeout: UI_TIMEOUT });
    const asked = await (await refused).json();
    expect(asked.success, 'not saved yet').toBe(false);
    expect(asked.message, 'no toast: the dialog shows the step').toBe('');
    expect(asked.model.coverage.gaps.map((g: any) => [g.propertyId, g.tagId, g.kind]), 'one required gap')
      .toEqual([[propertyA, groupTask, 'required']]);
    await expect(page.locator('#complianceWorkerTakeoverTitle')).toHaveText('Vælg, hvem der overtager', {
      timeout: UI_TIMEOUT,
    });
    // The first test gave the successor access to the property.
    const select = page.locator(`#complianceWorkerTakeoverSelect-${propertyA}-${groupTask}`);
    await expect(select.locator(`optgroup[label="Har adgang til ${PROPERTY_A}"] option[value]`)
      .filter({ hasText: 'Tine Lund' }), 'the successor is under "Har adgang"').toHaveCount(1, { timeout: UI_TIMEOUT });
    await select.selectOption({ label: 'Tine Lund · Medarbejder' }, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'bulk-takeover');

    const { body } = await submitAndReload(page, '#complianceWorkerTakeoverSaveBtn', 'POST',
      `${WORKERS_API}/bulk/groups`, 'active', 'Overtag og gem');
    expect(body.model.results.map((r: any) => [r.siteId, r.success])).toEqual([[last, true]]);
    expect(await workerTagIds(page.request, token, last), 'Bent Holm is only in the chosen group')
      .toEqual([groupOther]);
    expect(await workerTagIds(page.request, token, successor), 'the successor took the group over')
      .toContain(groupTask);
    await expect(page.locator('#complianceWorkersMessage'))
      .toHaveText(`1 medarbejdere er nu kun i ${GROUP_OTHER}.`, { timeout: UI_TIMEOUT });
  });

  test('Tildel sprog sets the language of every chosen worker', async ({ page }) => {
    await openWorkersPage(page);
    await choose(page, last, second);
    await openBulk(page, '#complianceWorkersBulkLanguage', 'Tildel sprog til 2 medarbejdere');
    const select = page.locator('#complianceWorkerBulkLanguageSelect');
    const options = await select.locator('option').evaluateAll(
      (nodes: HTMLOptionElement[]) => nodes.map(o => o.textContent?.trim() ?? ''));
    const other = options.find(o => !o.endsWith('(da)'));
    expect(other, 'an active language other than Danish').toBeTruthy();
    await select.selectOption({ label: other! }, { timeout: UI_TIMEOUT });
    const code = /\(([^)]+)\)$/.exec(other!)![1];
    await captureNewPage(page, 'bulk-sprog');

    const { rows } = await submitAndReload(page, '#complianceWorkerBulkSaveBtn', 'POST',
      `${WORKERS_API}/bulk/language`, 'active', 'Tildel sprog');
    expect(rowOf(rows, last).languageCode, 'Bent Holm').toBe(code);
    expect(rowOf(rows, second).languageCode, 'Lise Krog').toBe(code);
    await expect(page.locator('#complianceWorkersMessage')).toContainText('2 medarbejdere har nu sproget', {
      timeout: UI_TIMEOUT,
    });
  });
});
