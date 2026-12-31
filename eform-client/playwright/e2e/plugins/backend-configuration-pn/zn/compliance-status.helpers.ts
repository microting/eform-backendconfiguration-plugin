/**
 * Shared by the shard-zn specs of part 4 of the Compliance module: the "Status" tab (control sets, their tree and a
 * control's rounds) and "Udfør fra kontoret". Every wait is bounded (wait-helpers.ts) and every call the page makes is
 * awaited through waitForApiResponse, so a call that never arrives is named (plugin CLAUDE.md, "Playwright tests fail
 * fast").
 *
 * As in compliance-module.helpers.ts, the expected values are written out, not imported from the app, and the labels
 * are Danish, the test user's language.
 *
 * Seeding goes through the module's own API, as part 3's helpers do: a rollout of Microting's locked set "Miljøtilsyn"
 * to one property, the start of its control, "Skift startdato" on the control's task (the task list's own API, which
 * backfills one round per past month), and one round registered from the office. The one thing the API cannot do is
 * create a property and its worker; that goes through the plugin's pages (seedPropertiesAndWorkers).
 */
import { APIRequestContext, Locator, Page, Response, expect } from '@playwright/test';
import { BASE_URL, callOk } from '../archive-api-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, VANDSYSTEM, isApi, okBody } from './compliance-module.helpers';
import {
  MILJOETILSYN,
  PLANNING_ACTIONS_API,
  ROLLOUTS_API,
  SETS_API,
  STATE_NOT_STARTED,
  STATE_RUNNING,
  Planning,
  controlAt,
  localDate,
  planningOf,
  taskListOf,
  today,
} from './compliance-control-sets.helpers';

export const CONTROL_STATUS_API = `${MODULE_API}/control-status`;
export const STATUS_URL = `/plugins/${PLUGIN}/compliance-module/status`;
export const TASK_LIST_API = `/api/${PLUGIN}/task-list`;
export const ADHOC_API = `/api/${PLUGIN}/adhoc`;
export const ADHOC_URL = `/plugins/${PLUGIN}/adhoc-tasks`;

/** ControlPlanningAction.Start (CompliancePlanningModels.cs). */
const ACTION_START = 1;
/** ComplianceStatusService.EarliestFrom: the earliest "Fra" the server takes. */
export const EARLIEST_FROM = '2000-01-01';

/** The Danish UI texts the part 4 specs read (i18n/da.ts). */
export const STATUS_TEXT = {
  status: 'Status',
  done: 'Udført',
  notDone: 'Ikke udført',
  office: 'reg. af kontoret',
  officeTitle: 'Udfør fra kontoret',
  openInAdhoc: 'Åbn i Adhoc',
  deviation: 'Afvigelse',
  dash: '–',
};

// ---------------------------------------------------------------------------------------------------- models

export interface StatusNumbers {
  done: number;
  due: number;
  percent: number | null;
  notDone: number;
  /** P5: the done rounds the office registered ("Udført fra kontoret"). */
  officeDone: number;
  openFollowUps: number;
  controlPoints: number;
}

export interface StatusSetRow {
  setId: number;
  name: string;
  isLocked: boolean;
  propertyCount: number;
  numbers: StatusNumbers;
}

export interface StatusControl {
  linkId: number;
  name: string;
  numbers: StatusNumbers;
}

export interface StatusGroup {
  folderId: number;
  name: string;
  numbers: StatusNumbers;
  controls: StatusControl[];
  areas: { controls: StatusControl[] }[];
}

export interface StatusProperty {
  id: number;
  name: string;
  numbers: StatusNumbers;
  groups: StatusGroup[];
}

export interface StatusSet extends StatusSetRow {
  properties: StatusProperty[];
}

export interface StatusRound {
  complianceId: number;
  date: string;
  due: boolean;
  done: boolean;
  workerInitials: string | null;
  registeredByOffice: boolean;
  deviations: { fieldId: number; fieldLabel: string; text: string | null; adhocTaskId: number | null }[];
  canRegister: boolean;
}

export interface StatusRounds {
  linkId: number;
  controlName: string;
  propertyName: string;
  subControls: { fieldId: number; label: string }[];
  rounds: StatusRound[];
}

export interface OfficeField {
  fieldId: number;
  label: string;
  fieldType: string;
  required: boolean;
  officeCanFill: boolean;
  options: { key: string; text: string }[];
}

