/**
 * Shared by the shard-zn specs of part 3 of the Compliance module: control sets ("Program"), their rollout to
 * properties, the "Planlægning" tab with its places and own points, and the seeded property the switched-off spec
 * reads. Every wait is bounded (wait-helpers.ts) and every call the page makes is awaited through waitForApiResponse,
 * so a call that never arrives is named (plugin CLAUDE.md, "Playwright tests fail fast").
 *
 * As in compliance-module.helpers.ts, the expected values are written out, not imported from the app, and the labels
 * are Danish, the test user's language.
 */
import { APIRequestContext, expect, Locator, Page, Response, test } from '@playwright/test';
import { BASE_URL, call, callOk } from '../archive-api-helpers';
import { BackendConfigurationPropertiesPage, PropertyCreateUpdate } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { fillInDialog } from '../dialog-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  settleTransitions,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, MY_EFORMS_API, STATUS_API, TEMPLATES_API, isApi, okBody } from './compliance-module.helpers';

const PN_API = '/api/backend-configuration-pn';

export const SETS_API = `${MODULE_API}/sets`;
export const ROLLOUTS_API = `${MODULE_API}/rollouts`;
export const GROUP_CHECK_API = `${ROLLOUTS_API}/group-check`;
export const PLANNING_API = `${MODULE_API}/planning`;
export const PLANNING_ACTIONS_API = `${PLANNING_API}/actions`;
export const CONTROLS_API = `${MODULE_API}/controls`;
export const PROPERTIES_DICTIONARY_API = `${PN_API}/properties/dictionary`;
export const WORKER_TAGS_API = `${PN_API}/worker-tags`;
export const CALENDAR_WEEK_API = `${PN_API}/calendar/tasks/week`;
export const CALENDAR_TASKS_API = `${PN_API}/calendar/tasks`;
export const TASKS_INDEX_API = `${PN_API}/calendar/tasks/index`;
export const CALENDAR_BOARDS_API = `${PN_API}/calendar/boards`;

export function propertyLocationsApi(propertyId: number): string {
  return `${MODULE_API}/properties/${propertyId}/locations`;
}

const MODULE_URL = '/plugins/backend-configuration-pn/compliance-module';
export const PROGRAM_URL = `${MODULE_URL}/program`;
export const PLANNING_URL = `${MODULE_URL}/planning`;
export const CALENDAR_URL = '/plugins/backend-configuration-pn/calendar';
export const TASK_LIST_URL = '/plugins/backend-configuration-pn/task-list';

/** Microting's locked set (Resources/ComplianceSets/miljoetilsyn.json); a copy is named "<name> (kopi)". */
export const MILJOETILSYN = 'Miljøtilsyn';
export const MILJOETILSYN_COPY = 'Miljøtilsyn (kopi)';

/** Microting.EformBackendConfigurationBase ControlAppliesTo / ControlChange; CompliancePlanningModels.cs states. */
export const APPLIES_TO_PROPERTY = 0;
export const APPLIES_TO_EACH_OUTDOOR = 3;
export const CHANGE_NEW = 1;
export const CHANGE_UNCHANGED = 3;
export const STATE_NOT_STARTED = 1;
export const STATE_RUNNING = 2;
export const STATE_PAUSED = 3;
export const STATE_CLOSED = 4;
/** RepeatType (Infrastructure/Enums/RepeatType.cs): Week 2, Month 3. PropertyLocationKind Outdoor 3. */
export const REPEAT_WEEK = 2;
export const REPEAT_MONTH = 3;
export const LOCATION_OUTDOOR = 3;

/** The Danish UI texts the part 3 specs read (i18n/da.ts). */
export const TEXT = {
  program: 'Program',
  planning: 'Planlægning',
  lockedSet: 'Microting-sæt, kan ikke redigeres',
  theProperty: 'Ejendommen',
  eachOutdoor: 'Hver udendørs',
  everyMonth: 'Hver måned',
  noMembers: 'Gruppen har ingen medarbejdere på ejendommen',
  rolloutDone: 'Udrulningen er færdig',
  notStarted: 'Ikke startet',
  running: 'Kører',
  paused: 'Sat på pause',
  closed: 'Lukket',
  closeTitle: 'Luk kontrollerne?',
  closeOne: '1 kontrol lukkes. Medarbejderne får ikke flere runder. Du kan oprette den igen med Opret igen.',
  stable: 'Stald',
  yesNo: 'Ja/Nej',
  draft: 'Kladde',
  savedAsDraft: 'Skabelonen er i brug, så ændringen er gemt som kladde. Medarbejderne ser den, når du udgiver den',
};

export function propertyOfTotal(n: number, total: number): string {
  return `Ejendom ${n} af ${total}`;
}

export function ownPointsLabel(n: number): string {
  return `+ Egne punkter (${n})`;
}

/** Matches an element whose whole text is `text`. */
export function exactText(text: string): RegExp {
  return new RegExp(`^\\s*${escapeRegExp(text)}\\s*$`);
}

