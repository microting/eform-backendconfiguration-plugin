import { Browser, Locator, Page, Response, expect } from '@playwright/test';
import { LoginPage } from '../../Page objects/Login.page';
import { MyEformsPage } from '../../Page objects/MyEforms.page';
import { generateRandmString } from '../../helper-functions';
import { CalendarUiEnhancementsPage } from './calendar-ui-enhancements.page';
import { TaskListPage, stepDatepickerMonth } from './task-list.page';
import { BackendConfigurationPropertiesPage } from './BackendConfigurationProperties.page';
import { dialogReady } from './dialog-helpers';
import {
  BackendConfigurationPropertyWorkersPage,
  WorkerRowObject,
} from './BackendConfigurationPropertyWorkers.page';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from './wait-helpers';

/**
 * Real past compliance history, produced by production code (#1531 follow-up).
 *
 * CI runs with `skipCloudDeploy=true` and no background services, and the
 * calendar refuses a past start date, so nothing ever becomes overdue on its
 * own. This fixture creates a weekly task TODAY through the UI and then moves
 * the series back in time with the task list's batch action "Skift startdato"
 * (`POST task-list/change-start-date`), which backfills every past occurrence
 * through `EventDeployService.EnsureComplianceForOccurrenceAsync` — the same
 * path production takes. No SQL touches `Compliances` or `Cases`.
 *
 * The task runs on its own eForm, created from core's `XMLForEform`, whose
 * fields are all non-mandatory: the calendar's default eForm has mandatory
 * fields, which is why `p/calendar-complete.spec.ts` cannot save a completion.
 * With this eForm the Detaljer complete dialog saves with no answers at all.
 *
 * The task also gets its own report headline, created in the task list's
 * "Skift rapportoverskrift" dialog: Rapport lists only tasks with a headline
 * (#1301), and a fresh CI database has no planning tags at all, so without it
 * the task would never reach Rapport.
 *
 * The catch-up on compliance list reads is throttled per property for 10
 * minutes. Every fixture owns its property, so its first read is never
 * throttled, and the backfill inside change-start-date does not depend on it;
 * no other spec may share a fixture's property.
 *
 * Reference implementation: `i/task-list-eform-change-overdue-compliance.spec.ts`.
 */

const BASE_URL = 'http://localhost:4200';
export const COMPLIANCE_URL = `${BASE_URL}/plugins/backend-configuration-pn/compliance-report`;

// Danish labels (BackendConfiguration da.ts), matched as in the OEC spec.
export const LABEL_CHANGE_START_DATE = /Skift startdato/;
export const LABEL_CHANGE_EFORM = /Skift eForm/;
export const LABEL_CHANGE_REPORT_HEADLINE = /Skift rapportoverskrift/;
export const LABEL_PERIOD_12_MONTHS = /^\s*12 mdr\.\s*$/;

/** The Detaljer/Rapport status control: fixture name → API value and Danish label. */
export const STATUS_FILTER = {
  'not-done': { api: 'open', label: /^\s*Ikke udførte opgaver\s*$/ },
  done: { api: 'done', label: /^\s*Udførte opgaver\s*$/ },
  all: { api: 'all', label: /^\s*Alle opgaver\s*$/ },
} as const;
export type DetailsStatus = keyof typeof STATUS_FILTER;

export interface HistoryFixture {
  propertyName: string;
  taskTitle: string;
  eformLabel: string;
  /** "first surname" — what the complete dialog's worker select shows. */
  workerName: string;
  workerFirstName: string;
  workerSurname: string;
  /** The task's report headline (a PlanningTag created by `seedHistory`): its Rapport section's heading. */
  headline: string;
  /** The backdated start date as the task list renders it (dd-MM-yyyy); empty until `seedHistory`. */
  backdatedTo: string;
}

/** The `ComplianceReportRowModel` fields the history specs read (`POST compliance-report/index`). */
export interface DetailsRow {
  complianceId: number;
  title: string;
  /** yyyy-MM-dd. A completed row is placed on its Copenhagen done date (#1370). */
  taskDate: string;
  completed: boolean;
  doneAt: string | null;
  propertyId: number;
  propertyName: string;
  sdkCaseId: number;
  eformId: number | null;
  planningId: number;
  checkListId: number | null;
  isProjected: boolean;
}

