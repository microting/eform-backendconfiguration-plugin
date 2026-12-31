/**
 * Shared by the shard-zn specs of part 5 of the Compliance module: the tab "Kalender", a property's shared calendar
 * ("Vis kalender"), its share link and the public read-only page /p/kalender#<code>, and "Opsæt kalender". Every wait
 * is bounded (wait-helpers.ts) and every call the page makes is awaited through waitForApiResponse, so a call that
 * never arrives is named (plugin CLAUDE.md, "Playwright tests fail fast").
 *
 * The share code is a secret (spec section 5): it never goes into a URL path or query, a test title, a wait's
 * description or an assertion message, and it is never logged. The public page is opened from about:blank with
 * `location.assign` inside the page, so no Playwright step or navigation error names the URL with its fragment, and
 * the public call is matched on its X-Calendar-Code header. Failure messages that may hold browser text are redacted.
 * Failure artifacts (the video, the screenshot and error-context.md with its page snapshot) can still show the admin
 * bar's URL input; that is harmless because the code only resolves against the CI job's throwaway backend.
 *
 * As in the part 2 and 3 helpers, the expected values are written out, not imported from the app, and the labels are
 * Danish, the test user's language.
 */
import { randomBytes } from 'crypto';
import { APIRequestContext, expect, Locator, Page, Response } from '@playwright/test';
import { BASE_URL, callOk } from '../archive-api-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, SCHEDULED_CONTROL, TEMPLATES_API, isApi, okBody, readTemplate } from './compliance-module.helpers';
import {
  APPLIES_TO_PROPERTY,
  CALENDAR_WEEK_API,
  CalendarTask,
  NamedId,
  PLANNING_ACTIONS_API,
  Planning,
  REPEAT_MONTH,
  ROLLOUTS_API,
  SETS_API,
  STATE_RUNNING,
  escapeRegExp,
  exactText,
  localDate,
  planningOf,
  today,
} from './compliance-control-sets.helpers';

export const SHARED_CALENDARS_API = `${MODULE_API}/shared-calendars`;
/** PublicSharedCalendarController: the one anonymous action; the code travels in CODE_HEADER only. */
export const PUBLIC_CALENDAR_API = `/api/${PLUGIN}/public/shared-calendar`;
/** Lower case: Playwright's request.headers() names every header in lower case. */
const CODE_HEADER = 'x-calendar-code';

export const SHARED_CALENDARS_URL = `/plugins/${PLUGIN}/compliance-module/calendar`;
export const PUBLIC_CALENDAR_PATH = '/p/kalender';

/** ControlPlanningAction.Start (CompliancePlanningModels.cs). */
const ACTION_START = 1;

/** The Danish UI texts the part 5 specs read (i18n/da.ts). */
export const CALENDAR_TEXT = {
  tab: 'Kalender',
  setUp: 'Opsæt kalender',
  showCalendar: 'Vis kalender',
  shareWithLink: 'Del med link',
  stopLink: 'Stop link',
  stopConfirm: 'Linket holder op med at virke med det samme.',
  upcoming: 'Kommende',
  dead: 'Linket virker ikke.',
  deadText: 'Linket er ufuldstændigt eller er blevet stoppet. Bed om et nyt link fra ejendommen.',
};

/** "Kalenderen for <property> viser nu: <sets>." (Compliance module: Calendar shows now). */
export function calendarShowsNow(property: string, sets: string[]): string {
  return `Kalenderen for ${property} viser nu: ${sets.join(', ')}.`;
}

/** A code of the server's format (43 characters of base64url) that no link has: 32 random bytes. */
export function wellFormedUnknownCode(): string {
  return randomBytes(32).toString('base64url');
}

export function isWellFormedCode(code: unknown): boolean {
  return typeof code === 'string' && /^[A-Za-z0-9_-]{43}$/.test(code);
}

/**
 * The next midnight in Copenhagen: there the shared calendar's "today" changes (SharedCalendarReader's missed/upcoming
 * state and the link lookup use the Copenhagen date), so a round seeded "upcoming" today turns "missed". Copenhagen is
 * ahead of UTC, so this midnight comes before the runner's (UTC) midnight; the hour or two between them is refused by
 * {@link expectRunnerDayIsCopenhagenDay}, which is why no UTC boundary is needed here.
 */