/**
 * A local date as "yyyy-MM-dd". The specs and the browser run on the same CI runner, so this is the day the pages'
 * "today" (localDateString / localIsoDate) reads too.
 */
export function localDate(date: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${date.getFullYear()}-${pad(date.getMonth() + 1)}-${pad(date.getDate())}`;
}

export function today(): string {
  return localDate(new Date());
}

/** Monday and Sunday of this week, as the calendar asks for them (calendar-container getMondayOfWeek). */
export function thisWeek(): { weekStart: string; weekEnd: string } {
  const now = new Date();
  const monday = new Date(now.getFullYear(), now.getMonth(), now.getDate() - ((now.getDay() + 6) % 7));
  const sunday = new Date(monday.getFullYear(), monday.getMonth(), monday.getDate() + 6);
  return { weekStart: localDate(monday), weekEnd: localDate(sunday) };
}

/** The next midnight UTC: the server's "today" (DateTime.UtcNow.Date) and the CI runner's local day both end there. */
export function nextUtcMidnight(now = new Date()): Date {
  return new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() + 1));
}

/** The next Monday 00:00 UTC, where the calendar's week ends. */
export function nextUtcMonday(now = new Date()): Date {
  const daysToMonday = ((8 - now.getUTCDay()) % 7) || 7;
  return new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth(), now.getUTCDate() + daysToMonday));
}

/**
 * Fails at once, with a named reason, when less time is left before `boundary` than the block's budget: a block that
 * compares "today" or "this week" across tests would otherwise fail somewhere in the middle, minutes later.
 */
export function expectTimeLeftBefore(boundary: Date, budgetMs: number, what: string): void {
  const leftMs = boundary.getTime() - Date.now();
  expect(leftMs, `${what}: only ${Math.round(leftMs / 60000)} min are left before ${boundary.toISOString()}, the `
    + `block's budget is ${Math.round(budgetMs / 60000)} min; run the shard again after that time`)
    .toBeGreaterThanOrEqual(budgetMs);
}

export function hasPath(response: Response, method: string, pattern: RegExp): boolean {
  return response.request().method() === method && pattern.test(new URL(response.url()).pathname);
}

