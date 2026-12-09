import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc M6 folder pane (WS-N, spec §12 / §18 Web 7, p2-s0-04, and the Angular half of p1-s4-01 handed over by WS-I):
 * create a folder and a subfolder, drag a task into the subfolder, filter by folder (subfolders included) and by
 * "Uden mappe", bulk move, inline rename, the "into its own subfolder" refusal and the delete with its confirm text.
 * Runs as admin with AdhocAccessEnforced off, so `GET me` answers owner and every management control is shown.
 */
const rand = generateRandmString(6).toLowerCase();
const property = makeProperty('adhoc-folders', '5555555');
// The tasks are sent to this worker, so they are open (ny): the tree counts open tasks only, and a task without
// recipients would wait in Til fordeling (WS-O O7).
const worker: PropertyWorker = {
  name: 'John',
  surname: `Smith${rand}`,
  workerEmail: `john.smith.${rand}@example.org`,
  properties: [property.name],
};
const drift = `Drift-${rand}`;
const stalde = `Stalde-${rand}`;
const stald1 = `Stald 1-${rand}`;
const taskA = `Folder-A-${rand}`;
const taskB = `Folder-B-${rand}`;
const taskC = `Folder-C-${rand}`;

test.describe.serial('Adhoc M6 list — folder pane', () => {
  test('seed: property, a worker and three open tasks without a folder', async ({ page }) => {
    // Property + device user + three panel creates through the UI.
    test.setTimeout(210000);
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
    for (const title of [taskA, taskB, taskC]) {
      await adhocPage.openNewTask();
      await adhocPage.selectDrawerProperty(property.name);
      await fillInDialog(page, adhocPage.drawerTitleInput(), title);
      await adhocPage.assignDrawerWorker(worker.surname as string);
      await adhocPage.saveDrawer(true);
    }
    await expect(adhocPage.row(taskC)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(taskA, 'folder')).toContainText('Uden mappe');
  });

  test('create a folder and a subfolder, drag a task into the subfolder, filter by folder', async ({ page }) => {
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    await adhocPage.createFolder(drift);
    await adhocPage.createFolder(stalde, drift);
    expect(await adhocPage.folderCount(drift)).toBe(0);
    expect(await adhocPage.folderCount(stalde)).toBe(0);

    await adhocPage.selectFolder('all');
    await adhocPage.dragTaskToFolder(taskA, stalde);
    await expect(adhocPage.columnCell(taskA, 'folder')).toContainText(`${drift} › ${stalde}`, { timeout: UI_TIMEOUT });
    await expect(adhocPage.folderRow(drift).locator('.archive-folder-row__count')).toHaveText('1', { timeout: UI_TIMEOUT });

    // A folder lists its subfolders' tasks too; "Uden mappe" does not list it.
    await adhocPage.selectFolder(drift);
    await expect(adhocPage.row(taskA)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.row(taskB)).toHaveCount(0);
    await adhocPage.selectFolder('none');
    await expect(adhocPage.row(taskB)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.row(taskA)).toHaveCount(0);
  });

  test('bulk move two rows into a folder clears the selection', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    await adhocPage.checkRow(taskB);
    await adhocPage.checkRow(taskC);
    await expect(page.locator('#adhocBulkBar')).toContainText('2 valgt');
    await adhocPage.bulkMoveTo(drift);

    await expect(adhocPage.columnCell(taskB, 'folder')).toContainText(drift, { timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(taskC, 'folder')).toContainText(drift);
    await expect(page.locator('#adhocBulkBar')).toHaveCount(0);
  });

  test('screenshots of the list for review, in both themes (CI artifact adhoc-list-screenshots)', async ({ page }) => {
    // Full-page captures of the real app, uploaded by the workflow's "Archive adhoc list screenshots" step. Each view
    // is taken in the default theme (body.theme-eform) and again with the workspace theme's body class (CSS only).
    test.setTimeout(90000);
    const dir = 'playwright-results/adhoc-list';
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const capture = async (name: string): Promise<void> => {
      await page.screenshot({ path: `${dir}/adhoc-list-eform-${name}.png`, fullPage: true });
      await page.evaluate(() => document.body.classList.replace('theme-eform', 'theme-workspace'));
      try {
        await page.screenshot({ path: `${dir}/adhoc-list-workspace-${name}.png`, fullPage: true });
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
    const showSelectedRow = async (): Promise<void> => {
      await expect(adhocPage.tab('open')).toHaveAttribute('aria-selected', 'true', { timeout: UI_TIMEOUT });
      await expect(adhocPage.row(taskA)).toBeVisible({ timeout: UI_TIMEOUT });
      await adhocPage.checkRow(taskA);
      await expect(page.locator('#adhocBulkBar')).toBeVisible({ timeout: UI_TIMEOUT });
    };

    await page.setViewportSize({ width: 1440, height: 900 });
    await adhocPage.loginAndOpenAdhoc();
    await showSelectedRow();
    await capture('1440');

    const driftRow = adhocPage.folderRow(drift);
    await driftRow.hover();
    await driftRow.locator('[id^="adhocFolderMove-"]').click();
    const picker = adhocPage.folderTree().locator('select[id^="adhocFolderMoveSelect-"]');
    await expect(picker).toBeVisible({ timeout: UI_TIMEOUT });
    await capture('move-picker-1440');
    await picker.press('Escape');
    await expect(picker).toHaveCount(0);

    // Phone width: resize first, then reload, so the shell lays out for 390 px from the start.
    await page.setViewportSize({ width: 390, height: 844 });
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    // No row selection here: the 1440 captures already show a selected row.
    // At phone width the shell's side navigation is an overlay; close it so the list is what the capture shows.
    await closeSideNav();
    await expect(adhocPage.tab('open')).toHaveAttribute('aria-selected', 'true', { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(taskA)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect.poll(() => page.evaluate(() => document.documentElement.clientWidth), { timeout: UI_TIMEOUT }).toBe(390);
    // Nothing in the Adhoc list may push it wider than the phone. Measured on the list itself: the default
    // theme's app header is a fixed 1920 px wide until eform-angular-frontend#8279 caps it, which makes the
    // whole document 1920 px wide on any page (not an Adhoc layout issue).
    const listBox = await page.evaluate(() => {
      const list = document.querySelector('#main-list-view') as HTMLElement;
      return { right: list.getBoundingClientRect().right, scrollWidth: list.scrollWidth, clientWidth: list.clientWidth };
    });
    // TODO(#8279): restore the document-level scrollWidth <= 390 check once the header cap is on stable
    expect(listBox.right).toBeLessThanOrEqual(390);
    expect(listBox.scrollWidth).toBeLessThanOrEqual(listBox.clientWidth);
    await capture('390');

    // One other default-theme page of the plugin (the properties list with this run's seeded property), so the
    // app header cap from eform-angular-frontend#8279 can be checked outside Adhoc.
    const otherPage = async (name: string): Promise<void> => {
      await page.goto('http://localhost:4200/plugins/backend-configuration-pn/properties');
      if (name === '390') {
        await closeSideNav();
      }
      await expect(page.getByText(property.name).first()).toBeVisible({ timeout: UI_TIMEOUT });
      await page.screenshot({ path: `${dir}/other-page-eform-${name}.png`, fullPage: true });
    };
    await otherPage('390');
    await page.setViewportSize({ width: 1440, height: 900 });
    await otherPage('1440');
  });

  test('inline rename updates the path in the list', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    await adhocPage.renameFolder(stalde, stald1);
    await expect(adhocPage.columnCell(taskA, 'folder')).toContainText(`${drift} › ${stald1}`, { timeout: UI_TIMEOUT });
  });

  test('"Flyt mappe" moves a folder from the keyboard path (menu), no drag needed', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    // Stald 1 out to the top level and back inside Drift, both through the picker.
    await adhocPage.moveFolderViaMenu(stald1, 'Øverste niveau');
    await expect(adhocPage.columnCell(taskA, 'folder')).not.toContainText(drift, { timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(taskA, 'folder')).toContainText(stald1);
    await adhocPage.moveFolderViaMenu(stald1, `Inde i ${drift}`);
    await expect(adhocPage.columnCell(taskA, 'folder')).toContainText(`${drift} › ${stald1}`, { timeout: UI_TIMEOUT });
  });

  test('a folder cannot be dropped into its own subfolder', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    let moveRequests = 0;
    page.on('request', (r) => {
      if (/\/adhoc\/folders\/\d+\/move$/.test(r.url())) {
        moveRequests++;
      }
    });
    await adhocPage.dragFolder(drift, stald1, 'inside');

    await expect(adhocPage.folderError()).toHaveText('En mappe kan ikke flyttes ind i sin egen undermappe.', { timeout: UI_TIMEOUT });
    expect(moveRequests).toBe(0);
  });

  test('delete names the folders and tasks, then every task is under Uden mappe', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    const confirmText = await adhocPage.deleteFolder(drift);
    expect(confirmText).toContain('2 mapper og 3 opgaver berøres');

    await expect(adhocPage.folderRow(drift)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await adhocPage.selectFolder('none');
    for (const title of [taskA, taskB, taskC]) {
      await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });
    }
  });
});