export interface OfficeForm {
  complianceId: number;
  propertyName: string;
  controlName: string;
  plannedDate: string;
  defaultWorkerSiteId: number | null;
  workers: { siteId: number; name: string }[];
  fields: OfficeField[];
  alreadyRegistered: boolean;
}

export interface OfficeResult {
  caseId: number;
  followUpTaskIds: number[];
  alreadyRegistered: boolean;
  warnings: string[];
}

// ---------------------------------------------------------------------------------------------------- small helpers

/** The `from` and `to` a control-status call carried. */
export function periodOf(response: Response): { from: string | null; to: string | null } {
  const params = new URL(response.url()).searchParams;
  return { from: params.get('from'), to: params.get('to') };
}

export function isStatusList(r: Response): boolean {
  return isApi(r, 'GET', CONTROL_STATUS_API);
}

export function isStatusSet(r: Response, setId: number): boolean {
  return isApi(r, 'GET', `${CONTROL_STATUS_API}/sets/${setId}`);
}

export function isStatusRounds(r: Response, linkId: number): boolean {
  return isApi(r, 'GET', `${CONTROL_STATUS_API}/controls/${linkId}/rounds`);
}

export function officeRegistrationApi(complianceId: number): string {
  return `${CONTROL_STATUS_API}/rounds/${complianceId}/office-registration`;
}

/** "yyyy-MM-dd" (or a date-time) as the pages show a date: "dd-MM-yyyy". */
export function shownDate(value: string): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(value);
  expect(match, `"${value}" is a date`).not.toBeNull();
  return `${match![3]}-${match![2]}-${match![1]}`;
}

/** The first day of the month `months` back, as "yyyy-MM-dd" in the runner's zone. */
export function firstOfMonthsAgo(months: number, now = new Date()): string {
  return localDate(new Date(now.getFullYear(), now.getMonth() - months, 1));
}

/** The tone the page gives a percentage (statusTone): 95 and over green, 85 to 94 yellow, under 85 red. */
export function toneOf(percent: number | null): string {
  if (percent == null) {
    return 'neutral';
  }
  if (percent >= 95) {
    return 'success';
  }
  return percent >= 85 ? 'warning' : 'error';
}

/** The initials the Status tab shows for a worker: first letter of the first and of the last word of the name. */
export function initialsOf(name: string, surname: string): string {
  return `${name[0]}${surname[0]}`.toUpperCase();
}

// ---------------------------------------------------------------------------------------------------- API reads

export async function statusSetsViaApi(request: APIRequestContext, token: string, from: string,
  to: string): Promise<StatusSetRow[]> {
  return (await callOk(request, 'GET', `${CONTROL_STATUS_API}?from=${from}&to=${to}`, token,
    'reading the control status', { timeout: SLOW_API_TIMEOUT })).model ?? [];
}

export async function statusRoundsViaApi(request: APIRequestContext, token: string, linkId: number, from: string,
  to: string): Promise<StatusRounds> {
  return (await callOk(request, 'GET', `${CONTROL_STATUS_API}/controls/${linkId}/rounds?from=${from}&to=${to}`, token,
    `reading the rounds of control ${linkId}`, { timeout: SLOW_API_TIMEOUT })).model;
}

// ---------------------------------------------------------------------------------------------------- seeding

export interface SeedOptions {
  propertyId: number;
  propertyName: string;
  /** A worker group with live members on the property. */
  groupId: number;
  rolloutName: string;
}

export interface StatusSeed {
  setId: number;
  propertyId: number;
  linkId: number;
  /** The first day of the month the control's task was moved back to. */
  backdatedTo: string;
  /** The rounds that were due and not done after the backdate, newest first. */
  dueRounds: StatusRound[];
}

/** The id of Microting's locked "Miljøtilsyn". */
export async function lockedSetId(request: APIRequestContext, token: string): Promise<number> {
  const sets = (await callOk(request, 'GET', SETS_API, token, 'listing the control sets')).model ?? [];
  const matches = sets.filter((s: { name: string; isLocked: boolean }) => s.name === MILJOETILSYN && s.isLocked);
  expect(matches, `one locked set named ${MILJOETILSYN}`).toHaveLength(1);
  return matches[0].id;
}

/**
 * Rolls "Miljøtilsyn" out to the property (a new rollout, or the set's own rollout with the property added) and runs
 * it for that property only. Returns the control the rollout made there ("Vandsystem", on the property itself).
 */