export function nextDayBoundary(now = new Date()): Date {
  const parts = new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Europe/Copenhagen', hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23',
  }).formatToParts(now);
  const part = (type: string) => Number(parts.find(p => p.type === type)?.value ?? 0);
  const secondsIntoDay = part('hour') * 3600 + part('minute') * 60 + part('second');
  return new Date(now.getTime() + (86400 - secondsIntoDay) * 1000);
}

/**
 * Fails at once when the runner's day (today(): the browser's date, the rollout's and the start's date, which the
 * server checks against UTC in RequireNotPast) is not the day in Copenhagen, where the reader decides missed or
 * upcoming: between midnight in Copenhagen and midnight UTC the round seeded today would read as missed.
 */
export function expectRunnerDayIsCopenhagenDay(now = new Date()): void {
  const copenhagen = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Copenhagen' }).format(now);
  expect(copenhagen, `the runner's day ${localDate(now)} is the day in Copenhagen; run the shard again after `
    + 'midnight on the runner').toBe(localDate(now));
}

// ---------------------------------------------------------------------------------------------------- models

export interface SharedCalendarSetCount {
  controlSetId: number;
  name: string;
  isLocked: boolean;
  controlCount: number;
  runningCount: number;
}

export interface SharedCalendarRow {
  propertyId: number;
  propertyName: string;
  chr: string | null;
  sets: SharedCalendarSetCount[];
  shownSetIds: number[];
  link: { code: string; createdAt: string; expiresAt: string | null } | null;
}

export interface SharedCalendarEntry {
  date: string;
  set: number;
  group: string | null;
  control: string;
  place: string | null;
  state: 'done' | 'missed' | 'upcoming';
  doneOn: string | null;
}

export interface SharedCalendar {
  property: string;
  sets: { key: number; name: string }[];
  generatedAt: string;
  from: string;
  to: string;
  entries: SharedCalendarEntry[];
}

/** The answer's entries as "<date> <set name> <control> <state>", sorted: one line per round. */
export function entryLines(calendar: SharedCalendar): string[] {
  const names = new Map(calendar.sets.map(s => [s.key, s.name]));
  return calendar.entries.map(e => `${e.date} ${names.get(e.set) ?? `?${e.set}`} ${e.control} ${e.state}`).sort();
}

// ---------------------------------------------------------------------------------------------------- seeding (API)

/** The one locked set named `name` (Microting's "Miljøtilsyn"). */
export async function lockedSetId(request: APIRequestContext, token: string, name: string): Promise<number> {
  const sets = (await callOk(request, 'GET', SETS_API, token, 'listing the control sets')).model ?? [];
  const matches = sets.filter((s: NamedId & { isLocked: boolean }) => s.name === name && s.isLocked);
  expect(matches, `one locked set named ${name}`).toHaveLength(1);
  return matches[0].id;
}

/**
 * An own set holding one own scheduled template on the property itself: the template with one yes/no field that is
 * always shown, so the set gives it the fallback rhythm "Hver måned" (as Program does). Returns the set's id.
 */
export async function createOwnSet(request: APIRequestContext, token: string, setName: string, templateName: string,
  fieldLabel: string): Promise<number> {
  const templateId = (await callOk(request, 'POST', TEMPLATES_API, token, `creating the template ${templateName}`, {
    data: { name: templateName, type: SCHEDULED_CONTROL, folderId: null },
    timeout: SLOW_API_TIMEOUT,
  })).model;
  const template = await readTemplate(request, token, templateId);
  template.fields = [{
    fieldId: null, fieldKey: null, fieldType: 'CheckBox', required: false, displayIndex: 0,
    texts: [{ languageId: 1, label: fieldLabel, description: '' }], options: [], unitName: null, minValue: null,
    maxValue: null, decimalCount: null, frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
  }];
  await callOk(request, 'PUT', `${TEMPLATES_API}/${templateId}`, token, `adding a field to ${templateName}`, {
    data: template,
    timeout: SLOW_API_TIMEOUT,
  });

  const setId = (await callOk(request, 'POST', SETS_API, token, `creating the set ${setName}`, {
    data: { name: setName, description: null },
  })).model;
  expect(setId, `the set ${setName} has an id`).toBeGreaterThan(0);
  await callOk(request, 'PUT', `${SETS_API}/${setId}/templates`, token, `adding ${templateName} to ${setName}`, {
    data: [{
      controlTemplateId: templateId, templateName, sortOrder: 0, appliesTo: APPLIES_TO_PROPERTY,
      fallbackRepeatType: REPEAT_MONTH, fallbackRepeatEvery: 1, rhythmText: '', fieldCount: 1,
    }],
  });
  return setId;
}

