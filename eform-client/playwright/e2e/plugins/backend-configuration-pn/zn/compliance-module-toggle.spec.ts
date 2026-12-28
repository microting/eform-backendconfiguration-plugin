import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  settleTransitions,
  waitForApiResponse,
} from '../wait-helpers';
import { SCREENSHOT_DIR } from './compliance-control-sets.helpers';
import { MODULE_MENU_ID, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar } from './compliance-module.helpers';

/**
 * The plugin settings page, /plugins/backend-configuration-pn/settings (shard zn, after
 * compliance-module-templates.spec.ts, whose teardown leaves the module off): the "Compliance (ny)" toggle turns the
 * module on and off through PUT compliance-module/status, and the sidebar gains and loses the module's entry without a
 * page reload. The CI admin is the tenant's first user, so the toggle is enabled. Screenshots go to the compliance
 * screenshot artifact for the before/after page.
 */

const SETTINGS_URL = `/plugins/${PLUGIN}/settings`;
const TOGGLE = '#pluginSettingsComplianceModuleToggle button';

// Signing in (up to a minute on a cold app), the page's status read (API_TIMEOUT) and two switches
// (SLOW_API_TIMEOUT each: switching on publishes a template) plus the menu reloads: 5 minutes.
const TOGGLE_TEST_TIMEOUT = 300000;

async function openSettingsPage(page: Page): Promise<void> {
  await leaveCurrentDocument(page);
  const status = waitForApiResponse(page, 'GET compliance-module/status on the settings page',
    r => isApi(r, 'GET', STATUS_API), API_TIMEOUT);
  ignoreUnhandledRejections(status);
  await page.goto(`${BASE_URL}${SETTINGS_URL}`, { timeout: API_TIMEOUT });
  await okBody(await status, 'the settings page status read');
  await expect(page.locator('#pluginSettingsPage'), 'the settings page renders').toBeVisible({ timeout: UI_TIMEOUT });
}

/** Clicks the toggle (and the confirm, when given) and waits for the PUT to succeed. */
async function clickToggleAndWaitForPut(page: Page, confirmSelector?: string): Promise<void> {
  const put = waitForApiResponse(page, 'PUT compliance-module/status from the toggle',
    r => isApi(r, 'PUT', STATUS_API), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(put);
  await page.locator(TOGGLE).click({ timeout: UI_TIMEOUT });
  if (confirmSelector) {
    const confirm = page.locator(`.cdk-overlay-container ${confirmSelector}`);
    await expect(confirm, 'switching off asks first').toBeVisible({ timeout: UI_TIMEOUT });
    await confirm.click({ timeout: UI_TIMEOUT });
  }
  await okBody(await put, 'the switch');
}

test.describe('Plugin settings: the "Compliance (ny)" toggle', () => {
  test.describe.configure({ timeout: TOGGLE_TEST_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the module starts off (compliance-module-templates.spec.ts turned it off)').toBe(false);
  });

  test.afterAll(async ({ request }) => {
    // Leave the module off for the specs after this one, also when a test failed half way.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (status.model?.enabled) {
      await setComplianceModule(request, token, false);
    }
  });

  test('an unknown plugin URL still shows the not-found page', async ({ page }) => {
    // The new route is a single literal, not a catch-all: any other address keeps the host's not-found page, which is
    // also what /settings showed before this page existed.
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await page.goto(`${BASE_URL}/plugins/${PLUGIN}/settings-unknown`, { timeout: API_TIMEOUT });
    await expect(page.locator('#notFoundPage'), 'the host not-found page').toBeVisible({ timeout: UI_TIMEOUT });
    await page.screenshot({ path: `${SCREENSHOT_DIR}/plugin-settings-before-not-found.png`, fullPage: true, timeout: UI_TIMEOUT });
  });

  test('turns the module on and off, and the menu follows', async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await openSettingsPage(page);
    const menuEntry = page.locator(`app-navigation #${MODULE_MENU_ID}`);

    const toggle = page.locator(TOGGLE);
    await expect(toggle, 'the toggle shows the module off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(toggle, 'the first user may switch').toBeEnabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('#pluginSettingsFirstUserOnly'), 'no first-user notice for the first user').toHaveCount(0);
    await expect(menuEntry, 'no "Compliance (ny)" entry while off').toHaveCount(0, { timeout: UI_TIMEOUT });
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/plugin-settings-off.png`, fullPage: true, timeout: UI_TIMEOUT });

    // On: no confirm. The page says so and the sidebar gains the entry without a reload.
    await clickToggleAndWaitForPut(page);
    await expect(page.locator('#pluginSettingsSwitchedOn'), 'the page reports the module on').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(toggle, 'the toggle shows the module on').toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await expect(menuEntry, 'the sidebar gains "Compliance (ny)"').toBeVisible({ timeout: API_TIMEOUT });
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/plugin-settings-on.png`, fullPage: true, timeout: UI_TIMEOUT });

    // Off: confirmed first; the sidebar loses the entry.
    await clickToggleAndWaitForPut(page, '#pluginSettingsSwitchOffConfirm');
    await expect(page.locator('#pluginSettingsSwitchedOff'), 'the page reports the module off').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(toggle, 'the toggle shows the module off again').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(menuEntry, 'the sidebar loses "Compliance (ny)"').toHaveCount(0, { timeout: API_TIMEOUT });

    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(page.request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the server has the module off').toBe(false);
  });
});
