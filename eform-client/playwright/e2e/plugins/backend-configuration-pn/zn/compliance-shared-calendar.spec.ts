import { test, expect, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import {
  ADMIN_EMAIL,
  ADMIN_PASSWORD,
  apiToken,
  call,
  callOk,
  createUserInNewGroup,
  loginAs,
} from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { VANDSYSTEM, isApi, okBody, setComplianceModule, sidebarEntries, waitForSidebar } from './compliance-module.helpers';
import {
  MILJOETILSYN,
  captureState,
  expectRefusedByRouter,
  expectTimeLeftBefore,
  exactText,
  localDate,
  propertyIdByName,
  recordBrowserErrors,
  seedPropertiesAndWorkers,
  today,
  workerGroupByName,
} from './compliance-control-sets.helpers';
import {
  CALENDAR_TEXT,
  SHARED_CALENDARS_API,
  SHARED_CALENDARS_URL,
  SharedCalendar,
  calendarDay,
  calendarEntry,
  calendarShowsNow,
  calendarWeekFrom,
  clickAndAwaitApi,
  clickShowCalendar,
  createOwnSet,
  entryLines,
  expectCalendarTab,
  expectDeadLink,
  expectNoAngularErrors,
  expectNoUrlCarries,
  expectRunnerDayIsCopenhagenDay,
  expectTabRowChips,
  isSharedCalendarGet,
  isWellFormedCode,
  lockedSetId,
  mondayOf,
  nextDayBoundary,
  openPublicCalendar,
  closeShareOverlay,
  openSharedCalendarViewer,
  openShareOverlay,
  shareOverlay,
  openSharedCalendarsTab,
  publicNextMonth,
  recordRequestUrls,
  rollOutSet,
  setCheckbox,
  setSetChecked,
  setsPanel,
  sharedCalendarLinkApi,
  sharedCalendarRow,
  sharedCalendarRows,
  startAllControls,
} from './compliance-shared-calendar.helpers';

/**
 * Part 5 of the Compliance module switched ON (shard zn): the tab "Kalender", a property's shared calendar, its share
 * link, the public read-only page /p/kalender#<code> seen from a fresh context without login, "Stop link", and
 * "Opsæt kalender".
 *
 * Setup turns the switch on through the API as the first user, seeds a property with a worker in a group of its own,
 * rolls out Microting's locked set "Miljøtilsyn" (its "Vandsystem") and an own set with one own template to it, and
 * starts both controls from today: two running controls, each with a round today. Teardown stops the link and turns
 * the switch off again. The tests build on each other (the link, then its stop, then the set choice), so they run
 * serially. Every test signs in itself where it needs the admin; the anonymous test never does.
 *
 * The share code is a secret: it is held in memory only, and no title, wait description, assertion message or log
 * line carries it (compliance-shared-calendar.helpers.ts). A failure's video, screenshot or error-context.md (its page
 * snapshot) can still show the admin bar's URL input in tests 2 and 4. That is harmless, and not because the link is
 * stopped later: the code only resolves against this CI job's throwaway backend.
 */

// Signing in (up to a minute on a cold app) plus up to five page calls (API_TIMEOUT / SLOW_API_TIMEOUT): 5 minutes.
// Tests doing more set their own budget below.
const LOGIN_AND_PAGE_TIMEOUT = 300000;

// Each hook's and test's own budget (test.setTimeout), named so the date guard below adds up the same values. Why each
// is that size is said where it is used.
const BUDGET = {
  SETUP: 840000,
  TEARDOWN: 240000,
  TAB_AND_VIEWER: 360000,
  SHARE: 300000,
  ANONYMOUS: 300000,
  STOP: 360000,
  SET_UP: 360000,
  NON_ADMIN: 420000,
} as const;

const rand = generateRandmString(6);
const property = {
  name: `KS Kalendergård ${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '1111111',
};
const group = `KS-kalender-${rand}`;
const worker = {
  name: `KSk${rand}`,
  surname: 'Medarbejder',
  language: 'Dansk',
  workerEmail: `ks-k-${rand.toLowerCase()}@example.com`,
};
const ownSetName = `KS Eget sæt ${rand}`;
const ownTemplateName = `Tjek kalender ${rand}`;
const ownFieldLabel = `Port lukket ${rand}`;
/** The two controls the setup starts: Vandsystem of Miljøtilsyn and the own set's control. */
const CONTROLS = [VANDSYSTEM.name, ownTemplateName];

// A non-administrator in a group of its own, with access to the plugin (as part 3's compliance-sets spec).
const plainUser = {
  groupName: `zn-cal-${rand.toLowerCase()}`,
  email: `zn-cal-${rand.toLowerCase()}@example.com`,
  // Generated at run time: secret scanners flag a committed password-shaped literal. "Aa1" meets the password policy.
  password: `Aa1${generateRandmString(12)}`,
  firstName: 'Jane',
  lastName: `Doe ${rand}`,
  coreClaims: ['eforms_read', 'cases_read', 'case_read'],
  pluginClaims: { 'eform-backend-configuration-plugin': ['backend_configuration_plugin_access', 'properties_get'] },
  redirectLink: '/plugins/backend-configuration-pn/files',
};

/** Set by the setup. */
let propertyId = 0;
let miljoetilsynId = 0;
let ownSetId = 0;
/** The rounds of the two controls in this week, as the existing week calendar lists them: "<date> <title>", sorted. */
let weekRounds: string[] = [];
/** Set by the share test; held in memory only, never printed. */
let shareCode = '';

function seeded(): void {
  expect(propertyId * miljoetilsynId * ownSetId, 'the setup seeded the property and its two running sets')
    .toBeGreaterThan(0);
}

function shared(): void {
  expect(isWellFormedCode(shareCode), 'the share test made a link').toBe(true);
}

/** The rounds the shared calendar must hold today: Vandsystem of Miljøtilsyn and the own control of the own set. */
function expectedLines(sets: string[]): string[] {
  return [
    ...(sets.includes(MILJOETILSYN) ? [`${today()} ${MILJOETILSYN} ${VANDSYSTEM.name} upcoming`] : []),
    ...(sets.includes(ownSetName) ? [`${today()} ${ownSetName} ${ownTemplateName} upcoming`] : []),
  ].sort();
}

/** The rounds of the two controls in this week of a shared calendar answer, as "<date> <control>", sorted. */
function weekLines(calendar: SharedCalendar): string[] {
  const start = mondayOf(today());
  const monday = localDate(start);
  const sunday = localDate(new Date(start.getFullYear(), start.getMonth(), start.getDate() + 6));
  return calendar.entries.filter(e => e.date >= monday && e.date <= sunday && CONTROLS.includes(e.control))
    .map(e => `${e.date} ${e.control}`).sort();
}

/** Signs in as the admin and waits for the sidebar (the tests that need the admin; the anonymous one does not). */
async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/** Today's lines of a shared calendar answer. */
function todaysLines(calendar: SharedCalendar): string[] {
  return entryLines(calendar).filter(line => line.startsWith(`${today()} `));
}

/** Both running controls are in today's cell, "Kommende". */
async function expectTodaysEntries(page: Page, controls: string[]): Promise<void> {
  for (const control of controls) {
    const entry = calendarEntry(page, today(), control);
    await expect(entry, `"${control}" is shown once on today`).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(entry, `"${control}" is upcoming`).toHaveAttribute('title', CALENDAR_TEXT.upcoming,
      { timeout: UI_TIMEOUT });
  }
  await expect(calendarDay(page, today()).locator('.shared-calendar-entry'), 'today holds only these controls')
    .toHaveCount(controls.length, { timeout: UI_TIMEOUT });
}

test.describe.serial('The shared calendar, switched on', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ browser }) => {
    // The switch (SLOW_API_TIMEOUT), sign-in (a minute), a property, a worker group and a worker provisioned through
    // the SDK (SLOW_API_TIMEOUT plus two list calls), an own template with a field (2 x SLOW_API_TIMEOUT), an own set,
    // two rollouts each with a save, a run and a property run (SLOW_API_TIMEOUT, twice that for the property), the
    // start of both controls (2 x SLOW_API_TIMEOUT: it deploys their rounds) and a week read: 14 minutes.
    test.setTimeout(BUDGET.SETUP);
    // The rollout and the start go out "today" on the runner's (UTC) date, which the server checks against UTC; the
    // shared calendar decides missed or upcoming on the Copenhagen date. Both must be the same day now, and stay so
    // from this setup to the end of "Opsæt kalender": the setup and the first five tests, 42 minutes.
    expectRunnerDayIsCopenhagenDay();
    expectTimeLeftBefore(nextDayBoundary(),
      BUDGET.SETUP + BUDGET.TAB_AND_VIEWER + BUDGET.SHARE + BUDGET.ANONYMOUS + BUDGET.STOP + BUDGET.SET_UP,
      'the tests read today\'s rounds as upcoming and must run before midnight in Copenhagen');
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);

      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, [property], [{ property: property.name, group, worker }]);
      propertyId = await propertyIdByName(page.request, token, property.name);
      const workerTag = await workerGroupByName(page.request, token, group, propertyId);
      expect(workerTag.memberSiteIds ?? [], 'the worker is a member of the group on the property').toHaveLength(1);

      miljoetilsynId = await lockedSetId(page.request, token, MILJOETILSYN);
      ownSetId = await createOwnSet(page.request, token, ownSetName, ownTemplateName, ownFieldLabel);
      expect(await rollOutSet(page.request, token, miljoetilsynId, `Kalender Miljø ${rand}`, propertyId, workerTag.id),
        `${MILJOETILSYN} makes ${VANDSYSTEM.name} on the property`).toBe(1);
      expect(await rollOutSet(page.request, token, ownSetId, `Kalender eget ${rand}`, propertyId, workerTag.id),
        `${ownSetName} makes ${ownTemplateName} on the property`).toBe(1);
      const planning = await startAllControls(page.request, token, propertyId);
      expect(planning.controls.map(c => c.name).sort(), 'the property runs the two controls')
        .toEqual([...CONTROLS].sort());

      // The existing calendar: each started control has its round today, and its rounds of the week are kept to
      // compare with the shared calendar's.
      const week = await calendarWeekFrom(page.request, token, propertyId, mondayOf(today()));
      weekRounds = week.filter(t => CONTROLS.includes(t.title)).map(t => `${t.taskDate} ${t.title}`).sort();
      expect(weekRounds.filter(r => r.startsWith(`${today()} `)), 'the week calendar lists a round of each control today')
        .toEqual(CONTROLS.map(c => `${today()} ${c}`).sort());
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    // Stopping the link and the switch off (SLOW_API_TIMEOUT) with its read, then up to five cleanup calls
    // (API_TIMEOUT each): 4 minutes.
    test.setTimeout(BUDGET.TEARDOWN);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    // Asserted, not logged: a link left live after the spec, or a tenant that cannot turn the module off, is a defect.
    // "Stop link" with no live link answers success (idempotent).
    if (propertyId > 0) {
      await callOk(request, 'DELETE', sharedCalendarLinkApi(propertyId), token, 'stopping the share link');
    }
    await setComplianceModule(request, token, false);
    // The user and group are only test data: noted, never thrown. The property and its controls stay: no later spec
    // of the shard reads them, and the module is off for those that follow.
    try {
      const users = await callOk(request, 'POST', '/api/admin/get-users', token, 'listing users', {
        data: { sort: 'Id', isSortDsc: true, pageIndex: 0, pageSize: 10000, offset: 0 },
      });
      const user = (users.model?.entities ?? []).find((u: any) => u.email === plainUser.email);
      if (user) {
        await callOk(request, 'GET', `/api/admin/delete-user/${user.id}`, token, `deleting ${plainUser.email}`);
      }
      const groups = await callOk(request, 'POST', '/api/security/groups/index', token, 'listing security groups', {
        data: { sort: 'Id', nameFilter: plainUser.groupName, pageIndex: 0, pageSize: 100, isSortDsc: false, offset: 0 },
      });
      const found = (groups.model?.entities ?? []).find((g: any) => g.groupName === plainUser.groupName);
      if (found) {
        await callOk(request, 'DELETE', `/api/security/groups/${found.id}`, token, `deleting ${plainUser.groupName}`);
      }
    } catch (err: any) {
      test.info().annotations.push({
        type: 'cleanup skipped',
        description: `zn shared calendar cleanup of ${plainUser.email} (non-fatal): ${err?.message ?? err}`,
      });
    }
  });

  test('the tab lists the property with Miljøtilsyn, and "Vis kalender" shows the control on its deadline', async ({
    page,
  }) => {
    seeded();
    // Login, the tab (one call), the viewer (two calls, the calendar SDK-backed) and one API read: 6 minutes.
    test.setTimeout(BUDGET.TAB_AND_VIEWER);
    await signIn(page);
    const browserErrors = recordBrowserErrors(page);
    const rows = await openSharedCalendarsTab(page);
    const mine = rows.filter(r => r.propertyId === propertyId);
    expect(mine.map(r => ({
      name: r.propertyName, chr: r.chr, hasLink: r.link !== null,
      sets: r.sets.map(s => ({ id: s.controlSetId, name: s.name, isLocked: s.isLocked, running: s.runningCount })),
      shown: r.shownSetIds,
    })), 'the tab lists the property with both sets running, locked first, and shows both').toEqual([{
      name: property.name, chr: property.chrNumber, hasLink: false,
      sets: [
        { id: miljoetilsynId, name: MILJOETILSYN, isLocked: true, running: 1 },
        { id: ownSetId, name: ownSetName, isLocked: false, running: 1 },
      ],
      shown: [miljoetilsynId, ownSetId],
    }]);
    await expectCalendarTab(page);
    const row = sharedCalendarRow(page, propertyId);
    await expect(row.locator('td').nth(0)).toContainText(property.name, { timeout: UI_TIMEOUT });
    await expectTabRowChips(page, propertyId, [MILJOETILSYN, ownSetName], [MILJOETILSYN, ownSetName]);
    // The buttons carry an icon (tune / calendar_month) before their text, as Skallen's.
    await expect(row.locator(`#complianceSharedCalendarSetUp-${propertyId}`)).toHaveText(
      exactText(`tune${CALENDAR_TEXT.setUp}`),
      { timeout: UI_TIMEOUT });
    await captureState(page, '20-shared-calendars-tab');

    // "Vis kalender": the month of today, with both controls on today, the day the week calendar has their round.
    await expect(row.locator(`#complianceSharedCalendarShow-${propertyId}`))
      .toHaveText(exactText(`calendar_month${CALENDAR_TEXT.showCalendar}`), { timeout: UI_TIMEOUT });
    const { calendar, range } = await clickShowCalendar(page, propertyId);
    expect(range.from <= today() && today() <= range.to, 'the viewer asks for a range holding today').toBe(true);
    expect(calendar.property, 'the calendar is the property\'s').toBe(property.name);
    expect(calendar.sets.map(s => s.name), 'the calendar shows both sets, locked first')
      .toEqual([MILJOETILSYN, ownSetName]);
    expect(todaysLines(calendar), 'today\'s rounds: both controls, upcoming')
      .toEqual(expectedLines([MILJOETILSYN, ownSetName]));
    expect(weekLines(calendar), 'the shared calendar puts the week\'s rounds on the dates the week calendar lists')
      .toEqual(weekRounds);
    const vandsystem = calendar.entries.filter(e => e.date === today() && e.control === VANDSYSTEM.name);
    expect(vandsystem.map(e => ({ group: e.group, place: e.place, doneOn: e.doneOn })),
      `${VANDSYSTEM.name} is in its top folder, on the property itself`)
      .toEqual([{ group: VANDSYSTEM.folderPath[0], place: null, doneOn: null }]);

    await expect(page).toHaveURL(new RegExp(`${SHARED_CALENDARS_URL}/${propertyId}$`), { timeout: UI_TIMEOUT });
    await expectTodaysEntries(page, CONTROLS);
    await expect(calendarDay(page, today())).toHaveAttribute('aria-current', 'date', { timeout: UI_TIMEOUT });
    await expect(page.locator('#sharedCalendarSets .chip')).toHaveCount(2, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceSharedCalendarOpenShareLabel')).toHaveText(
      exactText(CALENDAR_TEXT.shareWithLink), { timeout: UI_TIMEOUT });
    await captureState(page, '21-shared-calendar-viewer');
    expectNoAngularErrors(browserErrors, 'the tab and the viewer');
  });

  test('"Del med link" shows a URL with the code after #; no request URL of the session contains the code', async ({
    page,
  }) => {
    seeded();
    // Login, the viewer twice (two calls each), the link's creation and an API read: 5 minutes.
    test.setTimeout(BUDGET.SHARE);
    await signIn(page);
    const urls = recordRequestUrls(page);
    await openSharedCalendarViewer(page, propertyId);
    const overlay = await openShareOverlay(page);
    await expect(overlay.locator('#complianceSharedCalendarExpiresAt'), '"Slutdato" starts empty')
      .toHaveValue('', { timeout: UI_TIMEOUT });

    const created = await clickAndAwaitApi(page, overlay.locator('#complianceSharedCalendarShareBtn'),
      `POST compliance-module/shared-calendars/${propertyId}/link`,
      r => isApi(r, 'POST', sharedCalendarLinkApi(propertyId)), API_TIMEOUT);
    expect(created.request().postDataJSON(), 'an empty "Slutdato" is a link without an end date')
      .toEqual({ expiresAt: null });
    const link = (await okBody(created, 'creating the share link')).model;
    expect(isWellFormedCode(link?.code), 'the answer holds a code of 43 base64url characters').toBe(true);
    expect(link.expiresAt, 'the link has no end date').toBeNull();
    shareCode = link.code;

    // The bar shows the URL read-only, the code after "#" (compared as a boolean: the value is not printed); again
    // after the viewer is opened anew, which reads the link back from the tab's list.
    const expected = `${new URL(page.url()).origin}/p/kalender#${shareCode}`;
    const expectLiveBar = async (when: string) => {
      const bar = shareOverlay(page).locator('#complianceSharedCalendarLinkBar');
      const input = bar.locator('#complianceSharedCalendarLinkUrl');
      await expect(input, `the URL is shown read-only ${when}`).toHaveAttribute('readonly', '', { timeout: UI_TIMEOUT });
      const shown = await input.inputValue({ timeout: UI_TIMEOUT });
      expect(shown === expected, `the URL is <origin>/p/kalender#<code> ${when}`).toBe(true);
      await expect(bar.locator('#complianceSharedCalendarStopBtn')).toHaveText(exactText(CALENDAR_TEXT.stopLink),
        { timeout: UI_TIMEOUT });
      await expect(bar.locator('#complianceSharedCalendarShareBtn')).toHaveCount(0, { timeout: UI_TIMEOUT });
    };
    await expectLiveBar('after "Del med link"');
    await closeShareOverlay(page);
    await openSharedCalendarViewer(page, propertyId);
    await openShareOverlay(page);
    await expectLiveBar('after reopening the viewer');
    await closeShareOverlay(page);

    // The tab's list carries the link to the admin; the API agrees. No URL the session sent, the reopened viewer's
    // reads included, holds the code.
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const row = (await sharedCalendarRows(page.request, token)).filter(r => r.propertyId === propertyId);
    expect(row.map(r => r.link?.code === shareCode), 'the tab\'s list holds the live link').toEqual([true]);
    expectNoUrlCarries(urls, shareCode, 'the admin session');
    // No screenshot: the page shows the code.
  });

  test('an anonymous context opens the link and sees the control and its state', async ({ browser }) => {
    seeded();
    shared();
    // A fresh context without login (no admin page is opened), the public page (one SDK-backed call) and its checks:
    // 5 minutes.
    test.setTimeout(BUDGET.ANONYMOUS);
    const context = await browser.newContext();
    try {
      const anonymous = await context.newPage();
      const urls = recordRequestUrls(anonymous);
      const browserErrors = recordBrowserErrors(anonymous);
      const answer = await openPublicCalendar(anonymous, shareCode, 'a live link');
      expect(answer.status, 'the public call answers 200').toBe(200);
      expect(answer.codeOnlyInHeader, 'the code went in the header only, without a login').toBe(true);
      expect(answer.contentLanguage, 'the link speaks the admin\'s language, Danish').toBe('da');
      const calendar = answer.calendar!;
      expect(calendar.property, 'the public calendar is the property\'s').toBe(property.name);
      expect(todaysLines(calendar), 'today\'s rounds: both controls, upcoming, as the admin sees them')
        .toEqual(expectedLines([MILJOETILSYN, ownSetName]));
      // The allow-list of spec section 4, nothing else: no ids, no names of people.
      expect(Object.keys(calendar).sort(), 'the answer\'s fields')
        .toEqual(['entries', 'from', 'generatedAt', 'property', 'sets', 'to']);
      expect(JSON.stringify(calendar), 'the answer names no worker').not.toContain(worker.name);

      await expect(anonymous.locator('#loginBtn'), 'no login is asked for').toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(anonymous.locator('#sharedCalendarProperty')).toHaveText(property.name, { timeout: UI_TIMEOUT });
      await expectTodaysEntries(anonymous, CONTROLS);
      await expect(anonymous.locator('#sharedCalendarPublicPage'), 'the page names no worker')
        .not.toContainText(worker.name, { timeout: UI_TIMEOUT });
      await expect(anonymous.locator('#sharedCalendarPublicDead')).toHaveCount(0, { timeout: UI_TIMEOUT });
      await captureState(anonymous, '22-shared-calendar-public');
      expectNoUrlCarries(urls, shareCode, 'the anonymous session');
      expectNoAngularErrors(browserErrors, 'the public page', shareCode);
    } finally {
      await context.close();
    }
  });

  test('"Stop link": the anonymous page shows "Linket virker ikke" on its next navigation', async ({ page, browser }) => {
    seeded();
    shared();
    // Login, the viewer (two calls), the public page (one call) in a fresh context, the stop and the next month's
    // call: 6 minutes.
    test.setTimeout(BUDGET.STOP);
    await signIn(page);
    const context = await browser.newContext();
    try {
      // The anonymous page is open on the live link first.
      const anonymous = await context.newPage();
      const anonymousUrls = recordRequestUrls(anonymous);
      const before = await openPublicCalendar(anonymous, shareCode, 'before the stop');
      expect(before.status, 'the link works before the stop').toBe(200);
      await expect(anonymous.locator('#sharedCalendarProperty')).toHaveText(property.name, { timeout: UI_TIMEOUT });

      // "Stop link" asks first, then withdraws the link; the bar offers "Del med link" again.
      const adminUrls = recordRequestUrls(page);
      await openSharedCalendarViewer(page, propertyId);
      const overlay = await openShareOverlay(page);
      await overlay.locator('#complianceSharedCalendarStopBtn').click({ timeout: UI_TIMEOUT });
      const confirm = overlay.locator('#complianceSharedCalendarStopConfirm');
      await expect(confirm).toContainText(CALENDAR_TEXT.stopConfirm, { timeout: UI_TIMEOUT });
      // No screenshot here: the bar still shows the live link's URL.
      const stop = await clickAndAwaitApi(page, confirm.locator('#complianceSharedCalendarStopConfirmBtn'),
        `DELETE compliance-module/shared-calendars/${propertyId}/link`,
        r => isApi(r, 'DELETE', sharedCalendarLinkApi(propertyId)), API_TIMEOUT);
      await okBody(stop, 'stopping the link');
      await expect(confirm).toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(overlay.locator('#complianceSharedCalendarShareBtn')).toHaveText(
        exactText(CALENDAR_TEXT.shareWithLink), { timeout: UI_TIMEOUT });
      await expect(overlay.locator('#complianceSharedCalendarLinkUrl')).toHaveCount(0, { timeout: UI_TIMEOUT });
      await closeShareOverlay(page);

      // The anonymous page's next navigation: 404, and the calendar is replaced by "Linket virker ikke".
      const after = await publicNextMonth(anonymous, shareCode, 'after the stop');
      expect(after.status, 'the stopped link answers 404').toBe(404);
      expect(after.codeOnlyInHeader, 'the code went in the header only').toBe(true);
      await expectDeadLink(anonymous);
      await expect(anonymous.locator('#sharedCalendarPublicPage'), 'nothing of the calendar is left')
        .not.toContainText(VANDSYSTEM.name, { timeout: UI_TIMEOUT });
      await captureState(anonymous, '23-shared-calendar-public-dead');

      // A fresh open of the same link is dead too.
      const reopened = await openPublicCalendar(anonymous, shareCode, 'reopened after the stop');
      expect(reopened.status, 'the stopped link answers 404 on a new visit').toBe(404);
      await expectDeadLink(anonymous);

      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      expect((await sharedCalendarRows(page.request, token)).filter(r => r.propertyId === propertyId)
        .map(r => r.link === null), 'the tab\'s list has no live link').toEqual([true]);
      expectNoUrlCarries(anonymousUrls, shareCode, 'the anonymous session');
      expectNoUrlCarries(adminUrls, shareCode, 'the admin session');
    } finally {
      await context.close();
    }
  });

  test('"Opsæt kalender" limits the calendar to the checked set and says so', async ({ page }) => {
    seeded();
    // Login, the viewer (two calls), the save and the calendar's read after it (SDK-backed), and the tab (one call):
    // 6 minutes.
    test.setTimeout(BUDGET.SET_UP);
    await signIn(page);
    const browserErrors = recordBrowserErrors(page);
    const { range } = await openSharedCalendarViewer(page, propertyId);
    const setUp = page.locator('#complianceSharedCalendarSetUpBtn');
    await expect(setUp).toHaveText(exactText(CALENDAR_TEXT.setUp), { timeout: UI_TIMEOUT });
    await setUp.click({ timeout: UI_TIMEOUT });
    await expect(setUp).toHaveAttribute('aria-expanded', 'true', { timeout: UI_TIMEOUT });
    const panel = setsPanel(page, propertyId);
    await expect(panel).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(setCheckbox(page, propertyId, miljoetilsynId)).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(setCheckbox(page, propertyId, ownSetId)).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(panel.locator(`#complianceSharedCalendarSetRunning-${miljoetilsynId}`))
      .toHaveText(exactText('1 kontroller kører'), { timeout: UI_TIMEOUT });

    // Only "Miljøtilsyn".
    await setSetChecked(page, propertyId, ownSetId, false);
    await captureState(page, '24-shared-calendar-set-up');
    // The read after the save, armed before the click so it cannot be missed.
    const reload = waitForApiResponse(page, `GET compliance-module/shared-calendars/${propertyId} after the save`,
      r => isSharedCalendarGet(r, propertyId, range), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(reload);
    const saved = await clickAndAwaitApi(page, panel.locator('#complianceSharedCalendarSetsSaveBtn'),
      `PUT compliance-module/shared-calendars/${propertyId}/sets`,
      r => isApi(r, 'PUT', `${SHARED_CALENDARS_API}/${propertyId}/sets`), API_TIMEOUT);
    expect(saved.request().postDataJSON(), 'the panel saves the checked set').toEqual({ controlSetIds: [miljoetilsynId] });
    expect((await okBody(saved, 'saving the calendar\'s sets')).model, 'the calendar shows Miljøtilsyn only')
      .toEqual([miljoetilsynId]);
    await expect(panel.locator('#complianceSharedCalendarSetsResult'))
      .toHaveText(exactText(calendarShowsNow(property.name, [MILJOETILSYN])), { timeout: UI_TIMEOUT });

    // The calendar is read again for the same range: Vandsystem only, and no set chips for a single set.
    const calendar: SharedCalendar = (await okBody(await reload, 'the calendar after the save')).model;
    expect(calendar.sets.map(s => s.name), 'the calendar shows one set').toEqual([MILJOETILSYN]);
    expect(entryLines(calendar).filter(line => line.includes(ownTemplateName)), 'no round of the own set is left')
      .toEqual([]);
    expect(todaysLines(calendar), 'today: Vandsystem only').toEqual(expectedLines([MILJOETILSYN]));
    await expectTodaysEntries(page, [VANDSYSTEM.name]);
    await expect(page.locator('#sharedCalendarSets'), 'no set chips for one set').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#sharedCalendarSubtitle')).toContainText(MILJOETILSYN, { timeout: UI_TIMEOUT });
    await expect(page.locator('#sharedCalendarSubtitle')).not.toContainText(ownSetName, { timeout: UI_TIMEOUT });
    await captureState(page, '25-shared-calendar-one-set');

    // The tab says the same: both sets still run, the calendar shows Miljøtilsyn.
    const rows = await openSharedCalendarsTab(page);
    expect(rows.filter(r => r.propertyId === propertyId).map(r => r.shownSetIds), 'the tab reads the choice')
      .toEqual([[miljoetilsynId]]);
    await expectTabRowChips(page, propertyId, [MILJOETILSYN, ownSetName], [MILJOETILSYN]);
    expectNoAngularErrors(browserErrors, 'the viewer and the tab');
  });

  test('a non-admin cannot reach /compliance-module/calendar; the URL redirects', async ({ page, browser }) => {
    seeded();
    // The non-admin's setup (about ten API calls, API_TIMEOUT each), their own login and two URLs, and one API
    // call: 7 minutes. (No refused POST of a link: were it accepted, the failure message would print the code.)
    test.setTimeout(BUDGET.NON_ADMIN);
    const adminToken = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await createUserInNewGroup(page.request, adminToken, plainUser);
    const userToken = await apiToken(page.request, plainUser.email, plainUser.password);

    const context = await browser.newContext();
    try {
      const userPage = await context.newPage();
      await loginAs(userPage, plainUser.email, plainUser.password);
      await waitForSidebar(userPage);
      expect((await sidebarEntries(userPage)).filter(e => (e.href ?? '').includes('/compliance-module')),
        'the non-admin has no entry for the module').toEqual([]);
      for (const path of [SHARED_CALENDARS_URL, `${SHARED_CALENDARS_URL}/${propertyId}`]) {
        await expectRefusedByRouter(userPage, path);
        await expect(userPage.locator('#complianceSharedCalendarsTable, #sharedCalendar'),
          `nothing of the calendar renders for ${path}`).toHaveCount(0, { timeout: UI_TIMEOUT });
        // Still signed in, on a rendered page.
        await waitForSidebar(userPage);
      }
    } finally {
      await context.close();
    }

    // And by API: the tab's controller is admin only.
    await call(page.request, 'GET', SHARED_CALENDARS_API, userToken,
      'GET compliance-module/shared-calendars as a non-admin (expecting 403)', { status: 403 });
  });
});