/**
 * Rolls a set out to one property from today with one group (a run's calls: save, start a run, run the
 * property). Returns how many controls the run made.
 */
export async function rollOutSet(request: APIRequestContext, token: string, setId: number, rolloutName: string,
  propertyId: number, workerTagId: number): Promise<number> {
  const rolloutId = (await callOk(request, 'POST', ROLLOUTS_API, token, `saving the rollout ${rolloutName}`, {
    data: {
      id: 0, controlSetId: setId, name: rolloutName, defaultStartDate: today(), defaultWorkerTagId: workerTagId,
      startHour: 7, duration: 1, properties: [{ propertyId, propertyName: '', workerTagId: null, groupHasMembers: true }],
    },
    timeout: SLOW_API_TIMEOUT,
  })).model;
  expect(rolloutId, `the rollout ${rolloutName} has an id`).toBeGreaterThan(0);
  const run = (await callOk(request, 'POST', `${ROLLOUTS_API}/${rolloutId}/runs`, token,
    `starting a run of ${rolloutName}`, { timeout: SLOW_API_TIMEOUT })).model;
  expect(run?.propertyIds, `the run of ${rolloutName} covers the property`).toEqual([propertyId]);
  const result = (await callOk(request, 'POST', `${ROLLOUTS_API}/${rolloutId}/runs/${run.runId}/properties/${propertyId}`,
    token, `running ${rolloutName} on property ${propertyId}`, { timeout: SLOW_API_TIMEOUT * 2 })).model;
  expect(result?.failed, `no control of ${rolloutName} failed: ${(result?.messages ?? []).join(' | ')}`).toBe(0);
  return result?.new ?? 0;
}

/** "Start valgte" from today for every control of the property ("Planlægning"'s call); returns the planning after. */
export async function startAllControls(request: APIRequestContext, token: string, propertyId: number): Promise<Planning> {
  const before = await planningOf(request, token, propertyId);
  const results: { linkId: number; success: boolean; message: string }[] = (await callOk(request, 'POST',
    PLANNING_ACTIONS_API, token, `starting the controls of property ${propertyId}`, {
      data: { action: ACTION_START, linkIds: before.controls.map(c => c.linkId), startDate: today() },
      timeout: SLOW_API_TIMEOUT * 2,
    })).model ?? [];
  expect(results.filter(r => !r.success), 'no control refused the start').toEqual([]);
  const after = await planningOf(request, token, propertyId);
  expect(after.controls.map(c => c.state), 'every control of the property runs')
    .toEqual(after.controls.map(() => STATE_RUNNING));
  return after;
}

