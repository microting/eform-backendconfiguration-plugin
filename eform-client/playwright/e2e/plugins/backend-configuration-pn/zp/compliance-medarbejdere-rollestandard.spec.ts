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
import { createWorkerViaApi, openWorkersPage, workerRow, workerRoles } from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R17b (shard zp): role standards as a live fallback in Medarbejdere › Opsætning. With the switch off the
 * page is today's (no "· standard"). Turning it on, the preview lists the role standard's gains ("+ får Adhoc (rollens
 * standard)") and what stays as it is (an Ejer without a login keeps Arkiv off); "Slå til" writes the gains, and the
 * cells that follow the standard say "· standard".
 *
 * Setup makes, through the API, a property with its own random CHR and CVR and two workers with a random suffix: E
 * (Medarbejder) and O (Ejer, no e-mail, so Arkiv cannot be given). The switch is restored to what the setup found.
 * It writes r17b-setup-off, r17b-preview and r17b-setup-on into the zp screenshot folder.
 */

// Setup: token, module switch (SDK-backed), property and two workers (SDK-backed, 60 s each), roles: 5 min.
// Teardown: token and the switch: 2 min. The test: a sign-in (up to a minute and a half on a cold app), two matrix
// loads, one preview and one switch-on that writes every role worker's gains through the shared saves: 8 min.
const BUDGET = { SETUP: 300000, TEARDOWN: 120000, TEST: 480000 } as const;
/** The switch-on writes the gains of every worker with a role, worker by worker, through the SDK-backed saves. */
const SWITCH_ON_TIMEOUT = 180000;

const rand = generateRandmString(6);
const PROPERTY = `R17b Standard ${rand}`;
const EMPLOYEE = { firstName: 'Cecilie', lastName: `Standard ${rand} E` };
const OWNER = { firstName: 'Dorte', lastName: `Standard ${rand} O` };

const FUNCTIONS_API = `${MODULE_API}/worker-functions`;
const ROLE_RIGHTS_API = `${MODULE_API}/role-rights`;
const PREVIEW_API = `${ROLE_RIGHTS_API}/preview`;
const SETUP_PATH = `/plugins/${PLUGIN}/compliance-module/workers/setup`;
const PROPERTIES_API = `/api/${PLUGIN}/properties`;

/** This spec's own CHR (5 digits: no CHR lookup) and CVR, random so no other property collides with them. */
const CHR = `${10000 + Math.floor(Math.random() * 90000)}`;
const CVR = `${10000000 + Math.floor(Math.random() * 90000000)}`;
/** This spec's own mobile range (6683xxxx); E and O differ by one. */
const PHONE = 66830000 + Math.floor(Math.random() * 9000);

let siteE = 0;
let siteO = 0;
let switchWasOn = false;

async function setRoleRights(request: APIRequestContext, token: string, enabled: boolean): Promise<void> {
  await callOk(request, 'PUT', ROLE_RIGHTS_API, token, `turning role rights ${enabled ? 'on' : 'off'}`, {
    data: { enabled }, timeout: SWITCH_ON_TIMEOUT,
  });
}

function waitForFunctions(page: Page, what: string, timeout = API_TIMEOUT): Promise<any> {
  const response = waitForApiResponse(page, `GET compliance-module/worker-functions (${what})`,
    (r: Response) => isApi(r, 'GET', FUNCTIONS_API), timeout);
  ignoreUnhandledRejections(response);
  return response.then(async r => (await okBody(r, `the functions (${what})`)).model);
}

function cell(page: Page, siteId: number, fn: string): Locator {
  return page.locator(`#complianceWorkerFunctionsRow-${siteId} .worker-function-cell[data-fn="${fn}"]`);
}

function toggle(page: Page): Locator {
  return page.locator('#complianceRoleRightsToggle button[role="switch"]');
}