export async function rollOut(request: APIRequestContext, token: string, o: SeedOptions & { setId: number }): Promise<Planning> {
  const { setId, propertyId, propertyName, groupId, rolloutName } = o;
  // The property names its own group: a reused rollout's default group may be another spec's.
  const property = { propertyId, propertyName, workerTagId: groupId, groupHasMembers: true };
  const existing = ((await callOk(request, 'GET', ROLLOUTS_API, token, 'listing the rollouts')).model ?? [])
    .find((r: { controlSetId: number }) => r.controlSetId === setId);
  let rolloutId: number;
  if (existing) {
    const model = (await callOk(request, 'GET', `${ROLLOUTS_API}/${existing.id}`, token,
      `reading rollout ${existing.id}`)).model;
    model.defaultStartDate = today();
    model.properties = [...model.properties, property];
    await callOk(request, 'PUT', `${ROLLOUTS_API}/${existing.id}`, token, `adding ${propertyName} to rollout ${existing.id}`,
      { data: model, timeout: SLOW_API_TIMEOUT });
    rolloutId = existing.id;
  } else {
    // The dialog's own defaults: 7 o'clock, one hour, the start date today.
    rolloutId = (await callOk(request, 'POST', ROLLOUTS_API, token, 'creating the rollout', {
      data: {
        id: 0, controlSetId: setId, name: rolloutName, defaultStartDate: today(), defaultWorkerTagId: groupId,
        startHour: 7, duration: 1, properties: [property],
      },
      timeout: SLOW_API_TIMEOUT,
    })).model;
  }
  expect(rolloutId, 'the rollout id').toBeGreaterThan(0);
  const run = (await callOk(request, 'POST', `${ROLLOUTS_API}/${rolloutId}/runs`, token, 'starting the run',
    { data: {}, timeout: SLOW_API_TIMEOUT })).model;
  // The run creates the control's task through the SDK.
  const result = (await callOk(request, 'POST', `${ROLLOUTS_API}/${rolloutId}/runs/${run.runId}/properties/${propertyId}`,
    token, `running ${propertyName}`, { data: {}, timeout: SLOW_API_TIMEOUT * 2 })).model;
  expect({ failed: result.failed, messages: result.messages }, `the run of ${propertyName} failed nowhere`)
    .toEqual({ failed: 0, messages: [] });
  expect(result.new + result.unchanged, `the run made or kept the control on ${propertyName}`).toBe(1);
  return planningOf(request, token, propertyId);
}

/**
 * Turns the control on the property into a started control with past rounds: the rollout, "Start", and "Skift
 * startdato" two months back on the control's task. The task list's own backfill makes one round and one SDK case per
 * past occurrence; the rounds before today are due and, with nobody having done them, "Ikke udført".
 *
 * Fails here, with the rounds named, when fewer than two rounds are due: the specs need one to register in the
 * background and one to register from the page.
 */
export async function seedRunningControl(request: APIRequestContext, token: string,
  o: SeedOptions): Promise<StatusSeed> {
  const { propertyId, propertyName } = o;
  const setId = await lockedSetId(request, token);
  const planning = await rollOut(request, token, { ...o, setId });
  const control = controlAt(planning, null);
  expect(control.name, 'the control the rollout made').toBe(VANDSYSTEM.name);
  expect(control.state, 'the new control is "Ikke startet"').toBe(STATE_NOT_STARTED);

  const started = (await callOk(request, 'POST', PLANNING_ACTIONS_API, token, 'starting the control', {
    data: { action: ACTION_START, linkIds: [control.linkId] },
    timeout: SLOW_API_TIMEOUT,
  })).model ?? [];
  expect(started.filter((r: { success: boolean }) => !r.success), 'no control refused "Start"').toEqual([]);
  expect(controlAt(await planningOf(request, token, propertyId), null).state, 'the control runs').toBe(STATE_RUNNING);

  const tasks = (await taskListOf(request, token, [propertyId])).filter(t => t.title === VANDSYSTEM.name);
  expect(tasks, `one task named ${VANDSYSTEM.name} on ${propertyName}`).toHaveLength(1);
  const backdatedTo = firstOfMonthsAgo(2);
  const body = { taskIds: [tasks[0].id], startDate: `${backdatedTo}T00:00:00.000Z` };
  const preview = (await callOk(request, 'POST', `${TASK_LIST_API}/change-start-date/preview`, token,
    'previewing "Skift startdato"', { data: body, timeout: SLOW_API_TIMEOUT })).model;
  expect(preview.overdueToCreate, 'moving the start two months back promises past rounds').toBeGreaterThanOrEqual(2);
  await callOk(request, 'POST', `${TASK_LIST_API}/change-start-date`, token, '"Skift startdato"',
    { data: body, timeout: SLOW_API_TIMEOUT * 2 });

  const rounds = await statusRoundsViaApi(request, token, control.linkId, EARLIEST_FROM, today());
  const dueRounds = rounds.rounds.filter(r => r.due && !r.done);
  expect(dueRounds.filter(r => r.canRegister).length,
    `at least two due, registrable rounds after "Skift startdato" (rounds: ${JSON.stringify(rounds.rounds)})`)
    .toBeGreaterThanOrEqual(2);
  return { setId, propertyId, linkId: control.linkId, backdatedTo, dueRounds };
}