/** The property's tasks in the week starting `monday`, as the existing calendar reads them (all boards, no filter). */
export async function calendarWeekFrom(request: APIRequestContext, token: string, propertyId: number,
  monday: Date): Promise<CalendarTask[]> {
  const sunday = new Date(monday.getFullYear(), monday.getMonth(), monday.getDate() + 6);
  const body = await callOk(request, 'POST', CALENDAR_WEEK_API, token, `reading the calendar of ${propertyId}`, {
    data: {
      propertyId, weekStart: localDate(monday), weekEnd: localDate(sunday), boardIds: [], tagNames: [], siteIds: [],
      workerTagIds: [],
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return body.model ?? [];
}

/** The Monday of the week holding a "yyyy-MM-dd" date. */
export function mondayOf(date: string): Date {
  const [y, m, d] = date.split('-').map(Number);
  const day = new Date(y, m - 1, d);
  return new Date(y, m - 1, d - ((day.getDay() + 6) % 7));
}

export async function sharedCalendarRows(request: APIRequestContext, token: string): Promise<SharedCalendarRow[]> {
  return (await callOk(request, 'GET', SHARED_CALENDARS_API, token, 'listing the shared calendars')).model ?? [];
}

// ---------------------------------------------------------------------------------------------------- the admin pages

export function sharedCalendarLinkApi(propertyId: number): string {
  return `${SHARED_CALENDARS_API}/${propertyId}/link`;
}

/** The viewer's read of a property's calendar; with `range`, only the read of that range. */
export function isSharedCalendarGet(r: Response, propertyId: number, range?: { from: string; to: string }): boolean {
  if (!isApi(r, 'GET', `${SHARED_CALENDARS_API}/${propertyId}`)) {
    return false;
  }
  const query = new URL(r.url()).searchParams;
  return !range || (query.get('from') === range.from && query.get('to') === range.to);
}

/** Clicks `target` and returns the response the click causes (armed before the click). */
export async function clickAndAwaitApi(page: Page, target: Locator, description: string,
  predicate: (r: Response) => boolean, timeout: number): Promise<Response> {
  const response = waitForApiResponse(page, description, predicate, timeout);
  ignoreUnhandledRejections(response);
  await target.click({ timeout: UI_TIMEOUT });
  return response;
}

/** Opens the tab "Kalender" by URL and returns the rows of the page's own list call. */
export async function openSharedCalendarsTab(page: Page): Promise<SharedCalendarRow[]> {
  await leaveCurrentDocument(page);
  const list = waitForApiResponse(page, 'GET compliance-module/shared-calendars on Kalender',
    r => isApi(r, 'GET', SHARED_CALENDARS_API), API_TIMEOUT);
  ignoreUnhandledRejections(list);
  await page.goto(`${BASE_URL}${SHARED_CALENDARS_URL}`, { timeout: API_TIMEOUT });
  const rows: SharedCalendarRow[] = (await okBody(await list, 'the shared calendars')).model ?? [];
  await expect(page.locator('#complianceSharedCalendarsTitle')).toHaveText('Egenkontrol', { timeout: UI_TIMEOUT });
  return rows;
}

export function sharedCalendarRow(page: Page, propertyId: number): Locator {
  return page.locator(`#complianceSharedCalendarsTable tbody tr[data-property-id="${propertyId}"]`);
}

/** The tab's row of a property shows `running` as its sets with running controls and `shown` as checked chips. */
export async function expectTabRowChips(page: Page, propertyId: number, running: string[], shown: string[]): Promise<void> {
  const row = sharedCalendarRow(page, propertyId);
  await expect(row.locator('td').nth(1).locator('.chip'), 'the sets with running controls')
    .toHaveText(running, { timeout: UI_TIMEOUT });
  await expect(row.locator('td').nth(2).locator('.chip.chip-selected'), 'the sets the calendar shows')
    .toHaveText(shown.map(name => `✓ ${name}`), { timeout: UI_TIMEOUT });
}

/** The module's tab "Kalender" is there and is the current one. */
export async function expectCalendarTab(page: Page): Promise<void> {
  const tab = page.locator('#complianceModuleTabs #complianceModuleTab-calendar');
  await expect(tab.locator('.compliance-module-tab__label')).toHaveText(exactText(CALENDAR_TEXT.tab), { timeout: UI_TIMEOUT });
  await expect(tab).toHaveAttribute('aria-selected', 'true', { timeout: UI_TIMEOUT });
}

export interface ViewerOpen {
  calendar: SharedCalendar;
  range: { from: string; to: string };
}

/**
 * Waits for the viewer's first calendar read (the month of today) and the share button, after `navigate` has
 * started the navigation to calendar/:propertyId ("Vis kalender" or the URL).
 */
async function awaitViewer(page: Page, propertyId: number, navigate: () => Promise<void>): Promise<ViewerOpen> {
  const read = waitForApiResponse(page, `GET compliance-module/shared-calendars/${propertyId} in the viewer`,
    r => isSharedCalendarGet(r, propertyId), SLOW_API_TIMEOUT);
  // The viewer reads the tab's rows (the share overlay reads them again when it opens); the first answer is enough to know the call works.
  const rows = waitForApiResponse(page, 'GET compliance-module/shared-calendars in the viewer',
    r => isApi(r, 'GET', SHARED_CALENDARS_API), API_TIMEOUT);
  ignoreUnhandledRejections(read, rows);
  await navigate();
  await okBody(await rows, 'the shared calendars in the viewer');
  const answer = await read;
  const calendar: SharedCalendar = (await okBody(answer, `the shared calendar of ${propertyId}`)).model;
  const url = new URL(answer.url());
  const range = { from: url.searchParams.get('from') ?? '', to: url.searchParams.get('to') ?? '' };
  await expect(page.locator('#sharedCalendarProperty')).toHaveText(calendar.property, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceSharedCalendarOpenShareBtn'), '"Del med link" is offered on the viewer')
    .toBeVisible({ timeout: UI_TIMEOUT });
  return { calendar, range };
}

/** Opens "Vis kalender" of a property by URL. */
export async function openSharedCalendarViewer(page: Page, propertyId: number): Promise<ViewerOpen> {
  await leaveCurrentDocument(page);
  return awaitViewer(page, propertyId, async () => {
    await page.goto(`${BASE_URL}${SHARED_CALENDARS_URL}/${propertyId}`, { timeout: API_TIMEOUT });
  });
}

/** Clicks "Vis kalender" in the tab's row of the property. */
export async function clickShowCalendar(page: Page, propertyId: number): Promise<ViewerOpen> {
  return awaitViewer(page, propertyId, async () => {
    await page.locator(`#complianceSharedCalendarShow-${propertyId}`).click({ timeout: UI_TIMEOUT });
  });
}

/** The share overlay ("Del med link" on the viewer): a MatDialog, so it lives in the CDK overlay container. */
export function shareOverlay(page: Page): Locator {
  return page.locator('.cdk-overlay-container mat-dialog-container').filter({
    has: page.locator('#complianceSharedCalendarLinkPanel'),
  });
}

/** Clicks "Del med link" on the viewer and waits for the overlay's panel. */
export async function openShareOverlay(page: Page): Promise<Locator> {
  await page.locator('#complianceSharedCalendarOpenShareBtn').click({ timeout: UI_TIMEOUT });
  const overlay = shareOverlay(page);
  await expect(overlay.locator('#complianceSharedCalendarLinkPanel')).toBeVisible({ timeout: UI_TIMEOUT });
  return overlay;
}

/** "Luk": the overlay closes and the viewer stays. */
export async function closeShareOverlay(page: Page): Promise<void> {
  await shareOverlay(page).locator('#complianceSharedCalendarCloseBtn').click({ timeout: UI_TIMEOUT });
  await expect(shareOverlay(page), 'the overlay closes').toHaveCount(0, { timeout: UI_TIMEOUT });
  await expect(page.locator('#sharedCalendarGrid'), '"Luk" leaves the viewer open').toBeVisible({ timeout: UI_TIMEOUT });
}

/** A day cell of the calendar grid. */
export function calendarDay(page: Page, date: string): Locator {
  return page.locator(`#sharedCalendarGrid .shared-calendar-day[data-date="${date}"]`);
}

/** The entry of a day cell whose control text is exactly `control` (a month cell's text has its state first). */
export function calendarEntry(page: Page, date: string, control: string): Locator {
  return calendarDay(page, date).locator('.shared-calendar-entry')
    .filter({ hasText: new RegExp(`(^|\\s)${escapeRegExp(control)}\\s*$`) });
}

/** The checkbox of a set in the "Opsæt kalender" panel is clicked through its label (as a user does). */
export async function setSetChecked(page: Page, propertyId: number, setId: number, checked: boolean): Promise<void> {
  const panel = setsPanel(page, propertyId);
  const box = setCheckbox(page, propertyId, setId);
  const label = panel.locator('label', { has: page.locator(`#complianceSharedCalendarSet-${setId}`) });
  await expect(box, `set ${setId} is enabled in the panel`).toBeEnabled({ timeout: UI_TIMEOUT });
  if ((await box.isChecked({ timeout: UI_TIMEOUT })) !== checked) {
    await label.click({ timeout: UI_TIMEOUT });
  }
  await expect(box).toBeChecked({ checked, timeout: UI_TIMEOUT });
}

/** The "Opsæt kalender" panel of a property. */
export function setsPanel(page: Page, propertyId: number): Locator {
  return page.locator(`#complianceSharedCalendarSets-${propertyId}`);
}

/** A set's checkbox inside the property's "Opsæt kalender" panel. */
export function setCheckbox(page: Page, propertyId: number, setId: number): Locator {
  return setsPanel(page, propertyId).locator(`#complianceSharedCalendarSet-${setId}`);
}

// ---------------------------------------------------------------------------------------------------- the code

/**
 * Records the URL of every request `page` sends from now on (the code must never be in one). Only `urls` holds
 * them; nothing is printed.
 */
export function recordRequestUrls(page: Page): string[] {
  const urls: string[] = [];
  page.on('request', request => urls.push(request.url()));
  return urls;
}

/** Fails, without printing the code or a URL, when a recorded request URL holds the code. */
export function expectNoUrlCarries(urls: string[], code: string, what: string): void {
  expect(urls.length, `${what}: requests were recorded`).toBeGreaterThan(0);
  expect(urls.filter(url => url.includes(code)).length, `${what}: the number of request URLs holding the code`)
    .toBe(0);
}

/** Replaces the code in a text that is going into a failure message. */
function redact(text: string, code: string): string {
  return text.split(code).join('<code>');
}

/**
 * Of the browser errors recordBrowserErrors (compliance-control-sets.helpers.ts) recorded, the Angular ones (NG0100
 * ExpressionChanged... and the like) must be none; other console errors (a 404 the page expects) are not judged.
 */
export function expectNoAngularErrors(errors: string[], what: string, code = ''): void {
  const angular = errors.filter(e => /NG0\d{3}|ExpressionChangedAfterItHasBeenChecked/.test(e));
  expect(code ? angular.map(e => redact(e, code)) : angular, `${what}: Angular errors in the browser`).toEqual([]);
}

export interface PublicAnswer {
  status: number;
  contentLanguage: string | null;
  calendar: SharedCalendar | null;
  /** Whether the request held the code in its header and nowhere in its URL, and carried no Authorization. */
  codeOnlyInHeader: boolean;
}

function isPublicCallWith(r: Response, code: string): boolean {
  return isApi(r, 'GET', PUBLIC_CALENDAR_API) && r.request().headers()[CODE_HEADER] === code;
}

async function readPublicAnswer(response: Response, code: string): Promise<PublicAnswer> {
  const headers = response.request().headers();
  const text = await response.text();
  return {
    status: response.status(),
    contentLanguage: response.headers()['content-language'] ?? null,
    calendar: response.status() === 200 && text ? JSON.parse(text) : null,
    codeOnlyInHeader: headers[CODE_HEADER] === code && !response.url().includes(code) && !('authorization' in headers),
  };
}

/**
 * Opens /p/kalender#<code> in `page` and returns the page's first call. From about:blank, by `location.assign` inside
 * the page: no Playwright step and no navigation error names the URL.
 */
export async function openPublicCalendar(page: Page, code: string, what: string): Promise<PublicAnswer> {
  await leaveCurrentDocument(page);
  const answer = waitForApiResponse(page, `GET public/shared-calendar from the public page (${what})`,
    r => isPublicCallWith(r, code), API_TIMEOUT);
  ignoreUnhandledRejections(answer);
  await page.evaluate(url => {
    // Deferred, so the evaluation returns before its document goes.
    setTimeout(() => window.location.assign(url), 0);
  }, `${BASE_URL}${PUBLIC_CALENDAR_PATH}#${code}`);
  const read = await readPublicAnswer(await answer, code);
  await expect(page.locator('#sharedCalendarPublicPage'), 'the public page is shown').toBeVisible({ timeout: UI_TIMEOUT });
  return read;
}

/** Clicks [>] on the public page and returns its call for the next month. */
export async function publicNextMonth(page: Page, code: string, what: string): Promise<PublicAnswer> {
  const answer = waitForApiResponse(page, `GET public/shared-calendar for the next month (${what})`,
    r => isPublicCallWith(r, code), API_TIMEOUT);
  ignoreUnhandledRejections(answer);
  await page.locator('#sharedCalendarPublicPage #sharedCalendarNextBtn').click({ timeout: UI_TIMEOUT });
  return readPublicAnswer(await answer, code);
}

/** The public page shows "Linket virker ikke." and no calendar. */
export async function expectDeadLink(page: Page): Promise<void> {
  const dead = page.locator('#sharedCalendarPublicPage #sharedCalendarPublicDead');
  await expect(dead.locator('.empty-panel__title')).toHaveText(CALENDAR_TEXT.dead, { timeout: UI_TIMEOUT });
  await expect(dead.locator('.empty-panel__text')).toHaveText(CALENDAR_TEXT.deadText, { timeout: UI_TIMEOUT });
  await expect(page.locator('#sharedCalendar'), 'no calendar is shown').toHaveCount(0, { timeout: UI_TIMEOUT });
}