/** One `ComplianceReportOverviewRowModel` (`POST compliance-report/overview`). */
export interface OverviewRow {
  propertyId: number;
  propertyName: string | null;
  total: number;
  done: number;
  overdue: number;
  dueTotal: number;
  dueDone: number;
  compliancePct: number | null;
}

export function escapeRegExp(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

/** Whole-text match tolerant of Angular's padding — a RegExp `hasText` sees the RAW text. */
export function exactText(value: string): RegExp {
  return new RegExp(`^\\s*${escapeRegExp(value)}\\s*$`);
}

/** yyyy-MM-dd of `d` in the runner's local zone. */
export function isoDate(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

/**
 * The `dateFrom` the page sends for "12 mdr.": today minus 12 months, clamped at
 * month ends — the page's `addClampedMonths(today, -12)`. Computed in the
 * runner's local zone, like the browser on the same runner.
 */
export function twelveMonthsAgoIso(): string {
  const d = new Date();
  d.setHours(0, 0, 0, 0);
  const targetMonth = d.getMonth() - 12;
  d.setMonth(targetMonth);
  if (d.getMonth() !== ((targetMonth % 12) + 12) % 12) {
    d.setDate(0);
  }
  return isoDate(d);
}

/** yyyy-MM-dd of an instant in Europe/Copenhagen, the zone the server dates occurrences in (#1374). */
export function copenhagenDate(instant: Date): string {
  // en-CA formats as yyyy-MM-dd.
  return new Intl.DateTimeFormat('en-CA', {
    timeZone: 'Europe/Copenhagen',
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).format(instant);
}

/** Today in Europe/Copenhagen (yyyy-MM-dd) — never the runner's UTC date. */
export function todayCopenhagen(): string {
  return copenhagenDate(new Date());
}

/** Asserts a 2xx response whose body carries `success: true`, and returns the parsed body. */
export async function expectApiSuccess(response: Response, what: string): Promise<any> {
  expect(response.ok(), `${what} must return 2xx`).toBeTruthy();
  const body = await response.json();
  expect(body?.success, `${what} must succeed: ${JSON.stringify(body?.message ?? '')}`).toBe(true);
  return body;
}

/** Opens a page-level mtx-select and picks the option whose label matches `label`. */
export async function pickFilterOption(page: Page, selectId: string, label: RegExp): Promise<void> {
  await page.locator(selectId).click({ timeout: UI_TIMEOUT });
  await page.locator('.ng-dropdown-panel .ng-option').filter({ hasText: label }).click({ timeout: UI_TIMEOUT });
  // `.ng-value-label`, never `.ng-value` (whose innerText carries the × glyph).
  await expect(page.locator(`${selectId} .ng-value-label`)).toHaveText(label, { timeout: UI_TIMEOUT });
}

/** A POST to `compliance-report/<endpoint>` whose JSON body satisfies `matches`. */
export function isCompliancePost(r: Response, endpoint: string, matches: (body: any) => boolean): boolean {
  if (!r.url().includes(`/api/backend-configuration-pn/compliance-report/${endpoint}`)
    || r.request().method() !== 'POST') {
    return false;
  }
  try {
    return matches(r.request().postDataJSON());
  } catch {
    return false;
  }
}

/** The complete dialog's `POST calendar/tasks/{id}/prepare-complete`. */
export function isPrepareComplete(r: Response): boolean {
  return (
    /\/api\/backend-configuration-pn\/calendar\/tasks\/\d+\/prepare-complete/.test(r.url())
    && r.request().method() === 'POST'
  );
}

/** Loads the Compliance page and waits for its filter bar. Arm response waits before calling it. */
export async function openCompliancePage(page: Page): Promise<void> {
  await page.goto(COMPLIANCE_URL, { timeout: API_TIMEOUT });
  await page.locator('#complianceFilterProperty').waitFor({ state: 'visible', timeout: SLOW_API_TIMEOUT });
}

/** Switches the Compliance page to Detaljer or Rapport. */
export async function selectComplianceMode(page: Page, mode: 'details' | 'report'): Promise<void> {
  const toggle = page.locator(`#complianceMode-${mode}`);
  await toggle.click({ timeout: UI_TIMEOUT });
  await expect(toggle).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
}

/** One `ComplianceReportCaseModel` — a Rapport row (`POST compliance-report/eform-columns`). */
export interface ReportCase {
  complianceId: number;
  sdkCaseId: number;
  propertyId: number;
  propertyName: string;
  title: string;
  taskDate: string;
  completed: boolean;
}

/** One `ComplianceReportHeadlineGroupModel`: a Rapport section, one table per eForm under it. */
export interface ReportGroup {
  headlineTagId: number | null;
  headlineName: string | null;
  tagsCaption: string;
  templates: { checkListId: number; checkListName: string; cases: ReportCase[] }[];
}

/** Every row of a Rapport response, across its sections and their eForm tables. */
export function reportCases(groups: ReportGroup[]): ReportCase[] {
  return groups.flatMap(g => (g.templates ?? []).flatMap(t => t.cases ?? []));
}

/** A Rapport section, addressed by its `data-section-key` (`h{headlineTagId}`, compliance-report-sections.ts). */
export function reportSection(page: Page, headlineTagId: number): Locator {
  return page.locator(`#complianceCasesRoot section.compliance-report__section[data-section-key="h${headlineTagId}"]`);
}

// ---------------------------------------------------------------------------
// Fixture lifecycle
// ---------------------------------------------------------------------------

/** Fictional names for one fixture; nothing is created yet and `backdatedTo` is empty. */
export function newHistoryFixture(rand: string): HistoryFixture {
  const workerFirstName = `CH${rand}`;
  const workerSurname = 'Medarbejder';
  return {
    propertyName: `CH Ejendom ${rand}`,
    taskTitle: `CH Opgave ${rand}`,
    eformLabel: `CH eForm ${rand}`,
    workerName: `${workerFirstName} ${workerSurname}`,
    workerFirstName,
    workerSurname,
    headline: `CH Overskrift ${rand}`,
    backdatedTo: '',
  };
}

/**
 * Builds the history through the UI: eForm (core My eForms), property and worker
 * (SDK site provisioning), a weekly calendar task, "Skift eForm" onto the eForm,
 * "Skift rapportoverskrift" onto a headline created in that dialog, then
 * "Skift startdato" `monthsBack` months back, whose synchronous backfill
 * (`EnsureComplianceForOccurrenceAsync`) writes one Compliance row + SDK case per
 * past occurrence. Expects a logged-in page. Sets `fx.backdatedTo`.
 */
export async function seedHistory(page: Page, fx: HistoryFixture, monthsBack: number): Promise<void> {
  // 1. The eForm. `/` is My eForms; XMLForEform has no mandatory field.
  await page.goto(BASE_URL, { timeout: API_TIMEOUT });
  await new MyEformsPage(page).createNewEform(fx.eformLabel);

  // 2. Property and worker.
  const propertiesPage = new BackendConfigurationPropertiesPage(page);
  await propertiesPage.goToProperties();
  await propertiesPage.createProperty({
    name: fx.propertyName,
    chrNumber: generateRandmString(5),
    address: generateRandmString(5),
    cvrNumber: '1111111',
  });
  const workersPage = new BackendConfigurationPropertyWorkersPage(page);
  await workersPage.goToPropertyWorkers();
  await workersPage.create({
    name: fx.workerFirstName,
    surname: fx.workerSurname,
    language: 'Dansk',
    properties: [fx.propertyName],
    workerEmail: `${fx.workerFirstName.toLowerCase()}@example.com`,
  });

  // 3. A weekly task, created as of today (the calendar refuses a past slot).
  const calendarPage = new CalendarUiEnhancementsPage(page);
  await calendarPage.goToCalendar();
  // selectProperty waits for the boards + week responses itself.
  await calendarPage.selectProperty(fx.propertyName);
  await calendarPage.openCreateModalAtSlot(0, 9);
  // Weekly BEFORE the rest of the form: fillAndSaveEvent saves as its last step.
  await calendarPage.selectRepeatPreset('weeklyOne');
  await calendarPage.fillAndSaveEvent(fx.taskTitle);

  const taskListPage = new TaskListPage(page);
  await taskListPage.goto();
  await taskListPage.search(fx.taskTitle);
  await expect(taskListPage.row(fx.taskTitle)).toBeVisible({ timeout: API_TIMEOUT });

  // 4. "Skift eForm" BEFORE the backdate, so the backfilled cases use the new eForm.
  // The dialog gets a copy of the page's eForm list as it is when it opens, and that list loads apart from the
  // tasks: opened first, it stays empty and the new eForm never shows (seen in CI on zm). The row's eForm cell
  // is resolved from the same list, so a label in it means the list is there.
  await expect(taskListPage.columnCell(fx.taskTitle, 'eform'), 'the page has loaded its eForm list')
    .toHaveText(/\S/, { timeout: API_TIMEOUT });
  await taskListPage.selectRow(fx.taskTitle);
  await taskListPage.pickBatchAction(LABEL_CHANGE_EFORM);
  await taskListPage.selectModalOption('batchEformSelect', exactText(fx.eformLabel));
  // Phase 1: submit only reveals the confirmation; phase 2: confirm posts.
  await taskListPage.submitModal();
  await expect(page.locator('#batchEformConfirmText')).toBeVisible({ timeout: UI_TIMEOUT });
  const changeEform = waitForApiResponse(
    page,
    'POST task-list/change-eform',
    r => r.url().endsWith('/api/backend-configuration-pn/task-list/change-eform') && r.request().method() === 'POST',
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(changeEform);
  await taskListPage.confirmModal();
  await expectApiSuccess(await changeEform, 'change-eform');
  await taskListPage.waitForModalClosed();
  await expect(taskListPage.columnCell(fx.taskTitle, 'eform')).toHaveText(exactText(fx.eformLabel), {
    timeout: API_TIMEOUT,
  });

  // 5. "Skift rapportoverskrift" onto a NEW headline, created in the dialog (RH3 in
  // j/task-list-batch-report-headline.spec.ts). BEFORE the backdate: change-start-date
  // round-trips the headline (BuildUpdateModel carries ItemPlanningTagId), so the
  // backfill runs on a task that already has it, and no later task edit can touch
  // the backfilled history.
  await taskListPage.selectRow(fx.taskTitle);
  await taskListPage.pickBatchAction(LABEL_CHANGE_REPORT_HEADLINE);
  const headlineSelect = page.locator('#batchReportHeadlineSelect');
  await dialogReady(page, headlineSelect);
  await headlineSelect.click({ timeout: UI_TIMEOUT });
  await page.locator('.ng-dropdown-panel').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  const tagCreated = waitForApiResponse(
    page,
    'POST items-planning-pn/tags (the new report headline)',
    r => /\/api\/items-planning-pn\/tags$/.test(r.url().split('?')[0]) && r.request().method() === 'POST',
    API_TIMEOUT
  );
  ignoreUnhandledRejections(tagCreated);
  // pressSequentially, not fill(): ng-select's addTag path listens to key events.
  await headlineSelect.locator('input').pressSequentially(fx.headline, { delay: 30 });
  // The addTag option for exactly the typed name. ng-select renders it as
  // `<span class="ng-tag-label">Opret ny</span>"<typed>"`: the typed text is a
  // SIBLING of .ng-tag-label, so the text filter goes on the option itself.
  const addTagOption = page
    .locator('.ng-dropdown-panel .ng-option')
    .filter({ has: page.locator('.ng-tag-label') })
    .filter({ hasText: fx.headline });
  await expect(addTagOption, 'the headline select must offer to add the typed headline').toHaveCount(1, {
    timeout: UI_TIMEOUT,
  });
  await addTagOption.click({ timeout: UI_TIMEOUT });
  await expectApiSuccess(await tagCreated, 'report headline tag create');
  await expect(headlineSelect.locator('.ng-value-label')).toHaveText(exactText(fx.headline), { timeout: UI_TIMEOUT });

  const changeHeadline = waitForApiResponse(
    page,
    'POST task-list/change-report-headline',
    r => r.url().endsWith('/api/backend-configuration-pn/task-list/change-report-headline') && r.request().method() === 'POST',
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(changeHeadline);
  await expect(taskListPage.batchModalSubmitButton()).toBeEnabled({ timeout: UI_TIMEOUT });
  await taskListPage.submitModal();
  await expectApiSuccess(await changeHeadline, 'change-report-headline');
  await taskListPage.waitForModalClosed();
  await expect(taskListPage.columnCell(fx.taskTitle, 'overskrift')).toHaveText(exactText(fx.headline), {
    timeout: API_TIMEOUT,
  });

  // 6. "Skift startdato" — the backdate. A saved batch action clears the selection.
  await taskListPage.selectRow(fx.taskTitle);
  await taskListPage.pickBatchAction(LABEL_CHANGE_START_DATE);
  const expectedDate = await taskListPage.pickPastStartDate(monthsBack);
  await taskListPage.waitForStartDatePreviewResolved();
  const overdueText = (await taskListPage.startDatePreviewCount('Overdue').innerText({ timeout: UI_TIMEOUT })).trim();
  const overdueMatch = /\d+/.exec(overdueText);
  expect(overdueMatch, `the Overdue preview count must contain a number; got "${overdueText}"`).not.toBeNull();
  expect(
    Number(overdueMatch![0]),
    'backdating a weekly task must promise overdue occurrences (is compliance on by default?)'
  ).toBeGreaterThanOrEqual(1);

  const changeStartDate = waitForApiResponse(
    page,
    'POST task-list/change-start-date',
    r => r.url().endsWith('/api/backend-configuration-pn/task-list/change-start-date') && r.request().method() === 'POST',
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(changeStartDate);
  await expect(taskListPage.batchModalSubmitButton()).toBeEnabled({ timeout: UI_TIMEOUT });
  await taskListPage.submitModal();
  await expectApiSuccess(await changeStartDate, 'change-start-date');
  await taskListPage.waitForModalClosed();
  await expect(taskListPage.columnCell(fx.taskTitle, 'taskDate')).toHaveText(expectedDate, { timeout: API_TIMEOUT });

  fx.backdatedTo = expectedDate;
}

/** Runs one cleanup step; its failure is logged, never thrown. */
async function cleanupStep(what: string, run: () => Promise<void>): Promise<void> {
  try {
    await run();
  } catch (err: any) {
    console.log(`cleanupHistory (non-fatal): ${what} failed: ${err?.message ?? err}`);
  }
}

/** Resolves true once `locator` is visible, false if it never shows within UI_TIMEOUT. */
function appears(locator: Locator): Promise<boolean> {
  return locator.waitFor({ state: 'visible', timeout: UI_TIMEOUT }).then(() => true, () => false);
}

/**
 * Deletes the fixture's worker, property and eForm through their UI pages. Every
 * step tolerates an already-missing entity (a spec may have deleted the property);
 * failures are logged, never thrown, and the whole teardown is bounded at 60s, so
 * it can neither fail the job nor mask a real test failure.
 */
export async function cleanupHistory(browser: Browser, fx: HistoryFixture): Promise<void> {
  const page = await browser.newPage().catch((err: any) => {
    console.log(`cleanupHistory (non-fatal): could not open a cleanup page: ${err?.message ?? err}`);
    return undefined;
  });
  if (!page) {
    return;
  }

  const cleanup = async () => {
    await page.goto(BASE_URL, { timeout: API_TIMEOUT });
    await new LoginPage(page).login();

    await cleanupStep(`delete worker "${fx.workerName}"`, async () => {
      const workersPage = new BackendConfigurationPropertyWorkersPage(page);
      await workersPage.goToPropertyWorkers();
      const row = page.locator('.mat-mdc-row').filter({ hasText: fx.workerFirstName });
      if (await appears(row)) {
        await new WorkerRowObject(page, workersPage, 1, fx.workerFirstName).delete();
      }
    });

    await cleanupStep(`delete property "${fx.propertyName}"`, async () => {
      const propertiesPage = new BackendConfigurationPropertiesPage(page);
      await propertiesPage.goToProperties();
      const row = page.locator('app-properties-table .mat-mdc-row').filter({ hasText: fx.propertyName });
      if (await appears(row)) {
        await propertiesPage.getRowObjectByName(fx.propertyName).delete();
      }
    });

    await cleanupStep(`delete eForm "${fx.eformLabel}"`, async () => {
      await page.goto(BASE_URL, { timeout: API_TIMEOUT });
      const row = page
        .locator('#mainPageEFormsTableBody tr.mat-mdc-row')
        .filter({ has: page.locator('.eform-label').filter({ hasText: exactText(fx.eformLabel) }) });
      if (!(await appears(row))) {
        return;
      }
      await row.locator('#actionMenu').click({ timeout: UI_TIMEOUT });
      // The mat-menu is projected into the CDK overlay, not the row; only this row's menu is open.
      await page.locator('.cdk-overlay-container [id^="delete-eform-btn-"]').click({ timeout: UI_TIMEOUT });
      const deleted = waitForApiResponse(
        page,
        'DELETE /api/templates/delete (eForm)',
        r => r.url().includes('/api/templates/delete/') && r.request().method() === 'DELETE',
        API_TIMEOUT
      );
      ignoreUnhandledRejections(deleted);
      await page.locator('#eFormDeleteDeleteBtn').click({ timeout: UI_TIMEOUT });
      await expectApiSuccess(await deleted, 'eForm delete');
    });
  };

  let cleanupTimer: ReturnType<typeof setTimeout> | undefined;
  try {
    await Promise.race([
      cleanup(),
      new Promise<void>(resolve => {
        cleanupTimer = setTimeout(() => {
          console.log('cleanupHistory (non-fatal): gave up after 60s');
          resolve();
        }, 60000);
      }),
    ]);
  } catch (err: any) {
    console.log(`cleanupHistory (non-fatal): ${err?.message ?? err}`);
  } finally {
    clearTimeout(cleanupTimer);
  }
  try { await page.close(); } catch {}
}

// ---------------------------------------------------------------------------
// Compliance page readers
// ---------------------------------------------------------------------------

/**
 * Opens Compliance → Detaljer over "12 mdr." with `status`, narrowed to
 * `propertyName` (or "Alle ejendomme" when null), clicks "Vis alle" and returns
 * the unpaged `compliance-report/index` entities — the list read that runs the
 * past-occurrence catch-up (`PastOccurrenceCatchUpService.CatchUpAsync`).
 * Returns only once the table renders exactly those rows. "Vis alle" because a
 * page holds only 10 rows and a backdated weekly series has more.
 *
 * The wait matches the request BODY: each filter change auto-fetches a partial filter set first.
 */
export async function loadDetailsRows(
  page: Page,
  propertyName: string | null,
  status: DetailsStatus
): Promise<DetailsRow[]> {
  const { api, label } = STATUS_FILTER[status];
  const expectedFrom = twelveMonthsAgoIso();
  await leaveCurrentDocument(page);
  const indexResponse = waitForApiResponse(
    page,
    `unpaged POST compliance-report/index (status ${api}, from ${expectedFrom}, property ${propertyName ?? 'all'})`,
    r => isCompliancePost(r, 'index', body =>
      body?.pageSize === 0
      && body?.status === api
      && body?.dateFrom === expectedFrom
      && (propertyName === null ? body?.propertyId == null : body?.propertyId != null)),
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(indexResponse);

  await openCompliancePage(page);
  if (propertyName !== null) {
    await pickFilterOption(page, '#complianceFilterProperty', exactText(propertyName));
  }
  await pickFilterOption(page, '#complianceFilterPeriod', LABEL_PERIOD_12_MONTHS);
  await selectComplianceMode(page, 'details');
  if (status !== 'not-done') {
    await pickFilterOption(page, '#complianceFilterStatus', label);
  }
  await expect(page.locator('#complianceFilterStatus .ng-value-label')).toHaveText(label, { timeout: UI_TIMEOUT });
  // After the status: a filter change drops "Vis alle" again.
  await page.locator('#compliancePageShowAll').click({ timeout: UI_TIMEOUT });

  const body = await expectApiSuccess(await indexResponse, 'compliance-report/index');
  const entities = (body?.model?.entities ?? []) as DetailsRow[];
  expect(
    body?.model?.total,
    `compliance-report/index capped its unpaged result (total ${body?.model?.total}, ${entities.length} rows returned)`
  ).toBeLessThanOrEqual(entities.length);

  await expect(
    page.locator('.compliance-details .compliance-details__row'),
    'Detaljer must render every row of the unpaged response'
  ).toHaveCount(entities.length, { timeout: UI_TIMEOUT });
  if (entities.length === 0) {
    await expect(page.locator('#complianceDetailsEmpty')).toBeVisible({ timeout: UI_TIMEOUT });
  }
  return entities;
}

/**
 * Opens Compliance → Oversigt over "12 mdr." for every property and returns the
 * `compliance-report/overview` rows (server-side `Aggregate`). Returns only once
 * the table renders one row per returned property.
 *
 * Armed before the page loads: the landing auto-fetch already uses "12 mdr."
 * when an earlier read in the same test saved that period (#1299), and then
 * picking it again fetches nothing.
 */
export async function loadOverview(page: Page): Promise<OverviewRow[]> {
  const expectedFrom = twelveMonthsAgoIso();
  await leaveCurrentDocument(page);
  const overviewResponse = waitForApiResponse(
    page,
    `POST compliance-report/overview from ${expectedFrom}`,
    r => isCompliancePost(r, 'overview', body => body?.dateFrom === expectedFrom && body?.propertyId == null),
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(overviewResponse);

  await openCompliancePage(page);
  await expect(page.locator('#complianceMode-overview')).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
  await pickFilterOption(page, '#complianceFilterPeriod', LABEL_PERIOD_12_MONTHS);

  const body = await expectApiSuccess(await overviewResponse, 'compliance-report/overview');
  const rows = (body?.model?.rows ?? []) as OverviewRow[];
  await expect(
    page.locator('tr.compliance-overview__row'),
    'Oversigt must render one row per returned property'
  ).toHaveCount(rows.length, { timeout: UI_TIMEOUT });
  return rows;
}

/**
 * Arms the wait for Rapport's `POST compliance-report/eform-columns` over "12 mdr.",
 * status "all", every property. Call it after `leaveCurrentDocument` and before
 * `openCompliancePage`, then hand it to `showReport`. Matched on the request BODY:
 * the mode switch first fetches with the default status.
 */
export function waitForReport(page: Page): Promise<Response> {
  const expectedFrom = twelveMonthsAgoIso();
  const report = waitForApiResponse(
    page,
    `POST compliance-report/eform-columns (status all, from ${expectedFrom}, every property)`,
    r => isCompliancePost(r, 'eform-columns', body =>
      body?.status === 'all' && body?.dateFrom === expectedFrom && body?.propertyId == null),
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(report);
  return report;
}

/**
 * On a loaded Compliance page: "12 mdr.", Rapport, "Alle opgaver". Returns the
 * `eform-columns` groups (`report` from `waitForReport`) once the page has
 * rendered them — the meta line is up and the card no longer busy.
 */
export async function showReport(page: Page, report: Promise<Response>): Promise<ReportGroup[]> {
  await pickFilterOption(page, '#complianceFilterPeriod', LABEL_PERIOD_12_MONTHS);
  await selectComplianceMode(page, 'report');
  await pickFilterOption(page, '#complianceFilterStatus', STATUS_FILTER.all.label);
  const body = await expectApiSuccess(await report, 'compliance-report/eform-columns');
  await expect(page.locator('#complianceReportMeta')).toBeVisible({ timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceCasesRoot')).toHaveAttribute('aria-busy', 'false', { timeout: UI_TIMEOUT });
  return (body?.model ?? []) as ReportGroup[];
}

/**
 * Completes the fixture's open occurrence dated `taskDate` through the Detaljer
 * complete dialog (`CalendarCompleteEventModalComponent`): row click →
 * `prepare-complete`, the single assignee pre-selected, then Save →
 * `PUT compliances/cases/calendar?source=compliance` (`UpdateFromCalendar`). The
 * done date stays the dialog's default — the occurrence's own start, i.e. on time —
 * unless `doneToday`, which picks today in the done-date picker (done late, #1370).
 *
 * Returns the picked day (yyyy-MM-dd) when `doneToday`, else null. The picker's
 * "today" is the BROWSER's date — the runner's, usually UTC — and the server keeps
 * that instant, so a caller must compare with this value, not `todayCopenhagen()`.
 */
export async function completeDetailsRow(
  page: Page,
  fx: HistoryFixture,
  taskDate: string,
  doneToday: boolean
): Promise<string | null> {
  const rows = await loadDetailsRows(page, fx.propertyName, 'not-done');
  const target = rows.filter(r => r.title === fx.taskTitle && !r.completed && r.taskDate === taskDate);
  expect(
    target.length,
    `exactly one open "${fx.taskTitle}" occurrence must be dated ${taskDate}; got ${JSON.stringify(target)}`
  ).toBe(1);

  const row = page.locator(`.compliance-details .compliance-details__row[data-compliance-id="${target[0].complianceId}"]`);
  await expect(row, 'the occurrence must render once in Detaljer').toHaveCount(1, { timeout: UI_TIMEOUT });
  await expect(row).toHaveClass(/is-clickable/, { timeout: UI_TIMEOUT });

  const prepareComplete = waitForApiResponse(
    page,
    'POST calendar/tasks/{id}/prepare-complete',
    isPrepareComplete,
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(prepareComplete);
  // The title cell, not the row centre: the actions cell stops propagation.
  await row.locator('.compliance-details__title').click({ timeout: UI_TIMEOUT });
  const prepared = await expectApiSuccess(await prepareComplete, 'prepare-complete');
  expect(prepared?.model?.complianceId, 'prepare-complete must resolve the clicked occurrence')
    .toBe(target[0].complianceId);

  const modal = page.locator('app-calendar-complete-event-modal');
  await expect(modal).toHaveCount(1, { timeout: UI_TIMEOUT });
  // One assignee → pre-selected (#1187).
  await expect(modal.locator('#completeWorkerSelect .ng-value-label')).toHaveText(exactText(fx.workerName), {
    timeout: UI_TIMEOUT,
  });

  let pickedDay: string | null = null;
  if (doneToday) {
    await modal.locator('#completeDoneAt').click({ timeout: UI_TIMEOUT });
    const calendar = page.locator('.mat-datepicker-content');
    await calendar.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    // The picker opens on the default done date's month (the occurrence's), so
    // step forward to today's month. Bounded: the history is at most a year old.
    const today = calendar.locator('.mat-calendar-body-today');
    for (let i = 0; i < 13 && (await today.count()) === 0; i++) {
      await stepDatepickerMonth(page, 'next');
    }
    // The browser runs on the runner's clock and zone, so this is the day it marks as today.
    pickedDay = isoDate(new Date());
    await today.click({ timeout: UI_TIMEOUT });
    await calendar.waitFor({ state: 'hidden', timeout: UI_TIMEOUT });
  }

  // Enabled once the template and the case have loaded and a worker + done date are set.
  const saveBtn = modal.locator('#completeSaveBtn');
  await expect(saveBtn).toBeEnabled({ timeout: API_TIMEOUT });
  const save = waitForApiResponse(
    page,
    'PUT compliances/cases/calendar',
    r => r.url().includes('/api/backend-configuration-pn/compliances/cases/calendar') && r.request().method() === 'PUT',
    SLOW_API_TIMEOUT
  );
  ignoreUnhandledRejections(save);
  await saveBtn.click({ timeout: UI_TIMEOUT });
  await expectApiSuccess(await save, `completing "${fx.taskTitle}" on ${taskDate}`);
  await expect(modal, 'a successful save closes the complete dialog').toHaveCount(0, { timeout: UI_TIMEOUT });
  return pickedDay;
}
