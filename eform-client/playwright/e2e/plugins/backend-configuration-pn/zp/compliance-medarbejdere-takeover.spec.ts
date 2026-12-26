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
import { ENSURE_API, GROUPS_API, createGroupsPropertyViaApi, workerTagIds } from './compliance-grupper.helpers';
import {
  DEFAULT_ROLE_KEY,
  WORKERS_API,
  createWorkerViaApi,
  openEditDialog,
  openResignDialog,
  openWorkersPage,
  submitAndReload,
  workerRoles,
  workerRows,
} from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R10 (phase 8c): the coverage pre-check and takeover of "Medarbejdere" in Compliance (ny), end to end
 * (shard zp). Ophør of the last member of a group with an open calendar task, and Redigér taking a group off its last
 * member, show "Vælg, hvem der overtager" in place of the form; "Overtag og …" gives the successor the group (and the
 * property access) first, then saves. The last Miljøteam member on a property may resign without a successor.
 *
 * Setup switches the module on and makes, through the API, two properties, two groups with a weekly calendar task each
 * on the first property, and four workers. The tests build on each other (the successor of the first is in the
 * second's "Har adgang" list), so they run serially. They also write takeover-ophoer, takeover-rediger and
 * takeover-miljoeteam into the zp screenshot folder (captureNewPage) for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, two properties, Miljøteam, two groups, two calendar tasks and four workers (SDK-backed, 60 s
  // each) and the roles: 13 min.
  SETUP: 780000,
  // Token and the switch: 2 min.
  TEARDOWN: 120000,
  // Sign-in, the page (four pickers, 60 s each), the refused save, the takeover save (SDK-backed moves and save,
  // 60 s each), the list refresh and two API reads: 8 min.
  TEST: 480000,
} as const;

const PROPERTY_A = 'R10 Overtag Bakkevej';
const PROPERTY_B = 'R10 Overtag Søvej';
const GROUP_OPHOER = 'R10 Foder';
const GROUP_REDIGER = 'R10 Vask';

let token = '';
let propertyA = 0;
let propertyB = 0;
let groupOphoer = 0;
let groupRediger = 0;
let miljoeteam = 0;
let successor = 0;
let leavingOphoer = 0;
let leavingRediger = 0;
let leavingMiljoeteam = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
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

async function createGroup(request: APIRequestContext, name: string): Promise<number> {
  const body = await callOk(request, 'POST', GROUPS_API, token, `creating the group ${name}`, {
    data: { name, description: '' },
    timeout: SLOW_API_TIMEOUT,
  });
  expect(body.model?.tagId, `the group ${name} is made`).toBeGreaterThan(0);
  return body.model.tagId;
}

function isResign(r: Response, siteId: number): boolean {
  return isApi(r, 'POST', `${WORKERS_API}/${siteId}/resign`);
}

function isUpdate(r: Response, siteId: number): boolean {
  return isApi(r, 'PUT', `${WORKERS_API}/${siteId}`);
}

/**
 * Clicks the dialog's save and waits for the coverage refusal (success false, no message, the gaps in the model); the
 * takeover step must then be shown in place of the form.
 */
async function saveAndExpectTakeover(page: Page, button: string, matches: (r: Response) => boolean,
  what: string): Promise<any> {
  const refused = waitForApiResponse(page, `${what} (answered with the gaps)`, matches, SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(refused);
  await page.locator(button).click({ timeout: UI_TIMEOUT });
  const body = await (await refused).json();
  expect(body.success, `${what} is not saved yet`).toBe(false);
  expect(body.message, 'no toast: the dialog shows the step').toBe('');
  await expect(page.locator('#complianceWorkerTakeover')).toBeVisible({ timeout: UI_TIMEOUT });
  await expect(page.locator('#toast-container .toast-error'), 'no error toast').toHaveCount(0, { timeout: UI_TIMEOUT });
  return body.model.coverage;
}

async function chooseSuccessor(page: Page, propertyId: number, tagId: number, group: 'Har adgang' | 'Andre'):
  Promise<void> {
  const select = page.locator(`#complianceWorkerTakeoverSelect-${propertyId}-${tagId}`);
  const label = group === 'Har adgang' ? `Har adgang til ${PROPERTY_A}` : 'Andre – får adgang';
  await expect(select.locator(`optgroup[label="${label}"] option[value]`).filter({ hasText: 'Tove Kirk' }),
    `the successor is under "${label}"`).toHaveCount(1, { timeout: UI_TIMEOUT });
  await select.selectOption({ label: 'Tove Kirk · Medarbejder' }, { timeout: UI_TIMEOUT });
}

test.describe('Medarbejdere takeover (Compliance (ny))', () => {
  test.describe.configure({ mode: 'serial', timeout: BUDGET.TEST });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    propertyA = await createGroupsPropertyViaApi(request, token, PROPERTY_A, '54331');
    propertyB = await createGroupsPropertyViaApi(request, token, PROPERTY_B, '54332');
    miljoeteam = (await callOk(request, 'POST', ENSURE_API, token, 'ensuring Miljøteam', {
      data: { repair: false },
      timeout: SLOW_API_TIMEOUT,
    })).model?.tagId;
    expect(miljoeteam, 'Miljøteam exists').toBeGreaterThan(0);
    groupOphoer = await createGroup(request, GROUP_OPHOER);
    groupRediger = await createGroup(request, GROUP_REDIGER);
    const eformId = await eformIdByLabel(request, token, 'Kvittering');
    await groupCalendarTask(request, propertyA, 'R10 Fodring', eformId, groupOphoer);
    await groupCalendarTask(request, propertyA, 'R10 Vask af stald', eformId, groupRediger);

    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    const base = { email: '', languageCode: 'da', roleId, hireDate: '2026-02-01', referencePeriodMonths: 12 as const };
    successor = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Tove', lastName: 'Kirk', employeeNo: '6101', phoneNumber: '66770011',
      propertyIds: [propertyB], tagIds: [],
    });
    leavingOphoer = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Ole', lastName: 'Bach', employeeNo: '6102', phoneNumber: '66770012',
      propertyIds: [propertyA], tagIds: [groupOphoer],
    });
    leavingRediger = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Rikke', lastName: 'Dam', employeeNo: '6103', phoneNumber: '66770013',
      propertyIds: [propertyA], tagIds: [groupRediger],
    });
    leavingMiljoeteam = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Mads', lastName: 'Vig', employeeNo: '6104', phoneNumber: '66770014',
      propertyIds: [propertyB], tagIds: [miljoeteam],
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

  test('Ophør of the last member of a group with a task asks who takes over, moves first, then resigns', async ({ page }) => {
    await openWorkersPage(page);
    await openResignDialog(page, leavingOphoer);

    const coverage = await saveAndExpectTakeover(page, '#complianceWorkerResignSaveBtn',
      r => isResign(r, leavingOphoer), 'Ophør of Ole Bach');
    expect(coverage.gaps.map((g: any) => [g.propertyId, g.tagId, g.kind]), 'one required gap')
      .toEqual([[propertyA, groupOphoer, 'required']]);
    await expect(page.locator('#complianceWorkerTakeoverTitle')).toHaveText('Vælg, hvem der overtager', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('.complianceWorkerTakeoverGap label'))
      .toHaveText(`${GROUP_OPHOER} på ${PROPERTY_A} · 1 åben opgave`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerTakeoverSkipBtn'), 'a required gap cannot be skipped').toHaveCount(0, {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceWorkerTakeoverSaveBtn')).toBeDisabled({ timeout: UI_TIMEOUT });
    await chooseSuccessor(page, propertyA, groupOphoer, 'Andre');
    await captureNewPage(page, 'takeover-ophoer');

    const { body, rows } = await submitAndReload(page, '#complianceWorkerTakeoverSaveBtn', 'POST',
      `${WORKERS_API}/${leavingOphoer}/resign`, 'active', 'Overtag og ophør');
    expect(body.success).toBe(true);
    expect(rows.map(r => r.siteId), 'Ole Bach left Aktive').not.toContain(leavingOphoer);
    const moved = rows.find(r => r.siteId === successor);
    expect(moved?.properties.map((p: any) => p.id), 'the successor got the property').toContain(propertyA);
    expect(await workerTagIds(page.request, token, successor), 'the successor got the group').toContain(groupOphoer);
  });

  test('Redigér taking a group off its last member asks who takes over, then saves', async ({ page }) => {
    await openWorkersPage(page);
    await openEditDialog(page, leavingRediger);
    await page.locator(`#complianceWorkerTag-${groupRediger}`).uncheck({ timeout: UI_TIMEOUT });

    await saveAndExpectTakeover(page, '#complianceWorkerSaveBtn', r => isUpdate(r, leavingRediger), 'Redigér of Rikke Dam');
    await expect(page.locator('.complianceWorkerTakeoverGap label'))
      .toHaveText(`${GROUP_REDIGER} på ${PROPERTY_A} · 1 åben opgave`, { timeout: UI_TIMEOUT });
    // The first test gave the successor access to the property.
    await chooseSuccessor(page, propertyA, groupRediger, 'Har adgang');
    await captureNewPage(page, 'takeover-rediger');

    const { body } = await submitAndReload(page, '#complianceWorkerTakeoverSaveBtn', 'PUT',
      `${WORKERS_API}/${leavingRediger}`, 'active', 'Overtag og gem');
    expect(body.success).toBe(true);
    expect(await workerTagIds(page.request, token, successor), 'the successor got the group').toContain(groupRediger);
    expect(await workerTagIds(page.request, token, leavingRediger), 'Rikke Dam left it').not.toContain(groupRediger);
  });

  test('the last Miljøteam member on a property may resign without a successor', async ({ page }) => {
    await openWorkersPage(page);
    await openResignDialog(page, leavingMiljoeteam);

    const coverage = await saveAndExpectTakeover(page, '#complianceWorkerResignSaveBtn',
      r => isResign(r, leavingMiljoeteam), 'Ophør of Mads Vig');
    expect(coverage.gaps.map((g: any) => [g.propertyId, g.kind]), 'one Miljøteam gap')
      .toEqual([[propertyB, 'miljoeteam']]);
    await expect(page.locator('#complianceWorkerTakeoverTitle')).toHaveText('En ejendom står uden Miljøteam', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceWorkerTakeoverMiljoeteamText')).toHaveText(
      'Mads Vig er den sidste fra Miljøteam på denne ejendom. Vælg, hvem der overtager Miljøteam, før ophøret gemmes.',
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerTakeoverSkipBtn')).toHaveText('Ophør uden at tildele', {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'takeover-miljoeteam');

    const { rows } = await submitAndReload(page, '#complianceWorkerTakeoverSkipBtn', 'POST',
      `${WORKERS_API}/${leavingMiljoeteam}/resign`, 'active', 'Ophør uden at tildele');
    expect(rows.map(r => r.siteId), 'Mads Vig left Aktive').not.toContain(leavingMiljoeteam);
    const resigned = await workerRows(page.request, token, 'resigned');
    expect(resigned.map(r => r.siteId), 'Mads Vig is in Ophørte').toContain(leavingMiljoeteam);
    expect(await workerTagIds(page.request, token, successor), 'nobody was given Miljøteam').not.toContain(miljoeteam);
  });
});
