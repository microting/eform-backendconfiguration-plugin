/**
 * Shared by the shard-zp specs of the new "Medarbejdere" view of Compliance (ny) (roadmap step R9). Every wait is
 * bounded (wait-helpers.ts) and every call the page makes is awaited through waitForApiResponse, so a call that never
 * arrives is named (plugin CLAUDE.md, "Playwright tests fail fast").
 *
 * The expected values are written out, not imported from the app: the specs run from the host checkout, and a value
 * read from the product would follow its changes. Labels are Danish, the test user's language.
 */
import { APIRequestContext, expect, Locator, Page, Response } from '@playwright/test';
import { BASE_URL, callOk } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
import { clickMenuItem, openRowActionMenu } from '../row-action-menu';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { MODULE_API, PLUGIN, isApi, okBody } from '../zn/compliance-module.helpers';
import { sdkLanguageIds } from './compliance-ejendomme.helpers';

export const WORKERS_API = `${MODULE_API}/workers`;
export const WORKER_ROLES_API = `${MODULE_API}/worker-roles`;
export const WORKERS_PATH = `/plugins/${PLUGIN}/compliance-module/workers`;
const PN_API = `/api/${PLUGIN}`;
const PROPERTIES_API = `${PN_API}/properties`;
const PROPERTIES_DICTIONARY_API = `${PN_API}/properties/dictionary`;
const WORKER_GROUPS_API = `${MODULE_API}/worker-groups`;
const WORKER_GROUPS_ENSURE_API = `${WORKER_GROUPS_API}/miljoeteam/ensure`;
const LANGUAGES_API = '/api/settings/languages';

/** The Danish texts the specs read (i18n/da.ts). */
export const TEXT = {
  title: 'Medarbejdere',
  create: 'Opret medarbejder',
  hireDateMissing: 'Ansættelsesdato mangler',
  ownRequest: 'Fratrådt efter eget ønske',
  seasonEnded: 'Sæsonansættelse slut',
  none: '—',
};

/** WorkerRole.Key of the role a new worker starts with ("Medarbejder"). */
export const DEFAULT_ROLE_KEY = 'employee';

/** WorkerResignReason: the stored numbers. */
export const REASON_OWN_REQUEST = 1;
export const REASON_SEASON_ENDED = 3;

export type WorkerTab = 'active' | 'resigned';

export interface WorkerRole {
  id: number;
  key: string;
  name: string;
  sortOrder: number;
  isLeader: boolean;
}

export interface WorkerSave {
  firstName: string;
  lastName: string;
  employeeNo: string;
  phoneNumber: string;
  email: string;
  languageCode: string;
  roleId: number | null;
  hireDate: string | null;
  referencePeriodMonths: 4 | 12 | null;
  propertyIds: number[];
  tagIds: number[];
}

// ---------------------------------------------------------------------------------------------------- API

export async function workerRoles(request: APIRequestContext, token: string): Promise<WorkerRole[]> {
  return (await callOk(request, 'GET', WORKER_ROLES_API, token, 'listing the worker roles')).model ?? [];
}

/** The rows of one tab, as the list call returns them. */
export async function workerRows(request: APIRequestContext, token: string, tab: WorkerTab): Promise<any[]> {
  return (await callOk(request, 'GET', `${WORKERS_API}?tab=${tab}`, token, `listing the ${tab} workers`)).model?.rows ?? [];
}

/** "Opret medarbejder" through the API (SDK-backed); returns the new site id. */
export async function createWorkerViaApi(request: APIRequestContext, token: string, model: WorkerSave): Promise<number> {
  const body = await callOk(request, 'POST', WORKERS_API, token, `creating worker ${model.firstName} ${model.lastName}`, {
    data: model,
    timeout: SLOW_API_TIMEOUT,
  });
  const siteId = body.model?.siteId;
  expect(siteId, 'the create answers the new site id').toBeGreaterThan(0);
  return siteId;
}

/** "Ophør" through the API (SDK-backed). */
export async function resignWorkerViaApi(request: APIRequestContext, token: string, siteId: number,
  resignedAt: string, reason: number | null): Promise<void> {
  await callOk(request, 'POST', `${WORKERS_API}/${siteId}/resign`, token, `resigning worker ${siteId}`, {
    data: { resignedAt, reason, reasonText: null },
    timeout: SLOW_API_TIMEOUT,
  });
}

/** A property through the old create endpoint (SDK-backed: folders, sites); returns its id. The CHR has 5 digits, so no
 * CHR lookup is made. CHR and CVR together must be unique among live properties: a second spec in the shard that
 * creates one passes its own CHR. */
