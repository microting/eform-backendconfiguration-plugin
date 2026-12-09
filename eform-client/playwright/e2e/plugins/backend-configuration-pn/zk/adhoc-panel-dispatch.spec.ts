import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc M6 side panel — Til fordeling, Gem, Tildel og udsend, Udsend igen, Mappe and the edit conflict
 * (WS-O, spec §18 Web 2-4, §13.1, §10.4). Shard zk loads no DB dump: the first test seeds a property and the worker
 * "Jane Doe…" through the UI. Worker groups have no UI seeding helper in this suite; the group parts of Tildelt and
 * the toast are covered by the panel's Angular specs.
 */
const rand = generateRandmString(6).toLowerCase();
const property = makeProperty('adhoc-panel', '7171717');
const worker: PropertyWorker = {
  name: 'Jane',
  surname: `Doe${rand}`,
  workerEmail: `jane.doe.${rand}@example.org`,
  properties: [property.name],
};
const title = `Skift pære ${rand}`;
const renamed = `Skift pære i laden ${rand}`;
const folder = `Lade-${rand}`;
const comment = `Husk stigen ${rand}`;
const ADHOC_URL = 'http://localhost:4200/plugins/backend-configuration-pn/adhoc-tasks';

test.describe.serial('Adhoc M6 side panel — Udsend', () => {
  test('seed: property and the worker Jane', async ({ page }) => {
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

  test('a task without recipients waits in Til fordeling; Gem, then Tildel og udsend', async ({ page }) => {
    // One create, one Gem, one dispatch and their list reloads.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.search(rand);

    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await adhocPage.fillTitle(title);
    await expect(page.locator('#adhocCreateHint')).toContainText('Uden modtagere lander opgaven i Til fordeling.');
    await expect(page.locator('#adhocPanelCreate')).toContainText('Opret opgave');
    await adhocPage.saveDrawer(true);
    await expect(page.locator('.toast-success .toast-message').first()).toContainText(`"${title}" ligger i Til fordeling.`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocToDistributeBadge')).toHaveText('1', { timeout: UI_TIMEOUT });

    await adhocPage.selectTab('toDistribute');
    await adhocPage.openTask(title);
    await expect(page.locator('#adhocPanelHeader')).toContainText('Oprettet af');

    // Gem: the draft bar shows while the title differs, and the save writes an Edited event.
    await adhocPage.fillTitle(renamed);
    await expect(page.locator('#adhocDraftBar')).toContainText('Ændringer er ikke gemt');
    await adhocPage.saveEditedDrawer();
    await expect(adhocPage.historyRows().and(page.locator('[data-type="Edited"]'))).toContainText('Redigeret af dig kl.', { timeout: UI_TIMEOUT });

    // A deadline alone is not enough: Udsend needs a recipient (advisory hint on fordel).
    await adhocPage.quickDeadline('tomorrow');
    await expect(page.locator('#adhocDispatchBtn')).toBeDisabled();
    await expect(page.locator('#adhocDispatchBtn')).toContainText('Udsend opgave');
    await expect(page.locator('#adhocDispatchHint')).toContainText('Vælg modtagere under Tildelt og en frist under Udfør senest.');

    await adhocPage.assignDrawerWorker(worker.surname as string);
    await expect(adhocPage.pendingSummary()).toContainText('Nye:');
    await expect(adhocPage.pendingSummary()).toContainText(worker.surname as string);

    // Leaving with unsent recipients asks first; "Annullér" keeps the panel and the pending change.
    await page.locator('#adhocPanelClose').click();
    await expect(adhocPage.blockedMessage()).toContainText('Du har ikke udsendt ændringer');
    await expect(adhocPage.blockedMessage()).toContainText('Kassér ændringer?');
    await page.locator('#adhocPanelDiscardCancel').click();
    await expect(adhocPage.blockedMessage()).toHaveCount(0);
    await expect(adhocPage.pendingSummary()).toBeVisible();

    await adhocPage.dispatch();
    await expect(page.locator('.toast-success .toast-message').first())
      .toContainText(new RegExp(`"${renamed}" er fordelt til .*${worker.surname} med frist \\d{2}\\.\\d{2}\\.\\d{4}`), { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocToDistributeBadge')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await adhocPage.selectTab('open');
    await expect(adhocPage.row(renamed)).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('Udsend igen posts the typed comment; Mappe applies at once', async ({ page }) => {
    // One dispatch, one reopen, one folder create and one move.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.search(rand);

    await adhocPage.openTask(renamed);
    await expect(adhocPage.historyRows().and(page.locator('[data-type="Dispatched"]')))
      .toContainText(new RegExp(`Udsendt af dig kl\\. \\d{2}\\.\\d{2} til .*${worker.surname}`), { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocDispatchBtn')).toContainText('Udsend opgave igen');

    // The comment being typed goes with Udsend (not with Enter).
    await page.locator('#adhocPanelCommentInput').fill(comment);
    await adhocPage.dispatch();
    await expect(page.locator('.toast-success .toast-message').first())
      .toContainText(`"${renamed}" er sendt igen til`, { timeout: UI_TIMEOUT });

    await adhocPage.openTask(renamed);
    await expect(adhocPage.commentTexts()).toHaveText([comment], { timeout: UI_TIMEOUT });
    await expect(adhocPage.historyRows().and(page.locator('[data-type="Redispatched"]'))).toContainText(/med kommentar$/);
    await adhocPage.closeDrawer();

    await adhocPage.createFolder(folder);
    await adhocPage.openTask(renamed);
    await adhocPage.moveTaskToFolderInPanel(folder);
    await expect(adhocPage.columnCell(renamed, 'folder')).toContainText(folder, { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocDraftBar')).toHaveCount(0);
  });

  test('two leaders edit the same task: the second Gem keeps its draft, one message, and saves on the new version', async ({ page, context }) => {
    // Two pages, two task loads, three Gem round-trips and one reload.
    test.setTimeout(90000);
    const first = new BackendConfigurationAdhocPage(page);
    await first.loginAndOpenAdhoc();
    await first.search(rand);
    await first.openTask(renamed);

    // The second page shares the signed-in session (same browser context).
    const otherPage = await context.newPage();
    const second = new BackendConfigurationAdhocPage(otherPage);
    await otherPage.goto(ADHOC_URL);
    await second.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await second.search(rand);
    await second.openTask(renamed);
    await second.fillTitle(`Skiftet af en anden ${rand}`);
    await second.saveEditedDrawer();
    await otherPage.close();

    const mine = `Mit forslag ${rand}`;
    await first.fillTitle(mine);
    await Promise.all([first.waitForAdhocApi('stale Gem', 'PUT', '\\d+'), page.locator('#adhocDraftSave').click()]);
    const conflictToasts = page.locator('#toast-container .toast-error');
    await expect(conflictToasts).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(conflictToasts).toContainText('Opgaven er ændret af en anden. Dine ændringer er bevaret');
    // The draft survived the conflict: still my title, still unsaved.
    await expect(first.drawerTitleInput()).toHaveValue(mine);
    await expect(page.locator('#adhocDraftBar')).toBeVisible();

    // Gem again goes through on the new version.
    await first.saveEditedDrawer();
    await expect(first.row(mine)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocDraftBar')).toHaveCount(0);
  });
});
