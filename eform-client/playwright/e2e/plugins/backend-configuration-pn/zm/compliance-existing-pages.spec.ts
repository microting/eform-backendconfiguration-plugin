import { test, expect, Page } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { CalendarUiEnhancementsPage } from '../calendar-ui-enhancements.page';
import { TaskListPage } from '../task-list.page';
import {
  ADMIN_EMAIL,
  ADMIN_PASSWORD,
  apiToken,
  callOk,
  createUserInNewGroup,
  loginAs,
} from '../archive-api-helpers';
import {
  DetailsRow,
  cleanupHistory,
  completeDetailsRow,
  escapeRegExp,
  exactText,
  loadDetailsRows,
  newHistoryFixture,
  openCompliancePage,
  reportCases,
  reportSection,
  seedHistory,
  showReport,
  todayCopenhagen,
  waitForReport,
} from '../compliance-history-fixture';
import { API_TIMEOUT, UI_TIMEOUT, leaveCurrentDocument } from '../wait-helpers';

/**
 * What the existing compliance and calendar pages show a customer who has NOT
 * turned on the new Compliance module (shard zm). The module's later steps must
 * leave this file unedited and green.
 *
 * Every list is compared whole and in order, so an extra, missing, renamed or
 * moved entry fails. Do not loosen a list to get green: a difference here is a
 * change for existing customers.
 *
 * The expected values are written out, not imported from the app: the specs run
 * from the host checkout, and a value read from the product would follow its
 * changes. Labels are Danish, the test user's language.
 *
 * The task is `../compliance-history-fixture.ts`'s weekly task on its own
 * property, worker, eForm and headline, backdated to the 1st of last month. The
 * backdate also moves the series to that date's weekday.
 */

const MONTHS_BACK = 1;
const PLUGIN = 'backend-configuration-pn';
/** The calendar every property gets automatically. */
const DEFAULT_BOARD = 'Default';
// For every test that logs in through LoginPage, whose own waits allow about 3.5 min
// on a cold app. Set on the describe, so it also covers the login in beforeEach;
// the config's 2 min would not.
const LOGIN_AND_PAGE_TIMEOUT = 300000;
const DANISH_WEEKDAYS = ['søndag', 'mandag', 'tirsdag', 'onsdag', 'torsdag', 'fredag', 'lørdag'];

interface MenuEntry {
  id: string;
  label: string;
  /** null for a group, which opens instead of navigating. */
  href: string | null;
}

function menuLink(name: string, label: string, path = name): MenuEntry {
  return { id: `${PLUGIN}-${name}`, label, href: `/plugins/${PLUGIN}/${path}` };
}

function menuGroup(name: string, label: string, children: [path: string, label: string][]): MenuEntry[] {
  return [
    { id: `${PLUGIN}-${name}`, label, href: null },
    ...children.map(([path, childLabel]) => menuLink(`${name}-${path}`, childLabel, `${name}/${path}`)),
  ];
}

// What the administrator and the plain user both see on this database: the entries of
// EformBackendConfigurationPlugin.GetNavigationMenu, ordered by Position. Reports v1 shares position 9 with
// Properties and comes later in the source.
const PLUGIN_MENU: MenuEntry[] = [
  menuLink('statistics', 'Overblik'),
  menuLink('reportsv2', 'Rapporter'),
  menuLink('task-wizard', 'Alle planlagte opgaver'),
  menuLink('calendar-task-list', 'Opgaver og handlinger'),
  menuLink('task-tracker', 'Aktive planlagte opgaver'),
  menuLink('task-management', 'Forefaldende opgaver'),
  menuLink('files', 'PDF-arkiv'),
  menuLink('documents', 'Word-dokumenter'),
  menuLink('property-workers', 'Medarbejdere'),
  menuLink('properties', 'Ejendomme'),
  menuLink('reports', 'Rapporter v1'),
  menuLink('google-drive-accounts', 'Tilsluttede Google Drive-konti'),
  menuLink('task-list', 'Opgaveliste'),
  menuLink('adhoc', 'Adhoc overblik', 'adhoc-tasks'),
  menuLink('compliance-report', 'Compliance'),
  ...menuGroup('tail-bite', 'Halebid', [
    ['overview', 'Overblik'],
    ['outbreaks', 'Udbrud'],
    ['registrations', 'Registreringer'],
    ['locations', 'Lokationer og QR'],
    ['rules', 'Udbrudsregler'],
    ['action-types', 'Handlingstyper'],
    ['reports', 'Rapporter'],
  ]),
  ...menuGroup('chemicals', 'Kemi', [
    ['inventory', 'Beholdning'],
    ['locations', 'Lokationer'],
    ['permissions', 'Rettigheder'],
    ['settings', 'Indstillinger'],
    ['history', 'Historik'],
  ]),
  menuLink('notifications', 'Notifikationer'),
];

