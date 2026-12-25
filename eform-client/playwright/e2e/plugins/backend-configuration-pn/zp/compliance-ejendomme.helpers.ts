/**
 * Shared by the shard-zp specs: the test base for the new Ejendomme pages of "Compliance (ny)" (roadmap step N8).
 * Every wait is bounded (wait-helpers.ts) and every call the page makes is awaited through waitForApiResponse, so a
 * call that never arrives is named (plugin CLAUDE.md, "Playwright tests fail fast").
 *
 * The expected values are written out, not imported from the app: the specs run from the host checkout, and a value
 * read from the product would follow its changes. Labels are Danish, the test user's language.
 */
import { APIRequestContext, expect, Locator, Page, Request, Response, test } from '@playwright/test';
import { BASE_URL, callOk } from '../archive-api-helpers';
import { exactText } from '../compliance-history-fixture';
import { dialogReady, fillInDialog } from '../dialog-helpers';
import { clickMenuItem, openRowActionMenu } from '../row-action-menu';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, isApi, okBody } from '../zn/compliance-module.helpers';

// ------------------------------------------------------------------------------------------- the new pages

/**
 * The routes of the new Ejendomme pages (spec 2026-12-25-compliance-ejendomme-design.md, R5-R7), under the module's
 * route. `1` stands for any property id.
 */
export const NEW_PAGE_PATHS = [
  `/plugins/${PLUGIN}/compliance-module/properties`,
  `/plugins/${PLUGIN}/compliance-module/properties/1`,
  `/plugins/${PLUGIN}/compliance-module/properties/setup`,
];

/** The read endpoints of the new pages (same spec, R5-R7). Each must give no data while the module is off. */
export const NEW_API_URLS = [
  `${MODULE_API}/properties`,
  `${MODULE_API}/properties/1/card`,
  `${MODULE_API}/properties/1/card/areas?closed=false`,
  `${MODULE_API}/properties/1/card/workers`,
  `${MODULE_API}/properties/1/card/controls`,
  `${MODULE_API}/area-matrix`,
  `${MODULE_API}/cvr-lookup/12345678`,
];

/** Elements only the module's pages render (module-tabs and the pages so far); none may show while it is off. */
const MODULE_PAGE_SELECTOR = 'app-compliance-module-tabs, #complianceModuleTabs, #complianceTemplatesWorkspace';

/**
 * Opens `path` while the module is off and checks that the user is kept out. Two outcomes are refusals, and which one
 * happens depends on whether the page has been built yet:
 *  - the route exists: complianceModuleGuard sends the user to the start page ("Mine eForms");
 *  - the route does not exist yet: the host's not-found page shows, with the URL kept.
 * Either way no module page renders. The check stays valid when R5-R7 add the routes.
 */
