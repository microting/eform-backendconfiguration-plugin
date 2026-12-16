import { test, expect } from '@playwright/test';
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
 * fast here rather than surfacing as an unrelated panel assertion.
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
const taskTitle = `Adhoc-Panel-Task-${rand}`;

async function login(page: import('@playwright/test').Page): Promise<void> {
  await page.goto(BASE_URL);
  await new LoginPage(page).login();
}

// The 15th of next month: always at least 15 days out, so inside the "6+ days" (green) deadline band, and never in
// the current month, so `pickPanelDeadline` steps a month on every day this runs.
const today = new Date();
const deadline = new Date(today.getFullYear(), today.getMonth() + 1, 15);

test.describe.serial('Adhoc overblik — new task panel (all sections)', () => {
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
    await adhocPage.selectPanelProperty(property.name);
    await adhocPage.fillTitle(taskTitle);
    await adhocPage.setUrgent(true);
    await adhocPage.createPanelTag(tagName);
    await expect(adhocPage.panelSelectedTagChips().filter({ hasText: tagName })).toBeVisible({ timeout: 10000 });

    // Tildelt: the worker is a recipient, so the task is created and sent at once (it lands in Åbne).
    // M6: no Kun tildelte/Alle control on the web (D-11 is app-only), so the #1331 toggle checks are gone.
    await adhocPage.assignPanelWorker(worker.name as string);

    // Udfør senest: "Sæt dato" and the week-numbered month, a month or more ahead.
    await adhocPage.pickPanelDeadline(deadline.getFullYear(), deadline.getMonth() + 1, deadline.getDate());

    await expect(page.locator('#adhocPanelCreate')).toContainText('Opret og udsend');
    await adhocPage.savePanel(true);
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
