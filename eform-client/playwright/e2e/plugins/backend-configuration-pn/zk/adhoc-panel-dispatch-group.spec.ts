import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc M6 side panel — a Til fordeling task sent to a worker group (roadmap p1-s5-01, spec §18 Web 4, §13.3).
 * Groups are SDK worker tags: the seed creates the tag "Teknik-…" and a worker on the property who carries it, so
 * `GET groups` lists the group (it lists only groups with a live member on the task's property). Shard zk loads no
 * DB dump; everything is seeded through the UI.
 */
const rand = generateRandmString(6).toLowerCase();
const property = makeProperty('adhoc-group', '7373737');
const group = `Teknik-${rand}`;
const worker: PropertyWorker = {
  name: 'John',
  surname: `Smith${rand}`,
  workerEmail: `john.smith.${rand}@example.org`,
  properties: [property.name],
  tags: [group],
};
const title = `Tjek ventilation ${rand}`;

test.describe.serial('Adhoc M6 side panel — Udsend to a group', () => {
  test('seed: property, the worker tag Teknik and a worker who carries it', async ({ page }) => {
    // Property + tag + device user, all SDK-backed.
    test.setTimeout(180000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await workersPage.createTag(group);
    await workersPage.create(worker);
    await expect(page.locator('.mat-mdc-row').filter({ hasText: worker.surname as string })).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('a task in Til fordeling goes to the group Teknik with Udsend', async ({ page }) => {
    // One create, one dispatch, one reopen and their list reloads.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.search(rand);

    await adhocPage.openNewTask();
    await adhocPage.selectPanelProperty(property.name);
    await adhocPage.fillTitle(title);
    await adhocPage.savePanel(true);
    await expect(page.locator('.toast-success .toast-message').first()).toContainText(`"${title}" ligger i Til fordeling.`, { timeout: UI_TIMEOUT });

    await adhocPage.selectTab('toDistribute');
    await adhocPage.openTask(title);

    // The group is live on the property: its chip is in Tildelt > Tilføj before it is clicked.
    await adhocPage.openAssigneePicker();
    const groupChip = page.locator('#adhocAssigneePicker [id^="adhocAssigneeGroup-"]').filter({ hasText: group });
    await expect(groupChip).toBeVisible({ timeout: UI_TIMEOUT });
    await adhocPage.assignGroup(group);
    await expect(adhocPage.pendingSummary()).toContainText(group, { timeout: UI_TIMEOUT });

    await adhocPage.dispatch();
    await expect(page.locator('.toast-success .toast-message').first())
      .toContainText(new RegExp(`"${title}" er fordelt til .*Teknik-${rand}`), { timeout: UI_TIMEOUT });

    await adhocPage.selectTab('open');
    await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(title, 'assigned')).toContainText(group, { timeout: UI_TIMEOUT });

    await adhocPage.openTask(title);
    await expect(adhocPage.historyRows().and(page.locator('[data-type="Dispatched"]'))).toContainText(group, { timeout: UI_TIMEOUT });
  });
});
