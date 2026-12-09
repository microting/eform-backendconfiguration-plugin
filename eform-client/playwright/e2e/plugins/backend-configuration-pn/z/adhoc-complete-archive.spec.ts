import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage } from '../BackendConfigurationAdhoc.page';
import { ignoreUnhandledRejections } from '../wait-helpers';

/**
 * Adhoc overblik — complete / archive / delete lifecycle suite (M5/T1,
 * flow 3): complete via the "Udfør opgave" modal (with a selected
 * performer) → the task moves to "Udførte" and the task itself names the
 * performer as its completer → archive it from the side panel's footer on
 * "Udførte" (M6: no row menu; Historik is gone) → assert it under
 * "Arkiverede" → delete it from the side panel's footer → assert it's gone
 * everywhere.
 */
const BASE_URL = 'http://localhost:4200';
const rand = generateRandmString(8).toLowerCase();

const property = {
  name: `adhoc-ca-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '4444444',
};
const performer: PropertyWorker = {
  name: `AdhocPerformer${rand}`,
  surname: 'Testperson',
  workerEmail: `adhoc-performer-${rand}@example.com`,
  properties: [property.name],
};
const taskTitle = `Adhoc-Lifecycle-Task-${rand}`;

async function login(page: import('@playwright/test').Page): Promise<void> {
  await page.goto(BASE_URL);
  await new LoginPage(page).login();
}

test.describe.serial('Adhoc overblik — complete, archive, delete lifecycle', () => {
  test('seed: property + performer + one open task', async ({ page }) => {
    test.setTimeout(180000);
    await login(page);

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await workersPage.create(performer);
    await expect(
      page.locator('.mat-mdc-row').filter({ hasText: performer.name as string }),
    ).toBeVisible({ timeout: 15000 });

    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();
    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), taskTitle);
    // With a recipient the task is sent at once and is open (ny); without one it would wait in Til fordeling.
    await adhocPage.assignDrawerWorker(performer.name as string);
    await adhocPage.saveDrawer(true);
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });
  });

  test('complete with a selected performer — moves off Åbne, appears under Udførte, the task names the performer', async ({ page }) => {
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await expect(adhocPage.row(taskTitle)).toBeVisible();
    await adhocPage.completeTask(taskTitle);

    await adhocPage.selectCompletePerformer(performer.name as string);
    await adhocPage.confirmComplete();

    // Still on the default "Åbne" tab — the now-completed task must be gone.
    await expect(adhocPage.row(taskTitle)).toHaveCount(0, { timeout: 15000 });

    await adhocPage.selectTab('done');
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });
    await expect(adhocPage.statusChip(taskTitle)).toContainText('Udført');

    // The picked performer is the completer: the task the side panel loads names them (the old Historik page's
    // "Udført af" column showed the same `completedByName`). The panel's Historik rows name the signed-in actor.
    // The panel is still open on the task after Markér udført: close it, so the row click below loads it again.
    await adhocPage.closeDrawer();
    const taskLoaded = adhocPage.waitForAdhocApi('open the completed task', 'GET', '\\d+');
    ignoreUnhandledRejections(taskLoaded);
    await adhocPage.openTask(taskTitle);
    const viewed = await (await taskLoaded).json();
    expect(viewed?.model?.completedByName).toContain(performer.name as string);
    await expect(adhocPage.historyRows().and(page.locator('[data-type="Completed"]'))).toBeVisible({ timeout: 15000 });
    await adhocPage.closeDrawer();
  });

  test('archive from the side panel on Udførte — appears under Arkiverede', async ({ page }) => {
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();
    await adhocPage.selectTab('done');

    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });
    await adhocPage.archiveTask(taskTitle);
    // The list reloads after the archive: the task leaves Udførte.
    await expect(adhocPage.row(taskTitle)).toHaveCount(0, { timeout: 15000 });

    await adhocPage.selectTab('archived');
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });
    await expect(adhocPage.statusChip(taskTitle)).toContainText('Arkiveret');
  });

  test('delete from the side panel — gone everywhere', async ({ page }) => {
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();
    await adhocPage.selectTab('archived');

    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });
    // Slet in the panel footer, then the inline C8 bar ("Slet opgaven? Den kan ikke gendannes. …").
    await adhocPage.deleteTask(taskTitle);

    await expect(adhocPage.row(taskTitle)).toHaveCount(0, { timeout: 15000 });
  });
});
