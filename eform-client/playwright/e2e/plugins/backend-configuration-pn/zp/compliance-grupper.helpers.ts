/**
 * Shared by the shard-zp specs of "Grupper" in Compliance (ny) (roadmap step R11). Every wait is bounded
 * (wait-helpers.ts) and every call the page makes is awaited through waitForApiResponse, so a call that never arrives
 * is named (plugin CLAUDE.md, "Playwright tests fail fast"). The expected texts are written out in Danish, the test
 * user's language, not imported from the app.
 */
import { APIRequestContext, expect, Locator, Page, Response } from '@playwright/test';
import { BASE_URL, callOk } from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse }
  from '../wait-helpers';
import { propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { MODULE_API, PLUGIN, isApi, okBody } from '../zn/compliance-module.helpers';
import { sdkLanguageIds } from './compliance-ejendomme.helpers';
import { WORKERS_API } from './compliance-medarbejdere.helpers';

export const GROUPS_API = `${MODULE_API}/worker-groups`;
export const ENSURE_API = `${GROUPS_API}/miljoeteam/ensure`;
export const STANDARD_PREVIEW_API = `${GROUPS_API}/standard/preview`;
export const STANDARD_API = `${GROUPS_API}/standard`;
export const GROUPS_PATH = `/plugins/${PLUGIN}/compliance-module/worker-groups`;
/** The old "Medarbejdergrupper" list (worker tags), which must show what Grupper changes. */
export const OLD_WORKER_TAGS_API = `/api/${PLUGIN}/worker-tags`;
const PROPERTIES_API = `/api/${PLUGIN}/properties`;

export const MILJOETEAM = 'Miljøteam';

/** The eight standard groups, in their order. */
export const STANDARD_NAMES = ['Teknik og vedligehold', 'Foder', 'Vask og hygiejne', 'Sundhed og medicin',
  'Levering og logistik', 'Gylle', 'Kontor', 'Mark'];

export const TEXT = {
  title: 'Grupper',
  locked: 'Låst',
  newGroup: 'Ny gruppe',
  nameInUse: 'Der findes allerede en gruppe med det navn.',
  notEmpty: 'Tag medarbejderne ud af gruppen først',
  noMembers: 'Ingen medarbejdere endnu. Tryk Tilføj i listen herunder.',
  exists: 'findes allerede',
};

// ---------------------------------------------------------------------------------------------------- API

/**
 * A property through the old create endpoint (SDK-backed); returns its id. The old endpoint refuses a second live
 * property with the same CHR and CVR, so each R11 spec passes its own 5-digit CHR (no CHR lookup), different from the
 * '54321' that compliance-medarbejdere*.spec.ts use later in the shard.
 */
export async function createGroupsPropertyViaApi(request: APIRequestContext, token: string, name: string,
  chr: string): Promise<number> {
  await callOk(request, 'POST', PROPERTIES_API, token, `creating property ${name}`, {
    data: {
      address: 'Testvej 11, 7200 Grindsted',
      chr,
      cvr: '12345611',
      isFarm: true,
      languagesIds: await sdkLanguageIds(request, token),
      mainMailAddress: 'grupper-r11@example.com',
      name,
      tailBiteEnabled: false,
      workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, name);
}

export async function groupsViaApi(request: APIRequestContext, token: string): Promise<any[]> {
  return (await callOk(request, 'GET', GROUPS_API, token, 'listing the worker groups')).model?.groups ?? [];
}

/** The old worker-tags list, as the old Medarbejdere page reads it. */
export async function oldWorkerTags(request: APIRequestContext, token: string): Promise<{ id: number; name: string }[]> {
  return (await callOk(request, 'GET', OLD_WORKER_TAGS_API, token, 'listing the old worker tags')).model ?? [];
}

/** A worker's group ids, read from R9's list. */
export async function workerTagIds(request: APIRequestContext, token: string, siteId: number): Promise<number[]> {
  const rows = (await callOk(request, 'GET', `${WORKERS_API}?tab=active`, token, 'listing the active workers')).model?.rows ?? [];
  const row = rows.find((r: any) => r.siteId === siteId);
  expect(row, `worker ${siteId} is active`).toBeDefined();
  return row.tags.map((t: any) => t.id);
}

// ---------------------------------------------------------------------------------------------------- UI

function isGroupsList(r: Response): boolean {
  return isApi(r, 'GET', GROUPS_API);
}

/** Arms the wait for the page's group list; returns the groups. Arm it before the action that sends it. */
export function waitForGroupsList(page: Page, what: string): Promise<any[]> {
  const list = waitForApiResponse(page, `GET compliance-module/worker-groups (${what})`, isGroupsList, API_TIMEOUT);
  ignoreUnhandledRejections(list);
  return list.then(async response => (await okBody(response, `the groups (${what})`)).model?.groups ?? []);
}

/** Opens "Grupper" by URL: the Miljøteam ensure, then the list and the active workers. Returns the groups. */
export async function openGroupsPage(page: Page): Promise<any[]> {
  await leaveCurrentDocument(page);
  // The ensure may create Miljøteam (an SDK tag).
  const ensure = waitForApiResponse(page, 'POST worker-groups/miljoeteam/ensure on Grupper',
    r => isApi(r, 'POST', ENSURE_API), SLOW_API_TIMEOUT);
  const workers = waitForApiResponse(page, 'GET compliance-module/workers on Grupper',
    r => isApi(r, 'GET', WORKERS_API), SLOW_API_TIMEOUT);
  const list = waitForApiResponse(page, 'GET compliance-module/worker-groups on Grupper', isGroupsList, SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(ensure, workers, list);
  await page.goto(`${BASE_URL}${GROUPS_PATH}`, { timeout: API_TIMEOUT });
  await okBody(await ensure, 'the Miljøteam ensure');
  const groups = (await okBody(await list, 'the groups')).model?.groups ?? [];
  await okBody(await workers, 'the active workers on Grupper');
  await expect(page.locator('#complianceWorkerGroupsTitle')).toHaveText(TEXT.title, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceWorkerGroupsList button[id^="complianceWorkerGroup-"]'),
    `the list shows ${groups.length} groups`).toHaveCount(groups.length, { timeout: UI_TIMEOUT });
  return groups;
}

export function groupButton(page: Page, tagId: number): Locator {
  return page.locator(`#complianceWorkerGroup-${tagId}`);
}

/** Selects a group in the list; the right side shows it. */
export async function selectGroup(page: Page, tagId: number): Promise<void> {
  await groupButton(page, tagId).click({ timeout: UI_TIMEOUT });
  await expect(groupButton(page, tagId)).toHaveAttribute('aria-pressed', 'true', { timeout: UI_TIMEOUT });
}

/**
 * Clicks `button` and waits for its call (SDK-backed) and the list reload after it; returns the call's body and the
 * reloaded groups. `ok` false expects a refusal (200 with success false) and no reload.
 */
export async function clickAndReload(page: Page, button: Locator, method: 'POST' | 'PUT' | 'DELETE',
  pathname: string | RegExp, what: string, ok = true): Promise<{ body: any; groups: any[] }> {
  const matches = (r: Response) => r.request().method() === method && (typeof pathname === 'string'
    ? new URL(r.url()).pathname === pathname
    : pathname.test(new URL(r.url()).pathname));
  const sent = waitForApiResponse(page, `${method} ${pathname} (${what})`, matches, SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(sent);
  const list = ok ? waitForGroupsList(page, `the reload after ${what}`) : Promise.resolve([]);
  await button.click({ timeout: UI_TIMEOUT });
  const response = await sent;
  if (!ok) {
    const body = await response.json();
    expect(body?.success, `${what} is refused`).toBe(false);
    return { body, groups: [] };
  }
  const body = await okBody(response, what);
  return { body, groups: await list };
}
