import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc panel Historik (#1575, spec §14; M6 WS-O side panel): an edit writes an "Edited" event, and the panel
 * renders it as a Historik row. The viewer is the actor, so the row says "dig" ("you") instead of the admin's name.
 *
 * Shard `zh` loads no DB dump, so the test seeds its own property and task. One test, to keep the shard short.
 */
const rand = generateRandmString(8).toLowerCase();
const property = makeProperty('adhoc-hist', '6666666');
const title = `Historik-${rand}`;
const renamed = `Historik-rettet-${rand}`;

test.describe.serial('Adhoc drawer — Historik from events (#1575)', () => {
  test('editing a task shows an Edited row in its Historik', async ({ page }) => {
    // Property create (SDK-backed) + task create + one edit round-trip + one drawer open.
    test.setTimeout(180000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    await adhocPage.goToAdhoc();
    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), title);
    await adhocPage.saveDrawer(true);
    // No recipients: the new task waits in Til fordeling (WS-O O7).
    await adhocPage.selectTab('toDistribute');
    await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });

    await adhocPage.openTask(title);
    await fillInDialog(page, adhocPage.drawerTitleInput(), renamed);
    await adhocPage.saveEditedDrawer();
    await expect(adhocPage.row(renamed)).toBeVisible({ timeout: UI_TIMEOUT });

    // Gem keeps the panel open on the saved task; its Historik already holds the new event.
    await expect(adhocPage.historyRows().and(page.locator('[data-type="Created"]'))).toBeVisible({ timeout: UI_TIMEOUT });
    const edited = adhocPage.historyRows().and(page.locator('[data-type="Edited"]'));
    await expect(edited).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(edited).toContainText(/Redigeret af dig|Edited by you/);
    await adhocPage.closeDrawer();
  });
});
