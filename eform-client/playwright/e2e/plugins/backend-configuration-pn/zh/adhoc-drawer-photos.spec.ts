import * as path from 'path';
import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { UI_TIMEOUT, ignoreUnhandledRejections } from '../wait-helpers';

/**
 * Adhoc overblik — photos in the side panel (#1565, M6 WS-O; spec §10.3).
 *
 *   - Create mode only QUEUES the picked file (a preview thumbnail); it is
 *     uploaded with `POST .../adhoc/{id}/photos` right after the task is
 *     created, before the panel closes. Removing a queued preview asks
 *     "Slet billede?" first.
 *   - In the panel a photo is added and removed explicitly and at once:
 *     "Annuller" in "Slet billede?" keeps it, "Slet" sends
 *     `DELETE .../adhoc/{id}/photos/{photoId}` (no staged delete, no Gem).
 *
 * With S3 off, as in CI, photos are stored by `LocalAdhocPhotoStorage`.
 */
const rand = generateRandmString(8).toLowerCase();
// Same fixture as z/adhoc-nonadmin-access.spec.ts and w/calendar-attachments*.spec.ts.
const PHOTO_FIXTURE = path.resolve(__dirname, '../fixtures/calendar-attachments/sample.png');

const property = makeProperty('adhoc-ph', '6666666');
const taskTitle = `Adhoc-Photo-Task-${rand}`;

test.describe.serial('Adhoc overblik — panel photos (#1565)', () => {
  test('seed: property', async ({ page }) => {
    // One SDK-backed property create.
    test.setTimeout(180000);
    await new BackendConfigurationAdhocPage(page).login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
  });

  test('create mode queues the photo and uploads it after the task is created', async ({ page }) => {
    // Login + task create + one photo upload + one task re-fetch.
    test.setTimeout(120000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();

    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), taskTitle);

    await adhocPage.photoUploadInput().setInputFiles(PHOTO_FIXTURE);
    await expect(adhocPage.queuedPhotoThumbs()).toHaveCount(1, { timeout: UI_TIMEOUT });
    // Nothing exists server-side yet, so there is no "existing" thumbnail.
    await expect(adhocPage.photoThumbs()).toHaveCount(0);

    // Cancelling the "Slet billede?" confirm keeps the queued preview.
    await adhocPage.cancelPhotoDelete(0, 'queued');
    await expect(adhocPage.queuedPhotoThumbs()).toHaveCount(1);

    const uploadResponsePromise = adhocPage.waitForAdhocApi('queued upload after create', 'POST', '\\d+/photos');
    // Awaited only after saveDrawer() below; keep an early timeout from failing the run unobserved.
    ignoreUnhandledRejections(uploadResponsePromise);
    await adhocPage.saveDrawer(true);
    const uploadResponse = await uploadResponsePromise;
    expect(uploadResponse.status()).toBe(200);
    // Failures come back as HTTP 200 with success: false.
    expect((await uploadResponse.json()).success).toBe(true);
    // No recipients: the task waits in Til fordeling (WS-O O7).
    await adhocPage.selectTab('toDistribute');
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: UI_TIMEOUT });

    await adhocPage.openTask(taskTitle);
    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: UI_TIMEOUT });
    await adhocPage.closeDrawer();
  });

  test('cancelling "Slet billede?" keeps the photo; confirming removes it at once', async ({ page }) => {
    // Login + two task re-fetches + one photo delete.
    test.setTimeout(120000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.selectTab('toDistribute');

    await adhocPage.openTask(taskTitle);
    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: UI_TIMEOUT });
    await adhocPage.cancelPhotoDelete(0, 'existing');
    await expect(adhocPage.photoThumbs()).toHaveCount(1);

    await adhocPage.deletePhoto(0, 'existing');
    await expect(adhocPage.photoThumbs()).toHaveCount(0);
    // No draft bar: a photo removal is not a draft change.
    await expect(page.locator('#adhocDraftBar')).toHaveCount(0);
    await adhocPage.closeDrawer();

    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await adhocPage.selectTab('toDistribute');
    await adhocPage.openTask(taskTitle);
    await expect(adhocPage.drawerTitleInput()).toHaveValue(taskTitle, { timeout: UI_TIMEOUT });
    await expect(adhocPage.photoThumbs()).toHaveCount(0);
    await adhocPage.closeDrawer();
  });
});