/**
 * The two rounds the specs use, by their date and not by the order the API lists them: the oldest registrable due
 * round is registered in the setup (the done one), the newest is left for the page (the missed one).
 */
export function pickRounds(dueRounds: StatusRound[]): { done: StatusRound; missed: StatusRound } {
  const key = (r: StatusRound) => `${r.date.slice(0, 10)}#${String(r.complianceId).padStart(12, '0')}`;
  const registrable = dueRounds.filter(r => r.canRegister).sort((a, b) => key(a).localeCompare(key(b)));
  expect(registrable.length, 'two registrable due rounds').toBeGreaterThanOrEqual(2);
  return { done: registrable[0], missed: registrable[registrable.length - 1] };
}

/** What an office registration answers for one field: a value the field accepts, or null for an optional one. */
function answerFor(field: OfficeField): string | null {
  if (!field.officeCanFill) {
    return null;
  }
  switch (field.fieldType) {
    case 'Number':
      // Inside the template's 0 to 300, so no rule fires.
      return '12';
    case 'CheckBox':
      return field.required ? 'checked' : null;
    case 'SingleSelect':
    case 'MultiSelect':
      return field.required ? field.options[0]?.key ?? null : null;
    case 'Date':
      return field.required ? today() : null;
    default:
      return field.required ? 'ok' : null;
  }
}

/** Registers a round from the office through the API, for the round's default worker (else the first one). */
export async function registerRoundViaApi(request: APIRequestContext, token: string,
  complianceId: number): Promise<OfficeResult> {
  const form: OfficeForm = (await callOk(request, 'GET', officeRegistrationApi(complianceId), token,
    `reading the office form of round ${complianceId}`, { timeout: SLOW_API_TIMEOUT })).model;
  expect(form.alreadyRegistered, `round ${complianceId} is not registered yet`).toBe(false);
  const siteId = form.defaultWorkerSiteId ?? form.workers[0]?.siteId;
  expect(siteId, `round ${complianceId} offers a worker`).toBeGreaterThan(0);
  const result = (await callOk(request, 'POST', officeRegistrationApi(complianceId), token,
    `registering round ${complianceId} from the office`, {
      data: {
        siteId,
        doneDate: today(),
        note: null,
        answers: form.fields.map(f => ({ fieldId: f.fieldId, value: answerFor(f), deviation: false, deviationNote: null })),
      },
      timeout: SLOW_API_TIMEOUT * 2,
    })).model as OfficeResult;
  expect(result.followUpTaskIds, 'no deviation, no follow-up').toEqual([]);
  return result;
}

// ---------------------------------------------------------------------------------------------------- the Status page

export function setRows(page: Page): Locator {
  return page.locator('#complianceStatusTable tbody tr[data-level="set"]');
}

export function setRow(page: Page, setId: number): Locator {
  return page.locator(`#complianceStatusTable tr[data-level="set"][data-set-id="${setId}"]`);
}

export function propertyRow(page: Page, propertyId: number): Locator {
  return page.locator(`#complianceStatusTable tr[data-level="property"][data-property-id="${propertyId}"]`);
}

export function controlRow(page: Page, linkId: number): Locator {
  return page.locator(`#complianceStatusTable tr[data-level="control"][data-link-id="${linkId}"]`);
}

export function roundRow(page: Page, complianceId: number): Locator {
  return page.locator(`#complianceStatusRoundsPanel .status-round[data-compliance-id="${complianceId}"]`);
}

/**
 * Arms the wait for a call the page makes and returns what to await once the action that causes it has been made: the
 * response and the model of its OperationDataResult (failing with the status and body when it is not a successful
 * one). Arm every call before the action, so an answer that comes quickly is not missed.
 */
