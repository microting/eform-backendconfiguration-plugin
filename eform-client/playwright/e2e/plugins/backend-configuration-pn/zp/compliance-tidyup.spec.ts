import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import {
  DEFAULT_ROLE_KEY,
  REASON_SEASON_ENDED,
  createWorkerViaApi,
  openTab,
  openWorkersPage,
  resignWorkerViaApi,
  workerRoles,
  workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * Compliance (ny) tidy-up (shard zp): on the property card the rows' Område and Betegnelse are the workspace's flat
 * fields and the sidebar marks Ejendomme › Oversigt; on Medarbejdere › Ophørte the Ejendomme cell groups several
 * properties by town behind a link, as on Aktive (MM-1). Screenshots go to the zp artifact for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, two SDK-backed property creates, one area, a worker create and its resign: 7 min.
  SETUP: 420000,
  // Sign-in, the card and its reads, the sidebar: 4 min.
  CARD: 240000,
  // Sign-in, the workers page with its pickers, the Ophørte tab: 4 min.
  RESIGNED: 240000,
} as const;

const PROPERTIES_API = `${MODULE_API}/properties`;
const LOCATIONS_API = (id: number) => `${PROPERTIES_API}/${id}/locations`;
const CARD_PATH = (id: number) => `/plugins/${PLUGIN}/compliance-module/properties/${id}`;
const OVERVIEW_MENU_ID = `${PLUGIN}-compliance-ejendomme-oversigt`;
const KIND_STABLE = 1;
const COMPLIANCE = 1;

// This run's own names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const FIRST = { name: `Tidy Vejle ${STAMP}`, street: `Ryddevej ${STAMP}`, zipCode: '7100', city: 'Vejle' };
const SECOND = { name: `Tidy Grindsted ${STAMP}`, street: `Ryddevej ${STAMP}`, zipCode: '7200', city: 'Grindsted' };
const STABLE = `Løbestald tidy ${STAMP}`;

let firstId = 0;
let resignedSiteId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

test.describe.serial('Compliance (ny) tidy-up: card fields, sidebar mark, Ophørte Ejendomme', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    const ids: number[] = [];
    for (const property of [FIRST, SECOND]) {
      const created = await callOk(request, 'POST', PROPERTIES_API, token, `creating ${property.name}`, {
        data: { ...property, chr: null, cvr: null, ownerName: null, languageIds: [] },
        timeout: SLOW_API_TIMEOUT,
      });
      ids.push(created.model.id);
    }
    firstId = ids[0];
    await callOk(request, 'POST', LOCATIONS_API(firstId), token, `creating ${STABLE}`, {
      data: { parentId: null, kind: KIND_STABLE, name: STABLE, modules: [COMPLIANCE] },
    });
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    resignedSiteId = await createWorkerViaApi(request, token, {
      email: '', languageCode: 'da', roleId, tagIds: [], hireDate: '2025-09-01', firstName: 'Tove',
      lastName: `Ryd ${STAMP}`, employeeNo: '', phoneNumber: `45${STAMP}`, referencePeriodMonths: 4, propertyIds: ids,
    });
    await resignWorkerViaApi(request, token, resignedSiteId, '2026-11-30', REASON_SEASON_ENDED);
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('the card\'s Område and Betegnelse are flat fields, and the sidebar marks Ejendomme › Oversigt', async ({ page }) => {
    test.setTimeout(BUDGET.CARD);
    await leaveCurrentDocument(page);
    const areas = waitForApiResponse(page, `GET ${LOCATIONS_API(firstId)} (the open areas)`,
      r => isApi(r, 'GET', LOCATIONS_API(firstId)), API_TIMEOUT);
    ignoreUnhandledRejections(areas);
    await page.goto(`${BASE_URL}${CARD_PATH(firstId)}?tab=areas`, { timeout: API_TIMEOUT });
    await okBody(await areas, 'the open areas');
    await expect(page.locator('#compliancePropertyCardName')).toHaveText(FIRST.name, { timeout: UI_TIMEOUT });

    const row = page.locator('app-compliance-property-areas-tab #compliancePropertyCardAreasTable tbody tr')
      .filter({ has: page.locator('.location-name') });
    await expect(row).toHaveCount(1, { timeout: UI_TIMEOUT });
    // index.html gives <body> theme-workspace statically; the field style is scoped under it.
    await expect(page.locator('body')).toHaveClass(/\btheme-workspace\b/, { timeout: UI_TIMEOUT });
    for (const control of [row.locator('select.location-type'), row.locator('input.location-name')]) {
      // The workspace field (ws-field-input): 11px 12px padding and a full-width box, not the browser's plain look.
      await expect(control).toHaveCSS('padding-top', '11px', { timeout: UI_TIMEOUT });
      await expect(control).toHaveCSS('padding-left', '12px', { timeout: UI_TIMEOUT });
      await expect(control).toHaveCSS('box-sizing', 'border-box', { timeout: UI_TIMEOUT });
    }

    const overview = page.locator(`app-navigation #${OVERVIEW_MENU_ID}`);
    await expect(overview, 'the card opens the Ejendomme dropdown').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(overview, 'the card marks Ejendomme › Oversigt').toHaveClass(/selected-node/, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'tidyup-01-ejendomskort');
  });

  test('Ophørte groups several properties by town behind a link that lists them', async ({ page }) => {
    test.setTimeout(BUDGET.RESIGNED);
    await openWorkersPage(page);
    await openTab(page, 'resigned');

    const row = workerRow(page, resignedSiteId);
    await expect(row.locator('.complianceWorkerProperties'), 'one per town, as on Aktive')
      .toHaveText(/^\s*Grindsted 1\s*·\s*Vejle 1\s*$/, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'tidyup-02-medarbejdere-ophorte');
    await row.locator('.complianceWorkerPropertiesLink').click({ timeout: UI_TIMEOUT });
    const items = page.locator('.cdk-overlay-container .complianceWorkerPropertiesItem');
    await expect(items, 'the link lists both properties').toHaveCount(2, { timeout: UI_TIMEOUT });
    for (const property of [FIRST, SECOND]) {
      await expect(items.filter({ hasText: property.name }), `the list has ${property.name}`).toHaveCount(1,
        { timeout: UI_TIMEOUT });
    }
    await page.keyboard.press('Escape');
    await expect(items).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
