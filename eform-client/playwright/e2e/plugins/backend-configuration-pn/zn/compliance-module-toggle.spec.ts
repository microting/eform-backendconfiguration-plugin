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
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { SCREENSHOT_DIR } from './compliance-control-sets.helpers';
import {
  MODULE_API, MODULE_MENU_ID, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar,
} from './compliance-module.helpers';

/**
 * The plugin settings page, /plugins/backend-configuration-pn/settings (shard zn, after
 * compliance-module-templates.spec.ts, whose teardown leaves the module off): the "Compliance (ny)" toggle turns the
 * module on and off through PUT compliance-module/status, and the sidebar gains and loses the module's entry without a
 * page reload. The CI admin is the tenant's first user, so the toggle is enabled. Screenshots go to the compliance
 * screenshot artifact for the before/after page.
 */

const SETTINGS_URL = `/plugins/${PLUGIN}/settings`;
const TOGGLE = '#pluginSettingsComplianceModuleToggle button';
const LOGBOOKS_TOGGLE = '#pluginSettingsLogbooksToggle button';
const LOGBOOKS_SWITCH_API = `${MODULE_API}/logbooks-switch`;
const LOGBOOKS_SETTING = 'BackendConfigurationSettings:ComplianceLogbooksEnabled';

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

/** Clicks the "Logbøger" toggle and waits for its PUT to succeed (one row write: API_TIMEOUT). */
async function clickLogbooksToggleAndWaitForPut(page: Page): Promise<void> {
  const put = waitForApiResponse(page, 'PUT compliance-module/logbooks-switch from the Logbøger toggle',
    r => isApi(r, 'PUT', LOGBOOKS_SWITCH_API), API_TIMEOUT);
  ignoreUnhandledRejections(put);
  await page.locator(LOGBOOKS_TOGGLE).click({ timeout: UI_TIMEOUT });
  await okBody(await put, 'the logbook switch');
}

async function serverStatus(page: Page): Promise<{ enabled?: boolean; logbooksEnabled?: boolean }> {
  const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
  const status = await callOk(page.request, 'GET', STATUS_API, token, 'reading the compliance module status');
  return status.model ?? {};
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
    // The logbook test writes the logbook row; put it back to off (never deleted) so a later module-on sees no logbooks.
    await runMariadbSql(`UPDATE PluginConfigurationValues SET Value='false' WHERE Name='${LOGBOOKS_SETTING}';`,
      `switch ${LOGBOOKS_SETTING} off`, customerDatabase('eform-backend-configuration-plugin'));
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

  test('the Logbøger toggle works only while the module is on and keeps its state over module off and on', async ({ page }) => {
    // Signing in (up to a minute), four module switches (SLOW_API_TIMEOUT each, switching on publishes a template) with
    // their menu reloads, and two one-row logbook writes: 8 minutes.
    test.setTimeout(480000);
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await openSettingsPage(page);
    const toggle = page.locator(TOGGLE);
    const logbooks = page.locator(LOGBOOKS_TOGGLE);
    const needsModule = page.locator('#pluginSettingsLogbooksNeedsModule');

    // Module off: the logbook toggle is there, off and greyed, with the hint to turn the module on first.
    await expect(toggle, 'the module starts off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(logbooks, 'the logbook toggle shows off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(logbooks, 'no logbook switch while the module is off').toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(needsModule, 'the hint names the module').toBeVisible({ timeout: UI_TIMEOUT });

    // Module on: the logbook toggle is enabled and still off (default off).
    await clickToggleAndWaitForPut(page);
    await expect(toggle, 'the module is on').toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await expect(logbooks, 'the first user may switch logbooks').toBeEnabled({ timeout: UI_TIMEOUT });
    await expect(logbooks, 'logbooks default off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(page.locator('#pluginSettingsLogbooksHint'), 'the logbook hint').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(needsModule, 'no module hint while the module is on').toHaveCount(0);
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/plugin-settings-logbooks-off.png`, fullPage: true, timeout: UI_TIMEOUT });

    // Logbooks on: no confirm; the server reads it back.
    await clickLogbooksToggleAndWaitForPut(page);
    await expect(page.locator('#pluginSettingsLogbooksSwitchedOn'), 'the page reports logbooks on').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(logbooks, 'the logbook toggle shows on').toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await expect(toggle, 'the module stays on').toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    expect((await serverStatus(page)).logbooksEnabled, 'the server has logbooks on').toBe(true);
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/plugin-settings-logbooks-on.png`, fullPage: true, timeout: UI_TIMEOUT });

    // Module off: the logbook toggle shows off and greyed again.
    await clickToggleAndWaitForPut(page, '#pluginSettingsSwitchOffConfirm');
    await expect(toggle, 'the module is off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(logbooks, 'logbooks count as off while the module is off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(logbooks, 'no logbook switch while the module is off').toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(needsModule, 'the hint names the module').toBeVisible({ timeout: UI_TIMEOUT });
    expect((await serverStatus(page)).logbooksEnabled, 'the server has logbooks off with the module').toBe(false);
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/plugin-settings-logbooks-module-off.png`, fullPage: true, timeout: UI_TIMEOUT });

    // Module on again: turning the module off did not clear the logbook row, so logbooks are back on.
    await clickToggleAndWaitForPut(page);
    await expect(logbooks, 'logbooks are back on').toHaveAttribute('aria-checked', 'true', { timeout: API_TIMEOUT });
    expect((await serverStatus(page)).logbooksEnabled, 'the server has logbooks on again').toBe(true);

    // Logbooks off, then the module off, as the specs after this one expect.
    await clickLogbooksToggleAndWaitForPut(page);
    await expect(page.locator('#pluginSettingsLogbooksSwitchedOff'), 'the page reports logbooks off').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(logbooks, 'the logbook toggle shows off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    expect((await serverStatus(page)).logbooksEnabled, 'the server has logbooks off').toBe(false);
    await clickToggleAndWaitForPut(page, '#pluginSettingsSwitchOffConfirm');
    expect((await serverStatus(page)).enabled, 'the server has the module off').toBe(false);
  });
});
