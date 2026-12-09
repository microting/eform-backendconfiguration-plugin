import { test, expect, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc M6 WS-P (spec §18 Web 5): the period row of Udførte and Arkiverede. "90 dage" by default; "30 dage" leaves
 * out a task completed 40 days ago and the request carries the matching completedFrom/completedTo; Åbne has no
 * period row and sends null; back on Udførte the period is still "30 dage"; Arkivér from the row menu (P6) lands the
 * task on Arkiverede under the same period. Ends with both-theme screenshots (CI artifact adhoc-rules-screenshots).
 * The tasks are created through the admin API; one is completed through the row menu, one through the API.
 */
const API = '/api/backend-configuration-pn/adhoc';
const rand = generateRandmString(6).toLowerCase();
const property = makeProperty('adhoc-period', '6666666');
const recent = `Period-Recent-${rand}`;
const old = `Period-Old-${rand}`;
const open = `Period-Open-${rand}`;
const ids: Record<string, number> = {};

/** yyyy-MM-dd of `date` in Europe/Copenhagen (the CI tenant zone). */
function copenhagenDay(date: Date): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Copenhagen', year: 'numeric', month: '2-digit', day: '2-digit' })
    .format(date);
}

async function login(page: Page): Promise<BackendConfigurationAdhocPage> {
  const adhocPage = new BackendConfigurationAdhocPage(page);
  await adhocPage.loginAndOpenAdhoc();
  return adhocPage;
}

test.describe.serial('Adhoc M6 — Udførte/Arkiverede period filter', () => {
  test('seed: property, three tasks, two completed (one through the row menu)', async ({ page }) => {
    // UI login + property (~30 s), four API calls, one complete modal.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const properties = await callOk(page.request, 'GET', `${API}/properties`, token, 'listing adhoc properties');
    const propertyId = properties.model.find((p: { name: string }) => p.name === property.name)?.id;
    expect(propertyId, `property ${property.name}`).toBeTruthy();
    for (const title of [recent, old, open]) {
      const created = await callOk(page.request, 'POST', `${API}/`, token, `creating ${title}`, { data: { title, propertyId } });
      ids[title] = created.model.id;
    }
    await callOk(page.request, 'POST', `${API}/${ids[old]}/completed`, token, `completing ${old}`, { data: { completed: true } });
    // Completed 40 days ago: inside 60/90 days, outside 30 days.
    const out = await runMariadbSql(
      `UPDATE AdhocTasks SET CompletedAt = DATE_SUB(UTC_TIMESTAMP(), INTERVAL 40 DAY) WHERE Id = ${Number(ids[old])}; SELECT ROW_COUNT();`,
      `move the completion of ${old} 40 days back`, customerDatabase('eform-backend-configuration-plugin'));
    expect(out.trim(), 'exactly one task moved back').toBe('1');

    await adhocPage.goToAdhoc();
    await expect(adhocPage.row(recent)).toBeVisible({ timeout: UI_TIMEOUT });
    await adhocPage.completeTask(recent);
    await adhocPage.confirmComplete();
    await expect(adhocPage.row(recent)).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('Udførte: 90 days by default, 30 days leaves out the old task, Åbne has no period', async ({ page }) => {
    // Login and five list requests.
    test.setTimeout(60000);
    const adhocPage = await login(page);
    await expect(adhocPage.periodRow()).toHaveCount(0);

    await adhocPage.selectTab('done');
    await expect(adhocPage.periodRow()).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.periodChip('90')).toHaveAttribute('aria-pressed', 'true');
    await expect(adhocPage.row(recent)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.row(old)).toBeVisible({ timeout: UI_TIMEOUT });

    const res = await adhocPage.selectPeriod('30');
    const body = res.request().postDataJSON();
    const today = copenhagenDay(new Date());
    // 30 days including today: 29 calendar days back from the tenant's today.
    const fromDate = new Date(`${today}T00:00:00Z`);
    fromDate.setUTCDate(fromDate.getUTCDate() - 29);
    const from = fromDate.toISOString().slice(0, 10);
    expect(body.tab).toBe(1);
    expect(body.completedTo).toBe(today);
    expect(body.completedFrom).toBe(from);
    await expect(adhocPage.row(old)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(recent)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.periodActiveLine()).toContainText(today.split('-').reverse().join('.'));

    const [openRes] = await Promise.all([adhocPage.waitForAdhocApi('Åbne', 'POST', 'index'), adhocPage.tab('open').click()]);
    expect(openRes.request().postDataJSON().completedFrom).toBeNull();
    expect(openRes.request().postDataJSON().completedTo).toBeNull();
    await expect(adhocPage.periodRow()).toHaveCount(0);

    await adhocPage.selectTab('done');
    await expect(adhocPage.periodChip('30')).toHaveAttribute('aria-pressed', 'true', { timeout: UI_TIMEOUT });
    await expect(adhocPage.row(old)).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('Arkivér from the row menu; Arkiverede lists it under the current period', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = await login(page);
    await adhocPage.selectTab('done');
    await expect(adhocPage.row(recent)).toBeVisible({ timeout: UI_TIMEOUT });

    await adhocPage.archiveTask(recent);
    await expect(adhocPage.row(recent)).toHaveCount(0, { timeout: UI_TIMEOUT });

    await adhocPage.selectTab('archived');
    await expect(adhocPage.periodRow()).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(adhocPage.row(recent)).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('screenshots of Udførte with the period row, in both themes (CI artifact adhoc-rules-screenshots)', async ({ page }) => {
    // Two widths, two themes, one reload.
    test.setTimeout(60000);
    const dir = 'playwright-results/adhoc-rules';
    const capture = async (name: string): Promise<void> => {
      await settleTransitions(page);
      await page.screenshot({ path: `${dir}/adhoc-period-eform-${name}.png`, fullPage: true });
      await page.evaluate(() => document.body.classList.replace('theme-eform', 'theme-workspace'));
      try {
        // The theme swap starts colour transitions (e.g. the chips' 0.18 s background-color) too.
        await settleTransitions(page);
        await page.screenshot({ path: `${dir}/adhoc-period-workspace-${name}.png`, fullPage: true });
      } finally {
        await page.evaluate(() => document.body.classList.replace('theme-workspace', 'theme-eform'));
      }
    };
    await page.setViewportSize({ width: 1440, height: 900 });
    const adhocPage = await login(page);
    await adhocPage.selectTab('done');
    await expect(adhocPage.periodRow()).toBeVisible({ timeout: UI_TIMEOUT });
    await capture('1440');

    await page.setViewportSize({ width: 390, height: 844 });
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    // At phone width the side navigation is an overlay; close it first so it covers nothing.
    await closeSideNav(page);
    // A reload starts the list on Åbne again (the tab lives in the store, not the URL): back to Udførte.
    await adhocPage.selectTab('done');
    await adhocPage.periodRow().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await expect.poll(() => page.evaluate(() => document.documentElement.clientWidth), { timeout: UI_TIMEOUT }).toBe(390);
    const box = await adhocPage.periodRow().evaluate((el) => ({ right: el.getBoundingClientRect().right, sw: el.scrollWidth, cw: el.clientWidth }));
    expect(box.right).toBeLessThanOrEqual(390);
    expect(box.sw).toBeLessThanOrEqual(box.cw);
    await capture('390');
  });
});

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