// task-list-table.component.ts `columns`; the first is the administrator's checkbox column.
const TASK_LIST_COLUMNS = [
  '',
  'Id',
  'Ejendom',
  'Kalender',
  'Rapportoverskrift',
  'Opgavenavn',
  'eForm',
  'Tildelt',
  'Etiketter',
  'Start dato',
  'Gentag',
  'Aktiv',
  'Compliance',
];

// compliance-report-page.component.ts `modes`.
const COMPLIANCE_VIEW_IDS = ['complianceMode-overview', 'complianceMode-details', 'complianceMode-report'];
const COMPLIANCE_VIEWS = ['Oversigt', 'Detaljer', 'Rapport'];

// compliance-details-view.component.html. Detaljer has no column headings, so its
// columns are its cells' classes; the title cell has none and is named by its content.
const DETAILS_COLUMNS = [
  'compliance-details__date',
  'compliance-details__property',
  'compliance-details__board',
  'compliance-details__status',
  'compliance-details__time',
  'compliance-details__body',
  'compliance-details__actions',
];

// compliance-report-view.component.ts `buildGridColumns`: six fixed columns, the
// form's answer columns, then the actions.
const REPORT_COLUMNS_BEFORE = ['Id', 'Ejendom', 'Udført af', 'Udført dato', 'Område', 'Billeder'];
const REPORT_COLUMNS_AFTER = ['Handlinger'];
// Every answerable field of core's Constants/XMLForEform.ts in the form's order, as
// "<page> - <field>" (ComplianceReportEformProjector).
const REPORT_FIELDS = [
  'Målinger - Skinnetemperatur',
  '1. svelle imod Sprogø - Venstre streng 1',
  '2. svelle imod Sprogø - Venstre streng 1',
  '1. svelle imod Nyborg - Venstre streng 1',
  '2. svelle imod Nyborg - Venstre streng 1',
  'Skinneudtrækkets stilling - Sprogø-enden (venstre streng)',
  'Sporvidde - Sporvidde 1',
  'Smørring - Kontaktflade sideskinne/tunge',
  'Kontrol af tilspændinger - Befæstelse ved tunger',
];

/** Every link and group in the sidebar, in DOM order, without its icon and badge. */
async function sidebarEntries(page: Page): Promise<MenuEntry[]> {
  return page.locator('app-navigation mat-tree a').evaluateAll(anchors =>
    anchors.map(anchor => {
      const copy = anchor.cloneNode(true) as HTMLElement;
      copy.querySelectorAll('mat-icon, .mat-badge-content').forEach(el => el.remove());
      return {
        id: anchor.id,
        label: (copy.textContent ?? '').replace(/\s+/g, ' ').trim(),
        href: anchor.getAttribute('href'),
      };
    })
  );
}

/** Opens both groups and compares the whole plugin menu. */
async function expectPluginMenu(page: Page, expected: MenuEntry[]): Promise<void> {
  // No landing page used here is inside a group, so both groups start closed.
  for (const [group, firstChild] of [['tail-bite', 'overview'], ['chemicals', 'inventory']]) {
    await page.locator(`#${PLUGIN}-${group}`).click({ timeout: API_TIMEOUT });
    await expect(page.locator(`#${PLUGIN}-${group}-${firstChild}`)).toBeVisible({ timeout: UI_TIMEOUT });
  }

  // By id OR link: a new plugin entry cannot hide by lacking one of them.
  await expect
    .poll(
      async () => (await sidebarEntries(page)).filter(e => e.id.startsWith(PLUGIN) || (e.href ?? '').includes(PLUGIN)),
      { message: 'the plugin menu, whole and in order', timeout: API_TIMEOUT }
    )
    .toEqual(expected);

  // In the whole sidebar, whichever plugin or custom entry it would come from.
  const complianceLabels = (await sidebarEntries(page)).map(e => e.label).filter(label => /compliance/i.test(label));
  expect(complianceLabels, 'the sidebar has one Compliance entry').toEqual(['Compliance']);
}

/** The fixture task's open occurrences dated before today, oldest first. */
function overdueOccurrences(rows: DetailsRow[]): DetailsRow[] {
  return rows
    .filter(r => r.title === fx.taskTitle && !r.completed && r.taskDate < todayCopenhagen())
    .sort((a, b) => a.taskDate.localeCompare(b.taskDate));
}

