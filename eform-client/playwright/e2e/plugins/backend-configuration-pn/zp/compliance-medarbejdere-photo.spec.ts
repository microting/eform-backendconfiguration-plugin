import { APIRequestContext, test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, call, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { PLUGIN, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';
import {
  DEFAULT_ROLE_KEY,
  WORKERS_API,
  createWorkerViaApi,
  openEditDialog,
  openWorkersPage,
  waitForWorkersList,
  workerRoles,
  workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * Roadmap step N7 (phase 8h): the worker photo on the new "Medarbejdere" view (shard zp). Upload ("Vælg fil") and
 * "Fjern billede" in Redigér, the photo in the list, and the photo read that only a logged-in admin gets (X3: no QR
 * link, no public address). The CI fixture has s3Enabled=false, so the photo is stored on the app's local disk, the
 * branch every photo spec of the plugin runs.
 *
 * Setup switches the module on and makes, through the API, a property and one worker ("Sofie Holm", initials SHO, which
 * no other zp spec uses). The tests build on each other (without photo, upload, remove), so they run serially. They
 * capture medarbejdere-foto-uden-liste, -uden-rediger, -med-rediger and -med-liste into the folder the PR workflow
 * uploads, for the before and after page.
 */

// Sign-in (up to a minute and a half on a cold app), the page with its four pickers (API_TIMEOUT each, parallel), the
// dialog, one photo call and its read (API_TIMEOUT each), the list refresh: 4 minutes.
const TEST_TIMEOUT = 240000;
// Token, the switch (SLOW_API_TIMEOUT), the property and its read-back, the roles and one create (SLOW_API_TIMEOUT): 5
// minutes.
const SETUP_TIMEOUT = 300000;

const PROPERTY_NAME = 'N7 Billede ejendom';
const WORKER = { firstName: 'Sofie', lastName: 'Holm', initials: 'SHO' };

let token = '';
let siteId = 0;

const photoPath = () => `${WORKERS_API}/${siteId}/photo`;

/**
 * Like createPropertyViaApi, but with its own CHR (54707): the create refuses a second live property with the same CVR
 * and CHR, and the helper's pair is used by the Medarbejdere specs that run after this file.
 */
async function createProperty(request: APIRequestContext, token: string): Promise<number> {
  await callOk(request, 'POST', `/api/${PLUGIN}/properties`, token, `creating property ${PROPERTY_NAME}`, {
    data: {
      address: 'Testvej 7, 7200 Grindsted',
      chr: '54707',
      cvr: '12345678',
      isFarm: true,
      languagesIds: await sdkLanguageIds(request, token),
      mainMailAddress: 'medarbejdere-n7@example.com',
      name: PROPERTY_NAME,
      tailBiteEnabled: false,
      workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, PROPERTY_NAME);
}

/**
 * A portrait photo as a browser makes one (600 × 800 PNG), drawn in the page: the dialog crops it to the centred square
 * and sends a 400 × 400 JPEG.
 */
async function portraitPng(page: Page): Promise<Buffer> {
  const dataUrl = await page.evaluate(() => {
    const canvas = document.createElement('canvas');
    canvas.width = 600;
    canvas.height = 800;
    const c = canvas.getContext('2d')!;
    c.fillStyle = '#7fa7c9';
    c.fillRect(0, 0, 600, 800);
    c.fillStyle = '#f1c9a5';
    c.beginPath();
    c.arc(300, 360, 150, 0, Math.PI * 2);
    c.fill();
    c.fillStyle = '#3b2f2a';
    c.fillRect(150, 210, 300, 70);
    return canvas.toDataURL('image/png');
  });
  return Buffer.from(dataUrl.split(',')[1], 'base64');
}

function waitForPhotoRead(page: Page, what: string) {
  const read = waitForApiResponse(page, `GET ${photoPath()} (${what})`, r => isApi(r, 'GET', photoPath()), API_TIMEOUT);
  ignoreUnhandledRejections(read);
  return read;
}

/**
 * The list's avatar cell of the worker: the photo when it has one, else the login avatar; this worker has no e-mail, so
 * no login, and gets Gravatar's default (René, 30.12.2026: no initials badge on Oversigt).
 */
const listPhoto = (page: Page) => workerRow(page, siteId).locator('.complianceWorkerPhoto');
const listAvatar = (page: Page) => workerRow(page, siteId).locator('img.complianceWorkerAvatar');
const DEFAULT_AVATAR = 'https://www.gravatar.com/avatar/?d=retro&s=32';
const dialogPhoto = (page: Page) => page.locator('#complianceWorkerPhotoBox .complianceWorkerPhoto');

/** The image has been decoded (an object URL that failed would leave naturalWidth 0). */
async function expectDecoded(page: Page, image: ReturnType<typeof listPhoto>, what: string): Promise<void> {
  await expect(image, `${what} is shown`).toBeVisible({ timeout: UI_TIMEOUT });
  await expect.poll(() => image.evaluate(img => (img as HTMLImageElement).naturalWidth), {
    message: `${what} is decoded`, timeout: UI_TIMEOUT,
  }).toBeGreaterThan(0);
}

async function closeDialog(page: Page): Promise<void> {
  const refresh = waitForWorkersList(page, 'active', 'the list refresh after a photo change');
  await page.locator('#complianceWorkerCancelBtn').click({ timeout: UI_TIMEOUT });
  await expect(page.locator('mat-dialog-container'), 'Annuller closes the dialog').toHaveCount(0, { timeout: UI_TIMEOUT });
  await refresh;
}

test.describe('Medarbejdere: the worker photo', () => {
  test.describe.configure({ mode: 'serial', timeout: TEST_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    const propertyId = await createProperty(request, token);
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    siteId = await createWorkerViaApi(request, token, {
      firstName: WORKER.firstName, lastName: WORKER.lastName, employeeNo: '4001', phoneNumber: '44668822', email: '',
      languageCode: 'da', roleId, hireDate: '2025-08-01', referencePeriodMonths: 4, propertyIds: [propertyId], tagIds: [],
    });
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('the photo is read only with a login, and there is none yet', async ({ request }) => {
    const anonymous = await request.fetch(`${BASE_URL}${photoPath()}`, { method: 'GET', timeout: API_TIMEOUT });
    expect(anonymous.status(), 'no token: refused').toBe(401);
    await call(request, 'GET', photoPath(), token, 'the photo of a worker without one', { status: 404 });
  });

  test('without a photo the list and Redigér show the default Gravatar, no initials', async ({ page }) => {
    const rows = await openWorkersPage(page);
    expect(rows.find(r => r.siteId === siteId)?.photoKey ?? null, 'no photo key yet').toBeNull();
    await expect(listAvatar(page)).toHaveAttribute('src', DEFAULT_AVATAR, { timeout: UI_TIMEOUT });
    await expect(listPhoto(page)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-foto-uden-liste');

    await openEditDialog(page, siteId);
    // The same picture as the list row (the login's avatar or Gravatar), never an initials badge.
    await expect(page.locator('img#complianceWorkerAvatar')).toHaveAttribute('src', DEFAULT_AVATAR, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPhotoBox .badge')).toHaveCount(0);
    await expect(page.locator('#complianceWorkerPhotoBox')).not.toContainText(WORKER.initials);
    await expect(page.locator('#complianceWorkerPhotoChoose')).toHaveText('Vælg fil', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPhotoRemove')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPhotoBox')).not.toContainText('Tag billede med mobil');
    await captureNewPage(page, 'medarbejdere-foto-uden-rediger');
    await page.locator('#complianceWorkerCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('"Vælg fil" stores the photo at once; the dialog and then the list show it', async ({ page, request }) => {
    await openWorkersPage(page);
    await openEditDialog(page, siteId);
    const upload = waitForApiResponse(page, `POST ${photoPath()}`, r => isApi(r, 'POST', photoPath()), API_TIMEOUT);
    ignoreUnhandledRejections(upload);
    const dialogRead = waitForPhotoRead(page, 'the dialog shows the new photo');

    await page.locator('#complianceWorkerPhotoInput').setInputFiles(
      { name: 'sofie.png', mimeType: 'image/png', buffer: await portraitPng(page) }, { timeout: UI_TIMEOUT });

    const body = await okBody(await upload, 'the photo upload');
    expect(body.model?.photoKey, 'the stored key names the worker').toMatch(new RegExp(`^worker-photo-${siteId}-`));
    expect((await dialogRead).headers()['cache-control'], 'never cached by a proxy').toContain('no-store');
    await expectDecoded(page, dialogPhoto(page), 'the photo in Redigér');
    await expect(page.locator('#complianceWorkerPhotoRemove')).toHaveText('Fjern billede', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-foto-med-rediger');

    // The list reads the same photo key, so it shows the Blob the dialog fetched without a second call.
    await closeDialog(page);
    await expectDecoded(page, listPhoto(page), 'the photo in the list');
    await expect(workerRow(page, siteId).locator('.complianceWorkerSub')).toHaveText(`${WORKER.initials} · 4001`, {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'medarbejdere-foto-med-liste');

    const read = await request.fetch(`${BASE_URL}${photoPath()}`, {
      method: 'GET', headers: { Authorization: `Bearer ${token}` }, timeout: API_TIMEOUT,
    });
    expect(read.status()).toBe(200);
    expect(read.headers()['content-type']).toContain('image/jpeg');
  });

  test('"Fjern billede" brings the avatar back, and the photo is gone', async ({ page, request }) => {
    const rows = await openWorkersPage(page);
    expect(rows.find(r => r.siteId === siteId)?.photoKey, 'the list row carries the key').toBeTruthy();
    await openEditDialog(page, siteId);
    await expectDecoded(page, dialogPhoto(page), 'the photo in Redigér');
    const remove = waitForApiResponse(page, `DELETE ${photoPath()}`, r => isApi(r, 'DELETE', photoPath()),
      SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(remove);

    await page.locator('#complianceWorkerPhotoRemove').click({ timeout: UI_TIMEOUT });

    await okBody(await remove, 'the photo removal');
    await expect(dialogPhoto(page)).toHaveCount(0, { timeout: UI_TIMEOUT });
    // The same picture as the list row (the login's avatar or Gravatar), never an initials badge.
    await expect(page.locator('img#complianceWorkerAvatar')).toHaveAttribute('src', DEFAULT_AVATAR, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPhotoBox .badge')).toHaveCount(0);
    await expect(page.locator('#complianceWorkerPhotoBox')).not.toContainText(WORKER.initials);
    await expect(page.locator('#complianceWorkerPhotoRemove')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await closeDialog(page);
    await expect(listPhoto(page)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(listAvatar(page)).toHaveAttribute('src', DEFAULT_AVATAR, { timeout: UI_TIMEOUT });
    await call(request, 'GET', photoPath(), token, 'the removed photo', { status: 404 });
  });
});
