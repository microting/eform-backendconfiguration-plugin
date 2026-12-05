import { expect, Page, Route, test } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { BackendConfigurationPropertyWorkersPage } from '../BackendConfigurationPropertyWorkers.page';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiRequest, waitForApiResponse } from '../wait-helpers';

/**
 * #1560 — the admin confirms a worker's phone and e-mail in "Rediger medarbejder", and the
 * Medarbejdere list shows per worker whether they are confirmed.
 *
 * The worker list and the host's contact endpoints (api/identity/contact/status, send-code,
 * confirm) are ROUTED: CI has no my.microting.com, and the confirmation itself is the host's and
 * the portal's (their own tests). What is asserted here is the plugin's UI contract:
 *  - send uses the number currently in the field, for the worker's saved e-mail;
 *  - the code entry, the countdown and a refusal sentence (Danish);
 *  - after confirm: the check mark in the field and the "Bekræftet" chip; editing the number clears the mark;
 *  - e-mail: an unsaved address cannot be sent ("Gem medarbejderen først.");
 *  - a worker the host reports as not available (Local mode / no central account) shows nothing;
 *  - the list shows the phone's check mark / "Ikke bekræftet" per row and reloads the status when the dialog closes.
 * Nothing is saved: every dialog is cancelled. Data is fictional.
 */

const JANE = { siteId: 9101, name: 'Jane Doe', email: 'jane.doe@example.org', phone: '+4512345678' };
const JOHN = { siteId: 9102, name: 'John Doe', email: 'john.doe@example.org', phone: '+4587654321' };
const NEW_PHONE = '+4511223344';

/**
 * A row as index-device-user returns it. createdAt / updatedAt are required: the ID cell formats
 * them for admins (date-fns `format`), and an undefined date throws there, which stops the grid
 * rendering every cell after the ID (CI run 47517992069: rows with only "9101" in them).
 */
function workerRow(w: typeof JANE): Record<string, unknown> {
  const [first, last] = w.name.split(' ');
  return {
    createdAt: '2026-11-02T08:00:00', updatedAt: '2026-11-30T08:00:00',
    id: w.siteId, siteId: w.siteId, siteUid: w.siteId, siteName: w.name, fullName: w.name,
    userFirstName: first, userLastName: last, workerEmail: w.email, phoneNumber: w.phone,
    propertyNames: [], propertyIds: [], tags: [], languageCode: 'da', language: 'Dansk', languageId: 1,
    isLocked: false, resigned: false, isLeader: false, loginIsManaged: true, isAdminLogin: false,
    canSetLeder: true, canEditWorkerTags: true, timeRegistrationEnabled: false, taskManagementEnabled: false,
    enableMobileAccess: false, webAccessEnabled: false, archiveEnabled: false, employeeNo: '', pinCode: '',
  };
}

/** What the routed status endpoint answers; tests flip it as the "portal" would. */
interface PortalState {
  janePhone: string;
  janePhoneConfirmed: boolean;
}

async function routeApi(page: Page, state: PortalState): Promise<{ confirmCodes: string[] }> {
  const confirmCodes: string[] = [];
  await page.route('**/api/backend-configuration-pn/properties/assignment/index-device-user', (route: Route) =>
    route.fulfill({ json: { success: true, message: '', model: [workerRow(JANE), workerRow(JOHN)] } }));

  await page.route(/\/api\/identity\/contact\/status(\?|$)/, (route: Route) => {
    const emails = (new URL(route.request().url()).searchParams.get('emails') ?? '').split(',');
    const model = emails.map(email => email === JANE.email
      ? { email, userId: 11, available: true, phone: state.janePhone, phoneConfirmed: state.janePhoneConfirmed, emailConfirmed: true }
      : { email, userId: null, available: false, phone: null, phoneConfirmed: false, emailConfirmed: false });
    return route.fulfill({ json: { success: true, message: '', model } });
  });

  await page.route('**/api/identity/contact/send-code', (route: Route) =>
    route.fulfill({ json: { success: true, message: 'Success', model: { sent: true, resendInSeconds: 60 } } }));

  await page.route('**/api/identity/contact/confirm', (route: Route) => {
    const body = route.request().postDataJSON();
    confirmCodes.push(body.code);
    if (body.code !== '482913') {
      return route.fulfill({ json: { success: false, message: 'ContactCodeWrong', model: { confirmed: false, triesLeft: 4 } } });
    }
    state.janePhone = body.target;
    state.janePhoneConfirmed = true;
    return route.fulfill({ json: { success: true, message: 'Success', model: { confirmed: true } } });
  });
  return { confirmCodes };
}

