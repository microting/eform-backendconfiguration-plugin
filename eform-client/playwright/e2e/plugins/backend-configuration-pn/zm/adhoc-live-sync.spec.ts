import { test, expect, APIRequestContext } from '@playwright/test';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { UI_TIMEOUT, waitForApiResponse } from '../wait-helpers';

/**
 * Adhoc live sync (phase 3): with `BackendConfigurationSettings:AdhocLiveSyncEnabled` on, the web page joins the
 * property on `/hub/backend-configuration` and reloads itself after an `AdhocChanged` hint - no reload by the user,
 * across two browsers. With the gate off there is no hub connection; the page reloads when the tab is shown again.
 * The server caches the gate for 60 s, so every switch waits on `GET adhoc/me`. Shard zm loads no DB dump.
 */
const property = makeProperty('adhoc-live', '7777778');
const rand = generateRandmString(6).toLowerCase();
const API = '/api/backend-configuration-pn/adhoc';
const SETTING = 'BackendConfigurationSettings:AdhocLiveSyncEnabled';
const BC_DB = customerDatabase('eform-backend-configuration-plugin');
/** The "Done means" budget: a change shows on the other page within 5 s. */
const LIVE_TIMEOUT = 5000;

const titleA = `Live-A-${rand}`;
const titleA2 = `Live-A2-${rand}`;
const titleB = `Live-B-${rand}`;
let propertyId: number;
let taskId: number;

/** Sets AdhocLiveSyncEnabled: one row, replaced (a duplicate Name would break the host's settings load). */
async function setLiveSync(on: boolean): Promise<void> {
  await runMariadbSql(
    `DELETE FROM PluginConfigurationValues WHERE Name='${SETTING}';
     INSERT INTO PluginConfigurationValues (Name, Value, CreatedAt, UpdatedAt, Version, WorkflowState, CreatedByUserId, UpdatedByUserId)
     VALUES ('${SETTING}', '${on ? 'true' : 'false'}', UTC_TIMESTAMP(), UTC_TIMESTAMP(), 1, 'created', 1, 1);`,
    `set ${SETTING} to ${on}`,
    BC_DB,
  );
}

/** The server caches the gate for 60 s: wait (bounded) until `GET adhoc/me` shows the new value. */
async function waitForLiveSync(request: APIRequestContext, token: string, expected: boolean): Promise<void> {
  await expect
    .poll(async () => (await callOk(request, 'GET', `${API}/me`, token, 'reading adhoc/me')).model.liveSync === true, {
      timeout: 75_000,
      intervals: [2000],
    })
    .toBe(expected);
}

