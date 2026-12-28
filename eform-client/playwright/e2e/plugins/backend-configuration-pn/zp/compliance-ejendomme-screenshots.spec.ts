import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import { STATUS_API, isApi, okBody, openTemplatesPage, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * The CI screenshot harness for the new Ejendomme pages (roadmap step N8, shard zp). Every page in NEW_PAGES is opened
 * with the module on and saved as a full-page screenshot in playwright-results/compliance-ejendomme/; the PR workflow
 * uploads the folder as the artifact compliance-ejendomme-screenshots, to compare with the Skallen mockups before
 * merge. The expected differences are the ones in docs/superpowers/specs/2026-12-25-compliance-divergences-for-niels.md.
 *
 * A step that ships a page adds it to NEW_PAGES. The harness check below runs whether or not any page is listed, so
 * the artifact always exists and the mechanism is proven.
 */

interface NewPage {
  /** The screenshot's file name, without .png. */
  name: string;
  /** The route, under BASE_URL. */
  path: string;
  /** The API calls the page makes on load (method and pathname); each is awaited and must succeed. */
  calls: { method: 'GET' | 'POST'; pathname: string }[];
  /** An element the page shows once it has rendered its data. */
  ready: string;
}

const NEW_PAGES: NewPage[] = [];

// Sign-in (up to a minute and a half on a cold app) and one page load (API_TIMEOUT per call): 3 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 180000;

test.describe('Screenshots of the new Ejendomme pages', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    // Switching on publishes the locked templates through the SDK (SLOW_API_TIMEOUT), well within the describe's budget.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('harness check: the module\'s landing page, where the Ejendomme tab will go', async ({ page }) => {
    await openTemplatesPage(page);
    await expect(page.locator('#complianceTemplatesTitle')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, '00-compliance-module-landing');
  });

  for (const newPage of NEW_PAGES) {
    test(`${newPage.name}: ${newPage.path}`, async ({ page }) => {
      await leaveCurrentDocument(page);
      const calls = newPage.calls.map(c => waitForApiResponse(page, `${c.method} ${c.pathname} on ${newPage.name}`,
        r => isApi(r, c.method, c.pathname), API_TIMEOUT));
      ignoreUnhandledRejections(...calls);
      await page.goto(`${BASE_URL}${newPage.path}`, { timeout: API_TIMEOUT });
      for (const [i, response] of calls.entries()) {
        await okBody(await response, `${newPage.calls[i].method} ${newPage.calls[i].pathname}`);
      }
      await expect(page.locator(newPage.ready), `${newPage.name} has rendered`).toBeVisible({ timeout: UI_TIMEOUT });
      await captureNewPage(page, newPage.name);
    });
  }
});