export async function expectRouteRefused(page: Page, path: string): Promise<void> {
  await leaveCurrentDocument(page);
  await page.goto(`${BASE_URL}${path}`, { timeout: API_TIMEOUT });
  const startPage = page.locator('#mainPageEFormsTableBody');
  const notFound = page.locator('#notFoundPage');
  await expect(startPage.or(notFound), `${path} ends on the start page or the not-found page`)
    .toBeVisible({ timeout: API_TIMEOUT });

  if (await notFound.isVisible()) {
    test.info().annotations.push({ type: 'route not built yet', description: `${path}: not-found page` });
    await expect(page, `${path} keeps its URL on the not-found page`).toHaveURL(`${BASE_URL}${path}`, {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#notFoundUrl')).toHaveText(path, { timeout: UI_TIMEOUT });
  } else {
    test.info().annotations.push({ type: 'route refused by the guard', description: path });
    await expect(page, `the guard sends ${path} to the start page`).toHaveURL(`${BASE_URL}/`, { timeout: UI_TIMEOUT });
  }
  await expect(page.locator(MODULE_PAGE_SELECTOR), `no module page renders for ${path}`).toHaveCount(0, {
    timeout: UI_TIMEOUT,
  });
}

/**
 * Calls `url` as an administrator while the module is off and checks that it gives no data. Two answers are refusals:
 *  - 404 from ComplianceModuleFilter, once the endpoint exists;
 *  - the host's SPA fallback (ApplicationBuilderExtensions.UseAngularMiddleware turns an unmatched route's 404 into
 *    200 index.html), while it does not exist yet.
 * An endpoint without the filter would answer JSON, and fails here.
 */
export async function expectNoDataWhileOff(request: APIRequestContext, token: string, url: string): Promise<void> {
  const res = await request.get(`${BASE_URL}${url}`, {
    headers: { Authorization: `Bearer ${token}` },
    timeout: API_TIMEOUT,
  });
  if (res.status() === 404) {
    return;
  }
  const contentType = res.headers()['content-type'] ?? '';
  const text = await res.text();
  expect(res.status(), `GET ${url} while off answers 404 or the SPA fallback: HTTP ${res.status()} ${text}`).toBe(200);
  expect(contentType, `GET ${url} while off: a 200 must be the SPA fallback, not data (${text.slice(0, 200)})`)
    .toContain('text/html');
  expect(text, `GET ${url} while off: the 200 is the Angular index page`).toContain('<app-root');
  test.info().annotations.push({ type: 'endpoint not built yet', description: `${url}: SPA fallback` });
}

// ------------------------------------------------------------------------------------------- screenshots

/** Where the shard's screenshots go; the PR workflow uploads the folder as the artifact compliance-ejendomme-screenshots. */
const SCREENSHOT_DIR = 'playwright-results/compliance-ejendomme';

/**
 * A full-page screenshot saved as `<name>.png`, for comparing a new page with its Skallen mockup in CI. It asserts
 * nothing: the page's own checks decide the test.
 */
export async function captureNewPage(page: Page, name: string): Promise<void> {
  await settleForScreenshot(page);
  await page.screenshot({ path: `${SCREENSHOT_DIR}/${name}.png`, fullPage: true, timeout: UI_TIMEOUT });
}

/** No pointer over the page, no tooltip and no toast: none of them is part of what a screenshot compares. */
async function settleForScreenshot(page: Page): Promise<void> {
  await page.mouse.move(0, 0);
  await expect(page.locator('.mat-mdc-tooltip'), 'no tooltip is open').toHaveCount(0, { timeout: UI_TIMEOUT });
  // ngx-toastr's default timeOut is 5 s.
  await expect(page.locator('#toast-container .ngx-toastr'), 'no toast is showing').toHaveCount(0, { timeout: UI_TIMEOUT });
}

// ------------------------------------------------------------------------------------------- Ejendomme (old page)

const PROPERTIES_API = `/api/${PLUGIN}/properties`;
const PROPERTIES_INDEX_API = `${PROPERTIES_API}/index`;
export const PROPERTIES_URL = `/plugins/${PLUGIN}/properties`;
/** The sidebar link of the old page (EformBackendConfigurationPlugin.GetNavigationMenu). */
export const PROPERTIES_MENU_ID = `${PLUGIN}-properties`;
export const PROPERTIES_MENU_LABEL = 'Ejendomme';

/** The languages a new property gets (the host's applicationLanguagesTranslated), by code, in that order. */
const PROPERTY_LANGUAGE_CODES = ['da', 'en-US', 'de-DE'];

/** What the dialogs are filled with. The CHR has 5 digits, so no CHR lookup is made (it starts at 6). */
export interface PropertyInput {
  cvr: string;
  mainMailAddress: string;
  name: string;
  chr: string;
  address: string;
}

/** The keys of the create request, written out (PropertyCreateModalComponent.onCreateProperty). */
export const CREATE_REQUEST_KEYS = [
  'address',
  'chr',
  'cvr',
  'isFarm',
  'languagesIds',
  'mainMailAddress',
  'name',
  'tailBiteEnabled',
  'workorderEnable',
];

/**
 * The keys of the update request, written out: the row as the list returned it (PropertiesModel), the form, and
 * languagesIds (PropertyEditModalComponent.onUpdateProperty).
 */
export const UPDATE_REQUEST_KEYS = [
  'address',
  'chr',
  'complianceStatus',
  'complianceStatusThirty',
  'cvr',
  'id',
  'industryCode',
  'isFarm',
  'isWorkersAssigned',
  'languages',
  'languagesIds',
  'mainMailAddress',
  'name',
  'tailBiteEnabled',
  'workorderEnable',
  'workorderEntityListId',
];

/** The SDK ids of PROPERTY_LANGUAGE_CODES, from the endpoint the create dialog reads them from. */
export async function sdkLanguageIds(request: APIRequestContext, token: string): Promise<number[]> {
  const body = await callOk(request, 'GET', '/api/settings/languages', token, 'reading the SDK languages');
  const languages: { id: number; languageCode: string }[] = body.model?.languages ?? [];
  return PROPERTY_LANGUAGE_CODES.map(code => {
    const language = languages.find(l => l.languageCode === code);
    expect(language, `the SDK has the language ${code}`).toBeDefined();
    return language!.id;
  });
}

function isPropertiesIndex(r: Response): boolean {
  return isApi(r, 'POST', PROPERTIES_INDEX_API);
}

/** Opens the old Ejendomme page by URL; returns the rows of its list call after the table shows them. */
export async function openPropertiesPage(page: Page): Promise<any[]> {
  await leaveCurrentDocument(page);
  const list = waitForApiResponse(page, 'POST properties/index on Ejendomme', isPropertiesIndex, API_TIMEOUT);
  ignoreUnhandledRejections(list);
  await page.goto(`${BASE_URL}${PROPERTIES_URL}`, { timeout: API_TIMEOUT });
  const rows: any[] = (await okBody(await list, 'the property list')).model?.entities ?? [];
  await expectRowNames(page, rows.map(r => r.name));
  await expect(page.locator('#propertyCreateBtn')).toBeVisible({ timeout: UI_TIMEOUT });
  return rows;
}

async function expectRowNames(page: Page, names: string[]): Promise<void> {
  await expect(page.locator('app-properties-table .propertyName'), 'the table shows the rows of the list call')
    .toHaveText(names, { timeout: UI_TIMEOUT });
}

/** The row of the table that shows property `name`. */
export function propertyRow(page: Page, name: string): Locator {
  return page.locator('app-properties-table .mat-mdc-row')
    .filter({ has: page.locator('.propertyName', { hasText: exactText(name) }) });
}

/**
 * The page area of the Ejendomme page (sub-header and table) as a screenshot clip. The sidebar is left out on purpose:
 * it gains "Compliance (ny)" when the module is on, and the page itself must not change.
 */
async function propertiesPageClip(page: Page): Promise<{ x: number; y: number; width: number; height: number }> {
  return page.locator('app-properties-container').evaluate(container => {
    // The sub-header card and the grid: app-properties-table itself is an inline element, whose box can be empty.
    const rects = Array.from(container.querySelectorAll(':scope > mat-card, mtx-grid'))
      .map(child => child.getBoundingClientRect())
      .filter(r => r.width > 0 && r.height > 0);
    const left = Math.floor(Math.min(...rects.map(r => r.left)));
    const top = Math.floor(Math.min(...rects.map(r => r.top)));
    const right = Math.ceil(Math.max(...rects.map(r => r.right)));
    const bottom = Math.ceil(Math.max(...rects.map(r => r.bottom)));
    return { x: left, y: top, width: right - left, height: bottom - top };
  }, undefined, { timeout: UI_TIMEOUT });
}

/**
 * Compares the Ejendomme page area with its committed baseline. The property id is masked: the off and the on run
 * each create a property, so it differs between them.
 */
export async function expectPropertiesPageScreenshot(page: Page, name: string): Promise<void> {
  await settleForScreenshot(page);
  await expect(page, `the Ejendomme page matches ${name}`).toHaveScreenshot(name, {
    clip: await propertiesPageClip(page),
    mask: [page.locator('app-properties-table .propertyId')],
    timeout: UI_TIMEOUT,
  });
}

/** Compares the open dialog with its committed baseline; the property id is masked as on the page. */
export async function expectDialogScreenshot(page: Page, name: string): Promise<void> {
  await settleForScreenshot(page);
  const dialog = page.locator('mat-dialog-container');
  await expect(dialog, `the dialog matches ${name}`).toHaveScreenshot(name, {
    // The delete dialog's first line is "ID <id>"; the other dialogs have no such line.
    mask: [dialog.locator('[mat-dialog-content] > div').nth(0).locator('strong')],
    timeout: UI_TIMEOUT,
  });
}

/** Opens "New property" and waits until it has settled with an empty form. */
export async function openCreateDialog(page: Page): Promise<void> {
  await page.locator('#propertyCreateBtn').click({ timeout: UI_TIMEOUT });
  await dialogReady(page, page.locator('#createCVRNumber'));
  for (const field of ['#createCVRNumber', '#createMainMailAddress', '#createPropertyName', '#createCHRNumber',
    '#createPropertyAddress']) {
    await expect(page.locator(field), `${field} starts empty`).toHaveValue('', { timeout: UI_TIMEOUT });
  }
}

export async function fillCreateDialog(page: Page, input: PropertyInput): Promise<void> {
  await fillInDialog(page, page.locator('#createCVRNumber'), input.cvr);
  await fillInDialog(page, page.locator('#createMainMailAddress'), input.mainMailAddress);
  await fillInDialog(page, page.locator('#createPropertyName'), input.name);
  await fillInDialog(page, page.locator('#createCHRNumber'), input.chr);
  await fillInDialog(page, page.locator('#createPropertyAddress'), input.address);
  await expect(page.locator('#propertyCreateSaveBtn'), 'Save is enabled once CVR and name are filled')
    .toBeEnabled({ timeout: UI_TIMEOUT });
}

/**
 * Clicks a dialog's Save / Delete and waits for its call and the list refresh after it. Returns the request the page
 * sent and the rows the refreshed list returned.
 */
export async function submitDialog(
  page: Page,
  button: string,
  method: 'POST' | 'PUT' | 'DELETE',
  what: string
): Promise<{ request: Request; rows: any[] }> {
  // Create and delete provision through the SDK (folders, sites).
  const sent = waitForApiResponse(page, `${method} properties (${what})`,
    r => isApi(r, method, PROPERTIES_API), SLOW_API_TIMEOUT);
  const list = waitForApiResponse(page, `POST properties/index (list refresh after ${what})`,
    isPropertiesIndex, SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(sent, list);
  await page.locator(button).click({ timeout: UI_TIMEOUT });
  const response = await sent;
  await okBody(response, what);
  const rows: any[] = (await okBody(await list, `the property list after ${what}`)).model?.entities ?? [];
  await expect(page.locator('mat-dialog-container'), `the dialog closes after ${what}`).toHaveCount(0, {
    timeout: UI_TIMEOUT,
  });
  await expectRowNames(page, rows.map(r => r.name));
  return { request: response.request(), rows };
}

/** Opens a row's action menu item ("editPropertyBtn" / "deletePropertyBtn") for property `name`. */
export async function openRowDialog(page: Page, name: string, item: 'editPropertyBtn' | 'deletePropertyBtn',
  firstField: string): Promise<void> {
  const menuItem = await openRowActionMenu(page, propertyRow(page, name), `property ${name}`);
  await clickMenuItem(page, menuItem(item), item);
  await dialogReady(page, page.locator(firstField));
}