/** The backdated start date (dd-MM-yyyy) as a local midnight. */
function parseStartDate(value: string): Date {
  const [day, month, year] = value.split('-').map(Number);
  return new Date(year, month - 1, day);
}

/** The day numbers Monday..Sunday of the runner's current week; the browser shares its clock and zone. */
function currentWeekDayNumbers(): string[] {
  const now = new Date();
  const mondayOffset = (now.getDay() + 6) % 7;
  // The constructor normalises days outside the month, so month ends and New Year need no special case.
  return Array.from({ length: 7 }, (_, i) =>
    String(new Date(now.getFullYear(), now.getMonth(), now.getDate() - mondayOffset + i).getDate())
  );
}

const rand = generateRandmString(6);
const fx = newHistoryFixture(rand);
let seeded = false;

// A non-administrator in a group of its own, for EP06.
const plainUser = {
  groupName: `ep06-${rand.toLowerCase()}`,
  email: `ep06-${rand.toLowerCase()}@example.com`,
  // Generated at run time: secret scanners flag a committed password-shaped literal.
  // "Aa1" meets the password policy.
  password: `Aa1${generateRandmString(12)}`,
  firstName: 'Jane',
  lastName: `Doe ${rand}`,
  coreClaims: ['eforms_read', 'cases_read', 'case_read'],
  pluginClaims: { 'eform-backend-configuration-plugin': ['backend_configuration_plugin_access', 'properties_get'] },
  redirectLink: `/plugins/${PLUGIN}/files`,
};

// Apart from the seeded tests: the menu needs no seed, so a failed seed cannot skip these.
test.describe('The plugin menu, unchanged without the Compliance module', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.afterAll(async ({ request }) => {
    // Up to five API calls (API_TIMEOUT each). Logged, never thrown, like cleanupHistory.
    test.setTimeout(180000);
    try {
      const adminAccess = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
      const users = await callOk(request, 'POST', '/api/admin/get-users', adminAccess, 'listing users', {
        data: { sort: 'Id', isSortDsc: true, pageIndex: 0, pageSize: 10000, offset: 0 },
      });
      const user = (users.model?.entities ?? []).find((u: any) => u.email === plainUser.email);
      if (user) {
        await callOk(request, 'GET', `/api/admin/delete-user/${user.id}`, adminAccess, `deleting ${plainUser.email}`);
      }
      const groups = await callOk(request, 'POST', '/api/security/groups/index', adminAccess, 'listing security groups', {
        data: { sort: 'Id', nameFilter: plainUser.groupName, pageIndex: 0, pageSize: 100, isSortDsc: false, offset: 0 },
      });
      const group = (groups.model?.entities ?? []).find((g: any) => g.groupName === plainUser.groupName);
      if (group) {
        await callOk(request, 'DELETE', `/api/security/groups/${group.id}`, adminAccess, `deleting ${plainUser.groupName}`);
      }
    } catch (err: any) {
      console.log(`EP06 cleanup of ${plainUser.email} (non-fatal): ${err?.message ?? err}`);
    }
  });

  test('EP01: the plugin menu has exactly today\'s entries, in order, with one Compliance', async ({ page }) => {
    await page.goto('http://localhost:4200', { timeout: API_TIMEOUT });
    await new LoginPage(page).login();

    await expectPluginMenu(page, PLUGIN_MENU);
  });

  test('EP06: a non-administrator\'s menu has exactly today\'s entries', async ({ page }) => {
    // The host's MenuService.FilterMenuForUser hides an entry only if it has security
    // groups and the user is in none of them. On this freshly installed database the
    // plugin's entries have none, so Notifikationer, administrators only from the next
    // startup, is still here. One more restart before the tests would change this list.
    const adminAccess = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await createUserInNewGroup(page.request, adminAccess, plainUser);
    await loginAs(page, plainUser.email, plainUser.password);

    await expectPluginMenu(page, PLUGIN_MENU);
  });
});