/** Armed before the gesture that causes it; a test that fails earlier must not also report this wait. */
function statusResponse(page: Page) {
  const response = waitForApiResponse(page, 'contact status', r => /\/api\/identity\/contact\/status(\?|$)/.test(r.url()), API_TIMEOUT);
  ignoreUnhandledRejections(response);
  return response;
}

async function openWorkersPage(page: Page, workersPage: BackendConfigurationPropertyWorkersPage): Promise<void> {
  const status = statusResponse(page);
  await workersPage.goToPropertyWorkers();
  await status;
  await expect(workersPage.workerRow(JANE.name)).toBeVisible({ timeout: UI_TIMEOUT });
}

test.describe('Property worker — phone and e-mail confirmation', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('http://localhost:4200');
    await new LoginPage(page).login();
  });

  test('send the SMS code to the number in the field, confirm it, and see it on the list', async ({ page }) => {
    // 2 min: login (cold app) plus a handful of routed calls; every wait inside is bounded.
    test.setTimeout(120000);
    const state: PortalState = { janePhone: JANE.phone, janePhoneConfirmed: false };
    const { confirmCodes } = await routeApi(page, state);
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await openWorkersPage(page, workersPage);

    // List: Jane's phone is not confirmed. The list marks the phone only (the e-mail is confirmed in the dialog).
    const janeRow = workersPage.workerRow(JANE.name);
    const janePhoneMark = janeRow.locator('[id^="phoneNumberContact-"]');
    await expect(janePhoneMark).toHaveAttribute('data-contact', 'not-confirmed', { timeout: UI_TIMEOUT });
    await expect(janePhoneMark).toHaveText('Ikke bekræftet', { timeout: UI_TIMEOUT });
    await expect(janeRow.locator('[data-contact]'), 'only the phone carries a mark').toHaveCount(1, { timeout: UI_TIMEOUT });

    const status = statusResponse(page);
    await workersPage.openEditModalFor(JANE.name);
    await status;
    const dialog = page.locator('mat-dialog-container');

    // E-mail confirmed, phone not.
    await expect(dialog.locator('#contactConfirmedChip-email')).toContainText('Bekræftet', { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#workerEmailConfirmedMark')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactNotConfirmedChip-sms')).toHaveText('Ikke bekræftet', { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#phoneNumberConfirmedMark')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // Send: to the number now in the field, not the saved one; the worker is named by the saved e-mail.
    await dialog.locator('#phoneNumber').fill(NEW_PHONE);
    const sendRequest = waitForApiRequest(page, 'contact send-code', r => r.url().includes('/api/identity/contact/send-code'), API_TIMEOUT);
    ignoreUnhandledRejections(sendRequest);
    await dialog.locator('#contactSendBtn-sms').click({ timeout: UI_TIMEOUT });
    expect((await sendRequest).postDataJSON()).toEqual({ email: JANE.email, channel: 'sms', target: NEW_PHONE });

    await expect(dialog.locator('#contactSendBtn-sms')).toContainText('Send igen om', { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactSendBtn-sms')).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactReadAloud-sms')).toHaveText('Bed medarbejderen læse koden op.', { timeout: UI_TIMEOUT });
    await expect(dialog.locator('mat-form-field').filter({ has: page.locator('#contactCode-sms') }).locator('mat-label'))
      .toHaveText('Kode fra SMS', { timeout: UI_TIMEOUT });

    // A wrong code: the tries left, in Danish.
    await dialog.locator('#contactCode-sms').fill('111111');
    await dialog.locator('#contactConfirmBtn-sms').click({ timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactMessage-sms')).toHaveText('Forkert kode. 4 forsøg tilbage.', { timeout: UI_TIMEOUT });

    // The right one: check mark in the field and "Bekræftet".
    await dialog.locator('#contactCode-sms').fill('482913');
    await dialog.locator('#contactConfirmBtn-sms').click({ timeout: UI_TIMEOUT });
    await expect(dialog.locator('#phoneNumberConfirmedMark')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactConfirmedChip-sms')).toContainText('Bekræftet', { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactCode-sms')).toHaveCount(0, { timeout: UI_TIMEOUT });
    expect(confirmCodes).toEqual(['111111', '482913']);

    // Editing the number afterwards clears the mark.
    await dialog.locator('#phoneNumber').fill('+4511223345');
    await expect(dialog.locator('#phoneNumberConfirmedMark')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactNotConfirmedChip-sms')).toBeVisible({ timeout: UI_TIMEOUT });
    await dialog.locator('#phoneNumber').fill(NEW_PHONE);
    await expect(dialog.locator('#phoneNumberConfirmedMark')).toBeVisible({ timeout: UI_TIMEOUT });

    // E-mail: an unsaved address cannot be confirmed.
    await dialog.locator('#workerEmail').fill('jane.new@example.org');
    await expect(dialog.locator('#contactNeedsSave-email')).toHaveText('Gem medarbejderen først.', { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#contactSendBtn-email')).toBeDisabled({ timeout: UI_TIMEOUT });

    // Cancel: nothing saved, so the row still lists JANE.phone. The list reads the status again, which
    // now says NEW_PHONE is confirmed - not the row's number, so the row stays "Ikke bekræftet".
    const reload = statusResponse(page);
    await workersPage.cancelEditBtn().click({ timeout: UI_TIMEOUT });
    await expect(dialog).toBeHidden({ timeout: UI_TIMEOUT });
    const reloaded = await reload;
    const janeStatus = (await reloaded.json()).model.find((r: { email: string }) => r.email === JANE.email);
    expect(janeStatus, 'the reload carries the newly confirmed number').toMatchObject({ phone: NEW_PHONE, phoneConfirmed: true });
    await expect(janePhoneMark).toHaveAttribute('data-contact', 'not-confirmed', { timeout: UI_TIMEOUT });
  });

  test('a worker without a my.microting.com account shows no confirmation, nor does a new worker', async ({ page }) => {
    // 2 min: login (cold app) plus routed calls; every wait inside is bounded.
    test.setTimeout(120000);
    await routeApi(page, { janePhone: JANE.phone, janePhoneConfirmed: false });
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await openWorkersPage(page, workersPage);

    const johnRow = workersPage.workerRow(JOHN.name);
    await expect(johnRow).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(johnRow.locator('[data-contact]')).toHaveCount(0, { timeout: UI_TIMEOUT });

    const status = statusResponse(page);
    await workersPage.openEditModalFor(JOHN.name);
    await status;
    const dialog = page.locator('mat-dialog-container');
    await expect(dialog.locator('app-worker-contact-verification')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await workersPage.cancelEditBtn().click({ timeout: UI_TIMEOUT });
    await expect(dialog).toBeHidden({ timeout: UI_TIMEOUT });

    // Create: never (the worker has no saved e-mail yet).
    await workersPage.newDeviceUserBtn().click({ timeout: UI_TIMEOUT });
    await expect(workersPage.cancelCreateBtn()).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(dialog.locator('app-worker-contact-verification')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await workersPage.cancelCreateBtn().click({ timeout: UI_TIMEOUT });
    await expect(dialog).toBeHidden({ timeout: UI_TIMEOUT });
  });
});
