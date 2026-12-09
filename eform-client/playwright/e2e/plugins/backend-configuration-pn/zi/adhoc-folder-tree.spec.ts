import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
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
const drift = `Drift-${rand}`;
const stalde = `Stalde-${rand}`;
const stald1 = `Stald 1-${rand}`;
const taskA = `Folder-A-${rand}`;
const taskB = `Folder-B-${rand}`;
const taskC = `Folder-C-${rand}`;

test.describe.serial('Adhoc M6 list — folder pane', () => {
  test('seed: property and three tasks without a folder', async ({ page }) => {
    // Property + three drawer saves through the UI.
    test.setTimeout(150000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    await adhocPage.goToAdhoc();
    for (const title of [taskA, taskB, taskC]) {
      await adhocPage.openNewTask();
      await adhocPage.selectDrawerProperty(property.name);
      await fillInDialog(page, adhocPage.drawerTitleInput(), title);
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

  test('screenshots of the list for review (CI artifact adhoc-list-screenshots)', async ({ page }) => {
    // Three full-page captures of the real app; uploaded by the workflow's "Archive adhoc list screenshots" step.
    test.setTimeout(60000);
    const dir = 'playwright-results/adhoc-list';
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await page.setViewportSize({ width: 1440, height: 900 });
    await adhocPage.loginAndOpenAdhoc();
    await expect(adhocPage.tab('open')).toHaveAttribute('aria-selected', 'true');
    await expect(adhocPage.row(taskA)).toBeVisible({ timeout: UI_TIMEOUT });
    await adhocPage.checkRow(taskA);
    await expect(page.locator('#adhocBulkBar')).toBeVisible();
    await page.screenshot({ path: `${dir}/adhoc-list-1440.png`, fullPage: true });

    const driftRow = adhocPage.folderRow(drift);
    await driftRow.hover();
    await driftRow.locator('[id^="adhocFolderMove-"]').click();
    const picker = adhocPage.folderTree().locator('select[id^="adhocFolderMoveSelect-"]');
    await expect(picker).toBeVisible({ timeout: UI_TIMEOUT });
    await page.screenshot({ path: `${dir}/adhoc-list-move-picker-1440.png`, fullPage: true });
    await picker.press('Escape');
    await expect(picker).toHaveCount(0);

    await page.setViewportSize({ width: 390, height: 844 });
    await expect(adhocPage.row(taskA)).toBeVisible();
    await page.screenshot({ path: `${dir}/adhoc-list-390.png`, fullPage: true });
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
