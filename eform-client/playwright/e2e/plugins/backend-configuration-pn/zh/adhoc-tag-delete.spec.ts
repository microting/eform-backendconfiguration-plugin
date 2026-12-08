import { test, expect, Page } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage } from '../BackendConfigurationAdhoc.page';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';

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
const BASE_URL = 'http://localhost:4200';
const rand = generateRandmString(8).toLowerCase();

const property = {
  name: `adhoc-td-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '7777777',
};
const doomedTag = `slettes-${rand}`;
const keptTag = `beholdes-${rand}`;
const taggedTitle = `Adhoc-Tagged-${rand}`;
const untaggedTitle = `Adhoc-Untagged-${rand}`;

async function login(page: Page): Promise<void> {
  await page.goto(BASE_URL);
  await new LoginPage(page).login();
}

function isIndexCall(r: import('@playwright/test').Response): boolean {
  return r.url().includes('/api/backend-configuration-pn/adhoc/index') && r.request().method() === 'POST';
}

async function createTask(adhocPage: BackendConfigurationAdhocPage, page: Page, title: string, tags: string[]): Promise<void> {
  await adhocPage.openNewTask();
  await adhocPage.selectDrawerProperty(property.name);
  await fillInDialog(page, adhocPage.drawerTitleInput(), title);
  for (const tag of tags) {
    await adhocPage.selectDrawerTag(tag);
    await expect(adhocPage.drawerSelectedTagChips().filter({ hasText: tag })).toBeVisible({ timeout: UI_TIMEOUT });
  }
  await adhocPage.saveDrawer(true);
  await expect(adhocPage.row(title)).toBeVisible({ timeout: UI_TIMEOUT });
}

test.describe.serial('Adhoc overblik — tag delete from the filter popup (#1565)', () => {
  test('seed: property, two tags from the popup, a tagged and an untagged task', async ({ page }) => {
    // Property create (SDK-backed) + two tag creates + two task creates.
    test.setTimeout(180000);
    await login(page);

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();
    for (const tag of [doomedTag, keptTag]) {
      await adhocPage.createTagInFilter(tag);
      await expect(adhocPage.tagFilterRow(tag)).toBeVisible({ timeout: UI_TIMEOUT });
    }
    // Close the popup (toggle button) before opening the drawer.
    await adhocPage.tagFilterBtn().click();
    await expect(adhocPage.tagFilterPanel()).toHaveCount(0, { timeout: UI_TIMEOUT });

    await createTask(adhocPage, page, taggedTitle, [doomedTag, keptTag]);
    await createTask(adhocPage, page, untaggedTitle, []);
    await expect(adhocPage.columnCell(taggedTitle, 'tags')).toContainText(doomedTag);
    await expect(adhocPage.columnCell(taggedTitle, 'tags')).toContainText(keptTag);
  });

  test('deleting a tag that is an active filter drops the filter and the tag from its task', async ({ page }) => {
    // Login + filter re-fetch + tag delete + re-fetch + one reload.
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();
    await expect(adhocPage.row(untaggedTitle)).toBeVisible({ timeout: UI_TIMEOUT });

    // Filter on the doomed tag: only the tagged task is left.
    await adhocPage.openTagFilterPanel();
    await Promise.all([
      waitForApiResponse(page, 'POST .../adhoc/index (tag filter on)', isIndexCall, API_TIMEOUT),
      adhocPage.tagFilterCheckbox(doomedTag).click(),
    ]);
    await expect(adhocPage.tagFilterCountBadge()).toHaveText('1', { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(taggedTitle)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.row(untaggedTitle)).toHaveCount(0, { timeout: UI_TIMEOUT });

    // Delete it: the filter is dropped, so the table re-fetches unfiltered.
    const unfilteredIndex = waitForApiResponse(page, 'POST .../adhoc/index (tag filter dropped)', isIndexCall, API_TIMEOUT);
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
    await expect(adhocPage.columnCell(taggedTitle, 'tags')).toContainText(keptTag, { timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(taggedTitle, 'tags')).not.toContainText(doomedTag);
    await adhocPage.openTagFilterPanel();
    await expect(adhocPage.tagFilterRow(keptTag)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.tagFilterRow(doomedTag)).toHaveCount(0);
  });
});
