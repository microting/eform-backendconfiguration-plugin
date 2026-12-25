import { APIRequestContext, Locator, Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import {
  ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, call, callOk, createUserInNewGroup, loginAs,
} from '../archive-api-helpers';
import { BackendConfigurationPropertiesPage, PropertyCreateUpdate } from '../BackendConfigurationProperties.page';
import {
  API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, isApi, okBody, setComplianceModule, waitForSidebar } from './compliance-module.helpers';
import {
  PROPERTIES_DICTIONARY_API, expectRefusedByRouter, openPlanning, propertyIdByName, propertyLocationsApi,
} from './compliance-control-sets.helpers';

/**
 * The customer's area types, switched ON (shard zn): "Områder" › "Typer (hele kunden)" adds a stable type with Halebid
 * among its defaults, "Steder på ejendommen" makes two areas from it with the suggested names "Farestald" and
 * "Farestald 2", closing the type keeps it on those areas as "Farestald (afsluttet)" and takes it out of "+ Nyt sted",
 * and a non-admin cannot reach the area-types routes or the page.
 *
 * Setup turns the switch on as the first user (as compliance-shared-areas.spec.ts), seeds a property and switches
 * Halebid on for it, so a Farestald area keeps both its defaults. The tests build on each other (the type, then its
 * areas, then the close), so they run serially. Teardown deletes the two areas and the type (a type is customer-wide:
 * left behind it would show in every later "Områder"), the non-admin and its group, and the property, and turns the
 * switch off with a fresh token so the specs after this one in the shard see the module off. The type's name is the
 * one the test names use, so the setup asserts that no live type has it; the property carries a random suffix.
 *
 * compliance-shared-area-types-off.spec.ts sorts just before this file and never sets the switch; both sort after
 * compliance-sets.spec.ts, so the switched-off specs before it still run on a tenant that never had the module.
 */

// Every wait is bounded on its own (wait-helpers.ts: UI_TIMEOUT 15 s, API_TIMEOUT 30 s, SLOW_API_TIMEOUT 60 s; a cold
// sign-in by a minute), so a hang is named by its own wait. Each budget is that worst single wait plus the typical time
// of the rest of the work, with room for one cold sign-in.
const BUDGET = {
  // The switch (SDK-backed, up to SLOW_API_TIMEOUT), a cold sign-in (a minute), the property and its Halebid switch
  // through the property dialogs (about 30 s) and five calls: 4 min.
  SETUP: 240000,
  // About twelve calls (about a second each) and the switch off (up to SLOW_API_TIMEOUT): 3 min.
  TEARDOWN: 180000,
  // Sign-in (a minute), the "Områder" page and up to two changes with their rereads (about 20 s), three calls: 3 min.
  UI_TEST: 180000,
  // Sign-in (a minute), "Planlægning" and the "Områder" page, two creates with their rereads (about 30 s), three calls:
  // 3 min.
  PLACES_TEST: 180000,
  // A security group with its user (about ten calls), the user's own sign-in (a minute), one refused navigation and
  // five calls: 4 min.
  NON_ADMIN: 240000,
} as const;

const rand = generateRandmString(6);
const property: PropertyCreateUpdate = {
  name: `KS Typer ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
};
const TYPE_NAME = 'Farestald';

// A non-administrator in a group of its own, with access to the plugin (as compliance-shared-areas.spec.ts).
const plainUser = {
  groupName: `zn-at-${rand.toLowerCase()}`,
  email: `zn-at-${rand.toLowerCase()}@example.com`,
  // Generated at run time: secret scanners flag a committed password-shaped literal. "Aa1" meets the password policy.
  password: `Aa1${generateRandmString(12)}`,
  firstName: 'Jane',
  lastName: `Doe ${rand}`,
  coreClaims: ['eforms_read', 'cases_read', 'case_read'],
  pluginClaims: { 'eform-backend-configuration-plugin': ['backend_configuration_plugin_access', 'properties_get'] },
  redirectLink: '/plugins/backend-configuration-pn/files',
};

/** LocationModule and PropertyLocationKind (Microting.EformBackendConfigurationBase). */
const MODULE_COMPLIANCE = 1;
const MODULE_TAIL_BITE = 2;
const KIND_STABLE = 1;
/** The Farestald type's defaults once Halebid is ticked, and so the modules of each area made from it. */
const DEFAULT_MODULES = [MODULE_COMPLIANCE, MODULE_TAIL_BITE];

const AREA_TYPES_API = `${MODULE_API}/area-types`;
const AREAS_URL = '/plugins/backend-configuration-pn/compliance-module/areas';

/** The Danish UI texts the spec reads (i18n/da.ts). */
const TEXT = {
  areas: 'Områder',
  stable: 'Stald',
  closedType: `${TYPE_NAME} (afsluttet)`,
  stableDefaults: 'Standard for nye: Compliance, Halebid',
};

/** The eBoard colours a stable type may carry (AreaTypeRules.Palette). */
const PALETTE = ['#d04d4d', '#5ba8ff', '#fd9b6b', '#9588fd', '#fff286', '#e6cfff', '#ff88cf', '#bfd8ff'];

let propertyId = 0;
/** Set by the tests in order: the type, then the two areas made from it. */
let typeId = 0;
let firstAreaId = 0;
let secondAreaId = 0;

function areaTypeApi(id: number): string {
  return `${AREA_TYPES_API}/${id}`;
}

/** The customer's area types (live and closed) as the API lists them. */
async function listTypes(request: APIRequestContext, token: string): Promise<any[]> {
  return (await callOk(request, 'GET', AREA_TYPES_API, token, 'listing the area types')).model ?? [];
}

/** The property's areas, flat, as the area tree route lists them. */
async function listAreas(request: APIRequestContext, token: string): Promise<any[]> {
  const flat = (areas: any[]): any[] => areas.flatMap(a => [a, ...flat(a.children ?? [])]);
  return flat((await callOk(request, 'GET', propertyLocationsApi(propertyId), token,
    `reading the places of ${property.name}`)).model ?? []);
}

/** Arms a wait for the next GET of `pathname`, before the action that makes it. */
function waitForGet(page: Page, what: string, pathname: string): Promise<Response> {
  const response = waitForApiResponse(page, what, r => isApi(r, 'GET', pathname), API_TIMEOUT);
  ignoreUnhandledRejections(response);
  return response;
}

function waitForTypes(page: Page, what: string): Promise<Response> {
  return waitForGet(page, `GET compliance-module/area-types ${what}`, AREA_TYPES_API);
}

/** Opens "Områder" by URL on "Typer (hele kunden)" and waits for the property list and the panel's type list. */
async function openTypesTab(page: Page): Promise<Locator> {
  await leaveCurrentDocument(page);
  const properties = waitForGet(page, 'GET properties/dictionary on Områder', PROPERTIES_DICTIONARY_API);
  const types = waitForTypes(page, 'on "Typer"');
  await page.goto(`${BASE_URL}${AREAS_URL}?propertyId=${propertyId}&tab=types`, { timeout: API_TIMEOUT });
  await okBody(await properties, 'the properties');
  await okBody(await types, 'the area types');
  await expect(page.locator('#complianceAreasTitle')).toHaveText(TEXT.areas, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceAreasTabTypes')).toHaveAttribute('aria-selected', 'true',
    { timeout: UI_TIMEOUT });
  return page.locator('#complianceAreaTypesPanel');
}

/**
 * Runs `act`, which opens "Steder på ejendommen", and returns the area tree once it and the types it offers are read.
 */
async function readPlaces(page: Page, what: string, act: () => Promise<void>): Promise<Locator> {
  const tree = waitForGet(page, `GET the places of ${property.name} ${what}`, propertyLocationsApi(propertyId));
  const types = waitForTypes(page, what);
  await act();
  await okBody(await tree, `the places ${what}`);
  await okBody(await types, `the area types ${what}`);
  return page.locator('app-compliance-locations-tree');
}

/** Opens "Planlægning" on the property and clicks "Områder", which opens the page on "Steder på ejendommen". */
async function openPlacesFromPlanning(page: Page): Promise<Locator> {
  await openPlanning(page, propertyId, property.name);
  return readPlaces(page, 'on "Steder"', async () => {
    await page.locator('#compliancePlanningLocationsBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreasTitle')).toHaveText(TEXT.areas, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreasTabPlaces')).toHaveAttribute('aria-selected', 'true',
      { timeout: UI_TIMEOUT });
  });
}

/**
 * A change on the "Typer" panel: the panel reads the list again after every answer. `onAnswer` gets the change's
 * answer before the reread is awaited, so an id is kept for the teardown even when the reread fails.
 */
async function panelChange(page: Page, what: string, predicate: (r: Response) => boolean, act: () => Promise<void>,
  onAnswer: (body: any) => void = () => undefined): Promise<void> {
  const change = waitForApiResponse(page, what, predicate, API_TIMEOUT);
  const reread = waitForTypes(page, `after ${what}`);
  ignoreUnhandledRejections(change);
  await act();
  onAnswer(await okBody(await change, what));
  await okBody(await reread, `the area types after ${what}`);
}

/**
 * "+ Nyt sted" at the top with the type Farestald: checks the suggested name, the fixed kind and the ticked defaults,
 * saves, and returns the new area's id once the tree is read again.
 */
async function addFromType(page: Page, areas: Locator, expectedName: string,
  expectedDesignation: string): Promise<number> {
  await areas.locator('#complianceLocationNewBtn').click({ timeout: UI_TIMEOUT });
  const form = areas.locator('#complianceLocationNewBar');
  await expect(form).toBeVisible({ timeout: UI_TIMEOUT });
  await form.locator('#complianceLocationNewType').selectOption({ label: TYPE_NAME }, { timeout: UI_TIMEOUT });
  await expect(form.locator('#complianceLocationName'), `the name suggested from ${TYPE_NAME}`)
    .toHaveValue(expectedName, { timeout: UI_TIMEOUT });
  // The "Betegnelse" helper (R2): empty for the first area of the type, so it is never "… 1".
  await expect(form.locator('#complianceLocationDesignation'), 'the suggested Betegnelse')
    .toHaveValue(expectedDesignation, { timeout: UI_TIMEOUT });
  const kind = form.locator('#complianceLocationKind');
  await expect(kind, 'the type fixes the kind').toBeDisabled({ timeout: UI_TIMEOUT });
  await expect(kind.locator('option:checked'), 'a Farestald is a stable').toHaveText(TEXT.stable,
    { timeout: UI_TIMEOUT });
  for (const module of DEFAULT_MODULES) {
    await expect(form.locator(`#complianceLocationNewModule-${module}`), `default module ${module} is ticked`)
      .toBeChecked({ timeout: UI_TIMEOUT });
  }

  const create = waitForApiResponse(page, `POST the area ${expectedName}`,
    r => isApi(r, 'POST', propertyLocationsApi(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(create);
  const reread = waitForGet(page, `GET the places of ${property.name} after adding ${expectedName}`,
    propertyLocationsApi(propertyId));
  await form.locator('#complianceLocationSaveBtn').click({ timeout: UI_TIMEOUT });
  const body = await okBody(await create, `adding ${expectedName}`);
  // Halebid is on for the property, so no default is left out and the answer names none.
  expect(body.message ?? '', 'every default of the type was kept').toBe('');
  await okBody(await reread, `the places after adding ${expectedName}`);
  const id: number = body.model;
  expect(id, `${expectedName} has an id`).toBeGreaterThan(0);
  await expect(form, 'the form closes after the save').toHaveCount(0, { timeout: UI_TIMEOUT });
  return id;
}

/** The selected option of an area's Type select. */
function typeOf(areas: Locator, areaId: number): Locator {
  return areas.locator(`#complianceLocationType-${areaId} option:checked`);
}

test.describe('Area types, switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      // The type's name is fixed by the test names: fail here, not in a later test, if a live one already holds it.
      expect((await listTypes(page.request, token)).map(t => t.name), `no area type is called ${TYPE_NAME} yet`)
        .not.toContain(TYPE_NAME);

      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      const properties = new BackendConfigurationPropertiesPage(page);
      await properties.goToProperties();
      await properties.createProperty(property);
      // Halebid on the property: a Farestald area then keeps Halebid, its second default, at the top of the tree.
      await properties.getRowObjectByName(property.name).setTailBite(true);
      propertyId = await propertyIdByName(page.request, token, property.name);
      expect(await listAreas(page.request, token), 'the new property has no areas yet').toEqual([]);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // A fresh token: the setup's has long expired.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    /** Test data only: each step is logged, never thrown, so one refusal does not skip the steps after it. */
    const step = async (what: string, work: () => Promise<unknown>) => {
      try {
        await work();
      } catch (err: any) {
        console.log(`zn area types cleanup, ${what} (non-fatal): ${err?.message ?? err}`);
      }
    };
    // The areas first: a type is deleted only while no live area has it. Both need the module on.
    for (const id of [secondAreaId, firstAreaId]) {
      if (id > 0) {
        await step(`deleting the area ${id}`, () => callOk(request, 'DELETE',
          `${MODULE_API}/locations/${id}?closeControls=false`, token, `deleting the area ${id}`));
      }
    }
    if (typeId > 0) {
      await step(`deleting the area type ${TYPE_NAME}`,
        () => callOk(request, 'DELETE', areaTypeApi(typeId), token, `deleting the area type ${TYPE_NAME}`));
    }
    // Asserted, not logged: a tenant that cannot turn the module off is a defect.
    await setComplianceModule(request, token, false);
    await step(`deleting ${plainUser.email}`, async () => {
      const users = await callOk(request, 'POST', '/api/admin/get-users', token, 'listing users', {
        data: { sort: 'Id', isSortDsc: true, pageIndex: 0, pageSize: 10000, offset: 0 },
      });
      const user = (users.model?.entities ?? []).find((u: any) => u.email === plainUser.email);
      if (user) {
        await callOk(request, 'GET', `/api/admin/delete-user/${user.id}`, token, `deleting ${plainUser.email}`);
      }
    });
    await step(`deleting ${plainUser.groupName}`, async () => {
      const groups = await callOk(request, 'POST', '/api/security/groups/index', token, 'listing security groups', {
        data: { sort: 'Id', nameFilter: plainUser.groupName, pageIndex: 0, pageSize: 100, isSortDsc: false, offset: 0 },
      });
      const group = (groups.model?.entities ?? []).find((g: any) => g.groupName === plainUser.groupName);
      if (group) {
        await callOk(request, 'DELETE', `/api/security/groups/${group.id}`, token, `deleting ${plainUser.groupName}`);
      }
    });
    if (propertyId > 0) {
      await step(`deleting ${property.name}`, () => callOk(request, 'DELETE',
        `/api/backend-configuration-pn/properties?propertyId=${propertyId}`, token, `deleting ${property.name}`));
    }
  });

  test.describe('as the admin', () => {
    test.beforeEach(async ({ page }) => {
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
    });

    test('"Typer": adding "Farestald" under Stald with Halebid ticked lists it with 0 Ejendomme', async ({ page }) => {
      test.setTimeout(BUDGET.UI_TEST);
      const panel = await openTypesTab(page);
      const stables = panel.locator(`#complianceAreaTypes-${KIND_STABLE}`);
      await expect(stables.locator('h3'), 'the first section is Stald').toHaveText(TEXT.stable,
        { timeout: UI_TIMEOUT });

      await expect(stables.locator(`#complianceAreaTypesNewDefaults-${KIND_STABLE}`), 'Stald\'s "Standard for nye"')
        .toHaveText(TEXT.stableDefaults, { timeout: UI_TIMEOUT });
      // The colour a new stable gets: the first palette colour no type (live or closed) has, else the first.
      const before = await listTypes(page.request, await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD));
      const expectedColor = PALETTE.find(c => !before.some(t => t.color === c)) ?? PALETTE[0];

      await stables.locator(`#complianceAreaTypeNewName-${KIND_STABLE}`).fill(TYPE_NAME, { timeout: UI_TIMEOUT });
      await panelChange(page, `POST area-types ${TYPE_NAME}`, r => isApi(r, 'POST', AREA_TYPES_API),
        () => stables.locator(`#complianceAreaTypeAdd-${KIND_STABLE}`).click({ timeout: UI_TIMEOUT }),
        body => typeId = body.model);
      expect(typeId, `${TYPE_NAME} has an id`).toBeGreaterThan(0);

      const row = stables.locator(`tbody tr[data-area-type-id="${typeId}"]`);
      await expect(row.locator(`#complianceAreaTypeName-${typeId}`), 'listed under Stald').toHaveValue(TYPE_NAME,
        { timeout: UI_TIMEOUT });
      // R2: a new stable starts with Stald's "Standard for nye", Compliance and Halebid (until R2 it started in
      // Compliance only and Halebid was ticked on its row).
      const tailBite = row.locator(`#complianceAreaTypeModule-${typeId}-${MODULE_TAIL_BITE}`);
      await expect(tailBite, 'Halebid is ticked from the start').toBeChecked({ timeout: UI_TIMEOUT });
      await expect(row.locator(`#complianceAreaTypeModule-${typeId}-${MODULE_COMPLIANCE}`), 'Compliance stays ticked')
        .toBeChecked({ timeout: UI_TIMEOUT });
      await expect(row.locator('.area-type-count'), 'no property uses it yet').toHaveText('0', { timeout: UI_TIMEOUT });

      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      const saved = (await listTypes(page.request, token)).find(t => t.id === typeId);
      expect(saved, 'the server keeps the type').toMatchObject({
        name: TYPE_NAME, kind: KIND_STABLE, modules: DEFAULT_MODULES, closedAt: null,
        propertyCount: 0, color: expectedColor,
      });

      // "n navne · Bruges på n ejendomme", read again after the create, as the server counts it.
      const usage = (await callOk(page.request, 'GET', `${AREA_TYPES_API}/usage`, token, 'reading the usage line')).model;
      await expect(panel.locator('#complianceAreaTypesUsageTypes'), 'the open types').toHaveText(
        `${usage.typeCount} navne`, { timeout: UI_TIMEOUT });
      await expect(panel.locator('#complianceAreaTypesUsageProperties'), 'the properties using them').toHaveText(
        `Bruges på ${usage.propertyCount} ejendomme`, { timeout: UI_TIMEOUT });
    });

    test('"Steder": choosing Farestald suggests "Farestald", then "Farestald 2", and the rows show the type',
      async ({ page }) => {
        expect(typeId, 'the first test made the type').toBeGreaterThan(0);
        test.setTimeout(BUDGET.PLACES_TEST);
        const areas = await openPlacesFromPlanning(page);

        firstAreaId = await addFromType(page, areas, TYPE_NAME, '');
        const rowOf = (id: number) => areas.locator(`#complianceLocationsTable tbody tr[data-location-id="${id}"]`);
        await expect(rowOf(firstAreaId).locator('.location-name')).toHaveText(TYPE_NAME, { timeout: UI_TIMEOUT });
        // The next suggestion needs the first area in the rows: the name is then taken, so it is numbered.
        secondAreaId = await addFromType(page, areas, `${TYPE_NAME} 2`, '2');
        await expect(rowOf(secondAreaId).locator('.location-name')).toHaveText(`${TYPE_NAME} 2`,
          { timeout: UI_TIMEOUT });

        for (const id of [firstAreaId, secondAreaId]) {
          await expect(areas.locator(`#complianceLocationType-${id}`), `area ${id} has the type`)
            .toHaveValue(String(typeId), { timeout: UI_TIMEOUT });
          await expect(typeOf(areas, id), `area ${id} shows ${TYPE_NAME}`).toHaveText(TYPE_NAME,
            { timeout: UI_TIMEOUT });
          for (const module of DEFAULT_MODULES) {
            await expect(areas.locator(`#complianceLocationModule-${id}-${module}`),
              `area ${id} is used in module ${module}`).toBeChecked({ timeout: UI_TIMEOUT });
          }
        }

        const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
        const stored = (await listAreas(page.request, token)).map(a => ({
          id: a.id, name: a.name, kind: a.kind, areaTypeId: a.areaTypeId, modules: a.modules,
        }));
        expect(stored, 'the server keeps both areas with the type and its defaults').toEqual([
          { id: firstAreaId, name: TYPE_NAME, kind: KIND_STABLE, areaTypeId: typeId, modules: DEFAULT_MODULES },
          { id: secondAreaId, name: `${TYPE_NAME} 2`, kind: KIND_STABLE, areaTypeId: typeId, modules: DEFAULT_MODULES },
        ]);
        expect((await listTypes(page.request, token)).find(t => t.id === typeId)?.propertyCount,
          'one property now uses the type').toBe(1);
      });

    test('closing Farestald shows "Farestald (afsluttet)" on its areas and removes it from the add form',
      async ({ page }) => {
        expect(firstAreaId, 'the test before made the areas').toBeGreaterThan(0);
        test.setTimeout(BUDGET.UI_TEST);
        const panel = await openTypesTab(page);
        const row = panel.locator(`#complianceAreaTypes-${KIND_STABLE} tbody tr[data-area-type-id="${typeId}"]`);
        await expect(row.locator('.area-type-count'), 'one property uses it').toHaveText('1', { timeout: UI_TIMEOUT });
        await panelChange(page, `PUT area-types/${typeId}/close`, r => isApi(r, 'PUT', `${areaTypeApi(typeId)}/close`),
          () => row.locator(`#complianceAreaTypeClose-${typeId}`).click({ timeout: UI_TIMEOUT }));
        await expect(row, 'a closed type leaves the live list').toHaveCount(0, { timeout: UI_TIMEOUT });

        // "Steder": the tree and its types are read again when the tab opens.
        const areas = await readPlaces(page, 'on "Steder" after the close',
          () => page.locator('#complianceAreasTabPlaces').click({ timeout: UI_TIMEOUT }));
        for (const id of [firstAreaId, secondAreaId]) {
          await expect(areas.locator(`#complianceLocationType-${id}`), `area ${id} keeps the type`)
            .toHaveValue(String(typeId), { timeout: UI_TIMEOUT });
          await expect(typeOf(areas, id), `area ${id} shows the type as closed`).toHaveText(TEXT.closedType,
            { timeout: UI_TIMEOUT });
        }

        // The types are read (the rows above show the closed one), so its absence from the add form is real.
        await areas.locator('#complianceLocationNewBtn').click({ timeout: UI_TIMEOUT });
        const newType = areas.locator('#complianceLocationNewType');
        await expect(newType, 'the add form offers types').toBeVisible({ timeout: UI_TIMEOUT });
        await expect(newType.locator('option', { hasText: TYPE_NAME }), `${TYPE_NAME} is not offered`)
          .toHaveCount(0, { timeout: UI_TIMEOUT });
        await areas.locator('#complianceLocationCancelBtn').click({ timeout: UI_TIMEOUT });

        const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
        const closed = (await listTypes(page.request, token)).find(t => t.id === typeId);
        expect(closed?.closedAt, 'the server has the type closed').toBeTruthy();
        expect(closed?.propertyCount, 'its areas keep it').toBe(1);
      });
  });

  test('a non-admin cannot reach the area-types route', async ({ page, browser }) => {
    test.setTimeout(BUDGET.NON_ADMIN);
    expect(typeId, 'the first test made the type').toBeGreaterThan(0);
    expect(firstAreaId, 'the second test made an area of the type').toBeGreaterThan(0);
    const adminToken = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await createUserInNewGroup(page.request, adminToken, plainUser);
    const userToken = await apiToken(page.request, plainUser.email, plainUser.password);
    await call(page.request, 'GET', AREA_TYPES_API, userToken, 'GET area-types as a non-admin', { status: 403 });
    // Bodies that would change something if an admin sent them, so only the role refuses them.
    await call(page.request, 'POST', AREA_TYPES_API, userToken, 'POST area-types as a non-admin',
      { data: { name: `KS Type ${rand}`, kind: KIND_STABLE, color: null, modules: [MODULE_COMPLIANCE] }, status: 403 });
    await call(page.request, 'PUT', `${MODULE_API}/shared-locations/${firstAreaId}/type`, userToken,
      `PUT shared-locations/${firstAreaId}/type as a non-admin`, { data: { areaTypeId: null }, status: 403 });

    // And in the app, as compliance-sets.spec.ts does for "Program": the router refuses the page.
    const context = await browser.newContext();
    try {
      const userPage = await context.newPage();
      await loginAs(userPage, plainUser.email, plainUser.password);
      await waitForSidebar(userPage);
      await expectRefusedByRouter(userPage, `${AREAS_URL}?tab=types`);
      await expect(userPage.locator('#complianceAreasTitle'), 'nothing of "Områder" renders').toHaveCount(0,
        { timeout: UI_TIMEOUT });
      // Still signed in, on a rendered page.
      await waitForSidebar(userPage);
    } finally {
      await context.close();
    }

    // Nothing changed: no type was added and the area keeps its type.
    expect((await listTypes(page.request, adminToken)).map(t => t.name), 'no type was added')
      .not.toContain(`KS Type ${rand}`);
    expect((await listAreas(page.request, adminToken)).find(a => a.id === firstAreaId)?.areaTypeId,
      'the area keeps its type').toBe(typeId);
  });
});
