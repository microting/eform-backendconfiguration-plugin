import { test, expect, Page } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import {
  DetailsRow,
  OverviewRow,
  cleanupHistory,
  completeDetailsRow,
  copenhagenDate,
  exactText,
  expectApiSuccess,
  loadDetailsRows,
  loadOverview,
  newHistoryFixture,
  openCompliancePage,
  reportCases,
  reportSection,
  seedHistory,
  showReport,
  todayCopenhagen,
  waitForReport,
} from '../compliance-history-fixture';
import {
  API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';

/**
 * Compliance with real past history (shard zd, #1531).
 *
 * `../compliance-history-fixture.ts` builds a weekly task on its own property,
 * worker, no-mandatory-field eForm and report headline, and backdates it two
 * months through the task list's "Skift startdato", whose backfill writes one
 * Compliance row per past occurrence through production code. On top of that
 * history:
 *
 *   CH01  the missed occurrences are overdue in Detaljer and counted in Oversigt;
 *         an occurrence dated today is not (#1374).
 *   CH02  completing the three oldest on time gives a percentage
 *         (`Aggregate`: round(dueDone / dueTotal * 100)) and the matching pill band.
 *   CH03  an occurrence completed TODAY is placed on its done date (#1370), not
 *         on its task date.
 *   CH04  deleting the property, with overdue and completed history, removes it
 *         from Oversigt, Detaljer, Rapport and the property filter (#1531). Rapport
 *         is read BEFORE the delete too: the property's rows under the fixture's
 *         headline section are the positive control that makes their absence
 *         afterwards mean something.
 *
 * No count is hard-coded beyond what the scenario itself does (three on-time
 * completions): how many occurrences two months hold depends on the run date, so
 * every expectation comes from the `/index` and `/overview` responses and is
 * compared with the UI. Dates are Copenhagen dates (`todayCopenhagen`), as the
 * server's.
 *
 * Its own shard, so no other spec shares the fixture's property (see the
 * throttle note in the fixture). Runs in CI only (CLAUDE.md).
 */

// Two months: from the 1st of the month two months back, a weekly series has at
// least 8 occurrences before today on any run date (59+ days).
const MONTHS_BACK = 2;
const MIN_OVERDUE = 8;
const ON_TIME_COMPLETIONS = 3;

// Mirrors compliance-overview.helper.ts (COMPLIANCE_MID_MIN = 50, COMPLIANCE_HIGH_MIN = 80);
// a spec cannot import the app's source, which lives elsewhere once CI copies the specs.
function complianceLevel(pct: number): 'low' | 'mid' | 'high' {
  if (pct < 50) {
    return 'low';
  }
  return pct < 80 ? 'mid' : 'high';
}

/** A server DateTime as an instant; an offset-less value is UTC, as the SDK stores it. */
function parseServerInstant(value: string): Date {
  return new Date(/(Z|[+-]\d\d:\d\d)$/i.test(value) ? value : `${value}Z`);
}

function overviewRowFor(rows: OverviewRow[], propertyId: number): OverviewRow {
  const row = rows.find(r => r.propertyId === propertyId);
  if (!row) {
    throw new Error(
      `property ${propertyId} is missing from compliance-report/overview; got ` +
        JSON.stringify(rows.map(r => ({ id: r.propertyId, name: r.propertyName })))
    );
  }
  return row;
}

/** The Oversigt table row of a property, addressed by its id, never by text. */
function overviewTableRow(page: Page, propertyId: number) {
  return page.locator(`tr.compliance-overview__row[data-property-id="${propertyId}"]`);
}

const rand = generateRandmString(6);
const fx = newHistoryFixture(rand);

// State handed from test to test (describe.serial runs them in order, in one worker).
let seeded = false;
let propertyId = 0;
/** CH01's overdue occurrences, oldest first. */
let overdueRows: DetailsRow[] = [];
let onTimeDone = false;
let lateDone = false;

test.describe.serial('Compliance with backdated history — overdue, band, done-late, deleted property (#1531)', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('http://localhost:4200', { timeout: API_TIMEOUT });
    // login() waits for the app shell, so the app is loaded when it returns.
    await new LoginPage(page).login();
  });

  test.afterAll(async ({ browser }) => {
    // Tolerates the property CH04 already deleted; bounded and never throws.
    await cleanupHistory(browser, fx);
  });

  // =========================================================================
  // Seed — eForm, property, worker, weekly task, "Skift eForm",
  // "Skift rapportoverskrift", "Skift startdato".
  // =========================================================================
  test('seed: weekly task on its own eForm, backdated two months', async ({ page }) => {
    // 9 min: login (up to 2 min on a cold app), an eForm create, a property, a
    // worker with SDK provisioning (SLOW_API_TIMEOUT alone), the calendar load and
    // one event create, then three batch actions — change-eform, change-report-headline
    // (a tag create first) and change-start-date, whose synchronous backfill goes
    // through the SDK (SLOW_API_TIMEOUT each).
    test.setTimeout(540000);

    await seedHistory(page, fx, MONTHS_BACK);
    seeded = true;
  });

  // =========================================================================
  // CH01 — overdue rows in Detaljer, counted in Oversigt.
  // =========================================================================
  test('CH01: backdated weekly task lists its missed occurrences as overdue', async ({ page }) => {
    // 4 min: login (up to 2 min), then one Detaljer and one Oversigt load
    // (SLOW_API_TIMEOUT each; the first runs the past-occurrence catch-up).
    test.setTimeout(240000);
    expect(seeded, 'the seed test must have passed').toBe(true);

    const today = todayCopenhagen();
    const rows = await loadDetailsRows(page, fx.propertyName, 'not-done');
    const overdue = rows
      .filter(r => r.title === fx.taskTitle && !r.completed && r.taskDate < today)
      .sort((a, b) => a.taskDate.localeCompare(b.taskDate));
    expect(
      overdue.length,
      `backdating to ${fx.backdatedTo} must leave at least ${MIN_OVERDUE} overdue "${fx.taskTitle}" rows; got ` +
        JSON.stringify(rows.map(r => ({ title: r.title, taskDate: r.taskDate })))
    ).toBeGreaterThanOrEqual(MIN_OVERDUE);
    propertyId = overdue[0].propertyId;
    for (const row of overdue) {
      expect(row.propertyName, `row ${row.complianceId} must belong to the fixture property`).toBe(fx.propertyName);
      expect(row.propertyId, `row ${row.complianceId} must belong to the fixture property`).toBe(propertyId);
    }

    const overview = overviewRowFor(await loadOverview(page), propertyId);
    expect(overview.propertyName).toBe(fx.propertyName);
    // Strictly-before-today only: an open occurrence dated today, if the run date
    // falls on the series' weekday, is neither overdue nor due (#1374).
    expect(overview.overdue, 'Oversigt must count exactly the overdue Detaljer rows').toBe(overdue.length);
    expect(overview.dueTotal, 'nothing is done yet, so only the overdue rows are due').toBe(overdue.length);
    expect(overview.dueDone).toBe(0);
    await expect(overviewTableRow(page, propertyId).locator('.compliance-overview__overdue')).toHaveText(
      exactText(String(overdue.length)),
      { timeout: UI_TIMEOUT }
    );

    overdueRows = overdue;
  });

  // =========================================================================
  // CH02 — three on-time completions: a percentage and its band.
  // =========================================================================
  test('CH02: completing on time gives a percentage and the matching band', async ({ page }) => {
    // 7 min: login (up to 2 min), three completions — each a Detaljer load,
    // prepare-complete and the save, normally seconds each and every one bounded —
    // then one Oversigt load.
    test.setTimeout(420000);
    expect(overdueRows.length, 'CH01 must have found the overdue rows').toBeGreaterThanOrEqual(MIN_OVERDUE);

    for (const row of overdueRows.slice(0, ON_TIME_COMPLETIONS)) {
      await completeDetailsRow(page, fx, row.taskDate, false);
    }

    const overview = overviewRowFor(await loadOverview(page), propertyId);
    expect(overview.done, 'exactly the on-time completions are done').toBe(ON_TIME_COMPLETIONS);
    expect(overview.dueDone, 'an on-time completion of a past occurrence is due and done').toBe(ON_TIME_COMPLETIONS);
    expect(overview.compliancePct, 'a property with due work has a percentage').not.toBeNull();
    // `Aggregate` → `Percent`: Math.Round(dueDone / (double)dueTotal * 100, AwayFromZero).
    // Both counts are positive, so JS Math.round rounds the same way.
    const pct = overview.compliancePct!;
    expect(pct).toBe(Math.round((overview.dueDone / overview.dueTotal) * 100));

    const pill = overviewTableRow(page, propertyId).locator('.compliance-overview__pill');
    // formatCompliancePercent: `${pct}%`.
    await expect(pill).toHaveText(exactText(`${pct}%`), { timeout: UI_TIMEOUT });
    await expect(pill).toHaveClass(new RegExp(`(^|\\s)is-${complianceLevel(pct)}(\\s|$)`), { timeout: UI_TIMEOUT });

    onTimeDone = true;
  });

  // =========================================================================
  // CH03 — done late: placed by its done date.
  // =========================================================================
  test('CH03: an occurrence completed today is placed by its done date', async ({ page }) => {
    // 5 min: login (up to 2 min), one completion (a Detaljer load, prepare-complete,
    // the save) and two Detaljer loads, each bounded at SLOW_API_TIMEOUT.
    test.setTimeout(300000);
    expect(onTimeDone, 'CH02 must have completed the on-time rows').toBe(true);

    const late = overdueRows[ON_TIME_COMPLETIONS];
    // The day the dialog's picker marked as today (the browser's date, not Copenhagen's):
    // the server keeps that instant, so it is the expected done date.
    const pickedDay = await completeDetailsRow(page, fx, late.taskDate, true);
    expect(pickedDay, 'a done-today completion reports the day it picked').not.toBeNull();

    const done = await loadDetailsRows(page, fx.propertyName, 'done');
    const row = done.find(r => r.complianceId === late.complianceId);
    expect(
      row,
      `the late completion (complianceId ${late.complianceId}) must be listed as done; got ` +
        JSON.stringify(done.map(r => ({ id: r.complianceId, taskDate: r.taskDate, doneAt: r.doneAt })))
    ).toBeDefined();
    expect(row!.completed).toBe(true);
    expect(row!.doneAt, 'a completed row carries its done date').not.toBeNull();
    expect(copenhagenDate(parseServerInstant(row!.doneAt!)), 'doneAt must be the picked day').toBe(pickedDay);
    // #1370: a completed log is placed on its done date, not on the occurrence's date.
    expect(row!.taskDate, `the late completion must be placed on ${pickedDay}, not on ${late.taskDate}`).toBe(pickedDay);

    const open = await loadDetailsRows(page, fx.propertyName, 'not-done');
    expect(
      open.filter(r => r.title === fx.taskTitle && r.taskDate === late.taskDate),
      `no open occurrence may remain on ${late.taskDate}`
    ).toHaveLength(0);

    lateDone = true;
  });

  // =========================================================================
  // CH04 — #1531: a deleted property is gone from every tab. Runs last.
  // =========================================================================
  test('CH04: a deleted property is gone from every tab (#1531)', async ({ page }) => {
    // 7 min: login (up to 2 min), a Rapport load before the delete, the property
    // delete (API_TIMEOUT), then an Oversigt, a Detaljer and a Rapport load
    // (SLOW_API_TIMEOUT each).
    test.setTimeout(420000);
    expect(lateDone, 'CH03 must have left completed history behind').toBe(true);

    // --- Rapport BEFORE the delete: the positive control ---------------------
    // The fixture headline's section exists only through this task, and it holds
    // the property's deployed cases (open and CH02/CH03's completed ones). Without
    // it, "absent after the delete" could pass on a Rapport that never listed the
    // property.
    await leaveCurrentDocument(page);
    const reportBefore = waitForReport(page);
    await openCompliancePage(page);
    const groupsBefore = await showReport(page, reportBefore);
    const ownGroups = groupsBefore.filter(g => g.headlineName === fx.headline);
    expect(
      ownGroups,
      `Rapport must have exactly one section for the fixture headline "${fx.headline}"; got ` +
        JSON.stringify(groupsBefore.map(g => ({ id: g.headlineTagId, name: g.headlineName })))
    ).toHaveLength(1);
    const ownGroup = ownGroups[0];
    expect(ownGroup.headlineTagId, 'the fixture headline section carries its tag id').not.toBeNull();
    const ownTagId = ownGroup.headlineTagId!;
    const ownCases = reportCases([ownGroup]);
    expect(ownCases.length, 'the fixture headline section must list the property\'s answered cases')
      .toBeGreaterThanOrEqual(1);
    for (const c of ownCases) {
      expect(c.propertyName, `Rapport row ${c.complianceId} must belong to the fixture property`).toBe(fx.propertyName);
      expect(c.propertyId, `Rapport row ${c.complianceId} must belong to the fixture property`).toBe(propertyId);
    }
    expect(
      ownCases.filter(c => c.completed).length,
      'the CH02/CH03 completions are answered cases and must be in Rapport'
    ).toBeGreaterThanOrEqual(1);
    expect(
      reportCases(groupsBefore).filter(c => c.propertyName === fx.propertyName).length,
      'every Rapport row of the fixture property sits under its headline'
    ).toBe(ownCases.length);

    // A fresh shard has far fewer than COMPLIANCE_REPORT_PAGE_ROW_BUDGET (500)
    // answered rows, so the section's rows are rendered, not collapsed.
    const ownSection = reportSection(page, ownTagId);
    await expect(ownSection, 'Rapport must render the fixture headline section once').toHaveCount(1, {
      timeout: UI_TIMEOUT,
    });
    await expect(ownSection.locator('.compliance-report__heading')).toHaveText(exactText(fx.headline), {
      timeout: UI_TIMEOUT,
    });
    await expect(ownSection.locator('mtx-grid')).toContainText(fx.propertyName, { timeout: UI_TIMEOUT });

    // --- delete the property, with its overdue and completed history ---------
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    const propertyRows = page.locator('app-properties-table .mat-mdc-row').filter({ hasText: fx.propertyName });
    await expect(propertyRows).toHaveCount(1, { timeout: API_TIMEOUT });
    const deleted = waitForApiResponse(
      page,
      'DELETE /api/backend-configuration-pn/properties (delete property)',
      r => r.url().includes('/api/backend-configuration-pn/properties') && r.request().method() === 'DELETE',
      API_TIMEOUT
    );
    ignoreUnhandledRejections(deleted);
    await propertiesPage.getRowObjectByName(fx.propertyName).delete();
    await expectApiSuccess(await deleted, 'property delete');
    await expect(propertyRows).toHaveCount(0, { timeout: UI_TIMEOUT });

    // --- Oversigt ------------------------------------------------------------
    const overview = await loadOverview(page);
    expect(
      overview.filter(r => r.propertyId === propertyId || r.propertyName === fx.propertyName),
      'Oversigt must not list the deleted property'
    ).toHaveLength(0);
    await expect(
      page.locator('tr.compliance-overview__row .compliance-overview__property').filter({ hasText: exactText(fx.propertyName) })
    ).toHaveCount(0);

    // --- Detaljer: every status, every property ------------------------------
    const details = await loadDetailsRows(page, null, 'all');
    expect(
      details.filter(r => r.propertyId === propertyId || r.propertyName === fx.propertyName),
      'Detaljer must not list any occurrence of the deleted property'
    ).toHaveLength(0);
    await expect(
      page.locator('.compliance-details__row .compliance-details__property').filter({ hasText: exactText(fx.propertyName) })
    ).toHaveCount(0);

    // --- Rapport and the property filter, from one page load ------------------
    await leaveCurrentDocument(page);
    const dictionary = waitForApiResponse(
      page,
      'GET properties/dictionary (the property filter)',
      r => r.url().includes('/api/backend-configuration-pn/properties/dictionary') && r.request().method() === 'GET',
      API_TIMEOUT
    );
    const reportAfter = waitForReport(page);
    ignoreUnhandledRejections(dictionary);
    await openCompliancePage(page);

    const dictionaryBody = await expectApiSuccess(await dictionary, 'properties/dictionary');
    const propertyNames = ((dictionaryBody?.model ?? []) as { name: string }[]).map(p => p.name);
    expect(propertyNames, 'the property filter must not offer the deleted property').not.toContain(fx.propertyName);
    await page.locator('#complianceFilterProperty').click({ timeout: UI_TIMEOUT });
    const options = page.locator('.ng-dropdown-panel .ng-option:not(.ng-option-disabled)');
    await expect(options, 'the property filter renders every dictionary entry').toHaveCount(propertyNames.length, {
      timeout: UI_TIMEOUT,
    });
    await expect(options.filter({ hasText: exactText(fx.propertyName) })).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expect(page.locator('.ng-dropdown-panel')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // Rapport: the rows the positive control saw before the delete are gone, and
    // with them the fixture headline's section (no other task carries it).
    const groupsAfter = await showReport(page, reportAfter);
    expect(
      reportCases(groupsAfter).filter(c => c.propertyId === propertyId || c.propertyName === fx.propertyName),
      'Rapport must not list any row of the deleted property'
    ).toHaveLength(0);
    expect(
      groupsAfter.filter(g => g.headlineTagId === ownTagId),
      'the fixture headline section held only the deleted property\'s rows, so it must be gone'
    ).toHaveLength(0);
    await expect(reportSection(page, ownTagId)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(
      page.locator('#complianceCasesRoot .compliance-report__heading').filter({ hasText: exactText(fx.headline) })
    ).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceCasesRoot')).not.toContainText(fx.propertyName, { timeout: UI_TIMEOUT });
  });
});