test.describe.serial('Existing compliance and calendar pages, unchanged without the Compliance module', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeEach(async ({ page }) => {
    await page.goto('http://localhost:4200', { timeout: API_TIMEOUT });
    // login() waits for the app shell, so the app is loaded when it returns.
    await new LoginPage(page).login();
  });

  test.afterAll(async ({ browser }) => {
    // Runs after a failed test too; bounded and never throws.
    await cleanupHistory(browser, fx);
  });

  test('seed: weekly task backdated one month', async ({ page }) => {
    // 9 min in all, login in beforeEach included, as the fixture's other users: an
    // eForm, a property, a worker with SDK provisioning, one event and three batch
    // actions, the last with a synchronous backfill (SLOW_API_TIMEOUT each).
    test.setTimeout(540000);

    await seedHistory(page, fx, MONTHS_BACK);
    seeded = true;
  });

  test('EP02: the calendar shows the task on its weekday in this week', async ({ page }) => {
    expect(seeded, 'the seed test must have passed').toBe(true);

    const calendarPage = new CalendarUiEnhancementsPage(page);
    await calendarPage.goToCalendar();
    await calendarPage.selectProperty(fx.propertyName);

    // The calendar shows this week: its seven dates, with today among them.
    const grid = page.locator('app-calendar-week-grid');
    await expect(grid.locator('.calendar-day-header .day-header-number')).toHaveText(currentWeekDayNumbers(), {
      timeout: UI_TIMEOUT,
    });
    await expect(grid.locator('.calendar-day-header--today')).toHaveCount(1, { timeout: UI_TIMEOUT });

    // Once in the whole week, on the weekday of its start date (Monday is column 0).
    const dayIndex = (parseStartDate(fx.backdatedTo).getDay() + 6) % 7;
    await expect(
      calendarPage.getDayColumnTaskBlocks(dayIndex, fx.taskTitle),
      `the task started on ${fx.backdatedTo}, so it belongs in day column ${dayIndex}`
    ).toHaveCount(1, { timeout: API_TIMEOUT });
    const blocks = grid.locator('.task-block').filter({ hasText: fx.taskTitle });
    await expect(blocks, 'a weekly task is in the week once').toHaveCount(1, { timeout: UI_TIMEOUT });
    // An administrator sees the task id in front of the title.
    await expect(blocks.locator('.task-title')).toHaveText(new RegExp(`^\\s*\\d+\\s+${escapeRegExp(fx.taskTitle)}\\s*$`), {
      timeout: UI_TIMEOUT,
    });
    // seedHistory clicks the 09:00 slot; one hour is the calendar's default length.
    await expect(blocks.locator('.task-time')).toHaveText('09:00 – 10:00', { timeout: UI_TIMEOUT });
  });

  test('EP03: the task list has exactly today\'s columns, and the task\'s row', async ({ page }) => {
    expect(seeded, 'the seed test must have passed').toBe(true);

    const taskListPage = new TaskListPage(page);
    await taskListPage.goto();
    // The Kalender cell is filled only while exactly one property is selected.
    await taskListPage.selectProperty(fx.propertyName);

    await expect(taskListPage.getGrid().locator('.mat-mdc-header-row .mat-mdc-header-cell')).toHaveText(
      TASK_LIST_COLUMNS,
      { timeout: UI_TIMEOUT }
    );

    const weekday = DANISH_WEEKDAYS[parseStartDate(fx.backdatedTo).getDay()];
    const row = taskListPage.row(fx.taskTitle);
    await expect(row).toHaveCount(1, { timeout: API_TIMEOUT });
    await expect(row.locator('.mat-mdc-cell')).toHaveText(
      [
        '',
        /^\s*\d+\s*\(\d+\)\s*$/,
        fx.propertyName,
        DEFAULT_BOARD,
        fx.headline,
        // The title and its edit button's icon.
        new RegExp(`^\\s*${escapeRegExp(fx.taskTitle)}\\s*open_in_new\\s*$`),
        fx.eformLabel,
        fx.workerName,
        // The grid's placeholder: the task has no tags.
        '--',
        fx.backdatedTo,
        `Ugentligt hver ${weekday}`,
        'Ja',
        'Ja',
      ],
      { timeout: API_TIMEOUT }
    );
  });

  test('EP04: the compliance report has exactly today\'s views and Detaljer columns', async ({ page }) => {
    expect(seeded, 'the seed test must have passed').toBe(true);

    const rows = await loadDetailsRows(page, fx.propertyName, 'not-done');

    const views = page.locator('.compliance-mode-toggle [role="radio"]');
    await expect(views).toHaveText(COMPLIANCE_VIEWS, { timeout: UI_TIMEOUT });
    expect(await views.evaluateAll(buttons => buttons.map(b => b.id))).toEqual(COMPLIANCE_VIEW_IDS);

    const overdue = overdueOccurrences(rows);
    expect(overdue.length, `backdating to ${fx.backdatedTo} must leave overdue occurrences`).toBeGreaterThanOrEqual(1);

    // Every row, not a sample. Only our own classes count: Angular may add some of its own.
    const columnsPerRow = await page.locator('.compliance-details .compliance-details__row').evaluateAll(trs =>
      trs.map(tr =>
        Array.from(tr.children).map(td => {
          const ownClass = (el: Element | null) =>
            Array.from(el?.classList ?? []).filter(c => c.startsWith('compliance-details__')).join(' ');
          return ownClass(td) || ownClass(td.firstElementChild) || '(unknown column)';
        })
      )
    );
    expect(columnsPerRow, 'every Detaljer row has today\'s columns, in order').toEqual(rows.map(() => DETAILS_COLUMNS));
    // The week headings span exactly those columns.
    const weekSpans = await page
      .locator('.compliance-details .compliance-details__week-title')
      .evaluateAll(ths => ths.map(th => (th as HTMLTableCellElement).colSpan));
    expect(weekSpans.length, 'Detaljer groups its rows by week').toBeGreaterThanOrEqual(1);
    expect(weekSpans).toEqual(weekSpans.map(() => DETAILS_COLUMNS.length));

    // What those columns hold, on the oldest occurrence. The browser formats the
    // date, so a difference in Danish date data between it and Node cannot matter.
    const oldest = overdue[0];
    const dayLabel = await page.evaluate(iso => {
      const [year, month, day] = iso.split('-').map(Number);
      const label = new Date(year, month - 1, day).toLocaleDateString('da-DK', {
        weekday: 'long',
        day: 'numeric',
        month: 'long',
      });
      return label.charAt(0).toUpperCase() + label.slice(1);
    }, oldest.taskDate);
    await expect(
      page.locator(`.compliance-details .compliance-details__row[data-compliance-id="${oldest.complianceId}"] > td`)
    ).toHaveText(
      [
        dayLabel,
        fx.propertyName,
        DEFAULT_BOARD,
        // The status circle's icon, then the label.
        /^\s*check\s*Overskredet\s*$/,
        'Kl. 09:00 - 10:00',
        new RegExp(`^\\s*${escapeRegExp(fx.taskTitle)}\\s*${escapeRegExp(fx.workerName)}\\s*$`),
        // The administrator's delete button.
        'delete_outline',
      ],
      { timeout: UI_TIMEOUT }
    );
  });

  test('EP05: Rapport shows every answerable field of the form as a column, in the form\'s order', async ({ page }) => {
    // 7 min in all, login in beforeEach included: two Detaljer loads, one completion
    // and one Rapport load (SLOW_API_TIMEOUT each).
    test.setTimeout(420000);
    expect(seeded, 'the seed test must have passed').toBe(true);

    // Rapport lists answered forms, so answer one: the oldest occurrence, saved with
    // every field blank. A blank field keeps its column.
    const oldest = overdueOccurrences(await loadDetailsRows(page, fx.propertyName, 'not-done'))[0];
    expect(oldest, `backdating to ${fx.backdatedTo} must leave an overdue occurrence to complete`).toBeDefined();
    await completeDetailsRow(page, fx, oldest.taskDate, false);

    await leaveCurrentDocument(page);
    const report = waitForReport(page);
    await openCompliancePage(page);
    const ownGroups = (await showReport(page, report)).filter(g => g.headlineName === fx.headline);
    expect(ownGroups, `Rapport has one section for "${fx.headline}"`).toHaveLength(1);
    expect(ownGroups[0].headlineTagId, 'the section carries its headline\'s tag id').not.toBeNull();
    expect(
      reportCases(ownGroups).filter(c => c.completed && c.propertyName === fx.propertyName),
      'the completed occurrence is in the section'
    ).toHaveLength(1);

    const section = reportSection(page, ownGroups[0].headlineTagId!);
    await expect(section.locator('.compliance-report__heading')).toHaveText(exactText(fx.headline), {
      timeout: UI_TIMEOUT,
    });
    // One eForm, so one table and one header row.
    await expect(section.locator('.compliance-report__subheading')).toHaveText([fx.eformLabel], { timeout: UI_TIMEOUT });
    await expect(section.locator('mtx-grid .mat-mdc-header-row')).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(section.locator('mtx-grid .mat-mdc-header-row .mat-mdc-header-cell')).toHaveText(
      [...REPORT_COLUMNS_BEFORE, ...REPORT_FIELDS, ...REPORT_COLUMNS_AFTER],
      { timeout: UI_TIMEOUT }
    );
  });
});