async function narrow(page: Page): Promise<void> {
  await page.locator('#complianceWorkerFunctionsSearch').fill(rand, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceWorkerFunctionsMatrix .worker-function-row'), 'the search finds E and O')
    .toHaveCount(2, { timeout: UI_TIMEOUT });
}

test.describe('Medarbejdere › Opsætning (R17b), role standards', () => {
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
        languagesIds: await sdkLanguageIds(request, token), mainMailAddress: 'rolle-r17b@example.com', name: PROPERTY,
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
    siteE = await createWorkerViaApi(request, token, {
      ...EMPLOYEE, ...base, roleId: roleId('employee'), phoneNumber: `${PHONE}`,
    });
    siteO = await createWorkerViaApi(request, token, {
      ...OWNER, ...base, roleId: roleId('owner'), phoneNumber: `${PHONE + 1}`,
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // Restore what the setup found: the switch, and the module on for the shard.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    await setRoleRights(request, token, switchWasOn);
  });

  test('off shows no standard; on previews the gains, writes them, and marks "· standard"', async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await leaveCurrentDocument(page);
    const opened = waitForFunctions(page, 'opening Opsætning');
    await page.goto(`${BASE_URL}${SETUP_PATH}`, { timeout: API_TIMEOUT });
    const off = await opened;
    expect(off.roleRightsEnabled, 'the switch starts off').toBe(false);
    expect(off.rows.find((r: any) => r.siteId === siteE).roleStandard ?? null, 'off: no standard is sent').toBeNull();
    await narrow(page);

    // Off: today's page, nothing ticked and no "· standard".
    await expect(toggle(page)).toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(cell(page, siteE, 'adhoc').locator('input')).not.toBeChecked({ timeout: UI_TIMEOUT });
    await expect(page.locator('.worker-function-standard')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r17b-setup-off');

    // On: the preview lists the gains and what stays as it is.
    const preview = waitForApiResponse(page, 'GET role-rights/preview', (r: Response) => isApi(r, 'GET', PREVIEW_API),
      SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(preview);
    await toggle(page).click({ timeout: UI_TIMEOUT });
    const previewModel = (await okBody(await preview, 'the preview')).model;
    expect(previewModel.workers.find((w: any) => w.siteId === siteE)?.gains).toEqual(['adhoc']);
    expect(previewModel.workers.find((w: any) => w.siteId === siteO)?.gains)
      .toEqual(['appLeader', 'adhoc', 'chemical']);
    const rowE = page.locator(`#complianceRoleRightsPreview-${siteE}`);
    const rowO = page.locator(`#complianceRoleRightsPreview-${siteO}`);
    await expect(rowE.locator('.role-rights-preview-gain')).toHaveText(['+ får Adhoc (rollens standard)'],
      { timeout: UI_TIMEOUT });
    await expect(rowO.locator('.role-rights-preview-gain')).toHaveText(
      ['+ bliver leder i appen', '+ får Adhoc (rollens standard)', '+ får Kemi (rollens standard)'], { timeout: UI_TIMEOUT });
    await expect(rowO.locator('.role-rights-preview-refused')).toContainText('Arkiv forbliver som nu:',
      { timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceRoleRightsConfirm'));
    await rowE.scrollIntoViewIfNeeded({ timeout: UI_TIMEOUT });
    await settleTransitions(page);
    await captureNewPage(page, 'r17b-preview');

    // "Slå til" writes the gains; the cells that follow the standard say "· standard".
    const put = waitForApiResponse(page, 'PUT role-rights (on)', (r: Response) => isApi(r, 'PUT', ROLE_RIGHTS_API),
      SWITCH_ON_TIMEOUT);
    ignoreUnhandledRejections(put);
    const reloaded = waitForFunctions(page, 'after Slå til', SWITCH_ON_TIMEOUT);
    await page.locator('#complianceRoleRightsConfirm').click({ timeout: UI_TIMEOUT });
    const written = (await okBody(await put, 'the switch-on')).model;
    expect(written.applied.filter((x: any) => x.siteId === siteE).map((x: any) => x.fn)).toEqual(['adhoc']);
    expect(written.refused.filter((x: any) => x.siteId === siteO).map((x: any) => x.fn)).toEqual(['archive']);
    const on = await reloaded;
    const rowOn = on.rows.find((r: any) => r.siteId === siteE);
    expect(rowOn.adhoc, 'E got Adhoc').toBe(true);
    expect(rowOn.roleStandard).toEqual(['adhoc']);
    await expect(page.locator('#complianceRoleRightsDialogTitle')).toBeHidden({ timeout: UI_TIMEOUT });
    await expect(toggle(page)).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await expect(cell(page, siteE, 'adhoc').locator('input')).toBeChecked({ timeout: UI_TIMEOUT });
    for (const fn of ['adhoc', 'archive', 'chemical']) {
      await expect(cell(page, siteE, fn).locator('.worker-function-standard'), `E's ${fn} follows the standard`)
        .toHaveText('· standard', { timeout: UI_TIMEOUT });
    }
    // O's Arkiv could not be given: it is an own choice (off), so only the tick shows.
    await expect(cell(page, siteO, 'archive').locator('.worker-function-standard')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(cell(page, siteO, 'chemical').locator('input')).toBeChecked({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r17b-setup-on');
  });

  // René, 30.12.2026 (MED-fnstd): Oversigt writes "· standard" after the count, as Skallen's fnCelle.
  test('with the switch on, Oversigt says "n af 6 · standard" for E and only "n af 6" for O', async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    const rows = await openWorkersPage(page);
    const listed = (siteId: number) => rows.find(r => r.siteId === siteId);
    expect(listed(siteE)?.followsRoleStandard, 'E has the role standard').toBe(true);
    expect(listed(siteO)?.followsRoleStandard, 'O has an own choice (Arkiv)').toBe(false);
    const text = (siteId: number) => workerRow(page, siteId).locator('.complianceWorkerFunctionsText');
    await expect(text(siteE)).toHaveText(`${listed(siteE).functionsOn} af 6 · standard`, { timeout: UI_TIMEOUT });
    await expect(text(siteO)).toHaveText(`${listed(siteO).functionsOn} af 6`, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-fnstd');
  });
});
