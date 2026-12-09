import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage } from '../BackendConfigurationAdhoc.page';

/**
 * Adhoc overblik — "Ny opgave" in the side panel (M5/T1 flow 2, M6 WS-O):
 * fills the panel's fields (Ejendom, Opgavetekst, Haster, Ny etiket, Tildelt,
 * Udfør senest) and asserts the resulting row's content (Haster badge, tag
 * chip, "Tildelt" worker, "Udfør senest").
 *
 * Worker seeding reuses `BackendConfigurationPropertyWorkersPage.create()`
 * (device user + property assignment via the "Ejendomme" tab) - the same
 * flow `n/calendar-default-board.spec.ts` and others rely on elsewhere in
 * this suite. That page object's own comments note a known CI flakiness
 * (an occasional 500 from `create-device-user`, tolerated by closing the
 * dialog manually); the seed test below asserts the row actually landed in
 * the property-workers table before proceeding, so a failed seed fails
 * fast here rather than surfacing as an unrelated drawer assertion.
 */
const BASE_URL = 'http://localhost:4200';
const rand = generateRandmString(8).toLowerCase();

const property = {
  name: `adhoc-drw-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '3333333',
};
const worker: PropertyWorker = {
  name: `AdhocWorker${rand}`,
  surname: 'Testperson',
  workerEmail: `adhoc-worker-${rand}@example.com`,
  properties: [property.name],
};
const tagName = `adhoc-tag-${rand}`;
const taskTitle = `Adhoc-Drawer-Task-${rand}`;

async function login(page: import('@playwright/test').Page): Promise<void> {
  await page.goto(BASE_URL);
  await new LoginPage(page).login();
}

// A deadline ~20 days out — safely inside the "6+ days" (green) deadline
// band, and outside the current month so the datepicker's year/month
// navigation (`selectDateOnNewDatePicker`) is exercised meaningfully.
const deadline = new Date();
deadline.setDate(deadline.getDate() + 20);

test.describe.serial('Adhoc overblik — new task drawer (all sections)', () => {
  test('seed: property + assigned worker + tag', async ({ page }) => {
    test.setTimeout(180000);
    await login(page);

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await workersPage.create(worker);
    await expect(
      page.locator('.mat-mdc-row').filter({ hasText: worker.name as string }),
    ).toBeVisible({ timeout: 15000 });
  });

  test('fill property/title/urgent/tag/worker/executionRule/deadline and save', async ({ page }) => {
    test.setTimeout(180000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await adhocPage.openNewTask();

    // "Ejendom og opgave" (expanded by default).
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), taskTitle);
    await adhocPage.drawerUrgentCheckbox().click();
    await adhocPage.createDrawerTag(tagName);
    await expect(adhocPage.drawerSelectedTagChips().filter({ hasText: tagName })).toBeVisible({ timeout: 10000 });

    // Tildelt: the worker is a recipient, so the task is created and sent at once (it lands in Åbne).
    // M6: no Kun tildelte/Alle control on the web (D-11 is app-only), so the #1331 toggle checks are gone.
    await adhocPage.assignDrawerWorker(worker.name as string);

    // Udfør senest: "Sæt dato" and the week-numbered month, a month or more ahead.
    await adhocPage.pickDrawerDeadline(deadline.getFullYear(), deadline.getMonth() + 1, deadline.getDate());

    await expect(page.locator('#adhocPanelCreate')).toContainText('Opret og udsend');
    await adhocPage.saveDrawer(true);
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });
  });

  test('the saved row shows Haster, the tag, the assigned worker and the deadline', async ({ page }) => {
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    const row = adhocPage.row(taskTitle);
    await expect(row).toBeVisible();

    // Haster badge in the Opgave cell (adhoc-table.component.html - `*ngIf="row.urgent"`).
    await expect(adhocPage.columnCell(taskTitle, 'title').locator('.badge-error')).toContainText('Haster');

    // Selected tag rendered as a `.tag` in the Opgave cell (M6: no separate tags column).
    await expect(adhocPage.columnCell(taskTitle, 'title').locator('.tag')).toContainText(tagName);

    // "Tildelt" shows the assigned worker's display name.
    await expect(adhocPage.columnCell(taskTitle, 'assigned')).toContainText(worker.name as string);

    // "Udfør senest" is no longer "Ikke sat" - a date/overdue/today chip renders instead.
    await expect(adhocPage.columnCell(taskTitle, 'deadline').locator('.helper-text')).toHaveCount(0);
    await expect(adhocPage.columnCell(taskTitle, 'deadline').locator('.status-chip, .badge')).toBeVisible();
  });
});
