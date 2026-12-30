import { APIRequestContext, test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { SLOW_API_TIMEOUT, UI_TIMEOUT } from '../wait-helpers';
import { propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { PLUGIN, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';
import {
  DEFAULT_ROLE_KEY,
  createWorkerViaApi,
  openTab,
  openWorkersPage,
  workerRoles,
  workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * MM-1, Medarbejdere ▸ Oversigt (shard zp): Aktive / Ophørte as underline tab links with counts, the avatar with
 * "INI · lønnr", one property shown by its name (no count run into it), several as a link that opens their list, the
 * six function icons before "n af 6", and the 48 t chip. Ends with the screenshot medarbejdere-mm1-oversigt for the
 * before/after page. Setup makes two properties and two workers through the API; nothing is saved by the tests.
 */

// Sign-in (up to a minute and a half on a cold app) and the page with its pickers: 3 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 180000;
// Token, the switch, two properties and two worker creates (each SLOW_API_TIMEOUT): 6 minutes.
const SETUP_TIMEOUT = 360000;

const ONE_PROPERTY = 'MM1 Ejendom en';
const OTHER_PROPERTY = 'MM1 Ejendom to';
const FUNCTIONS = ['compliance', 'adhoc', 'archive', 'halebid', 'chemical', 'timeRegistration'];
let oneSiteId = 0;
let twoSiteId = 0;

/**
 * Like createPropertyViaApi, but with its own CHR: the create refuses a second live property with the same CVR and CHR,
 * and the helper's pair is used by the Medarbejdere specs that run after this file.
 */
async function createProperty(request: APIRequestContext, token: string, name: string, chr: string): Promise<number> {
  await callOk(request, 'POST', `/api/${PLUGIN}/properties`, token, `creating property ${name}`, {
    data: {
      address: 'Testvej 11, 7200 Grindsted',
      chr,
      cvr: '12345678',
      isFarm: true,
      languagesIds: await sdkLanguageIds(request, token),
      mainMailAddress: 'medarbejdere-mm1@example.com',
      name,
      tailBiteEnabled: false,
      workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, name);
}

test.describe('Medarbejdere ▸ Oversigt (MM-1)', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    const first = await createProperty(request, token, ONE_PROPERTY, '54811');
    const second = await createProperty(request, token, OTHER_PROPERTY, '54812');
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    const base = { email: '', languageCode: 'da', roleId, tagIds: [], hireDate: '2025-09-01' };
    oneSiteId = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Oskar', lastName: 'Nyborg', employeeNo: '4101', phoneNumber: '44110011',
      referencePeriodMonths: 4, propertyIds: [first],
    });
    twoSiteId = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Petra', lastName: 'Wiig', employeeNo: '4102', phoneNumber: '44110022',
      referencePeriodMonths: 12, propertyIds: [first, second],
    });
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('tabs, avatar, Ejendomme, Funktioner and 48 t', async ({ page }) => {
    const rows = await openWorkersPage(page);
    const active = page.locator('#complianceWorkersTab-active');
    await expect(active, 'Aktive is the current tab').toHaveAttribute('aria-selected', 'true', { timeout: UI_TIMEOUT });
    await expect(active.locator('.complianceWorkersTabCount'), 'the Aktive count is its own pill')
      .toHaveText(String(rows.length), { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkersTabs'), 'the tabs are a Material tab nav (underlined)')
      .toHaveClass(/mat-mdc-tab-nav-bar/, { timeout: UI_TIMEOUT });

    const one = workerRow(page, oneSiteId);
    const initials = (rows.find(r => r.siteId === oneSiteId)?.initials ?? '') as string;
    expect(initials, 'the create gave the worker initials').not.toBe('');
    // René, 30.12.2026 (MED-avatar): the login's avatar or a Gravatar, as time planning; no initials badge.
    await expect(one.locator('.complianceWorkerInitials')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(one.locator('img.complianceWorkerAvatar')).toHaveAttribute('src', /^(https:\/\/www\.gravatar\.com\/avatar\/|api\/images\/login-page-images\?fileName=)/, { timeout: UI_TIMEOUT });
    await expect(one.locator('.complianceWorkerSub')).toHaveText(`${initials} · 4101`, { timeout: UI_TIMEOUT });
    await expect(one.locator('.complianceWorkerProperties'), 'one property: its name only, no count')
      .toHaveText(ONE_PROPERTY, { timeout: UI_TIMEOUT });
    await expect(one.locator('.complianceWorkerFunctionIcon'), 'six function icons')
      .toHaveCount(FUNCTIONS.length, { timeout: UI_TIMEOUT });
    for (const [index, fn] of FUNCTIONS.entries()) {
      await expect(one.locator('.complianceWorkerFunctionIcon').nth(index)).toHaveAttribute('data-fn', fn, {
        timeout: UI_TIMEOUT,
      });
    }
    await expect(one.locator('.complianceWorkerPeriod .tag-green')).toHaveText('4 m', { timeout: UI_TIMEOUT });

    const two = workerRow(page, twoSiteId);
    await expect(two.locator('.complianceWorkerPeriod .tag-amber')).toHaveText('12 m', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-mm1-oversigt');
    await two.locator('.complianceWorkerPropertiesLink').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('.cdk-overlay-container .complianceWorkerPropertiesItem'), 'the link lists both properties')
      .toHaveText([ONE_PROPERTY, OTHER_PROPERTY], { timeout: UI_TIMEOUT });
    await page.keyboard.press('Escape');
    await expect(page.locator('.cdk-overlay-container .complianceWorkerPropertiesItem')).toHaveCount(0, { timeout: UI_TIMEOUT });

    await openTab(page, 'resigned');
    await expect(active).toHaveAttribute('aria-selected', 'false', { timeout: UI_TIMEOUT });
  });
});
