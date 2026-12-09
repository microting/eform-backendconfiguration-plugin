import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT, settleTransitions } from '../wait-helpers';

/**
 * Adhoc M6 side panel — "Ny opgave" sent at once, the footer (Markér udført, Arkivér, Gendan, Slet) and "…" Kopiér
 * (WS-O, spec §18 Web 2-3), then screenshots of the panel in both themes for review (CI artifact
 * adhoc-panel-screenshots). Shard zl (split from zk so each shard stays under 3 minutes) loads no DB dump: the first
 * test seeds a property and a worker through the UI.
 */
const rand = generateRandmString(6).toLowerCase();
const property = makeProperty('adhoc-footer', '7272727');
const worker: PropertyWorker = {
  name: 'John',
  surname: `Smith${rand}`,
  workerEmail: `john.smith.${rand}@example.org`,
  properties: [property.name],
};
const title = `Rens tagrende ${rand}`;
const screenTask = `Skærm i stalden ${rand}`;

test.describe.serial('Adhoc M6 side panel — create and footer', () => {
  test('seed: property and the worker John', async ({ page }) => {
    // Property + device user, both SDK-backed.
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
  });

  test('Opret og udsend, Markér udført, Arkivér, Gendan, Kopiér and Slet', async ({ page }) => {
    // One create, complete, archive, restore, copy and delete, each with its list reload.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.search(rand);

    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await adhocPage.fillTitle(title);
    await adhocPage.assignDrawerWorker(worker.surname as string);
    await adhocPage.quickDeadline('week');
    await expect(page.locator('#adhocPanelCreate')).toContainText('Opret og udsend');
    await expect(page.locator('#adhocCreateHint')).toHaveCount(0);
    await adhocPage.saveDrawer(true);
    await expect(page.locator('.toast-success .toast-message').first())
      .toContainText(new RegExp(`"${title}" er fordelt til .*${worker.surname} med frist`), { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });

    // Markér udført: the performer modal, then the task leaves Åbne for Udførte.
    await adhocPage.completeTask(title);
    await adhocPage.confirmComplete();
    await expect(adhocPage.row(title)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocPanelComplete')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await adhocPage.closeDrawer();
    await adhocPage.selectTab('done');
    await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });

    await adhocPage.archiveTask(title);
    await expect(page.locator('#adhocPanelRestore')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocPanelArchive')).toHaveCount(0);
    await adhocPage.selectTab('archived');
    await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });

    await adhocPage.restoreTask(title);
    await adhocPage.selectTab('done');
    await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });

    // "…" > Kopiér opgave: the panel opens on the copy, a task of its own with the same title.
    await adhocPage.copyTask(title, false);
    // Slet on the copy: the C8 text, then it is gone and the source stays.
    await page.locator('#adhocPanelDelete').click();
    await expect(page.locator('#adhocPanelDeleteBar'))
      .toContainText('Slet opgaven? Den kan ikke gendannes. Kommentarer og billeder slettes også.');
    await page.locator('#adhocPanelDeleteCancel').click();
    await expect(page.locator('#adhocPanelDeleteBar')).toHaveCount(0);
    await adhocPage.deleteOpenTask();
    await expect(adhocPage.row(title)).toHaveCount(1, { timeout: UI_TIMEOUT });
  });

  test('screenshots of the panel for review, in both themes (CI artifact adhoc-panel-screenshots)', async ({ page }) => {
    // Full-page captures of the real app, uploaded by the workflow's "Archive adhoc panel screenshots" step. Each view
    // is taken in the default theme (body.theme-eform) and again with the workspace theme's body class (CSS only).
    // One create, one archive and two page loads besides the captures.
    test.setTimeout(90000);
    const dir = 'playwright-results/adhoc-panel';
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const capture = async (name: string): Promise<void> => {
      await settleTransitions(page);
      await page.screenshot({ path: `${dir}/adhoc-panel-eform-${name}.png`, fullPage: true });
      await page.evaluate(() => document.body.classList.replace('theme-eform', 'theme-workspace'));
      try {
        // The theme swap starts colour transitions (e.g. the chips' 0.18 s background-color) too.
        await settleTransitions(page);
        await page.screenshot({ path: `${dir}/adhoc-panel-workspace-${name}.png`, fullPage: true });
      } finally {
        // Back to the default theme even when the capture fails, so later steps see the page as the app left it.
        await page.evaluate(() => document.body.classList.replace('theme-workspace', 'theme-eform'));
      }
    };
    // At phone width the shell's side navigation is an overlay: close it and wait until it has left the view.
    const closeSideNav = async (): Promise<void> => {
      const navBackdrop = page.locator('.mat-drawer-backdrop.mat-drawer-shown');
      if (await navBackdrop.isVisible()) {
        await navBackdrop.click();
      } else if ((await page.locator('mat-drawer.mat-drawer-opened').count()) > 0) {
        await page.keyboard.press('Escape');
      }
      await expect(page.locator('mat-drawer.mat-drawer-opened')).toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(page.locator('mat-drawer')).toBeHidden({ timeout: UI_TIMEOUT });
    };
    const leaveWithoutSaving = async (): Promise<void> => {
      await page.locator('#adhocPanelClose').click();
      await adhocPage.discardChanges();
      await adhocPage.panel().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
    };

    await page.setViewportSize({ width: 1440, height: 900 });
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.search(rand);
    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await adhocPage.fillTitle(screenTask);
    await adhocPage.saveDrawer(true);
    await adhocPage.selectTab('toDistribute');

    // Web 4: a fordel task with a pending recipient and the picker open.
    await adhocPage.openTask(screenTask);
    await adhocPage.assignDrawerWorker(worker.surname as string);
    await expect(adhocPage.pendingSummary()).toBeVisible();
    await capture('edit-1440');

    await page.locator('#adhocDeadlinePick').click();
    await expect(page.locator('#adhocDeadlineCalendar')).toBeVisible({ timeout: UI_TIMEOUT });
    await capture('calendar-1440');
    await page.locator('#adhocCalClose').click();
    await leaveWithoutSaving();

    // Web 3: Ny opgave with a recipient.
    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await adhocPage.fillTitle(`Ny ${rand}`);
    await adhocPage.assignDrawerWorker(worker.surname as string);
    await capture('create-1440');
    await leaveWithoutSaving();

    // Phone width: resize first, then reload, so the shell lays out for 390 px from the start.
    await page.setViewportSize({ width: 390, height: 844 });
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await closeSideNav();
    await adhocPage.search(rand);
    await adhocPage.selectTab('toDistribute');
    await adhocPage.openTask(screenTask);
    await expect.poll(() => page.evaluate(() => document.documentElement.clientWidth), { timeout: UI_TIMEOUT }).toBe(390);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390);
    const panelBox = await adhocPage.panel().boundingBox();
    expect((panelBox?.x ?? 0) + (panelBox?.width ?? 0)).toBeLessThanOrEqual(390);
    await capture('edit-390');

    // An archived task: read-only fields, Gendan and Slet.
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await adhocPage.search(rand);
    await adhocPage.selectTab('toDistribute');
    await adhocPage.archiveTask(screenTask);
    await expect(page.locator('#adhocPanelRestore')).toBeVisible({ timeout: UI_TIMEOUT });
    await capture('archived-1440');
  });
});
