import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, call, loginAs } from '../archive-api-helpers';
import { fillInDialog } from '../dialog-helpers';
import { UI_TIMEOUT } from '../wait-helpers';
import { propertyIdByName, seedPropertiesAndWorkers } from '../zn/compliance-control-sets.helpers';
import { expectNotFound, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { expectRouteRefused } from './compliance-ejendomme.helpers';
import {
  DEFAULT_ROLE_KEY,
  REASON_OWN_REQUEST,
  TEXT,
  WORKERS_API,
  WORKERS_PATH,
  WORKER_ROLES_API,
  WorkerRole,
  clickRowAction,
  expectRowCount,
  openCreateDialog,
  openEditDialog,
  openResignDialog,
  openTab,
  openWorkersPage,
  submitAndReload,
  waitForWorkersList,
  workerRoles,
  workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R9 (phase 8a): the new "Medarbejdere" view of Compliance (ny), end to end (shard zp).
 *
 * Setup switches the module on and seeds, through the old pages, a property, a worker group and a worker made on the
 * old Medarbejdere page (no profile: no role, no hire date, no initials yet). The tests build on each other: Opret makes
 * the worker that Redigér, the filters, Ophør and Genansæt then work on, so they run serially. The last test switches
 * the module off and checks that the page and the API are refused; teardown switches it on again.
 *
 * compliance-medarbejdere-screenshots.spec.ts sorts before this file and makes its own workers, with other names.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token 30 s, the switch (SLOW_API_TIMEOUT), sign-in, a property, a group and a worker through the old pages (the
  // budget part 3's setup gives the same seed: 8 min) and two reads: 12 min.
  SETUP: 720000,
  // Token, the switch and its read-back: 3 min.
  TEARDOWN: 180000,
  // Sign-in, the page (list and four pickers, parallel), a refused API create, the dialog, the create (SDK) and the
  // list refresh: 5 min.
  CREATE: 300000,
  // Sign-in, the page, one dialog and one save with its list refresh (or none): 4 min.
  ONE_SAVE: 240000,
  // Sign-in, the page and three list calls for the filters: 4 min.
  FILTERS: 240000,
  // Sign-in, the page, the resign (SDK) and its refresh, then the Ophørte tab: 5 min.
  RESIGN: 300000,
  // Sign-in, the switch off (SDK-backed), the route check and two API reads: 4 min.
  OFF: 240000,
} as const;

const PROPERTY = { name: 'R9 Medarbejdere ejendom', chrNumber: '24680', address: 'Engvej 1, 6600 Vejen', cvrNumber: '1111111' };
const GROUP = 'R9-medarbejdere';
const LEGACY = { name: 'Gamle', surname: 'Hansen', language: 'Dansk', workerEmail: 'r9-gamle@example.com' };
const CREATED = { firstName: 'Mette', lastName: 'Lund', phone: '22446688', employeeNo: '1021', hireDate: '01-12-2026' };
const EDITED_EMPLOYEE_NO = '2021';

let token = '';
let propertyId = 0;
let legacySiteId = 0;
let createdSiteId = 0;
let roles: WorkerRole[] = [];

/** A role that is neither the default nor a leader role, so the Rolle filter has something to tell apart. */
function filterRole(): WorkerRole {
  const role = roles.find(r => r.key !== DEFAULT_ROLE_KEY && !r.isLeader);
  expect(role, 'a role that is not "Medarbejder" and not a leader role').toBeDefined();
  return role!;
}

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

function created(): number {
  expect(createdSiteId, 'the Opret test made the worker').toBeGreaterThan(0);
  return createdSiteId;
}

test.describe('Medarbejdere (Compliance (ny)), switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      await signIn(page);
      await seedPropertiesAndWorkers(page, [PROPERTY], [{ property: PROPERTY.name, group: GROUP, worker: LEGACY }]);
      propertyId = await propertyIdByName(page.request, token, PROPERTY.name);
      roles = await workerRoles(page.request, token);
      expect(roles.map(r => r.key), 'the seeded roles include the default role').toContain(DEFAULT_ROLE_KEY);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // Leave the module as the setup found it for the shard: on.
    await setComplianceModule(request, await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD), true);
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('Opret is refused without Ansættelsesdato; with it the worker shows in Aktive with initials', async ({ page }) => {
    test.setTimeout(BUDGET.CREATE);
    const before = await openWorkersPage(page);
    const legacy = before.filter(r => r.firstName === LEGACY.name && r.lastName === LEGACY.surname);
    expect(legacy, 'the worker made on the old page is listed').toHaveLength(1);
    legacySiteId = legacy[0].siteId;
    await expect(page.locator('#complianceWorkersTab-active')).toHaveText(`Aktive ${before.length}`, { timeout: UI_TIMEOUT });

    // The server refuses a create without hire date (HIRE), whatever the dialog allows.
    const refused = await call(page.request, 'POST', WORKERS_API, token, 'creating a worker without hire date', {
      data: {
        firstName: 'Uden', lastName: 'Dato', employeeNo: '', phoneNumber: '22446699', email: '', languageCode: 'da',
        roleId: null, hireDate: null, referencePeriodMonths: null, propertyIds: [propertyId], tagIds: [],
      },
    });
    expect(refused?.success, 'a create without hire date is refused').toBe(false);
    expect(refused?.message, 'the refusal names the reason').toBeTruthy();

    await openCreateDialog(page);
    await fillInDialog(page, page.locator('#complianceWorkerFirstName'), CREATED.firstName);
    await fillInDialog(page, page.locator('#complianceWorkerLastName'), CREATED.lastName);
    await fillInDialog(page, page.locator('#complianceWorkerEmployeeNo'), CREATED.employeeNo);
    await fillInDialog(page, page.locator('#complianceWorkerPhone'), CREATED.phone);
    await page.locator(`#complianceWorkerProperty-${propertyId}`).check({ timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerRole').selectOption({ label: filterRole().name }, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerNoGroupNote'), 'no group chosen: the note shows').toBeVisible({
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceWorkerSaveBtn'), 'Opret needs Ansættelsesdato').toBeDisabled({
      timeout: UI_TIMEOUT,
    });
    await fillInDialog(page, page.locator('#complianceWorkerHireDate'), CREATED.hireDate);
    await page.locator('#complianceWorkerPeriod-4').check({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerSaveBtn')).toBeEnabled({ timeout: UI_TIMEOUT });

    const { body, rows } = await submitAndReload(page, '#complianceWorkerSaveBtn', 'POST', WORKERS_API, 'active',
      'creating the worker');
    createdSiteId = body.model?.siteId;
    expect(createdSiteId, 'the create answers the site id').toBeGreaterThan(0);
    // Mette Lund: the first letter of the first name and the first two of the last name, on a fresh shard.
    expect(body.model?.initials, 'the new worker gets initials').toBe('MLU');
    expect(rows.map(r => r.siteId), 'Aktive has the new worker').toContain(createdSiteId);

    const row = workerRow(page, createdSiteId);
    await expect(row.locator('img.complianceWorkerAvatar')).toHaveAttribute('src', /^(https:\/\/www\.gravatar\.com\/avatar\/|api\/images\/login-page-images\?fileName=)/, { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceWorkerName')).toHaveText('Mette Lund', { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceWorkerSub')).toHaveText(`MLU · ${CREATED.employeeNo}`, { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceWorkerRole')).toHaveText(filterRole().name, { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceWorkerHired')).toHaveText('12-2026', { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceWorkerPeriod')).toHaveText('4 m', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkersTab-active')).toHaveText(`Aktive ${before.length + 1}`, {
      timeout: UI_TIMEOUT,
    });
  });

  test('a worker made on the old page shows "—" in the list, and Redigér says Ansættelsesdato mangler', async ({ page }) => {
    test.setTimeout(BUDGET.ONE_SAVE);
    await openWorkersPage(page);
    expect(legacySiteId, 'the Opret test found the old-page worker').toBeGreaterThan(0);
    const row = workerRow(page, legacySiteId);
    await expect(row.locator('.complianceWorkerRole')).toHaveText(TEXT.none, { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceWorkerHired')).toHaveText(TEXT.none, { timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceWorkerPeriod')).toHaveText(TEXT.none, { timeout: UI_TIMEOUT });

    await openEditDialog(page, legacySiteId);
    await expect(page.locator('#complianceWorkerFirstName')).toHaveValue(LEGACY.name, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerHireDateMissing')).toHaveText(TEXT.hireDateMissing, {
      timeout: UI_TIMEOUT,
    });
    await page.locator('#complianceWorkerCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container'), 'Annuller closes the dialog').toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('Redigér saves a changed lønnummer', async ({ page }) => {
    test.setTimeout(BUDGET.ONE_SAVE);
    await openWorkersPage(page);
    const siteId = created();

    await openEditDialog(page, siteId);
    await expect(page.locator('#complianceWorkerHireDate')).toHaveValue(CREATED.hireDate, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerHireDateMissing')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await fillInDialog(page, page.locator('#complianceWorkerEmployeeNo'), EDITED_EMPLOYEE_NO);
    const { rows } = await submitAndReload(page, '#complianceWorkerSaveBtn', 'PUT', `${WORKERS_API}/${siteId}`,
      'active', 'saving Redigér');

    expect(rows.find(r => r.siteId === siteId)?.employeeNo, 'the list returns the new lønnummer').toBe(EDITED_EMPLOYEE_NO);
    await expect(workerRow(page, siteId).locator('.complianceWorkerSub')).toHaveText(`MLU · ${EDITED_EMPLOYEE_NO}`, {
      timeout: UI_TIMEOUT,
    });
  });

  test('search and Rolle filter the list on the server', async ({ page }) => {
    test.setTimeout(BUDGET.FILTERS);
    await openWorkersPage(page);
    const siteId = created();

    const searched = waitForWorkersList(page, 'active', 'searching for Lund');
    await page.locator('#complianceWorkersSearch').fill('Lund', { timeout: UI_TIMEOUT });
    expect((await searched).map(r => r.siteId), 'the search finds only Mette Lund').toEqual([siteId]);
    await expectRowCount(page, 1);
    await expect(workerRow(page, siteId)).toBeVisible({ timeout: UI_TIMEOUT });

    const reset = waitForWorkersList(page, 'active', 'Nulstil');
    await page.locator('#complianceWorkersReset').click({ timeout: UI_TIMEOUT });
    const all = await reset;
    expect(all.map(r => r.siteId), 'Nulstil shows everyone again').toEqual(expect.arrayContaining([siteId, legacySiteId]));
    // Without a search or a filter Nulstil is gone again (Skallen).
    await expect(page.locator('#complianceWorkersReset')).toHaveCount(0, { timeout: UI_TIMEOUT });

    const role = filterRole();
    const byRole = waitForWorkersList(page, 'active', `the Rolle filter ${role.name}`);
    await page.locator('#complianceWorkersRole').selectOption({ label: role.name }, { timeout: UI_TIMEOUT });
    const roleRows = await byRole;
    expect(roleRows.every(r => r.roleId === role.id), `every row has the role ${role.name}`).toBe(true);
    expect(roleRows.map(r => r.siteId), 'the filter keeps Mette Lund and drops the old-page worker')
      .toEqual(expect.arrayContaining([siteId]));
    expect(roleRows.map(r => r.siteId)).not.toContain(legacySiteId);
    await expectRowCount(page, roleRows.length);
    await expect(workerRow(page, legacySiteId)).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('Ophør moves the worker to Ophørte with the årsag', async ({ page }) => {
    test.setTimeout(BUDGET.RESIGN);
    await openWorkersPage(page);
    const siteId = created();

    await openResignDialog(page, siteId);
    await expect(page.locator('#complianceWorkerResignTitle')).toHaveText('Ophør Mette Lund', { timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerResignReason').selectOption({ label: TEXT.ownRequest }, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerResignReasonText'), 'a text only for Andet').toHaveCount(0, {
      timeout: UI_TIMEOUT,
    });
    const resignedAt = await page.locator('#complianceWorkerResignDate').inputValue({ timeout: UI_TIMEOUT });
    const { rows } = await submitAndReload(page, '#complianceWorkerResignSaveBtn', 'POST',
      `${WORKERS_API}/${siteId}/resign`, 'active', 'Ophør');
    expect(rows.map(r => r.siteId), 'Aktive no longer has the worker').not.toContain(siteId);
    await expect(workerRow(page, siteId)).toHaveCount(0, { timeout: UI_TIMEOUT });

    const resigned = await openTab(page, 'resigned');
    const row = resigned.find(r => r.siteId === siteId);
    expect(row, 'Ophørte has the worker').toBeDefined();
    expect(row.resignReason, 'the reason is stored').toBe(REASON_OWN_REQUEST);
    const [y, m, d] = resignedAt.split('-');
    // MM-2: a red "Ophørt <date>" chip, the reason beside it.
    const resignedCell = workerRow(page, siteId).locator('.complianceWorkerResignedAt');
    await expect(resignedCell.locator('.complianceWorkerResignedChip'))
      .toHaveText(`Ophørt ${d}-${m}-${y}`, { timeout: UI_TIMEOUT });
    await expect(resignedCell.locator('.complianceWorkerResignReason')).toHaveText(TEXT.ownRequest, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkersResignedNote')).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('Genansæt moves the worker back to Aktive', async ({ page }) => {
    test.setTimeout(BUDGET.RESIGN);
    await openWorkersPage(page);
    const siteId = created();
    await openTab(page, 'resigned');

    await clickRowAction(page, siteId, 'complianceWorkerRehire');
    await expect(page.locator('#complianceWorkersRehireConfirm span')).toHaveText('Genansæt Mette Lund?', {
      timeout: UI_TIMEOUT,
    });
    const { rows } = await submitAndReload(page, '#complianceWorkersRehireConfirmBtn', 'POST',
      `${WORKERS_API}/${siteId}/rehire`, 'resigned', 'Genansæt');
    expect(rows.map(r => r.siteId), 'Ophørte no longer has the worker').not.toContain(siteId);

    const active = await openTab(page, 'active');
    expect(active.map(r => r.siteId), 'Aktive has the worker again').toContain(siteId);
    await expect(workerRow(page, siteId).locator('.complianceWorkerSub')).toHaveText(/^\s*MLU · /, { timeout: UI_TIMEOUT });
  });

  test('switched off, the page is refused and the API answers 404', async ({ page }) => {
    test.setTimeout(BUDGET.OFF);
    await setComplianceModule(page.request, token, false);
    await expectRouteRefused(page, WORKERS_PATH);
    await expectNotFound(page.request, token, `${WORKERS_API}?tab=active`, 'GET workers while off');
    await expectNotFound(page.request, token, WORKER_ROLES_API, 'GET worker-roles while off');
  });
});

