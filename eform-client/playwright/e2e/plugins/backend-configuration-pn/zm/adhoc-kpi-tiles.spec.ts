import { test, expect, Page } from '@playwright/test';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationAdhocPage, AdhocKpiKey, makeProperty } from '../BackendConfigurationAdhoc.page';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { UI_TIMEOUT, settleTransitions, waitForApiResponse } from '../wait-helpers';

/**
 * Adhoc M6 KPI tiles (WS-U, spec §16/§18, p4-s0-04): Åbne opgaver with the module status chip, Overskredne, Haster,
 * Udført de sidste 7 dage and Løst inden for fristen, at the top of the list. Most tests answer `GET adhoc/kpis` with
 * `mockKpis`, so the numbers are fixed; one test reads the real endpoint (WS-S) for three tasks on the seeded
 * property. Runs as admin with AdhocAccessEnforced off, so
 * `GET me` answers owner and the tiles are shown. Shard zm loads no DB dump: the first test seeds one property for the
 * property filter. Screenshots in both themes go to the CI artifact adhoc-kpi-screenshots.
 */
const property = makeProperty('adhoc-kpi', '7777777');
const rand = generateRandmString(6).toLowerCase();
const API = '/api/backend-configuration-pn/adhoc';

const KPIS = {
  open: 7, urgentOpen: 3, overdueOpen: 2, doneInPeriod: 12, doneLast7Days: 5,
  onTimeRate: [
    { isoYear: 2026, isoWeek: 48, doneWithDeadline: 0, doneOnTime: 0 },
    { isoYear: 2026, isoWeek: 49, doneWithDeadline: 7, doneOnTime: 6 },
  ],
  moduleStatus: 'requiresAction',
};
const EMPTY = { open: 0, urgentOpen: 0, overdueOpen: 0, doneInPeriod: 0, doneLast7Days: 0, onTimeRate: [], moduleStatus: 'ok' };
const TILES: AdhocKpiKey[] = ['open', 'overdue', 'urgent', 'done7', 'onTime'];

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

/** Every tile lies inside `.adhoc-center`, and nothing makes the page scroll sideways. */
async function expectTilesFit(page: Page, adhocPage: BackendConfigurationAdhocPage): Promise<void> {
  await settleTransitions(page);
  const center = await page.locator('.adhoc-center').boundingBox({ timeout: UI_TIMEOUT });
  expect(center).not.toBeNull();
  for (const key of TILES) {
    const box = await adhocPage.kpiTile(key).boundingBox({ timeout: UI_TIMEOUT });
    expect(box, key).not.toBeNull();
    expect(box.x, key).toBeGreaterThanOrEqual(center.x - 0.5);
    expect(box.x + box.width, key).toBeLessThanOrEqual(center.x + center.width + 0.5);
  }
  const scroll = await page.evaluate(() => ({ doc: document.documentElement.scrollWidth, view: window.innerWidth }));
  expect(scroll.doc).toBeLessThanOrEqual(scroll.view);
}

