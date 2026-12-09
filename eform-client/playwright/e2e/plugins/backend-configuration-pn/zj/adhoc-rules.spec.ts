import { test, expect, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc M6 WS-P (spec §18 Web 6, §7.5 R-2, §9 W33): the Regler tab. The rule card with its switch, the meaning box
 * and the disabled "Ny regel"; the switch saves at once and survives a reload; "Alle medarbejdere" and the groups
 * exclude each other and the scope falls back to everyone; with an old Adhoc app install seen in the last 30 days,
 * switching on asks first, and Annullér sends nothing; the `rules` route works with back/forward and the old
 * `history` URL lands on the list. Ends with both-theme screenshots (CI artifact adhoc-rules-screenshots).
 *
 * Runs as admin with AdhocAccessEnforced off, so `GET me` answers owner and Regler is shown. The worker groups list
 * only groups with a live member, so one worker carries both groups (one SDK worker instead of two keeps the shard
 * short). The old install is a DeviceTokens row written with SQL, as the app's install report would.
 */
const rand = generateRandmString(6).toLowerCase();
const property = makeProperty('adhoc-rules', '7777777');
const teknik = 'Teknik';
const staldfolk = 'Staldfolk';
const worker: PropertyWorker = {
  name: `Jane${rand}`, surname: 'Doe', language: 'Dansk', properties: [property.name!],
  workerEmail: `jane-rules-${rand}@example.com`, tags: [teknik, staldfolk],
};
const PLUGIN_DB = customerDatabase('eform-backend-configuration-plugin');
const RULES_URL = 'http://localhost:4200/plugins/backend-configuration-pn/adhoc-tasks/rules';
// A fictional install of an old app version (below the first M6 release).
const installationId = `e2e-old-adhoc-${rand}`;
const pushId = ['e2e', 'push', rand].join('-');

async function openRules(page: Page): Promise<BackendConfigurationAdhocPage> {
  const adhocPage = new BackendConfigurationAdhocPage(page);
  await adhocPage.loginAndOpenAdhoc();
  await adhocPage.openRules();
  return adhocPage;
}

/** Reloads the Regler URL and waits for its `GET rules`. */
async function reloadRules(page: Page, adhocPage: BackendConfigurationAdhocPage): Promise<void> {
  await Promise.all([adhocPage.waitForAdhocApi('reload Regler', 'GET', 'rules'), page.reload()]);
  await adhocPage.ruleCard().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
}

/** Counts `PUT .../rules/submit_only` requests from now on. */
function countRulePuts(page: Page): () => number {
  let puts = 0;
  page.on('request', (r) => {
    if (r.method() === 'PUT' && r.url().endsWith('/adhoc/rules/submit_only')) {
      puts++;
    }
  });
  return () => puts;
}

/**
 * Waits for the running CSS transitions to end. The chips transition their background-color for 0.18 s but switch
 * their text colour at once, so a capture right after a click shows white text on the old grey background.
 */
async function settleTransitions(page: Page): Promise<void> {
  await page.evaluate(() => Promise.allSettled(
    document.getAnimations().filter((a) => a instanceof CSSTransition).map((a) => a.finished)));
}

/** At phone width the shell's side navigation is an overlay: close it and wait until it has left the view. */
async function closeSideNav(page: Page): Promise<void> {
  const navBackdrop = page.locator('.mat-drawer-backdrop.mat-drawer-shown');
  if (await navBackdrop.isVisible()) {
    await navBackdrop.click();
  } else if ((await page.locator('mat-drawer.mat-drawer-opened').count()) > 0) {
    await page.keyboard.press('Escape');
  }
  await expect(page.locator('mat-drawer.mat-drawer-opened')).toHaveCount(0, { timeout: UI_TIMEOUT });
  await expect(page.locator('mat-drawer')).toBeHidden({ timeout: UI_TIMEOUT });
}

test.describe.serial('Adhoc M6 — Regler', () => {
  test.afterAll(async ({ browser }) => {
    // Leaves the rule as seeded (off, everyone) and removes the fictional install, even after a failure.
    test.setTimeout(60000);
    await runMariadbSql(`DELETE FROM DeviceTokens WHERE InstallationId = '${installationId}';`,
      'remove the seeded old Adhoc install', PLUGIN_DB);
    const context = await browser.newContext();
    try {
      const token = await apiToken(context.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await callOk(context.request, 'PUT', '/api/backend-configuration-pn/adhoc/rules/submit_only', token,
        'switching the rule off again', { data: { enabled: false, appliesToAll: true, groupIds: [] } });
    } finally {
      await context.close();
    }
  });

  test('seed: property, the groups Teknik and Staldfolk, one worker in both', async ({ page }) => {
    // UI login, a property, two groups and one SDK worker (~30 s).
    test.setTimeout(150000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await workersPage.createTag(teknik);
    await workersPage.createTag(staldfolk);
    await workersPage.create(worker);
    await expect(page.locator('.mat-mdc-row').filter({ hasText: worker.name as string })).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('the rule card: off as seeded, switch on and off, each survives a reload', async ({ page }) => {
    // Login, Regler, two saves and two reloads.
    test.setTimeout(60000);
    const adhocPage = await openRules(page);
    await expect(page).toHaveURL(/\/adhoc-tasks\/rules(\?|$)/);
    await expect(adhocPage.rulesTab()).toHaveAttribute('aria-selected', 'true');
    await expect(adhocPage.ruleCard().locator('h3')).toHaveText('Medarbejdere sender kun opgaver ind');
    await expect(page.locator('#adhocRuleMeaning li')).toHaveCount(3);
    await expect(page.locator('#adhocNewRuleBtn')).toBeDisabled();
    await expect(adhocPage.ruleToggle()).toHaveAttribute('aria-checked', 'false');
    await expect(adhocPage.scopeChip('everyone')).toHaveAttribute('aria-pressed', 'true');
    // The list's filters, tree and table are not on Regler; the tabs and "Ny opgave" are.
    await expect(adhocPage.mainListView()).toHaveCount(0);
    await expect(adhocPage.newTaskBtn()).toBeVisible();

    await adhocPage.setRuleEnabled(true);
    await reloadRules(page, adhocPage);
    await expect(adhocPage.ruleToggle()).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });

    await adhocPage.setRuleEnabled(false);
    await reloadRules(page, adhocPage);
    await expect(adhocPage.ruleToggle()).toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
  });

  test('Gælder for: a group clears everyone, removing the last group falls back to everyone', async ({ page }) => {
    test.setTimeout(45000);
    const adhocPage = await openRules(page);
    await expect(adhocPage.scopeChip(teknik)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.scopeChip(staldfolk)).toBeVisible();

    await adhocPage.clickScope(teknik);
    await expect(adhocPage.scopeChip(teknik)).toHaveAttribute('aria-pressed', 'true', { timeout: UI_TIMEOUT });
    await expect(adhocPage.scopeChip('everyone')).toHaveAttribute('aria-pressed', 'false');

    await adhocPage.clickScope(teknik);
    await expect(adhocPage.scopeChip('everyone')).toHaveAttribute('aria-pressed', 'true', { timeout: UI_TIMEOUT });
    await expect(adhocPage.scopeChip(teknik)).toHaveAttribute('aria-pressed', 'false');
  });

  test('R-2: with an old app install, switching on asks; Annullér sends nothing', async ({ page }) => {
    // One SQL insert, login, Regler, a cancelled and a confirmed dialog.
    test.setTimeout(60000);
    const out = await runMariadbSql(
      'INSERT INTO DeviceTokens (AppId, InstallationId, FcmToken, SdkSiteId, Platform, AppVersion, LastSeenAt, ' +
      'TaskReminders, AppBadge, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version) ' +
      `VALUES ('adhoc', '${installationId}', '${pushId}', 990001, 'android', '1.4.0', UTC_TIMESTAMP(), ` +
      "0, 0, UTC_TIMESTAMP(), UTC_TIMESTAMP(), 'created', 0, 0, 1); SELECT ROW_COUNT();",
      'seed an old Adhoc app install', PLUGIN_DB);
    expect(out.trim(), 'one install seeded').toBe('1');

    const adhocPage = await openRules(page);
    await expect(adhocPage.ruleToggle()).toHaveAttribute('aria-checked', 'false');
    const puts = countRulePuts(page);

    await adhocPage.ruleToggle().click();
    await expect(adhocPage.ruleConfirmDialog()).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocRuleEnableText')).toContainText(/^\s*1 /);
    await page.locator('#adhocRuleEnableCancelBtn').click();
    await expect(adhocPage.ruleConfirmDialog()).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(adhocPage.ruleToggle()).toHaveAttribute('aria-checked', 'false');
    expect(puts(), 'Annullér must not save').toBe(0);

    await adhocPage.ruleToggle().click();
    await expect(adhocPage.ruleConfirmDialog()).toBeVisible({ timeout: UI_TIMEOUT });
    await Promise.all([
      adhocPage.waitForAdhocApi('confirm switch on', 'PUT', 'rules/submit_only'),
      page.locator('#adhocRuleEnableConfirmBtn').click(),
    ]);
    await expect(adhocPage.ruleToggle()).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    expect(puts()).toBe(1);

    // Switching off never asks.
    await adhocPage.setRuleEnabled(false);
    await expect(adhocPage.ruleConfirmDialog()).toHaveCount(0);
  });

  test('route: Regler has a URL, back and forward work, the old history URL lands on the list', async ({ page }) => {
    test.setTimeout(45000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.loginAndOpenAdhoc();
    await adhocPage.openRules();

    await page.goBack();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await expect(adhocPage.rulesTab()).toHaveAttribute('aria-selected', 'false');
    await page.goForward();
    await adhocPage.ruleCard().waitFor({ state: 'visible', timeout: UI_TIMEOUT });

    await page.goto('http://localhost:4200/plugins/backend-configuration-pn/adhoc-tasks/history');
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await expect(page).toHaveURL(/\/adhoc-tasks\/?(\?|$)/);
  });

  test('screenshots of Regler and the period filter, in both themes (CI artifact adhoc-rules-screenshots)', async ({ page }) => {
    // Rule on with Teknik, two widths, two themes, the R-2 dialog.
    test.setTimeout(75000);
    const dir = 'playwright-results/adhoc-rules';
    const capture = async (name: string): Promise<void> => {
      await settleTransitions(page);
      await page.screenshot({ path: `${dir}/adhoc-rules-eform-${name}.png`, fullPage: true });
      await page.evaluate(() => document.body.classList.replace('theme-eform', 'theme-workspace'));
      try {
        // The theme swap starts colour transitions (e.g. the chips' 0.18 s background-color) too.
        await settleTransitions(page);
        await page.screenshot({ path: `${dir}/adhoc-rules-workspace-${name}.png`, fullPage: true });
      } finally {
        // Back to the default theme even when the capture fails, so later steps see the page as the app left it.
        await page.evaluate(() => document.body.classList.replace('theme-workspace', 'theme-eform'));
      }
    };
    await page.setViewportSize({ width: 1440, height: 900 });
    const adhocPage = await openRules(page);

    // The R-2 dialog (the old install is still there until afterAll).
    await adhocPage.ruleToggle().click();
    await expect(adhocPage.ruleConfirmDialog()).toBeVisible({ timeout: UI_TIMEOUT });
    await capture('dialog-1440');
    await Promise.all([
      adhocPage.waitForAdhocApi('confirm switch on', 'PUT', 'rules/submit_only'),
      page.locator('#adhocRuleEnableConfirmBtn').click(),
    ]);
    await expect(adhocPage.ruleToggle()).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await adhocPage.clickScope(teknik);
    // Capture the settled state: the save has finished and only Teknik is selected.
    await expect(page.locator('#adhocRuleScope')).toHaveAttribute('aria-busy', 'false', { timeout: UI_TIMEOUT });
    await expect(adhocPage.scopeChip(teknik)).toHaveAttribute('aria-pressed', 'true', { timeout: UI_TIMEOUT });
    await expect(adhocPage.scopeChip('everyone')).toHaveAttribute('aria-pressed', 'false', { timeout: UI_TIMEOUT });
    // Away from the chip just clicked, so neither hover nor focus tints it in the capture.
    await page.mouse.move(0, 0);
    await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
    await capture('1440');

    await page.setViewportSize({ width: 390, height: 844 });
    await page.goto(RULES_URL);
    await adhocPage.ruleCard().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await closeSideNav(page);
    await expect.poll(() => page.evaluate(() => document.documentElement.clientWidth), { timeout: UI_TIMEOUT }).toBe(390);
    const box = await adhocPage.rulesView().evaluate((el) => ({ right: el.getBoundingClientRect().right, sw: el.scrollWidth, cw: el.clientWidth }));
    expect(box.right).toBeLessThanOrEqual(390);
    expect(box.sw).toBeLessThanOrEqual(box.cw);
    await capture('390');
  });
});
