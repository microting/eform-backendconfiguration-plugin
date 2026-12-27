import { APIRequestContext, Locator, Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
import {
  API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, settleTransitions,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';
import { createWorkerViaApi, workerRoles } from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R17a (shard zp): the "Rolle-rettigheder" switch in Medarbejdere › Opsætning. With the switch off the
 * page is today's (the toggle off, no "Leder (fra rollen)"). Turning it on shows the preview first ("who gains what":
 * a role leader "bliver leder i appen" on their property); "Slå til" writes it and the Afsnitsleder's row says
 * "Leder (fra rollen)", while the old Medarbejdere page still reads back no Leder tick. Turning it off asks first and
 * takes the label away.
 *
 * Setup makes, through the API, a property with its own random CHR and CVR and two workers with a random suffix: L
 * (Afsnitsleder) and M (Medarbejder). The switch is restored to what the setup found. It writes r17a-setup-off,
 * r17a-preview and r17a-setup-on into the zp screenshot folder.
 */

// Setup: token, module switch (SDK-backed), property and two workers (SDK-backed, 60 s each), roles: 5 min.
// Teardown: token and the switch: 2 min. The test: a sign-in (up to a minute and a half on a cold app), four matrix
// loads, one preview, two switch writes and one old-page list (SDK-backed): 8 min.
const BUDGET = { SETUP: 300000, TEARDOWN: 120000, TEST: 480000 } as const;

const rand = generateRandmString(6);
const PROPERTY = `R17a Roller ${rand}`;
const LEADER = { firstName: 'Agnete', lastName: `Rolle ${rand} L` };
const EMPLOYEE = { firstName: 'Bjarke', lastName: `Rolle ${rand} M` };

const FUNCTIONS_API = `${MODULE_API}/worker-functions`;
const ROLE_RIGHTS_API = `${MODULE_API}/role-rights`;
const PREVIEW_API = `${ROLE_RIGHTS_API}/preview`;
const SETUP_PATH = `/plugins/${PLUGIN}/compliance-module/workers/setup`;
const PROPERTIES_API = `/api/${PLUGIN}/properties`;
const OLD_INDEX_API = `/api/${PLUGIN}/properties/assignment/index-device-user`;

/** This spec's own CHR (5 digits: no CHR lookup) and CVR, random so no other property collides with them. */
const CHR = `${10000 + Math.floor(Math.random() * 90000)}`;
const CVR = `${10000000 + Math.floor(Math.random() * 90000000)}`;
/** This spec's own mobile range (6682xxxx); L and M differ by one. */
const PHONE = 66820000 + Math.floor(Math.random() * 9000);

let siteL = 0;
let siteM = 0;
let switchWasOn = false;

async function setRoleRights(request: APIRequestContext, token: string, enabled: boolean): Promise<void> {
  await callOk(request, 'PUT', ROLE_RIGHTS_API, token, `turning role rights ${enabled ? 'on' : 'off'}`, {
    data: { enabled },
  });
}

function waitForFunctions(page: Page, what: string): Promise<any> {
  const response = waitForApiResponse(page, `GET compliance-module/worker-functions (${what})`,
    (r: Response) => isApi(r, 'GET', FUNCTIONS_API), API_TIMEOUT);
  ignoreUnhandledRejections(response);
  return response.then(async r => (await okBody(r, `the functions (${what})`)).model);
}

function sub(page: Page, siteId: number): Locator {
  return page.locator(`#complianceWorkerFunctionsRow-${siteId} .worker-function-sub`);
}

function toggle(page: Page): Locator {
  return page.locator('#complianceRoleRightsToggle button[role="switch"]');
}

async function narrow(page: Page): Promise<void> {
  await page.locator('#complianceWorkerFunctionsSearch').fill(rand, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceWorkerFunctionsMatrix .worker-function-row'), 'the search finds L and M')
    .toHaveCount(2, { timeout: UI_TIMEOUT });
}

test.describe('Medarbejdere › Opsætning (R17a), Rolle-rettigheder', () => {
  test.describe.configure({ mode: 'serial', timeout: BUDGET.TEST });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    switchWasOn = (await callOk(request, 'GET', PREVIEW_API, token, 'reading the role rights switch')).model.enabled;
    await setRoleRights(request, token, false);
    await callOk(request, 'POST', PROPERTIES_API, token, `creating property ${PROPERTY}`, {
      data: {
        address: 'Testvej 17, 7200 Grindsted', chr: CHR, cvr: CVR, isFarm: true,
        languagesIds: await sdkLanguageIds(request, token), mainMailAddress: 'rolle-r17a@example.com', name: PROPERTY,
        tailBiteEnabled: false, workorderEnable: false,
      },
      timeout: SLOW_API_TIMEOUT,
    });
    const propertyId = await propertyIdByName(request, token, PROPERTY);
    const roles = await workerRoles(request, token);
    const roleId = (key: string) => {
      const id = roles.find(r => r.key === key)?.id ?? null;
      expect(id, `the role ${key} is seeded`).not.toBeNull();
      return id;
    };
    const base = { employeeNo: '', languageCode: 'da', hireDate: '2026-02-01', referencePeriodMonths: 4 as const,
      tagIds: [], propertyIds: [propertyId], email: '' };
    siteL = await createWorkerViaApi(request, token, {
      ...LEADER, ...base, roleId: roleId('section-manager'), phoneNumber: `${PHONE}`,
    });
    siteM = await createWorkerViaApi(request, token, {
      ...EMPLOYEE, ...base, roleId: roleId('employee'), phoneNumber: `${PHONE + 1}`,
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // Restore what the setup found: the switch, and the module on for the shard.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    await setRoleRights(request, token, switchWasOn);
  });

  test('off is today\'s page; on shows the preview first, then "Leder (fra rollen)"; off takes it away', async ({ page, request }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await leaveCurrentDocument(page);
    const opened = waitForFunctions(page, 'opening Opsætning');
    await page.goto(`${BASE_URL}${SETUP_PATH}`, { timeout: API_TIMEOUT });
    const off = await opened;
    expect(off.roleRightsEnabled, 'the switch starts off').toBe(false);
    await narrow(page);

    // Off: the toggle is off and no row says "Leder (fra rollen)".
    await expect(toggle(page)).toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceRoleRightsToggle')).toContainText('Rolle-rettigheder', { timeout: UI_TIMEOUT });
    await expect(sub(page, siteL)).toHaveText(/Afsnitsleder$/, { timeout: UI_TIMEOUT });
    await expect(page.locator('.worker-function-role-leader')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r17a-setup-off');

    // Turning on reads the preview first and writes nothing until "Slå til".
    const preview = waitForApiResponse(page, 'GET role-rights/preview', (r: Response) => isApi(r, 'GET', PREVIEW_API),
      SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(preview);
    await toggle(page).click({ timeout: UI_TIMEOUT });
    const previewModel = (await okBody(await preview, 'the preview')).model;
    // R17b: M (Medarbejder) is no leader; it gains only its role standard's Adhoc.
    expect(previewModel.workers.find((w: any) => w.siteId === siteM)?.gains, 'M gains Adhoc only').toEqual(['adhoc']);
    await expect(page.locator('#complianceRoleRightsDialogTitle')).toHaveText('Slå rolle-rettigheder til?',
      { timeout: UI_TIMEOUT });
    const rowL = page.locator(`#complianceRoleRightsPreview-${siteL}`);
    await expect(rowL.locator('.role-rights-preview-name')).toHaveText(`${LEADER.firstName} ${LEADER.lastName}`,
      { timeout: UI_TIMEOUT });
    // R17b: L also gains its role standard's Adhoc and Kemi.
    await expect(rowL.locator('.role-rights-preview-gain')).toHaveText(
      ['+ bliver leder i appen', '+ får Adhoc (rollens standard)', '+ får Kemi (rollens standard)'], { timeout: UI_TIMEOUT });
    await expect(rowL.locator('.role-rights-preview-properties')).toHaveText(PROPERTY, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceRoleRightsPreview-${siteM} .role-rights-preview-gain`))
      .toHaveText(['+ får Adhoc (rollens standard)'], { timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceRoleRightsConfirm'));
    await rowL.scrollIntoViewIfNeeded({ timeout: UI_TIMEOUT });
    await settleTransitions(page);
    await captureNewPage(page, 'r17a-preview');

    // "Slå til" writes the switch and the page reads again.
    const put = waitForApiResponse(page, 'PUT role-rights (on)', (r: Response) => isApi(r, 'PUT', ROLE_RIGHTS_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(put);
    const reloaded = waitForFunctions(page, 'after Slå til');
    await page.locator('#complianceRoleRightsConfirm').click({ timeout: UI_TIMEOUT });
    await okBody(await put, 'the switch-on');
    const on = await reloaded;
    expect(on.roleRightsEnabled).toBe(true);
    expect(on.rows.find((r: any) => r.siteId === siteL).roleLeader, 'L is a leader from the role').toBe(true);
    expect(on.rows.find((r: any) => r.siteId === siteM).roleLeader).toBe(false);
    await expect(page.locator('#complianceRoleRightsDialogTitle')).toBeHidden({ timeout: UI_TIMEOUT });
    await expect(toggle(page)).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await expect(sub(page, siteL)).toHaveText(/Afsnitsleder · Leder \(fra rollen\)$/, { timeout: UI_TIMEOUT });
    await expect(sub(page, siteM)).toHaveText(/Medarbejder$/, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r17a-setup-on');

    // The old Medarbejdere page still reads back only the stored tick (none).
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const old = await callOk(request, 'POST', OLD_INDEX_API, token, 'listing the old Medarbejdere page', {
      data: { showResigned: false, propertyIds: [], tagIds: [] }, timeout: SLOW_API_TIMEOUT,
    });
    expect(old.model.find((w: any) => w.siteId === siteL)?.isLeader, 'no Leder tick on the old page').toBe(false);

    // Turning off asks first, then takes the label away.
    await toggle(page).click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceRoleRightsDialogTitle')).toHaveText('Slå rolle-rettigheder fra?',
      { timeout: UI_TIMEOUT });
    const putOff = waitForApiResponse(page, 'PUT role-rights (off)', (r: Response) => isApi(r, 'PUT', ROLE_RIGHTS_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(putOff);
    const reloadedOff = waitForFunctions(page, 'after Slå fra');
    await page.locator('#complianceRoleRightsConfirm').click({ timeout: UI_TIMEOUT });
    await okBody(await putOff, 'the switch-off');
    expect((await reloadedOff).roleRightsEnabled).toBe(false);
    await expect(page.locator('#complianceRoleRightsDialogTitle')).toBeHidden({ timeout: UI_TIMEOUT });
    await expect(toggle(page)).toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(page.locator('.worker-function-role-leader')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
