import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc overblik — panel comments and "Kopier opgave" (#1565).
 *
 * A safety net for TODAY's behaviour ahead of the Adhoc rebuild; it pins
 * what the page does, not what it should do:
 *   - Comments are add-only and post immediately from the side panel (no
 *     "Gem" needed) and are there again after closing and reopening;
 *     create mode has no comment section at all.
 *   - Copy creates the copy server-side as soon as the modal is confirmed,
 *     keeps the source's title, tags and description, and opens it straight
 *     in the side panel. "Ja" copies the comments, "Nej" does not. Closing
 *     that panel without saving still leaves the copy behind.
 *
 * Titles are chosen so none is a substring of another (`row()` matches by
 * text). Shard `zh` loads no DB dump, so the first test seeds its own data.
 */
const rand = generateRandmString(8).toLowerCase();

const property = makeProperty('adhoc-cc', '5555555');
const sourceTitle = `Kilde-${rand}`;
const renamedCopyTitle = `Kopi-med-${rand}`;
const description = `Beskrivelse ${rand}`;
const tagName = `adhoc-cc-tag-${rand}`;
const commentText = `Kommentar fra web ${rand}`;

test.describe.serial('Adhoc overblik — comments and copy (#1565)', () => {
  test('seed: property + one tagged task with a description', async ({ page }) => {
    // Property create (SDK-backed) + one task create.
    test.setTimeout(180000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    await adhocPage.goToAdhoc();
    await adhocPage.openNewTask();
    // Create mode has no comment section: comments need an existing task.
    await expect(adhocPage.commentSection()).toHaveCount(0);
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), sourceTitle);
    await fillInDialog(page, adhocPage.drawerDescriptionTextarea(), description);
    await adhocPage.createDrawerTag(tagName);
    await expect(adhocPage.drawerSelectedTagChips().filter({ hasText: tagName })).toBeVisible({ timeout: UI_TIMEOUT });
    await adhocPage.saveDrawer(true);
    // No recipients: the task (and later its copies) waits in Til fordeling (WS-O O7).
    await adhocPage.selectTab('toDistribute');
    await expect(adhocPage.row(sourceTitle)).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('a comment added in the panel is saved at once and is there after closing unsaved', async ({ page }) => {
    // Login + two drawer opens (each a task re-fetch) + one comment post.
    test.setTimeout(120000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.selectTab('toDistribute');

    await adhocPage.openTask(sourceTitle);
    await expect(adhocPage.commentRows()).toHaveCount(0);
    await adhocPage.addComment(commentText);
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });
    await expect(adhocPage.commentComposer()).toHaveValue('');

    // Close WITHOUT saving: the comment is already stored server-side.
    await adhocPage.closeDrawer();

    await adhocPage.openTask(sourceTitle);
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });
    await adhocPage.closeDrawer();
  });

  test('copy "with comments" opens the copy in the panel with title, description, tag and comment', async ({ page }) => {
    // Login + copy round-trip + one update round-trip.
    test.setTimeout(120000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.selectTab('toDistribute');

    await adhocPage.copyTask(sourceTitle, true);

    // The panel is on the copy: same title and content as the source.
    await expect(adhocPage.panel()).toHaveAttribute('data-mode', 'edit', { timeout: UI_TIMEOUT });
    await expect(adhocPage.drawerTitleInput()).toHaveValue(sourceTitle);
    await expect(adhocPage.drawerDescriptionTextarea()).toHaveValue(description);
    await expect(adhocPage.drawerSelectedTagChips().filter({ hasText: tagName })).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });

    await fillInDialog(page, adhocPage.drawerTitleInput(), renamedCopyTitle);
    await adhocPage.saveEditedDrawer();

    // Both the source and the renamed copy are listed; the copy kept the tag.
    await expect(adhocPage.row(sourceTitle)).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(renamedCopyTitle)).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(adhocPage.columnCell(renamedCopyTitle, 'title')).toContainText(tagName);

    // The copied comment is stored on the copy, not just shown in the panel.
    await adhocPage.closeDrawer();
    await adhocPage.openTask(renamedCopyTitle);
    await expect(adhocPage.commentTexts()).toHaveText([commentText], { timeout: UI_TIMEOUT });
    await adhocPage.closeDrawer();
  });

  test('copy "without comments" leaves the comments behind, and the copy survives closing the panel unsaved', async ({ page }) => {
    // Login + copy round-trip + one page reload.
    test.setTimeout(120000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.selectTab('toDistribute');

    await adhocPage.copyTask(sourceTitle, false);
    await expect(adhocPage.drawerTitleInput()).toHaveValue(sourceTitle);
    await expect(adhocPage.commentRows()).toHaveCount(0);

    // Reload to read what the server now holds.
    await adhocPage.closeDrawer();
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await adhocPage.selectTab('toDistribute');

    // Today the copy is a real task from the moment the modal is confirmed,
    // so the source title is now listed twice. Exactly two, because the
    // earlier "with comments" copy was renamed away from the source title
    // before it was saved, and this file's titles are unique per run (rand).
    await expect(adhocPage.row(sourceTitle)).toHaveCount(2, { timeout: UI_TIMEOUT });
  });
});
