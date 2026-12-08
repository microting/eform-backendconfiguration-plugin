import * as path from 'path';
import { test, expect, Page } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage } from '../BackendConfigurationAdhoc.page';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';

/**
 * Adhoc overblik — photos in the task drawer (#1565).
 *
 * A safety net for TODAY's behaviour ahead of the Adhoc rebuild. The
 * edit-mode immediate upload is already exercised by
 * `z/adhoc-nonadmin-access.spec.ts` (its seed); this file covers the rest:
 *   - Create mode only QUEUES the picked file (a preview thumbnail); it is
 *     uploaded with `POST .../adhoc/{id}/photos` right after the task is
 *     created, before the drawer closes.
 *   - View mode shows the photo without a delete-X or an upload button.
 *   - Deleting an existing photo is only staged in the drawer: closing
 *     without saving keeps it; saving sends the reduced `photoIds` keep-set
 *     and the photo is gone.
 *
 * With S3 off, as in CI, photos are stored by `LocalAdhocPhotoStorage`.
 */
const BASE_URL = 'http://localhost:4200';
const rand = generateRandmString(8).toLowerCase();
// Same fixture as z/adhoc-nonadmin-access.spec.ts and w/calendar-attachments*.spec.ts.
const PHOTO_FIXTURE = path.resolve(__dirname, '../fixtures/calendar-attachments/sample.png');

const property = {
  name: `adhoc-ph-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '6666666',
};
const taskTitle = `Adhoc-Photo-Task-${rand}`;

async function login(page: Page): Promise<void> {
  await page.goto(BASE_URL);
  await new LoginPage(page).login();
}

test.describe.serial('Adhoc overblik — drawer photos (#1565)', () => {
  test('seed: property', async ({ page }) => {
    // One SDK-backed property create.
    test.setTimeout(180000);
    await login(page);
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
  });

  test('create mode queues the photo and uploads it after the task is created', async ({ page }) => {
    // Login + task create + one photo upload + one task re-fetch.
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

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

    const uploadResponsePromise = waitForApiResponse(
      page,
      'POST /api/backend-configuration-pn/adhoc/{id}/photos (queued upload after create)',
      (r) => /\/api\/backend-configuration-pn\/adhoc\/\d+\/photos$/.test(r.url()) && r.request().method() === 'POST',
      API_TIMEOUT,
    );
    // Awaited only after saveDrawer() below; keep an early timeout from failing the run unobserved.
    ignoreUnhandledRejections(uploadResponsePromise);
    await adhocPage.saveDrawer(true);
    const uploadResponse = await uploadResponsePromise;
    expect(uploadResponse.status()).toBe(200);
    // Failures come back as HTTP 200 with success: false.
    expect((await uploadResponse.json()).success).toBe(true);
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: UI_TIMEOUT });

    await adhocPage.openTaskFromRowMenu(taskTitle, 'view');
    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: UI_TIMEOUT });
    // Read-only: no delete-X on the thumbnail and no upload button.
    await expect(adhocPage.photoDeleteBtn(0)).toHaveCount(0);
    await expect(adhocPage.photoUploadInput()).toHaveCount(0);
    await adhocPage.closeDrawer();
  });

  test('a staged photo delete is discarded when the drawer closes without saving', async ({ page }) => {
    // Login + two task re-fetches.
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await adhocPage.openTaskFromRowMenu(taskTitle, 'edit');
    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: UI_TIMEOUT });
    await adhocPage.deletePhoto(0, 'existing');
    await expect(adhocPage.photoThumbs()).toHaveCount(0);
    await adhocPage.closeDrawer();

    await adhocPage.openTaskFromRowMenu(taskTitle, 'view');
    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: UI_TIMEOUT });
    await adhocPage.closeDrawer();
  });

  test('a photo deleted and saved in the edit drawer is gone', async ({ page }) => {
    // Login + two task re-fetches + one update.
    test.setTimeout(120000);
    await login(page);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await adhocPage.openTaskFromRowMenu(taskTitle, 'edit');
    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: UI_TIMEOUT });
    await adhocPage.deletePhoto(0, 'existing');
    await expect(adhocPage.photoThumbs()).toHaveCount(0);
    await adhocPage.saveEditedDrawer();

    await adhocPage.openTaskFromRowMenu(taskTitle, 'view');
    // Wait for the drawer to finish rendering the task before asserting absence.
    await expect(adhocPage.drawerTitleInput()).toHaveValue(taskTitle, { timeout: UI_TIMEOUT });
    await expect(adhocPage.photoThumbs()).toHaveCount(0);
    await adhocPage.closeDrawer();
  });
});
