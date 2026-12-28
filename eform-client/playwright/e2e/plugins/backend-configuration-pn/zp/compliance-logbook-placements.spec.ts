import { APIRequestContext, test, expect, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { dialogReady } from '../dialog-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { openProgram, propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { MODULE_API, PLUGIN, STATUS_API, TEMPLATES_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';

/**
 * Roadmap L3 (phase 10c, shard zp): a logbook is placed on properties in Program. With the logbook switch on, Program
 * shows "Logbøger" below "Sæt"; a logbook opens its placements dialog. The spec places a new Logbog on two properties,
 * then on every property with "Læg på alle ejendomme", then removes it from one. Screenshots: logbog-program-rail and
 * logbog-placering-dialog, written with captureNewPage into the folder the PR workflow uploads.
 *
 * The switch row (BackendConfigurationSettings:ComplianceLogbooksEnabled) is seeded by SQL before and removed after,
 * so the later specs of the shard see today's pages. The names are unique to this spec, and so are the properties' CHR
 * and CVR: a property is refused when another has the same pair (R7), so createPropertyViaApi
 * (compliance-medarbejdere.helpers, fixed numbers) would make the second property fail and leave one that blocks later
 * specs.
 */

// Sign-in (up to a minute and a half on a cold app) plus Program and three dialog saves (60 s each): 6 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 360000;
// Token, the switch, a template and two SDK-backed properties (60 s each): 5 minutes.
const SETUP_TIMEOUT = 300000;

const BC_DB = customerDatabase('eform-backend-configuration-plugin');
const SETTING = 'BackendConfigurationSettings:ComplianceLogbooksEnabled';
const LOGBOOKS_API = `${MODULE_API}/logbooks`;
/** ControlTemplateType.Logbook (compliance-templates.models.ts). */
const LOGBOOK = 2;

const rand = generateRandmString(6);
const logbookName = `L3 Skadedyr ${rand}`;
const firstName = `L3 Nordgården ${rand}`;
const secondName = `L3 Sydgården ${rand}`;

let logbookId = 0;
let firstId = 0;
let secondId = 0;

async function setLogbooks(on: boolean): Promise<void> {
  await runMariadbSql(
    `DELETE FROM PluginConfigurationValues WHERE Name='${SETTING}';` + (on
      ? ` INSERT INTO PluginConfigurationValues (Name, Value, CreatedAt, UpdatedAt, Version, WorkflowState, CreatedByUserId, UpdatedByUserId)
         VALUES ('${SETTING}', 'true', UTC_TIMESTAMP(), UTC_TIMESTAMP(), 1, 'created', 1, 1);`
      : ''),
    `set ${SETTING} ${on ? 'on' : 'off'}`,
    BC_DB,
  );
}

function digits(n: number): string {
  return Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
}

/** A property through the old create endpoint with its own CHR/CVR pair; returns its id. As in
 * compliance-ejendomme-matrix-apply.spec.ts: change both together. */
async function createProperty(request: APIRequestContext, token: string, name: string): Promise<number> {
  await callOk(request, 'POST', `/api/${PLUGIN}/properties`, token, `creating property ${name}`, {
    data: {
      address: `Logbogvej ${rand}`, chr: digits(5), cvr: digits(8), isFarm: true,
      languagesIds: await sdkLanguageIds(request, token), mainMailAddress: 'logbog-l3@example.com', name,
      tailBiteEnabled: false, workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, name);
}

const placementsApi = (): string => `${LOGBOOKS_API}/${logbookId}/placements`;

/** Program, once it has read the sets and the Logbøger rail its logbooks; the rail lists the new Logbog. */
async function openProgramWithLogbooks(page: Page): Promise<void> {
  const logbooks = waitForApiResponse(page, 'GET compliance-module/logbooks on Program',
    r => isApi(r, 'GET', LOGBOOKS_API), API_TIMEOUT);
  ignoreUnhandledRejections(logbooks);
  await openProgram(page);
  const list = (await okBody(await logbooks, 'the logbook list')).model ?? [];
  expect(list.map((x: any) => x.templateId), 'the rail lists the new Logbog').toContain(logbookId);
  await expect(page.locator('#complianceProgramLogbooks #complianceLogbookRail')).toBeVisible({ timeout: UI_TIMEOUT });
}

/** Opens the logbook's placements dialog and waits for its property list. */
async function openPlacements(page: Page): Promise<any[]> {
  const placements = waitForApiResponse(page, `GET compliance-module/logbooks/${logbookId}/placements`,
    r => isApi(r, 'GET', placementsApi()), API_TIMEOUT);
  ignoreUnhandledRejections(placements);
  await page.locator(`#complianceLogbook-${logbookId}`).click({ timeout: UI_TIMEOUT });
  const list = (await okBody(await placements, 'the placements')).model ?? [];
  await dialogReady(page, page.locator('#complianceLogbookPlacementsSave'));
  await expect(page.locator('#complianceLogbookPlacementsTitle')).toHaveText(`Læg "${logbookName}" på ejendomme`,
    { timeout: UI_TIMEOUT });
  return list;
}

function placementBox(page: Page, propertyId: number) {
  return page.locator('#complianceLogbookPlacements').locator(`#complianceLogbookPlacement-${propertyId}-input`);
}

/** Gem: one PUT with the ticked properties; returns its body's property ids. The dialog closes and the rail reloads. */
async function save(page: Page, what: string): Promise<number[]> {
  const put = waitForApiResponse(page, `PUT compliance-module/logbooks/${logbookId}/placements (${what})`,
    r => isApi(r, 'PUT', placementsApi()), SLOW_API_TIMEOUT);
  const reload = waitForApiResponse(page, `GET compliance-module/logbooks after ${what}`,
    r => isApi(r, 'GET', LOGBOOKS_API), API_TIMEOUT);
  ignoreUnhandledRejections(put, reload);
  await page.locator('#complianceLogbookPlacementsSave').click({ timeout: UI_TIMEOUT });
  const response = await put;
  await okBody(response, what);
  await okBody(await reload, `the logbook list after ${what}`);
  await expect(page.locator('#complianceLogbookPlacementsTitle')).toHaveCount(0, { timeout: UI_TIMEOUT });
  return (response.request().postDataJSON()?.propertyIds ?? []) as number[];
}

test.describe.serial('Logbog: placements in Program (L3)', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    await setLogbooks(true);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the status with logbooks on');
    expect(status.model?.logbooksEnabled, 'the logbook switch reads back on').toBe(true);

    logbookId = (await callOk(request, 'POST', TEMPLATES_API, token, `creating ${logbookName}`, {
      data: { name: logbookName, type: LOGBOOK, folderId: null },
      timeout: SLOW_API_TIMEOUT,
    })).model;
    firstId = await createProperty(request, token, firstName);
    secondId = await createProperty(request, token, secondName);
  });

  test.afterAll(async ({ request }) => {
    // Two SDK-backed property deletes (60 s each) and three short calls: 5 minutes.
    test.setTimeout(SETUP_TIMEOUT);
    try {
      const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
      try {
        if (logbookId > 0) {
          // Placed, the Logbog cannot be deleted (409 TemplateInUse): unplace it first, while the switch is still on.
          await callOk(request, 'PUT', placementsApi(), token, 'removing every placement', { data: { propertyIds: [] } });
          await callOk(request, 'DELETE', `${TEMPLATES_API}/${logbookId}`, token, `deleting ${logbookName}`);
        }
      } finally {
        // The properties go even when the Logbog's cleanup failed (that failure is still reported).
        for (const [id, name] of [[firstId, firstName], [secondId, secondName]] as const) {
          if (id > 0) {
            await callOk(request, 'DELETE', `/api/${PLUGIN}/properties?propertyId=${id}`, token, `deleting ${name}`,
              { timeout: SLOW_API_TIMEOUT });
          }
        }
      }
    } finally {
      await setLogbooks(false);
    }
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('place on two properties, then on all, then remove one', async ({ page }) => {
    await openProgramWithLogbooks(page);
    await expect(page.locator(`#complianceLogbookProperties-${logbookId}`)).toHaveText('på 0 ejendomme',
      { timeout: UI_TIMEOUT });

    // Two properties.
    const properties = await openPlacements(page);
    const ids = properties.map((p: any) => p.propertyId as number);
    expect(ids, 'the dialog lists both new properties').toEqual(expect.arrayContaining([firstId, secondId]));
    expect(properties.filter((p: any) => p.placed), 'a new Logbog is placed nowhere').toHaveLength(0);
    await placementBox(page, firstId).check({ timeout: UI_TIMEOUT });
    await placementBox(page, secondId).check({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-placering-dialog');
    expect((await save(page, 'two properties')).sort(), 'Gem sends the two ticked properties')
      .toEqual([firstId, secondId].sort());
    await expect(page.locator(`#complianceLogbookProperties-${logbookId}`)).toHaveText('på 2 ejendomme',
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-program-rail');

    // Læg på alle ejendomme.
    await openPlacements(page);
    await expect(placementBox(page, firstId)).toBeChecked({ timeout: UI_TIMEOUT });
    await page.locator('#complianceLogbookPlaceAll').click({ timeout: UI_TIMEOUT });
    for (const id of ids) {
      await expect(placementBox(page, id), `property ${id} is ticked`).toBeChecked({ timeout: UI_TIMEOUT });
    }
    expect((await save(page, 'all properties')).sort(), 'Gem sends every property').toEqual([...ids].sort());
    await expect(page.locator(`#complianceLogbookProperties-${logbookId}`))
      .toHaveText(ids.length === 1 ? 'på 1 ejendom' : `på ${ids.length} ejendomme`, { timeout: UI_TIMEOUT });

    // Remove one.
    await openPlacements(page);
    await placementBox(page, secondId).uncheck({ timeout: UI_TIMEOUT });
    const kept = await save(page, 'removing one property');
    expect(kept, 'the unticked property is not sent').not.toContain(secondId);
    expect(kept.sort(), 'every other property stays').toEqual(ids.filter(id => id !== secondId).sort());

    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const stored = (await callOk(page.request, 'GET', placementsApi(), token, 'reading the placements back')).model;
    const placed = stored.filter((p: any) => p.placed).map((p: any) => p.propertyId);
    expect(placed, 'the server holds the first property').toContain(firstId);
    expect(placed, 'the server no longer holds the removed one').not.toContain(secondId);
  });
});
