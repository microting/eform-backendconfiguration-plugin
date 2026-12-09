import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT, ignoreUnhandledRejections } from '../wait-helpers';

/**
 * Adhoc overblik — tag create, filter and delete in the toolbar tag popup
 * (#1565).
 *
 * A safety net for TODAY's behaviour ahead of the Adhoc rebuild:
 *   - Tags created in the popup are global and immediately pickable in the
 *     drawer.
 *   - Checking a tag filters the table and shows a count badge.
 *   - The row's delete icon removes the tag at once (no confirm modal), also
 *     from every task carrying it; an active filter on that tag is dropped,
 *     so the table is unfiltered again. Other tags are untouched.
 *
 * Tag names are chosen so neither is a substring of the other.
 */
const rand = generateRandmString(8).toLowerCase();

const property = makeProperty('adhoc-td', '7777777');
const doomedTag = `slettes-${rand}`;
const keptTag = `beholdes-${rand}`;
const taggedTitle = `Adhoc-Tagged-${rand}`;
const untaggedTitle = `Adhoc-Untagged-${rand}`;

test.describe.serial('Adhoc overblik — tag delete from the filter popup (#1565)', () => {
  test('seed: property, two tags from the popup, a tagged and an untagged task', async ({ page }) => {
    // Property create (SDK-backed) + two tag creates + two task creates.
    test.setTimeout(180000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    await adhocPage.goToAdhoc();
    for (const tag of [doomedTag, keptTag]) {
      await adhocPage.createTagInFilter(tag);
      await expect(adhocPage.tagFilterRow(tag)).toBeVisible({ timeout: UI_TIMEOUT });
    }
    // Close the popup (toggle button) before opening the drawer.
    await adhocPage.tagFilterBtn().click();
    await expect(adhocPage.tagFilterPanel()).toHaveCount(0, { timeout: UI_TIMEOUT });

    await adhocPage.createTaskWithTags(property.name, taggedTitle, [doomedTag, keptTag]);
    await adhocPage.createTaskWithTags(property.name, untaggedTitle, []);
    // No recipients: both tasks wait in Til fordeling (WS-O O7).
    await adhocPage.selectTab('toDistribute');
    await expect(adhocPage.columnCell(taggedTitle, 'title')).toContainText(doomedTag);
    await expect(adhocPage.columnCell(taggedTitle, 'title')).toContainText(keptTag);
  });

  test('deleting a tag that is an active filter drops the filter and the tag from its task', async ({ page }) => {
    // Login + filter re-fetch + tag delete + re-fetch + one reload.
    test.setTimeout(120000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.selectTab('toDistribute');
    await expect(adhocPage.row(untaggedTitle)).toBeVisible({ timeout: UI_TIMEOUT });

    // Filter on the doomed tag: only the tagged task is left.
    await adhocPage.openTagFilterPanel();
    await Promise.all([
      adhocPage.waitForAdhocApi('tag filter on', 'POST', 'index'),
      adhocPage.tagFilterCheckbox(doomedTag).click(),
    ]);
    await expect(adhocPage.tagFilterCountBadge()).toHaveText('1', { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(taggedTitle)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.row(untaggedTitle)).toHaveCount(0, { timeout: UI_TIMEOUT });

    // Delete it: the filter is dropped, so the table re-fetches unfiltered.
    const unfilteredIndex = adhocPage.waitForAdhocApi('tag filter dropped', 'POST', 'index');
    // Awaited after the delete; keep an early timeout from failing the run unobserved.
    ignoreUnhandledRejections(unfilteredIndex);
    await adhocPage.deleteTagInFilter(doomedTag);
    await unfilteredIndex;
    await expect(adhocPage.tagFilterRow(doomedTag)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(adhocPage.tagFilterRow(keptTag)).toBeVisible();
    await expect(adhocPage.tagFilterCountBadge()).toHaveCount(0);
    await expect(adhocPage.row(untaggedTitle)).toBeVisible({ timeout: UI_TIMEOUT });

    // The server dropped the tag from the task too, not only from the cache.
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await adhocPage.selectTab('toDistribute');
    await expect(adhocPage.columnCell(taggedTitle, 'title')).toContainText(keptTag, { timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(taggedTitle, 'title')).not.toContainText(doomedTag);
    await adhocPage.openTagFilterPanel();
    await expect(adhocPage.tagFilterRow(keptTag)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.tagFilterRow(doomedTag)).toHaveCount(0);
  });
});
