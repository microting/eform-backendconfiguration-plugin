import { test, expect, Page } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { API_TIMEOUT, UI_TIMEOUT, waitForApiRequest } from '../wait-helpers';

/**
 * Adhoc M6 list (WS-N, spec §18 Web 1): the four tabs with their counts, completing a task moves it from Åbne to
 * Udførte, the Tildelt filter and "Søg opgave". Seeds via the UI on shard zi's fresh database: one property, the
 * worker "Jane Doe…" on it and three tasks, one assigned to her. Every count is read with the search set to this
 * run's suffix, so the folder-tree spec's tasks in the same shard never leak in (the counts honour every filter but
 * the tab).
 */
const rand = generateRandmString(8).toLowerCase();
const property = makeProperty('adhoc-tabs', '4444444');
const worker: PropertyWorker = {
  name: 'Jane',
  surname: `Doe${rand}`,
  workerEmail: `jane.doe.${rand}@example.org`,
  properties: [property.name],
};
const janesTask = `Tabs-Jane-${rand}`;
const otherTask = `Tabs-Other-${rand}`;
const doneTask = `Tabs-Done-${rand}`;

async function openListForThisRun(page: Page): Promise<BackendConfigurationAdhocPage> {
  const adhocPage = new BackendConfigurationAdhocPage(page);
  await adhocPage.loginAndOpenAdhoc();
  await adhocPage.search(rand);
  return adhocPage;
}

test.describe.serial('Adhoc M6 list — tabs, counts and filters', () => {
  test('seed: property, worker Jane, three tasks (one for Jane)', async ({ page }) => {
    // Property + device user + three drawer saves through the UI.
    test.setTimeout(180000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await workersPage.create(worker);
    await expect(page.locator('.mat-mdc-row').filter({ hasText: worker.surname as string })).toBeVisible({ timeout: UI_TIMEOUT });

    await adhocPage.goToAdhoc();
    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), janesTask);
    await adhocPage.assignDrawerWorker(worker.surname as string);
    await adhocPage.saveDrawer(true);

    for (const title of [otherTask, doneTask]) {
      await adhocPage.openNewTask();
      await adhocPage.selectDrawerProperty(property.name);
      await fillInDialog(page, adhocPage.drawerTitleInput(), title);
      await adhocPage.saveDrawer(true);
    }
    await expect(adhocPage.row(doneTask)).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('tabs show their counts; Til fordeling has no badge at 0', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = await openListForThisRun(page);

    await expect(adhocPage.tab('open')).toHaveAttribute('aria-selected', 'true');
    await expect(adhocPage.tab('open').locator('.adhoc-tab-count')).toHaveText('3', { timeout: UI_TIMEOUT });
    expect(await adhocPage.tabCount('done')).toBe(0);
    expect(await adhocPage.tabCount('archived')).toBe(0);
    await expect(page.locator('#adhocToDistributeBadge')).toHaveCount(0);
    expect(await adhocPage.rowCount()).toBe(3);

    await adhocPage.selectTab('done');
    await expect(adhocPage.row(janesTask)).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('completing a task moves it from Åbne to Udførte and updates the counts', async ({ page }) => {
    test.setTimeout(90000);
    const adhocPage = await openListForThisRun(page);

    await adhocPage.completeTask(doneTask);
    await adhocPage.confirmComplete();
    await expect(adhocPage.row(doneTask)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(adhocPage.tab('open').locator('.adhoc-tab-count')).toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(adhocPage.tab('done').locator('.adhoc-tab-count')).toHaveText('1', { timeout: UI_TIMEOUT });

    await adhocPage.selectTab('done');
    await expect(adhocPage.row(doneTask)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.statusChip(doneTask)).toContainText('Udført');
  });

  test('Tildelt = Jane sends her as the assignee filter', async ({ page }) => {
    // The index filter itself is WS-J's (#1584); this pins what the list sends.
    test.setTimeout(60000);
    const adhocPage = await openListForThisRun(page);

    const indexRequest = waitForApiRequest(
      page,
      'POST .../adhoc/index with assigneeSiteId',
      (r) => r.url().endsWith('/api/backend-configuration-pn/adhoc/index')
        && r.method() === 'POST'
        && typeof r.postDataJSON()?.assigneeSiteId === 'number',
      API_TIMEOUT,
    );
    await adhocPage.selectAssigneeFilter(worker.surname as string);
    const request = await indexRequest;

    expect(request.postDataJSON().assigneeSiteId).toBeGreaterThan(0);
    expect(request.postDataJSON().tab).toBe(0);
    expect(request.postDataJSON().status).toBeNull();
  });

  test('Søg opgave narrows the list', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    await adhocPage.search(janesTask);
    await expect(adhocPage.row(janesTask)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.row(otherTask)).toHaveCount(0);
    await expect(page.locator('app-adhoc-filters mat-label', { hasText: 'Søg opgave' })).toBeVisible();
  });
});