export function armApiCall<T = any>(page: Page, what: string, predicate: (r: Response) => boolean,
  timeout = SLOW_API_TIMEOUT): () => Promise<{ response: Response; model: T }> {
  const wait = waitForApiResponse(page, what, predicate, timeout);
  ignoreUnhandledRejections(wait);
  return async () => {
    const response = await wait;
    return { response, model: (await okBody(response, what)).model as T };
  };
}

/** {@link armApiCall}, the action, and the awaited answer. */
export async function expectApiCall<T = any>(page: Page, what: string, predicate: (r: Response) => boolean,
  act: () => Promise<unknown>, timeout = SLOW_API_TIMEOUT): Promise<{ response: Response; model: T }> {
  const answer = armApiCall<T>(page, what, predicate, timeout);
  await act();
  return answer();
}

/**
 * Opens "Status" by URL and returns the set list the page read (År til dato, 1 January to today), once the table shows
 * exactly those sets.
 */
export async function openStatusPage(page: Page): Promise<{ sets: StatusSetRow[]; from: string | null; to: string | null }> {
  await leaveCurrentDocument(page);
  // The SDK reads the form names and states.
  const { response, model } = await expectApiCall<StatusSetRow[]>(page, 'GET compliance-module/control-status on Status',
    isStatusList, () => page.goto(`${BASE_URL}${STATUS_URL}`, { timeout: API_TIMEOUT }));
  const sets = model ?? [];
  await expect(page.locator('#complianceStatusTitle')).toHaveText('Egenkontrol', { timeout: UI_TIMEOUT });
  await expect(setRows(page), 'the table shows the sets the page read').toHaveCount(sets.length, { timeout: UI_TIMEOUT });
  return { sets, ...periodOf(response) };
}

/**
 * From the opened Status page: the period from 2000 (so the backdated rounds are in it whatever the day), the seeded
 * set's own page opened (a child route `status/<setId>`, carrying the period; its property and group rows are open
 * by themselves), and the control's rounds in the panel. Returns the rounds the page read.
 */