test.describe.serial('Adhoc M6 list — KPI tiles', () => {
  test('seed: a property for the filter', async ({ page }) => {
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
  });

  test('tiles show the numbers', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const urls = await adhocPage.mockKpis(KPIS);
    await adhocPage.loginAndOpenAdhoc();

    await expect(adhocPage.kpiValue('open')).toHaveText('7', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('overdue')).toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('urgent')).toHaveText('3', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('done7')).toHaveText('5', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('onTime')).toHaveText('85 %', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiTile('onTime').locator('.kpi-card__hint')).toHaveText('Uge 49 · mål 85 %', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiTile('onTime')).toHaveClass(/adhoc-kpi--on-target/, { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiTile('overdue')).toHaveClass(/adhoc-kpi--alert/, { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiStatus()).toHaveText('Kræver handling', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiStatus()).toHaveClass(/status-chip--inaktiv/, { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpis()).toHaveAttribute('aria-busy', 'false', { timeout: UI_TIMEOUT });

    expect(urls.length).toBeGreaterThan(0);
    const query = new URL(urls[urls.length - 1]).searchParams;
    expect(query.get('from')).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    expect(query.get('to')).toMatch(/^\d{4}-\d{2}-\d{2}$/);
    expect(query.has('propertyId')).toBe(false);
  });

  test('the property filter reaches the request', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const urls = await adhocPage.mockKpis(KPIS);
    await adhocPage.loginAndOpenAdhoc();
    await expect(adhocPage.kpiValue('open')).toHaveText('7', { timeout: UI_TIMEOUT });

    await adhocPage.selectPropertyFilter(property.name);

    await expect.poll(() => urls.some(u => new URL(u).searchParams.has('propertyId')), { timeout: UI_TIMEOUT }).toBe(true);
    await expect(adhocPage.kpiValue('open')).toHaveText('7', { timeout: UI_TIMEOUT });
  });

  test('empty state', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.mockKpis(EMPTY);
    await adhocPage.loginAndOpenAdhoc();

    for (const key of ['open', 'overdue', 'urgent', 'done7'] as AdhocKpiKey[]) {
      await expect(adhocPage.kpiValue(key)).toHaveText('0', { timeout: UI_TIMEOUT });
    }
    await expect(adhocPage.kpiValue('onTime')).toHaveText('–', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiTile('onTime').locator('.kpi-card__hint'))
      .toHaveText('Ingen udførte opgaver med frist', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiStatus()).toHaveText('I orden', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiTile('overdue')).not.toHaveClass(/adhoc-kpi--alert/, { timeout: UI_TIMEOUT });
  });

  test('the KPI call fails, the list does not', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.mockKpis(null, 500);
    await adhocPage.loginAndOpenAdhoc();

    await expect(page.locator('#adhocKpisUnavailable')).toHaveText('Nøgletallene kan ikke hentes lige nu.', { timeout: UI_TIMEOUT });
    await expect(page.locator('.adhoc-kpi')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhoc-no-access')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(adhocPage.tab('open')).toBeVisible({ timeout: UI_TIMEOUT });
  });

  test('a 403 from the KPIs (a property outside the leader scope) shows the neutral line, the page stays usable', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.mockKpis(null, 403);
    await adhocPage.loginAndOpenAdhoc();

    await expect(page.locator('#adhocKpisNoScope')).toHaveText('Ingen nøgletal for denne ejendom', { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocKpisUnavailable')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#adhoc-no-access')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(adhocPage.tab('open')).toBeVisible({ timeout: UI_TIMEOUT });
    await adhocPage.selectTab('done');
    await expect(adhocPage.tab('done')).toHaveAttribute('aria-selected', 'true', { timeout: UI_TIMEOUT });
  });

  test('tiles fit beside the panel and on a phone', async ({ page }) => {
    test.setTimeout(60000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.mockKpis({ ...KPIS, open: 1234 });
    await page.setViewportSize({ width: 1440, height: 900 });
    await adhocPage.loginAndOpenAdhoc();
    await expect(adhocPage.kpiValue('open')).toHaveText('1234', { timeout: UI_TIMEOUT });

    await adhocPage.openNewTask();
    await expectTilesFit(page, adhocPage);
    await adhocPage.closePanel();

    // Phone width: resize first, then reload, so the shell lays out for 390 px from the start.
    await page.setViewportSize({ width: 390, height: 844 });
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await closeSideNav(page);
    await expect(adhocPage.kpiValue('open')).toHaveText('1234', { timeout: UI_TIMEOUT });
    await expectTilesFit(page, adhocPage);
  });

  test('real endpoint: counts for a fresh property', async ({ page }) => {
    // Three API creates, one API complete and one SQL update, then the tiles through the real GET adhoc/kpis.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const properties = await callOk(page.request, 'GET', `${API}/properties`, token, 'listing adhoc properties');
    const propertyId = properties.model.find((p: { name: string }) => p.name === property.name)?.id;
    expect(propertyId, `property ${property.name}`).toBeTruthy();

    // executionRule 1 (everyone) counts as recipients, so each task is open (ny), not waiting in Til fordeling.
    const create = async (title: string, urgent: boolean): Promise<number> => {
      const created = await callOk(page.request, 'POST', `${API}/`, token, `creating ${title}`,
        { data: { title, propertyId, executionRule: 1, urgent } });
      return Number(created.model.id);
    };
    await create(`KPI-A-urgent-${rand}`, true);
    const late = await create(`KPI-B-overdue-${rand}`, false);
    const done = await create(`KPI-C-done-${rand}`, false);
    await callOk(page.request, 'POST', `${API}/${done}/completed`, token, 'completing task C', { data: { completed: true } });
    // B's deadline two days ago (both the date column and the legacy timestamp), so it is overdue.
    const out = await runMariadbSql(
      `UPDATE AdhocTasks SET DeadlineDate = DATE_SUB(CURDATE(), INTERVAL 2 DAY), Deadline = DATE_SUB(UTC_TIMESTAMP(), INTERVAL 2 DAY) WHERE Id = ${late}; SELECT ROW_COUNT();`,
      'set task B\'s deadline two days back', customerDatabase('eform-backend-configuration-plugin'));
    expect(out.trim(), 'exactly one task got the past deadline').toBe('1');

    await adhocPage.goToAdhoc();
    const answered = waitForApiResponse(page, 'GET adhoc/kpis for the fresh property',
      (r) => r.url().includes(`${API}/kpis`) && new URL(r.url()).searchParams.get('propertyId') === String(propertyId),
      UI_TIMEOUT);
    await adhocPage.selectPropertyFilter(property.name);
    const res = await answered;
    expect(res.status()).toBe(200);
    const body = await res.json();
    // The real answer carries exactly the fields the web model reads.
    expect(Object.keys(body.model).sort())
      .toEqual(['doneInPeriod', 'doneLast7Days', 'moduleStatus', 'onTimeRate', 'open', 'overdueOpen', 'urgentOpen']);
    expect(Object.keys(body.model.onTimeRate[0]).sort()).toEqual(['doneOnTime', 'doneWithDeadline', 'isoWeek', 'isoYear']);
    expect(body.model.onTimeRate).toHaveLength(8);

    await expect(adhocPage.kpiValue('open')).toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('urgent')).toHaveText('1', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('overdue')).toHaveText('1', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('done7')).toHaveText('1', { timeout: UI_TIMEOUT });
    // C had no deadline, so no week has a deadline-bearing completion.
    await expect(adhocPage.kpiValue('onTime')).toHaveText('–', { timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiStatus()).toHaveText('Kræver handling', { timeout: UI_TIMEOUT });
  });

  test('screenshots in both themes (CI artifact adhoc-kpi-screenshots)', async ({ page }) => {
    // Full-page captures of the real app, uploaded by the workflow's "Archive adhoc KPI screenshots" step. Each view
    // is taken in the default theme (body.theme-eform) and again with the workspace theme's body class (CSS only).
    test.setTimeout(90000);
    const dir = 'playwright-results/adhoc-kpi';
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const capture = async (name: string): Promise<void> => {
      await settleTransitions(page);
      await page.screenshot({ path: `${dir}/adhoc-kpi-eform-${name}.png`, fullPage: true });
      await page.evaluate(() => document.body.classList.replace('theme-eform', 'theme-workspace'));
      try {
        await settleTransitions(page);
        await page.screenshot({ path: `${dir}/adhoc-kpi-workspace-${name}.png`, fullPage: true });
      } finally {
        // Back to the default theme even when the capture fails, so later steps see the page as the app left it.
        await page.evaluate(() => document.body.classList.replace('theme-workspace', 'theme-eform'));
      }
    };
    // The answer each view shows; the route reads it on every request.
    let model: object = KPIS;
    await page.route('**/api/backend-configuration-pn/adhoc/kpis**', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ success: true, message: '', model }) }));

    await page.setViewportSize({ width: 1440, height: 900 });
    await adhocPage.loginAndOpenAdhoc();
    await expect(adhocPage.kpiValue('open')).toHaveText('7', { timeout: UI_TIMEOUT });
    await capture('1440-ready');

    await adhocPage.openNewTask();
    await capture('1440-panel-open');
    await adhocPage.closePanel();

    model = EMPTY;
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiStatus()).toHaveText('I orden', { timeout: UI_TIMEOUT });
    await capture('1440-empty');

    model = KPIS;
    await page.setViewportSize({ width: 1024, height: 800 });
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await expect(adhocPage.kpiValue('open')).toHaveText('7', { timeout: UI_TIMEOUT });
    await capture('1024-ready');

    await page.setViewportSize({ width: 390, height: 844 });
    await page.reload();
    await adhocPage.mainListView().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await closeSideNav(page);
    await expect(adhocPage.kpiValue('open')).toHaveText('7', { timeout: UI_TIMEOUT });
    await capture('390-ready');
  });
});
