import { test, expect, Page } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc overblik — drawer comments and "Kopier opgave" (#1565).
 *
 * A safety net for TODAY's behaviour ahead of the Adhoc rebuild; it pins
 * what the page does, not what it should do:
 *   - Comments are add-only and post immediately from the edit drawer (no
 *     "Gem ændringer" needed); view mode lists them without the composer;
 *     create mode has no comment section at all.
 *   - Copy creates the copy server-side as soon as the modal is confirmed,
 *     keeps the source's title, tags and description, and opens it straight
 *     in the edit drawer. "Ja" copies the comments, "Nej" does not. Closing
 *     that drawer without saving still leaves the copy behind.
 *
 * Titles are chosen so none is a substring of another (`row()` matches by
 * text). Shard `zh` loads no DB dump, so the first test seeds its own data.
 */
const BASE_URL = 'http://localhost:4200';
const rand = generateRandmString(8).toLowerCase();

const property = {
  name: `adhoc-cc-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '5555555',
};
const sourceTitle = `Kilde-${rand}`;
const renamedCopyTitle = `Kopi-med-${rand}`;
const description = `Beskrivelse ${rand}`;
const tagName = `adhoc-cc-tag-${rand}`;
const commentText = `Kommentar fra web ${rand}`;

async function login(page: Page): Promise<void> {
  await page.goto(BASE_URL);
  await new LoginPage(page).login();
}

test.describe.serial('Adhoc overblik — comments and copy (#1565)', () => {
  test('seed: property + one tagged task with a description', async ({ page }) => {
    // Property create (SDK-backed) + one task create.
    test.setTimeout(180000);
    await login(page);

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();
    await adhocPage.openNewTask();
    // Create mode has no comment section: comments need an existing task.
    await expect(page.locator('.adhoc-drawer .adhoc-drawer__comments')).toHaveCount(0);
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), sourceTitle);
    await fillInDialog(page, adhocPage.drawerDescriptionTextarea(), description);
    await adhocPage.createDrawerTag(tagName);
    await expect(adhocPage.drawerSelectedTagChips().filter({ hasText: tagName })).toBeVisible({ timeout: UI_TIMEOUT });
    await adhocPage.saveDrawer(true);
    await expect(adhocPage.row(sourceTitle)).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('a comment added in the edit drawer is saved at once and shown read-only in view mode', async ({ page }) => {
    // Login + two drawer opens (each a task re-fetch) + one comment post.
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await adhocPage.openTaskFromRowMenu(sourceTitle, 'edit');
    await expect(adhocPage.commentRows()).toHaveCount(0);
    await adhocPage.addComment(commentText);
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });
    await expect(adhocPage.commentComposer().locator('textarea')).toHaveValue('');

    // Close WITHOUT saving: the comment is already stored server-side.
    await adhocPage.closeDrawer();

    await adhocPage.openTaskFromRowMenu(sourceTitle, 'view');
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });
    await expect(adhocPage.commentComposer()).toHaveCount(0);
    await adhocPage.closeDrawer();
  });

  test('copy "with comments" opens the copy in the edit drawer with title, description, tag and comment', async ({ page }) => {
    // Login + copy round-trip + one update round-trip.
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await adhocPage.copyTask(sourceTitle, true);

    // The edit drawer is on the copy: same title and content as the source.
    await expect(adhocPage.drawerSaveBtn()).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.drawerTitleInput()).toHaveValue(sourceTitle);
    await expect(adhocPage.drawerDescriptionTextarea()).toHaveValue(description);
    await expect(adhocPage.drawerSelectedTagChips().filter({ hasText: tagName })).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });

    await fillInDialog(page, adhocPage.drawerTitleInput(), renamedCopyTitle);
    await adhocPage.saveEditedDrawer();

    // Both the source and the renamed copy are listed; the copy kept the tag.
    await expect(adhocPage.row(sourceTitle)).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(renamedCopyTitle)).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(renamedCopyTitle, 'tags')).toContainText(tagName);

    // The copied comment is stored on the copy, not just shown in the drawer.
    await adhocPage.openTaskFromRowMenu(renamedCopyTitle, 'view');
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });
    await adhocPage.closeDrawer();
  });

  test('copy "without comments" leaves the comments behind, and the copy survives closing the drawer unsaved', async ({ page }) => {
    // Login + copy round-trip + one page reload.
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await adhocPage.copyTask(sourceTitle, false);
    await expect(adhocPage.drawerTitleInput()).toHaveValue(sourceTitle);
    await expect(adhocPage.commentRows()).toHaveCount(0);

    // Closing without saving does not refresh the table (the drawer closes
    // with `false`), so reload to read what the server now holds.
    await adhocPage.closeDrawer();
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });

    // Today the copy is a real task from the moment the modal is confirmed:
    // the source title is now listed twice.
    await expect(adhocPage.row(sourceTitle)).toHaveCount(2, { timeout: UI_TIMEOUT });
  });
});