export async function drillDownToRounds(page: Page, s: StatusSeed, propertyName: string): Promise<StatusRounds> {
  await page.locator('#complianceStatusPeriod').selectOption('custom', { timeout: UI_TIMEOUT });
  // Choosing "Valgfri periode" reads nothing; a new "Fra" does.
  await expectApiCall(page, `GET control-status from ${EARLIEST_FROM}`,
    r => isStatusList(r) && periodOf(r).from === EARLIEST_FROM && periodOf(r).to === today(),
    () => page.locator('#complianceStatusFrom').fill(EARLIEST_FROM, { timeout: UI_TIMEOUT }));

  const toggle = page.locator(`#complianceStatusToggle-${s.setId}`);
  const { model: tree } = await expectApiCall<StatusSet>(page, `GET control-status/sets/${s.setId}`,
    r => isStatusSet(r, s.setId) && periodOf(r).from === EARLIEST_FROM, () => toggle.click({ timeout: UI_TIMEOUT }));
  await expect(page, 'the set opens on its own page').toHaveURL(new RegExp(`${STATUS_URL}/${s.setId}\\?`),
    { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceStatusBack'), 'with the way back to all controls').toBeVisible({ timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceStatusKpiDone'), 'the KPI tile: controls done').toHaveText(String(tree.numbers.done),
    { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceStatusKpiNotDone'), 'the KPI tile: missing').toHaveText(String(tree.numbers.notDone),
    { timeout: UI_TIMEOUT });
  const mine = tree.properties.find(p => p.id === s.propertyId);
  expect(mine, `the set lists ${propertyName}`).toBeTruthy();
  const group = mine!.groups.find(g => g.controls.some(c => c.linkId === s.linkId));
  expect(group, 'the control sits on the property itself, under its control area').toBeTruthy();
  const property = propertyRow(page, s.propertyId);
  await expect(property.locator(`#complianceStatusPropertyToggle-${s.propertyId}`))
    .toHaveAttribute('aria-expanded', 'true', { timeout: UI_TIMEOUT });
  await expect(page.locator(`#complianceStatusGroupToggle-${s.propertyId}-${group!.folderId}`))
    .toHaveAttribute('aria-expanded', 'true', { timeout: UI_TIMEOUT });
  await expectNumbers(property, mine!.numbers, propertyName);

  const { model: rounds } = await expectApiCall<StatusRounds>(page, `GET the rounds of control ${s.linkId}`,
    r => isStatusRounds(r, s.linkId) && periodOf(r).from === EARLIEST_FROM,
    () => page.locator(`#complianceStatusDone-${s.linkId}`).click({ timeout: UI_TIMEOUT }));
  await expect(page.locator('#complianceStatusRoundsPanel')).toBeVisible({ timeout: UI_TIMEOUT });
  return rounds;
}

/** A round the panel shows as done: the date, "Udført", the worker's initials and, when the office did it, the mark. */
export async function expectDoneRound(page: Page, round: StatusRound, initials: string, byOffice: boolean): Promise<void> {
  const row = roundRow(page, round.complianceId);
  await expect(row.locator('.status-round__date')).toHaveText(shownDate(round.date), { timeout: UI_TIMEOUT });
  await expect(row.locator('.status-round__chip')).toHaveText(STATUS_TEXT.done, { timeout: UI_TIMEOUT });
  await expect(row.locator('.status-round__initials')).toHaveText(initials, { timeout: UI_TIMEOUT });
  await expect(row.locator('.status-round__office')).toHaveCount(byOffice ? 1 : 0, { timeout: UI_TIMEOUT });
  if (byOffice) {
    await expect(row.locator('.status-round__office')).toHaveText(STATUS_TEXT.office, { timeout: UI_TIMEOUT });
  }
  await expect(row.locator('[id^="complianceStatusRegister-"]'), 'a done round cannot be registered again')
    .toHaveCount(0, { timeout: UI_TIMEOUT });
}

/** A round the panel shows as missed: "Ikke udført" with the button that opens "Udfør fra kontoret", and nobody's mark. */
export async function expectOpenRound(page: Page, round: StatusRound): Promise<void> {
  const row = roundRow(page, round.complianceId);
  await expect(row.locator('.status-round__chip')).toContainText(STATUS_TEXT.notDone, { timeout: UI_TIMEOUT });
  await expect(row.locator(`#complianceStatusRegister-${round.complianceId}`)).toBeVisible({ timeout: UI_TIMEOUT });
  await expect(row.locator('.status-round__initials')).toHaveCount(0, { timeout: UI_TIMEOUT });
  await expect(row.locator('.status-round__office')).toHaveCount(0, { timeout: UI_TIMEOUT });
}

/** A row's number cells, against the numbers the server gave. */
export async function expectNumbers(row: Locator, numbers: StatusNumbers, what: string): Promise<void> {
  const cell = (i: number) => row.locator('td').nth(i);
  await expect(row, `${what}: the row's tone`).toHaveAttribute('data-tone', toneOf(numbers.percent),
    { timeout: UI_TIMEOUT });
  if (numbers.percent == null) {
    await expect(cell(4), `${what}: no percent while nothing fell due`).toHaveText(STATUS_TEXT.dash,
      { timeout: UI_TIMEOUT });
  } else {
    await expect(cell(3), `${what}: Udført`).toContainText(`${numbers.done}/${numbers.due}`, { timeout: UI_TIMEOUT });
    await expect(cell(4), `${what}: Udført %`).toHaveText(`${numbers.percent} %`, { timeout: UI_TIMEOUT });
  }
  if (numbers.notDone > 0) {
    await expect(cell(5), `${what}: Ikke udført`).toContainText(new RegExp(`^\\s*${numbers.notDone}\\b`),
      { timeout: UI_TIMEOUT });
  } else {
    await expect(cell(5), `${what}: nothing not done`).toHaveText(STATUS_TEXT.dash, { timeout: UI_TIMEOUT });
  }
  // P5: Udført fra kontoret before Åbne opf.; the open follow-ups sit in a chip after its "pending" icon.
  await expect(cell(6), `${what}: Udført fra kontoret`).toHaveText(numbers.officeDone > 0 ? String(numbers.officeDone)
    : STATUS_TEXT.dash, { timeout: UI_TIMEOUT });
  await expect(cell(7), `${what}: Åbne opf.`).toHaveText(numbers.openFollowUps > 0
    ? new RegExp(`^\\s*pending\\s*${numbers.openFollowUps}\\s*$`) : STATUS_TEXT.dash, { timeout: UI_TIMEOUT });
}

// ---------------------------------------------------------------------------------------------------- raw answers

/** One API call's status and body text, without any expectation: the switched-off spec compares both states. */
export async function rawAnswer(request: APIRequestContext, method: 'GET' | 'POST', url: string, token: string,
  data?: unknown): Promise<{ status: number; text: string }> {
  const res = await request.fetch(`${BASE_URL}${url}`, {
    method,
    data,
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    timeout: SLOW_API_TIMEOUT,
  });
  return { status: res.status(), text: await res.text() };
}