export async function createPropertyViaApi(request: APIRequestContext, token: string, name: string,
  chr = '54321'): Promise<number> {
  await callOk(request, 'POST', PROPERTIES_API, token, `creating property ${name}`, {
    data: {
      address: 'Testvej 9, 7200 Grindsted',
      chr,
      cvr: '12345678',
      isFarm: true,
      languagesIds: await sdkLanguageIds(request, token),
      mainMailAddress: 'medarbejdere-r9@example.com',
      name,
      tailBiteEnabled: false,
      workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, name);
}

// ---------------------------------------------------------------------------------------------------- UI

function isWorkersList(r: Response, tab?: WorkerTab): boolean {
  return isApi(r, 'GET', WORKERS_API) && (!tab || (new URL(r.url()).searchParams.get('tab') ?? 'active') === tab);
}

/** Arms the wait for the page's list call of `tab`; returns its rows. Arm it before the action that sends it. */
export function waitForWorkersList(page: Page, tab: WorkerTab, what: string): Promise<any[]> {
  const list = waitForApiResponse(page, `GET compliance-module/workers?tab=${tab} (${what})`,
    r => isWorkersList(r, tab), API_TIMEOUT);
  ignoreUnhandledRejections(list);
  return list.then(async response => (await okBody(response, `the ${tab} workers (${what})`)).model?.rows ?? []);
}

/** Opens "Medarbejdere" by URL and waits for the list and the pickers; returns the rows of Aktive. */
export async function openWorkersPage(page: Page): Promise<any[]> {
  await leaveCurrentDocument(page);
  const list = waitForWorkersList(page, 'active', 'the page opens');
  const pickers = [
    ['GET compliance-module/worker-roles', WORKER_ROLES_API],
    ['GET properties/dictionary', PROPERTIES_DICTIONARY_API],
    ['GET settings/languages', LANGUAGES_API],
  ].map(([what, path]) => waitForApiResponse(page, `${what} on Medarbejdere`, r => isApi(r, 'GET', path), API_TIMEOUT));
  // The Gruppe picker reads Grupper's list (R11) after the Miljøteam ensure, which may create the SDK tag.
  pickers.push(
    waitForApiResponse(page, 'POST worker-groups/miljoeteam/ensure on Medarbejdere',
      r => isApi(r, 'POST', WORKER_GROUPS_ENSURE_API), SLOW_API_TIMEOUT),
    waitForApiResponse(page, 'GET compliance-module/worker-groups on Medarbejdere',
      r => isApi(r, 'GET', WORKER_GROUPS_API), SLOW_API_TIMEOUT),
  );
  ignoreUnhandledRejections(...pickers);
  await page.goto(`${BASE_URL}${WORKERS_PATH}`, { timeout: API_TIMEOUT });
  const rows = await list;
  for (const picker of pickers) {
    await okBody(await picker, 'a picker of Medarbejdere');
  }
  await expect(page.locator('#complianceWorkersTitle')).toHaveText(TEXT.title, { timeout: UI_TIMEOUT });
  await expectRowCount(page, rows.length);
  return rows;
}

/** The table shows exactly `count` rows (none: the empty-state row only). */
export async function expectRowCount(page: Page, count: number): Promise<void> {
  await expect(page.locator('#complianceWorkersTable tbody tr[data-site-id]'), `the table shows ${count} workers`)
    .toHaveCount(count, { timeout: UI_TIMEOUT });
}

export function workerRow(page: Page, siteId: number): Locator {
  return page.locator(`#complianceWorkersTable tbody tr[data-site-id="${siteId}"]`);
}

/** Switches the tab and waits for its list; returns its rows. */
export async function openTab(page: Page, tab: WorkerTab): Promise<any[]> {
  const list = waitForWorkersList(page, tab, `switching to ${tab}`);
  await page.locator(`#complianceWorkersTab-${tab}`).click({ timeout: UI_TIMEOUT });
  const rows = await list;
  await expect(page.locator(`#complianceWorkersTab-${tab}`)).toHaveClass(/tab--active/, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceWorkersTable')).toHaveAttribute('data-tab', tab, { timeout: UI_TIMEOUT });
  await expectRowCount(page, rows.length);
  return rows;
}

/** Opens a row's action menu item ("complianceWorkerEdit" / "complianceWorkerResign" / "complianceWorkerRehire"). */
export async function clickRowAction(page: Page, siteId: number, item: string): Promise<void> {
  const menuItem = await openRowActionMenu(page, workerRow(page, siteId), `worker ${siteId}`);
  await clickMenuItem(page, menuItem(item), item);
}

/** Opens "Opret medarbejder" and waits until the dialog has settled. */
export async function openCreateDialog(page: Page): Promise<void> {
  await page.locator('#complianceWorkersCreate').click({ timeout: UI_TIMEOUT });
  await dialogReady(page, page.locator('#complianceWorkerFirstName'));
  await expect(page.locator('#complianceWorkerDialogTitle')).toHaveText(TEXT.create, { timeout: UI_TIMEOUT });
}

/** Opens a row's Redigér and waits until the dialog has settled. */
export async function openEditDialog(page: Page, siteId: number): Promise<void> {
  await clickRowAction(page, siteId, 'complianceWorkerEdit');
  await dialogReady(page, page.locator('#complianceWorkerFirstName'));
}

/** Opens a row's Ophør and waits until the dialog has settled. */
export async function openResignDialog(page: Page, siteId: number): Promise<void> {
  await clickRowAction(page, siteId, 'complianceWorkerResign');
  await dialogReady(page, page.locator('#complianceWorkerResignDate'));
}

/**
 * Clicks a dialog's save button and waits for its call and the list refresh after it; returns the call's body and the
 * refreshed rows. The dialog must have closed.
 */
export async function submitAndReload(page: Page, button: string, method: 'POST' | 'PUT', pathname: string | RegExp,
  tab: WorkerTab, what: string): Promise<{ body: any; rows: any[] }> {
  const matches = (r: Response) => r.request().method() === method && (typeof pathname === 'string'
    ? new URL(r.url()).pathname === pathname
    : pathname.test(new URL(r.url()).pathname));
  // Create, update, resign and rehire save through the SDK.
  const sent = waitForApiResponse(page, `${method} ${pathname} (${what})`, matches, SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(sent);
  const list = waitForWorkersList(page, tab, `the list refresh after ${what}`);
  await page.locator(button).click({ timeout: UI_TIMEOUT });
  const body = await okBody(await sent, what);
  const rows = await list;
  await expect(page.locator('mat-dialog-container'), `no dialog is open after ${what}`).toHaveCount(0, {
    timeout: UI_TIMEOUT,
  });
  await expectRowCount(page, rows.length);
  return { body, rows };
}