test.describe.serial('Adhoc live sync — two browsers', () => {
  // Shard zm shares the database: whatever happens, leave the gate at its default (off).
  test.afterAll(async () => {
    await setLiveSync(false);
  });

  test('seed: property, gate on', async ({ page }) => {
    // Property creation (~1 min cold) plus up to 60 s of server-side gate cache.
    test.setTimeout(240000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const properties = await callOk(page.request, 'GET', `${API}/properties`, token, 'listing adhoc properties');
    propertyId = properties.model.find((p: { name: string }) => p.name === property.name)?.id;
    expect(propertyId, `property ${property.name}`).toBeTruthy();

    await setLiveSync(true);
    await waitForLiveSync(page.request, token, true);
  });

  test('a task created elsewhere appears without reload', async ({ page }) => {
    // Login, list and hub join; the change itself must show within 5 s.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const joined = adhocPage.liveHubJoined();
    await adhocPage.loginAndOpenAdhoc();
    await joined;

    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const created = await callOk(page.request, 'POST', `${API}/`, token, `creating ${titleA}`,
      { data: { title: titleA, propertyId, executionRule: 1 } });
    taskId = Number(created.model.id);

    await expect(adhocPage.row(titleA)).toBeVisible({ timeout: LIVE_TIMEOUT });
  });

  test('a title edit in browser B shows in browser A', async ({ page, browser }) => {
    // Two logins, a panel open and a save; the change itself must show within 5 s.
    test.setTimeout(150000);
    const adhocA = new BackendConfigurationAdhocPage(page);
    const joined = adhocA.liveHubJoined();
    await adhocA.loginAndOpenAdhoc();
    await joined;
    await expect(adhocA.row(titleA)).toBeVisible({ timeout: UI_TIMEOUT });

    const contextB = await browser.newContext();
    try {
      const pageB = await contextB.newPage();
      const adhocB = new BackendConfigurationAdhocPage(pageB);
      await adhocB.loginAndOpenAdhoc();
      await adhocB.openTask(titleA);
      await adhocB.fillTitle(titleA2);
      await adhocB.saveEditedPanel();

      await expect(adhocA.row(titleA2)).toBeVisible({ timeout: LIVE_TIMEOUT });
    } finally {
      await contextB.close();
    }
  });

  test("a delete elsewhere closes A's open panel and drops the row", async ({ page }) => {
    // Login, hub join, panel open; the delete must show within 5 s.
    test.setTimeout(120000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const joined = adhocPage.liveHubJoined();
    await adhocPage.loginAndOpenAdhoc();
    await joined;
    await expect(adhocPage.row(titleA2)).toBeVisible({ timeout: UI_TIMEOUT });
    await adhocPage.openTask(titleA2);
    await expect(adhocPage.panel()).toBeVisible({ timeout: UI_TIMEOUT });

    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await callOk(page.request, 'DELETE', `${API}/${taskId}`, token, `deleting ${titleA2}`);

    await expect(adhocPage.panel()).toHaveCount(0, { timeout: LIVE_TIMEOUT });
    await expect(adhocPage.row(titleA2)).toHaveCount(0, { timeout: LIVE_TIMEOUT });
  });

  test('gate off: no hub, the tab shown again reloads', async ({ page }) => {
    // Up to 60 s of server-side gate cache, then login and the reload on focus.
    test.setTimeout(180000);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setLiveSync(false);
    await waitForLiveSync(page.request, token, false);

    const hubSockets: string[] = [];
    page.on('websocket', (ws) => {
      if (ws.url().includes('/hub/backend-configuration')) {
        hubSockets.push(ws.url());
      }
    });
    const adhocPage = new BackendConfigurationAdhocPage(page);
    const firstList = waitForApiResponse(page, 'POST adhoc/index (first list)',
      (r) => r.url().includes('/adhoc/index'), UI_TIMEOUT);
    const me = waitForApiResponse(page, 'GET adhoc/me (gate off)',
      (r) => /\/adhoc\/me(\?|$)/.test(r.url()) && r.request().method() === 'GET', UI_TIMEOUT);
    await adhocPage.loginAndOpenAdhoc();
    await firstList;
    // The page has applied `liveSync: false` only once `me` is in: assert after it, not before.
    expect((await (await me).json()).model.liveSync).toBe(false);
    expect(hubSockets).toEqual([]);

    await callOk(page.request, 'POST', `${API}/`, token, `creating ${titleB}`,
      { data: { title: titleB, propertyId, executionRule: 1 } });
    await expect(adhocPage.row(titleB)).toHaveCount(0);

    // Hide the tab, then show it again: the page reloads on the second event.
    const reloaded = waitForApiResponse(page, 'POST adhoc/index after the tab is shown',
      (r) => r.url().includes('/adhoc/index'), UI_TIMEOUT);
    await page.evaluate(() => {
      const setHidden = (hidden: boolean) => {
        Object.defineProperty(document, 'hidden', { configurable: true, get: () => hidden });
        Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => (hidden ? 'hidden' : 'visible') });
        document.dispatchEvent(new Event('visibilitychange'));
      };
      setHidden(true);
      setHidden(false);
    });
    await reloaded;
    await expect(adhocPage.row(titleB)).toBeVisible({ timeout: UI_TIMEOUT });
    expect(hubSockets).toEqual([]);
  });
});