export function escapeRegExp(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function queryParam(response: Response, name: string): string | null {
  return new URL(response.url()).searchParams.get(name);
}

function postBody(response: Response): any {
  try {
    return response.request().postDataJSON();
  } catch {
    return null;
  }
}

// ---------------------------------------------------------------------------------------------------- seeding

export interface SeedWorker {
  property: string;
  group: string;
  worker: PropertyWorker;
}

/**
 * Properties, worker groups and workers through the plugin's own pages (BackendConfigurationProperties.page.ts and
 * BackendConfigurationPropertyWorkers.page.ts): a worker is created through the SDK, which only the page drives with
 * the full model. Each worker carries its group on its property, so the group has live members there. Expects a
 * signed-in page with the sidebar shown.
 */
export async function seedPropertiesAndWorkers(page: Page, properties: PropertyCreateUpdate[],
  workers: SeedWorker[]): Promise<void> {
  const propertiesPage = new BackendConfigurationPropertiesPage(page);
  await propertiesPage.goToProperties();
  for (const property of properties) {
    await propertiesPage.createProperty(property);
  }
  const workersPage = new BackendConfigurationPropertyWorkersPage(page);
  await workersPage.goToPropertyWorkers();
  await expect(workersPage.newDeviceUserBtn(), 'the workers page is open').toBeVisible({ timeout: API_TIMEOUT });
  for (const group of [...new Set(workers.map(w => w.group))]) {
    await workersPage.createTag(group);
  }
  for (const w of workers) {
    await workersPage.create({ ...w.worker, properties: [w.property], tags: [w.group] });
  }
}

// ---------------------------------------------------------------------------------------------------- API

export interface NamedId {
  id: number;
  name: string;
}

export async function propertyIdByName(request: APIRequestContext, token: string, name: string): Promise<number> {
  const body = await callOk(request, 'GET', PROPERTIES_DICTIONARY_API, token, 'listing the properties');
  const matches = (body.model ?? []).filter((p: NamedId) => p.name === name);
  expect(matches, `one property named ${name}`).toHaveLength(1);
  return matches[0].id;
}

export interface WorkerGroup extends NamedId {
  memberSiteIds: number[] | null;
}

/** The worker groups with live members, on one property when `propertyId` is given (WorkerTagsController). */
export async function workerGroups(request: APIRequestContext, token: string, propertyId?: number): Promise<WorkerGroup[]> {
  const url = propertyId === undefined ? WORKER_TAGS_API : `${WORKER_TAGS_API}?propertyId=${propertyId}`;
  return (await callOk(request, 'GET', url, token, `listing the worker groups${propertyId ? ` of ${propertyId}` : ''}`))
    .model ?? [];
}

export async function workerGroupByName(request: APIRequestContext, token: string, name: string,
  propertyId?: number): Promise<WorkerGroup> {
  const matches = (await workerGroups(request, token, propertyId)).filter(g => g.name === name);
  expect(matches, `one worker group named ${name}${propertyId ? ` with members on property ${propertyId}` : ''}`)
    .toHaveLength(1);
  return matches[0];
}

/** The id of the eForm labelled `label` in "Mine eForms" (the host's own list request). */
export async function eformIdByLabel(request: APIRequestContext, token: string, label: string): Promise<number> {
  const body = await callOk(request, 'POST', MY_EFORMS_API, token, 'listing Mine eForms', {
    data: { sort: 'Id', nameFilter: label, tagIds: [], pageIndex: 0, pageSize: 10000, isSortDsc: true, offset: 0 },
    timeout: SLOW_API_TIMEOUT,
  });
  const matches = (body.model?.templates ?? []).filter((t: any) => t.label === label);
  expect(matches.length, `an eForm labelled ${label}`).toBeGreaterThan(0);
  return matches[0].id;
}

export interface CalendarTask {
  id: number;
  title: string;
  status: boolean;
  propertyId: number;
  taskDate: string;
}

/** This week's tasks of a property, as the calendar reads them (all boards, no filter). */
export async function calendarWeek(request: APIRequestContext, token: string, propertyId: number): Promise<CalendarTask[]> {
  const body = await callOk(request, 'POST', CALENDAR_WEEK_API, token, `reading this week's calendar of ${propertyId}`, {
    data: { propertyId, ...thisWeek(), boardIds: [], tagNames: [], siteIds: [], workerTagIds: [] },
    timeout: SLOW_API_TIMEOUT,
  });
  return body.model ?? [];
}

/** The task list of some properties, with the page's own request (task-list-page loadTasks). */
export async function taskListOf(request: APIRequestContext, token: string, propertyIds: number[]): Promise<CalendarTask[]> {
  const body = await callOk(request, 'POST', TASKS_INDEX_API, token, `reading the task list of ${propertyIds.join(', ')}`, {
    data: {
      filters: {
        propertyIds, boardIds: [], eformIds: [], assignToIds: [], tagIds: [], status: null, complianceEnabled: null,
        nameFilter: null,
      },
      pagination: { sort: 'Id', isSortDsc: false },
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return body.model ?? [];
}

/** A weekly calendar task from today, on the property's first calendar, for the given workers (CalendarController). */
export async function createCalendarTask(request: APIRequestContext, token: string, propertyId: number, title: string,
  eformId: number, siteIds: number[]): Promise<void> {
  const boards = (await callOk(request, 'GET', `${CALENDAR_BOARDS_API}/${propertyId}`, token,
    `reading the calendars of ${propertyId}`)).model ?? [];
  expect(boards.length, `property ${propertyId} has a calendar`).toBeGreaterThan(0);
  await callOk(request, 'POST', CALENDAR_TASKS_API, token, `creating the calendar task ${title}`, {
    data: {
      propertyId, translates: [{ name: title, description: '', languageId: 1 }], eformId, startDate: today(),
      repeatType: REPEAT_WEEK, repeatEvery: 1, status: 1, sites: siteIds, workerTagIds: [], tagIds: [],
      complianceEnabled: false, startHour: 9, duration: 1, boardId: boards[0].id, color: boards[0].color,
      descriptionHtml: '',
    },
    timeout: SLOW_API_TIMEOUT,
  });
}

export interface PlanningRow {
  linkId: number;
  name: string;
  placeName: string | null;
  workerTagId: number;
  state: number;
  ownPointsCount: number;
}

export interface Planning {
  controls: PlanningRow[];
  leftOut: PlanningRow[];
}

export async function planningOf(request: APIRequestContext, token: string, propertyId: number): Promise<Planning> {
  return (await callOk(request, 'GET', `${PLANNING_API}?propertyId=${propertyId}`, token,
    `reading the controls of property ${propertyId}`)).model;
}

/** The one control of a planning whose place is `placeName` (null: the property itself). */
export function controlAt(planning: Planning, placeName: string | null): PlanningRow {
  const matches = planning.controls.filter(c => (c.placeName ?? null) === placeName);
  expect(matches, `one control ${placeName ? `at ${placeName}` : 'on the property itself'}`).toHaveLength(1);
  return matches[0];
}

/** Every part 3 endpoint answers `status`: 404 while the switch is off (ComplianceModuleFilter), 403 to a non-admin. */
export async function expectPartThreeStatus(request: APIRequestContext, token: string, propertyId: number,
  status = 404): Promise<void> {
  for (const [url, what] of [
    [SETS_API, 'GET compliance-module/sets'],
    [ROLLOUTS_API, 'GET compliance-module/rollouts'],
    [`${PLANNING_API}?propertyId=${propertyId}`, 'GET compliance-module/planning'],
    [propertyLocationsApi(propertyId), 'GET compliance-module/properties/{id}/locations'],
  ]) {
    await call(request, 'GET', url, token, `${what} (expecting ${status})`, { status });
  }
}

// ---------------------------------------------------------------------------------------------------- UI

/**
 * The module's URL by `history.pushState` and the router's popstate, inside the running app (as part 2's non-admin
 * test explains: the host's IsAdminGuard cancels the navigation and the router puts back the URL of the page the user
 * was on). Expects the sidebar to be shown. The starting URL is recorded only once the sign-in redirect has ended, at
 * `landingPath` (the user's redirectLink): the sidebar can render before that navigation has finished.
 */
export async function expectRefusedByRouter(page: Page, path: string,
  landingPath = '/plugins/backend-configuration-pn/files'): Promise<void> {
  await page.waitForURL(url => url.pathname === landingPath, { timeout: UI_TIMEOUT });
  const landing = page.url();
  expect(new URL(landing).pathname, 'the user starts on a page outside the module').not.toContain('/compliance-module');
  await page.evaluate(target => {
    history.pushState(null, '', target);
    window.dispatchEvent(new PopStateEvent('popstate', { state: null }));
  }, path);
  await expect(page, `the rejected navigation to ${path} puts the URL back`).toHaveURL(landing, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceModuleTabs, #complianceProgramWorkspace, #compliancePlanningTable'))
    .toHaveCount(0, { timeout: UI_TIMEOUT });
}

/** While the module is off the guard reads the switch and sends the user to the start page. */
export async function expectRedirectedToStartPage(page: Page, path: string): Promise<void> {
  await leaveCurrentDocument(page);
  const status = waitForApiResponse(page, `GET compliance-module/status from the guard for ${path}`,
    r => isApi(r, 'GET', STATUS_API), API_TIMEOUT);
  ignoreUnhandledRejections(status);
  await page.goto(`${BASE_URL}${path}`, { timeout: API_TIMEOUT });
  expect((await okBody(await status, 'the switch')).model?.enabled, 'the guard reads the switch off').toBe(false);
  await expect(page, `${path} redirects to the start page`).toHaveURL(`${BASE_URL}/`, { timeout: UI_TIMEOUT });
  await expect(page.locator('#mainPageEFormsTableBody'), 'the start page is Mine eForms')
    .toBeVisible({ timeout: API_TIMEOUT });
  await expect(page.locator('#complianceModuleTabs, #complianceProgramWorkspace, #compliancePlanningTable'))
    .toHaveCount(0, { timeout: UI_TIMEOUT });
}

/** Where the module's screenshots go; the PR workflow uploads the folder as the artifact compliance-screenshots. */
export const SCREENSHOT_DIR = 'playwright-results/compliance';

/**
 * A full-page screenshot of the page as it is now, saved as `<name>.png` for comparing in CI. It asserts nothing and
 * never decides a test: a capture that cannot be taken is noted as an annotation ("screenshot skipped") instead.
 */
export async function captureState(page: Page, name: string): Promise<void> {
  try {
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/${name}.png`, fullPage: true, timeout: UI_TIMEOUT });
  } catch (error) {
    test.info().annotations.push({
      type: 'screenshot skipped',
      description: `${name}: ${error instanceof Error ? error.message : String(error)}`,
    });
  }
}

/**
 * Starts recording the browser's errors (uncaught exceptions and console errors) on `page`, for a failure message that
 * names them: the job log and the report keep no browser console.
 */
export function recordBrowserErrors(page: Page): string[] {
  const errors: string[] = [];
  page.on('pageerror', error => errors.push(`pageerror: ${error.message}`));
  page.on('console', message => {
    if (message.type() === 'error') {
      errors.push(`console: ${message.text()}`);
    }
  });
  return errors;
}

/** Runs `assertion`; when it fails, the failure also lists the browser errors recorded so far. */
export async function withBrowserErrors(errors: string[], what: string, assertion: () => Promise<void>): Promise<void> {
  try {
    await assertion();
  } catch (error) {
    const message = error instanceof Error ? error.message : String(error);
    throw new Error(`${message}\nBrowser errors ${what}: ${errors.length ? errors.join(' | ') : 'none'}`);
  }
}

/** The task blocks the calendar shows. */
export function calendarBlocks(page: Page): Locator {
  return page.locator('app-calendar-container app-calendar-task-block .task-block');
}

/**
 * Matches a block's `.task-title` that shows `title`. For an administrator the calendar puts the task's id in front
 * of the title (`<span class="task-id">` in calendar-task-block, `[showId]="isAdmin"` in calendar-week-grid), so the
 * text is "<id> <title>" there.
 */
export function blockTitleText(title: string): RegExp {
  return new RegExp(`^\\s*(?:\\d+\\s+)?${escapeRegExp(title)}\\s*$`);
}

/** The titles of the task blocks the calendar shows, without the administrator's task-id prefix, sorted. */
async function blockTitles(page: Page): Promise<string[]> {
  return (await calendarBlocks(page).locator('.task-title').evaluateAll(titles => titles.map(title => {
    const copy = title.cloneNode(true) as HTMLElement;
    copy.querySelectorAll('.task-id').forEach(id => id.remove());
    return (copy.textContent ?? '').trim();
  }))).sort();
}

/** Waits until the calendar shows exactly these task titles (in any order). */
export async function expectCalendarTitles(page: Page, titles: string[], what: string): Promise<void> {
  await expect.poll(() => blockTitles(page), { message: what, timeout: UI_TIMEOUT }).toEqual([...titles].sort());
}

/**
 * Opens the calendar on a property and returns the tasks of the week the page read for it. A first visit shows the
 * first property; any other is picked from the toolbar's property menu, which loads the week again.
 */
export async function openCalendarOn(page: Page, propertyId: number, propertyName: string): Promise<CalendarTask[]> {
  await leaveCurrentDocument(page);
  const first = waitForApiResponse(page, 'POST calendar/tasks/week on opening the calendar',
    r => isApi(r, 'POST', CALENDAR_WEEK_API), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(first);
  await page.goto(`${BASE_URL}${CALENDAR_URL}`, { timeout: API_TIMEOUT });
  const firstWeek = await first;
  if (postBody(firstWeek)?.propertyId === propertyId) {
    return (await okBody(firstWeek, `the calendar week of ${propertyName}`)).model ?? [];
  }
  const mine = waitForApiResponse(page, `POST calendar/tasks/week for ${propertyName}`,
    r => isApi(r, 'POST', CALENDAR_WEEK_API) && postBody(r)?.propertyId === propertyId, SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(mine);
  const trigger = page.locator('#calendarPropertyButton');
  await trigger.click({ timeout: UI_TIMEOUT });
  await expect(trigger, 'the property menu opens').toHaveAttribute('aria-expanded', 'true', { timeout: UI_TIMEOUT });
  const panel = page.locator('.cdk-overlay-container .calendar-property-menu');
  await panel.locator('.property-item').filter({ hasText: exactText(propertyName) }).click({ timeout: UI_TIMEOUT });
  await expect(panel, 'the property menu closes on the pick').toHaveCount(0, { timeout: UI_TIMEOUT });
  return (await okBody(await mine, `the calendar week of ${propertyName}`)).model ?? [];
}

/** Opens the task list, narrows it to one property and returns the rows of the page's own list call. */
export async function openTaskListOn(page: Page, propertyId: number, propertyName: string): Promise<CalendarTask[]> {
  await leaveCurrentDocument(page);
  const initial = waitForApiResponse(page, 'POST calendar/tasks/index on opening the task list',
    r => isApi(r, 'POST', TASKS_INDEX_API), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(initial);
  await page.goto(`${BASE_URL}${TASK_LIST_URL}`, { timeout: API_TIMEOUT });
  await okBody(await initial, 'the task list');
  const narrowed = waitForApiResponse(page, `POST calendar/tasks/index for ${propertyName}`,
    r => isApi(r, 'POST', TASKS_INDEX_API)
      && JSON.stringify(postBody(r)?.filters?.propertyIds ?? []) === JSON.stringify([propertyId]), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(narrowed);
  await page.locator('#taskListPropertyFilter').click({ timeout: UI_TIMEOUT });
  await page.locator('ng-dropdown-panel .ng-option').filter({ hasText: exactText(propertyName) })
    .click({ timeout: UI_TIMEOUT });
  const rows = (await okBody(await narrowed, `the task list of ${propertyName}`)).model ?? [];
  // The multi-select stays open after a pick.
  await page.keyboard.press('Escape');
  await expect(page.locator('ng-dropdown-panel'), 'the property filter closes').toHaveCount(0, { timeout: UI_TIMEOUT });
  return rows;
}

/** The task list's rows (mtx-grid). */
export function taskListRows(page: Page): Locator {
  return page.locator('#taskListGrid .mat-mdc-row');
}

/**
 * The task list row whose task name is exactly `title`. Matched on the name's own span (`.tl-title-text`): the cell
 * also holds the edit button, whose icon ligature ("open_in_new") is part of the cell's text.
 */
export function taskListRow(page: Page, title: string): Locator {
  return taskListRows(page).filter({ has: page.locator('.mat-column-title .tl-title-text', { hasText: exactText(title) }) });
}

export interface ControlSetListItem {
  id: number;
  name: string;
  isLocked: boolean;
  templateCount: number;
  kind: string;
}

/**
 * Opens "Program" by URL; returns the Kontroller list once the page has rendered it (Miljøtilsyn first). Since E1 the
 * page reads no set on open: "Redigér" reads one ({@link openControlEditor}).
 */
export async function openProgram(page: Page): Promise<ControlSetListItem[]> {
  await leaveCurrentDocument(page);
  const list = waitForApiResponse(page, 'GET compliance-module/sets on Program', r => isApi(r, 'GET', SETS_API),
    API_TIMEOUT);
  ignoreUnhandledRejections(list);
  await page.goto(`${BASE_URL}${PROGRAM_URL}`, { timeout: API_TIMEOUT });
  const sets: ControlSetListItem[] = (await okBody(await list, 'the set list')).model ?? [];
  expect(sets.length, 'Program lists at least Microting\'s set').toBeGreaterThan(0);
  await expect(page.locator('#complianceProgramTitle')).toHaveText(TEXT.program, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceControlList tbody tr[data-set-id]')).toHaveCount(sets.length,
    { timeout: UI_TIMEOUT });
  return sets;
}

/** The control's row in Program's Kontroller list, checked to be listed. */
export async function selectSet(page: Page, sets: ControlSetListItem[], id: number): Promise<Locator> {
  const set = sets.find(s => s.id === id);
  expect(set, `set ${id} is in Program's list`).toBeTruthy();
  const row = page.locator(`#complianceControlList #complianceControlRow-${id}`);
  await expect(row.locator(`#complianceControlName-${id}`)).toContainText(set!.name, { timeout: UI_TIMEOUT });
  return row;
}

/**
 * "Redigér" on an own control: the page reads the set, then the editor reads the folders and the scheduled
 * templates. Returns the dialog and the set as it was read.
 */
export async function openControlEditor(page: Page, id: number): Promise<{ dialog: Locator; set: any }> {
  const read = waitForApiResponse(page, `GET compliance-module/sets/${id} for Redigér`,
    r => isApi(r, 'GET', `${SETS_API}/${id}`), API_TIMEOUT);
  const folders = waitForApiResponse(page, 'GET compliance-module/folders in the editor',
    r => isApi(r, 'GET', `${MODULE_API}/folders`), API_TIMEOUT);
  const templates = waitForApiResponse(page, 'GET compliance-module/templates?type=1 in the editor',
    r => isApi(r, 'GET', TEMPLATES_API) && new URL(r.url()).searchParams.get('type') === '1', API_TIMEOUT);
  ignoreUnhandledRejections(read, folders, templates);
  await page.locator(`#complianceControlEdit-${id}`).click({ timeout: UI_TIMEOUT });
  const set = (await okBody(await read, `set ${id}`)).model;
  await okBody(await folders, 'the folders');
  await okBody(await templates, 'the scheduled templates');
  const dialog = page.locator('mat-dialog-container');
  await expect(dialog.locator('#complianceControlEditor')).toBeVisible({ timeout: UI_TIMEOUT });
  await expect(dialog.locator('#complianceControlEditorLoading')).toHaveCount(0, { timeout: UI_TIMEOUT });
  return { dialog, set };
}

/** The text of the selected option of a <select>. */
export function selectedOption(page: Page, selector: string): Locator {
  return page.locator(`${selector} option:checked`);
}

export interface RolloutDialogOpen {
  dialog: Locator;
  /** The rollout the dialog opened, or null for a new one. */
  rollout: any | null;
}

/**
 * "Udrul til ejendomme" for the selected set. The dialog reads the properties, the worker groups and the rollouts;
 * a set that has a rollout opens it and checks its groups, one call per group (`groups`).
 */
export async function openRolloutDialog(page: Page, groups: number[] = []): Promise<RolloutDialogOpen> {
  const properties = waitForApiResponse(page, 'GET properties/dictionary in the rollout dialog',
    r => isApi(r, 'GET', PROPERTIES_DICTIONARY_API), API_TIMEOUT);
  const workerTags = waitForApiResponse(page, 'GET worker-tags in the rollout dialog',
    r => isApi(r, 'GET', WORKER_TAGS_API), API_TIMEOUT);
  const rollouts = waitForApiResponse(page, 'GET compliance-module/rollouts in the rollout dialog',
    r => isApi(r, 'GET', ROLLOUTS_API), API_TIMEOUT);
  const rollout = groups.length
    ? waitForApiResponse(page, 'GET compliance-module/rollouts/{id} for the set\'s rollout',
      r => hasPath(r, 'GET', new RegExp(`^${escapeRegExp(ROLLOUTS_API)}/\\d+$`)), API_TIMEOUT)
    : null;
  const checks = groups.map(group => waitForApiResponse(page, `GET rollouts/group-check for group ${group}`,
    r => isApi(r, 'GET', GROUP_CHECK_API) && queryParam(r, 'workerTagId') === String(group), API_TIMEOUT));
  ignoreUnhandledRejections(properties, workerTags, rollouts, ...(rollout ? [rollout] : []), ...checks);
  await expect(page.locator('#complianceSetRolloutBtn')).toBeEnabled({ timeout: UI_TIMEOUT });
  await page.locator('#complianceSetRolloutBtn').click({ timeout: UI_TIMEOUT });
  const dialog = page.locator('mat-dialog-container');
  await expect(dialog.locator('#complianceRolloutDialog')).toBeVisible({ timeout: UI_TIMEOUT });
  await okBody(await properties, 'the properties');
  await okBody(await workerTags, 'the worker groups');
  await okBody(await rollouts, 'the rollouts');
  const opened = rollout ? (await okBody(await rollout, 'the set\'s rollout')).model : null;
  for (const [i, check] of checks.entries()) {
    await okBody(await check, `the group check of group ${groups[i]}`);
  }
  return { dialog, rollout: opened };
}

/**
 * Ticks a property in the rollout dialog and waits for the group check it starts for `group` (one check per group
 * of the selection goes out; only `group`'s is waited for, the others answered before). Returns the property ids
 * the group has no member on.
 */
export async function tickRolloutProperty(page: Page, propertyId: number, group: number): Promise<number[]> {
  const check = waitForApiResponse(page, `GET rollouts/group-check for group ${group} after ticking ${propertyId}`,
    r => isApi(r, 'GET', GROUP_CHECK_API) && queryParam(r, 'workerTagId') === String(group)
      && new URL(r.url()).searchParams.getAll('propertyIds').includes(String(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(check);
  await page.locator(`#complianceRolloutPropertyCheck-${propertyId}`).check({ timeout: UI_TIMEOUT });
  return (await okBody(await check, `the group check after ticking ${propertyId}`)).model ?? [];
}

/** Fills a field of the open dialog once the dialog has settled (dialog-helpers.ts). */
export async function fillDialogField(page: Page, selector: string, value: string): Promise<void> {
  await fillInDialog(page, page.locator(`mat-dialog-container ${selector}`), value);
}

/** The rollout's property requests of a run, one per property, in any order. */
export function waitForRunProperties(page: Page, propertyIds: number[]): Promise<Response>[] {
  const waits = propertyIds.map(id => waitForApiResponse(page, `POST rollouts/{id}/runs/{runId}/properties/${id}`,
    r => hasPath(r, 'POST', new RegExp(`^${escapeRegExp(ROLLOUTS_API)}/\\d+/runs/\\d+/properties/${id}$`)),
    SLOW_API_TIMEOUT * 2));
  ignoreUnhandledRejections(...waits);
  return waits;
}

export interface RunTotals {
  new: string;
  changed: string;
  unchanged: string;
  leftOut: string;
  skipped: string;
  failed: string;
}

/** The progress of a finished run: "Ejendom n af n", "Udrulningen er færdig" and the totals. */
export async function expectRunFinished(dialog: Locator, total: number, totals: RunTotals): Promise<void> {
  await expect(dialog.locator('#complianceRunDone')).toHaveText(TEXT.rolloutDone, { timeout: UI_TIMEOUT });
  await expect(dialog.locator('#complianceRunProgressText')).toHaveText(propertyOfTotal(total, total),
    { timeout: UI_TIMEOUT });
  const shown = {
    new: (await dialog.locator('#complianceRunNew').innerText({ timeout: UI_TIMEOUT })).trim(),
    changed: (await dialog.locator('#complianceRunChanged').innerText({ timeout: UI_TIMEOUT })).trim(),
    unchanged: (await dialog.locator('#complianceRunUnchanged').innerText({ timeout: UI_TIMEOUT })).trim(),
    leftOut: (await dialog.locator('#complianceRunLeftOut').innerText({ timeout: UI_TIMEOUT })).trim(),
    skipped: (await dialog.locator('#complianceRunSkipped').innerText({ timeout: UI_TIMEOUT })).trim(),
    failed: (await dialog.locator('#complianceRunFailed').innerText({ timeout: UI_TIMEOUT })).trim(),
  };
  expect(shown, 'the run\'s totals').toEqual(totals);
}

/** Closes the rollout dialog after its run; Program reads its list again. */
export async function closeRolloutDialog(page: Page, dialog: Locator): Promise<void> {
  const list = waitForApiResponse(page, 'GET compliance-module/sets after the rollout dialog closed',
    r => isApi(r, 'GET', SETS_API), API_TIMEOUT);
  ignoreUnhandledRejections(list);
  await expect(dialog.locator('#complianceRolloutCloseBtn')).toBeEnabled({ timeout: UI_TIMEOUT });
  await dialog.locator('#complianceRolloutCloseBtn').click({ timeout: UI_TIMEOUT });
  await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  await okBody(await list, 'the set list');
}

export function isPlanningOf(r: Response, propertyId: number): boolean {
  return isApi(r, 'GET', PLANNING_API) && queryParam(r, 'propertyId') === String(propertyId);
}

/**
 * Opens "Planlægning" by URL on a property and returns the page's planning read. The page opens on the first property;
 * another is picked in its property select. (Navigated by URL: the page's tabs are not relied on.)
 */
export async function openPlanning(page: Page, propertyId: number, propertyName: string): Promise<Planning> {
  await leaveCurrentDocument(page);
  const properties = waitForApiResponse(page, 'GET properties/dictionary on Planlægning',
    r => isApi(r, 'GET', PROPERTIES_DICTIONARY_API), API_TIMEOUT);
  const first = waitForApiResponse(page, 'GET compliance-module/planning for the first property',
    r => isApi(r, 'GET', PLANNING_API), API_TIMEOUT);
  ignoreUnhandledRejections(properties, first);
  await page.goto(`${BASE_URL}${PLANNING_URL}`, { timeout: API_TIMEOUT });
  await okBody(await properties, 'the properties');
  const firstPlanning = await first;
  await expect(page.locator('#compliancePlanningTitle')).toHaveText(TEXT.planning, { timeout: UI_TIMEOUT });
  if (queryParam(firstPlanning, 'propertyId') === String(propertyId)) {
    return (await okBody(firstPlanning, `the controls of ${propertyName}`)).model;
  }
  await okBody(firstPlanning, 'the controls of the first property');
  const mine = waitForApiResponse(page, `GET compliance-module/planning for ${propertyName}`,
    r => isPlanningOf(r, propertyId), API_TIMEOUT);
  ignoreUnhandledRejections(mine);
  await page.locator('#compliancePlanningProperty').selectOption({ label: propertyName }, { timeout: UI_TIMEOUT });
  return (await okBody(await mine, `the controls of ${propertyName}`)).model;
}

export function planningRow(page: Page, linkId: number): Locator {
  return page.locator(`#compliancePlanningTable tbody tr[data-link-id="${linkId}"]`);
}

/**
 * Clicks a button that posts planning/actions and waits for the action and the page's read after it. Returns the
 * reload; fails when any control refused.
 */
export async function runPlanningAction(page: Page, propertyId: number, click: () => Promise<void>,
  what: string): Promise<Planning> {
  const action = waitForApiResponse(page, `POST compliance-module/planning/actions (${what})`,
    r => isApi(r, 'POST', PLANNING_ACTIONS_API), SLOW_API_TIMEOUT);
  const reload = waitForApiResponse(page, `GET compliance-module/planning after ${what}`,
    r => isPlanningOf(r, propertyId), API_TIMEOUT);
  ignoreUnhandledRejections(action, reload);
  await click();
  const results: { linkId: number; success: boolean; message: string }[] =
    (await okBody(await action, what)).model ?? [];
  expect(results.filter(r => !r.success), `no control refused ${what}`).toEqual([]);
  return (await okBody(await reload, `the controls after ${what}`)).model;
}

/** Ticks a control's row (the selection is cleared after every action). */
export async function selectControl(page: Page, linkId: number): Promise<void> {
  const box = page.locator(`#compliancePlanningSelect-${linkId}`);
  await box.check({ timeout: UI_TIMEOUT });
  await expect(box).toBeChecked({ timeout: UI_TIMEOUT });
}

/** The template editor by URL, with the draft state it reads; returns both. */
export async function openEditorWithDraft(page: Page, id: number): Promise<{ template: any; draftState: any }> {
  await leaveCurrentDocument(page);
  const template = waitForApiResponse(page, `GET compliance-module/templates/${id} in the editor`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}`), API_TIMEOUT);
  const draft = waitForApiResponse(page, `GET compliance-module/templates/${id}/draft in the editor`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}/draft`), API_TIMEOUT);
  // The preview is drawn by the SDK's ReadeForm.
  const preview = waitForApiResponse(page, `GET compliance-module/templates/${id}/preview in the editor`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}/preview`), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(template, draft, preview);
  await page.goto(`${BASE_URL}${MODULE_URL}/templates/${id}`, { timeout: API_TIMEOUT });
  const model = (await okBody(await template, `template ${id}`)).model;
  const draftState = (await okBody(await draft, `the draft state of template ${id}`)).model;
  await okBody(await preview, `the preview of template ${id}`);
  await expect(page.locator('#complianceEditorTitle')).toBeVisible({ timeout: UI_TIMEOUT });
  return { template: model, draftState };
}

/** Adds a yes/no field with a label in the open editor, as field `index`. */
export async function addYesNoField(page: Page, index: number, label: string): Promise<void> {
  await page.locator('#complianceEditorAddField').click({ timeout: UI_TIMEOUT });
  await page.locator(`#complianceField-${index}Type`).selectOption({ label: TEXT.yesNo }, { timeout: UI_TIMEOUT });
  await page.locator(`#complianceField-${index}Label`).fill(label, { timeout: UI_TIMEOUT });
}

/** Gem straight to the form: the save, the reload and the new preview. Returns the reload. */
export async function saveToForm(page: Page, id: number): Promise<any> {
  const put = waitForApiResponse(page, `PUT compliance-module/templates/${id}`,
    r => isApi(r, 'PUT', `${TEMPLATES_API}/${id}`), SLOW_API_TIMEOUT);
  const reload = waitForApiResponse(page, `GET compliance-module/templates/${id} after Gem`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}`), SLOW_API_TIMEOUT);
  const preview = waitForApiResponse(page, `GET compliance-module/templates/${id}/preview after Gem`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}/preview`), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(put, reload, preview);
  await page.locator('#complianceEditorSaveBtn').click({ timeout: UI_TIMEOUT });
  await okBody(await put, `saving template ${id}`);
  const model = (await okBody(await reload, `template ${id} after Gem`)).model;
  await okBody(await preview, `the preview of template ${id} after Gem`);
  return model;
}

/** A Danish template label of a field, or undefined. */
export function danishLabel(field: any): string | undefined {
  return (field?.texts ?? []).find((t: any) => t.languageId === 1)?.label ?? undefined;
}
