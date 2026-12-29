import { APIRequestContext, Locator, Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { propertyIdByName, propertyLocationsApi } from '../zn/compliance-control-sets.helpers';
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';

/**
 * Roadmap step R5 (phase 7a, shard zp): "Ejendomme › Opsætning", the read-only matrix of properties × area types.
 *
 * The setup makes two properties and two area types (a stable type with a colour and a room type) through the existing
 * endpoints, and on the first property two Farestald areas, one Vaskerum, one area without a type and one area nested
 * below the first Farestald. The matrix must show Farestald 2 and Vaskerum 1, "+2 uden type", and the second
 * property with empty cells. Search narrows the rows. A screenshot goes to the zp artifact for the Skallen comparison.
 *
 * Module off is N8's (compliance-ejendomme-base.spec.ts lists properties/setup and area-matrix). This file sorts after
 * it, because that spec needs an empty property list. Names carry a random suffix, so the types never collide with
 * another spec's (a type is customer-wide), and the teardown removes everything it made.
 */

// Setup and teardown: the module switch (SDK-backed, up to a minute) and two properties through the old create endpoint
// (SDK-backed, up to a minute each), then about ten calls: 5 min. The UI test: a sign-in (up to a minute and a half on
// a cold app) and three matrix loads (API_TIMEOUT each): 4 min.
const BUDGET = { SETUP: 300000, TEARDOWN: 300000, UI_TEST: 240000 } as const;

const rand = generateRandmString(6);
const PROPERTY_A = `R5 Matrix ${rand} A`;
const PROPERTY_B = `R5 Matrix ${rand} B`;
const STABLE_TYPE = `R5 Farestald ${rand}`;
const ROOM_TYPE = `R5 Vaskerum ${rand}`;
const STABLE_COLOR = '#d04d4d';

/** PropertyLocationKind (Microting.EformBackendConfigurationBase). */
const KIND_STABLE = 1;
const KIND_ROOM = 2;
const MODULE_COMPLIANCE = 1;

const AREA_TYPES_API = `${MODULE_API}/area-types`;
const AREA_MATRIX_API = `${MODULE_API}/area-matrix`;
const MATRIX_URL = `/plugins/${PLUGIN}/compliance-module/properties/setup`;

let propertyA = 0;
let propertyB = 0;
let stableTypeId = 0;
let roomTypeId = 0;
/** Children before their parents, so the teardown can delete them in this order. */
const areaIds: number[] = [];

/** `n` random digits: the properties get a CHR and CVR of their own, so no duplicate rule can refuse them. */
function digits(n: number): string {
  return Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
}

/** A property through the old create endpoint (SDK-backed); returns its id. A 5-digit CHR makes no CHR lookup. */
async function createProperty(request: APIRequestContext, token: string, name: string): Promise<number> {
  await callOk(request, 'POST', `/api/${PLUGIN}/properties`, token, `creating property ${name}`, {
    data: {
      address: `Matrixvej ${rand}`, chr: digits(5), cvr: digits(8), isFarm: true,
      languagesIds: await sdkLanguageIds(request, token), mainMailAddress: 'ejendomme-r5@example.com', name,
      tailBiteEnabled: false, workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, name);
}

async function createType(request: APIRequestContext, token: string, name: string, kind: number,
  color: string | null): Promise<number> {
  const body = await callOk(request, 'POST', AREA_TYPES_API, token, `creating the area type ${name}`, {
    data: { name, kind, color, modules: [MODULE_COMPLIANCE] },
  });
  return body.model;
}

async function createArea(request: APIRequestContext, token: string, propertyId: number,
  area: { name: string; kind: number; areaTypeId?: number; parentId?: number }): Promise<number> {
  const body = await callOk(request, 'POST', propertyLocationsApi(propertyId), token, `creating the area ${area.name}`,
    { data: { parentId: area.parentId ?? null, kind: area.kind, name: area.name, areaTypeId: area.areaTypeId ?? null } });
  areaIds.unshift(body.model);
  return body.model;
}

/** Arms the wait for the page's matrix call with `search`; returns its model. Arm it before the action that sends it. */
function waitForMatrix(page: Page, search: string, what: string): Promise<any> {
  const response = waitForApiResponse(page, `GET compliance-module/area-matrix?search=${search} (${what})`,
    (r: Response) => isApi(r, 'GET', AREA_MATRIX_API) && (new URL(r.url()).searchParams.get('search') ?? '') === search,
    API_TIMEOUT);
  ignoreUnhandledRejections(response);
  return response.then(async r => (await okBody(r, `the matrix (${what})`)).model);
}

function matrixRow(page: Page, propertyId: number): Locator {
  return page.locator(`#complianceAreaMatrixRow-${propertyId}`);
}

/** The cell of `typeId` in the property's row. */
function cell(page: Page, propertyId: number, typeId: number): Locator {
  return matrixRow(page, propertyId).locator(`.area-matrix-cell[data-type-id="${typeId}"]`);
}

async function search(page: Page, term: string): Promise<any> {
  const matrix = waitForMatrix(page, term, `searching "${term}"`);
  await page.locator('#complianceAreaMatrixSearch').fill(term, { timeout: UI_TIMEOUT });
  return matrix;
}

test.describe('Ejendomme › Opsætning (R5), read only', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    propertyA = await createProperty(request, token, PROPERTY_A);
    propertyB = await createProperty(request, token, PROPERTY_B);
    stableTypeId = await createType(request, token, STABLE_TYPE, KIND_STABLE, STABLE_COLOR);
    roomTypeId = await createType(request, token, ROOM_TYPE, KIND_ROOM, null);

    const first = await createArea(request, token, propertyA,
      { name: STABLE_TYPE, kind: KIND_STABLE, areaTypeId: stableTypeId });
    await createArea(request, token, propertyA, { name: `${STABLE_TYPE} 2`, kind: KIND_STABLE, areaTypeId: stableTypeId });
    await createArea(request, token, propertyA, { name: ROOM_TYPE, kind: KIND_ROOM, areaTypeId: roomTypeId });
    await createArea(request, token, propertyA, { name: `R5 Kontor ${rand}`, kind: KIND_ROOM });
    await createArea(request, token, propertyA, { name: `R5 Sektion ${rand}`, kind: KIND_STABLE, parentId: first });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    /** Test data only: each step is logged, never thrown, so one refusal does not skip the steps after it. */
    const step = async (what: string, work: () => Promise<unknown>) => {
      try {
        await work();
      } catch (err: any) {
        console.log(`zp R5 matrix cleanup, ${what} (non-fatal): ${err?.message ?? err}`);
      }
    };
    // The areas first (children first): a type is deleted only while no live area has it.
    for (const id of areaIds) {
      await step(`deleting the area ${id}`, () => callOk(request, 'DELETE',
        `${MODULE_API}/locations/${id}?closeControls=false`, token, `deleting the area ${id}`));
    }
    for (const [id, name] of [[stableTypeId, STABLE_TYPE], [roomTypeId, ROOM_TYPE]] as const) {
      if (id > 0) {
        await step(`deleting the area type ${name}`,
          () => callOk(request, 'DELETE', `${AREA_TYPES_API}/${id}`, token, `deleting the area type ${name}`));
      }
    }
    for (const [id, name] of [[propertyA, PROPERTY_A], [propertyB, PROPERTY_B]] as const) {
      if (id > 0) {
        await step(`deleting ${name}`, () => callOk(request, 'DELETE',
          `/api/${PLUGIN}/properties?propertyId=${id}`, token, `deleting ${name}`));
      }
    }
  });

  test('shows the counts per type, "+n uden type", the groups and search', async ({ page }) => {
    test.setTimeout(BUDGET.UI_TEST);
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);

    await leaveCurrentDocument(page);
    const loaded = waitForMatrix(page, '', 'opening Opsætning');
    await page.goto(`${BASE_URL}${MATRIX_URL}`, { timeout: API_TIMEOUT });
    const all = await loaded;
    expect(all.types.map((t: any) => t.id), 'both new types are columns').toEqual(
      expect.arrayContaining([stableTypeId, roomTypeId]));
    await expect(page.locator('#complianceAreaMatrixTitle')).toHaveText('Opsætning ejendomme', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaMatrixGroup-1')).toHaveText('Stalde', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaMatrixGroup-2')).toHaveText('Rum', { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceAreaMatrixType-${stableTypeId} .area-matrix-type-name`))
      .toHaveText(STABLE_TYPE, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceAreaMatrixType-${stableTypeId} .area-matrix-dot`), 'the stable colour dot')
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceAreaMatrixType-${roomTypeId} .area-matrix-dot`), 'no colour, no dot')
      .toHaveCount(0, { timeout: UI_TIMEOUT });

    const matrix = await search(page, rand);
    expect(matrix.rows.map((r: any) => r.propertyId), 'the search finds both properties, by name').toEqual(
      [propertyA, propertyB]);
    await expect(page.locator('.area-matrix-row'), 'only the two properties are shown').toHaveCount(2,
      { timeout: UI_TIMEOUT });
    await expect(cell(page, propertyA, stableTypeId), 'two Farestald at the top').toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(cell(page, propertyA, roomTypeId)).toHaveText('1', { timeout: UI_TIMEOUT });
    await expect(matrixRow(page, propertyA).locator('.area-matrix-untyped'),
      'the area without a type and the nested section').toHaveText('+2 uden type', { timeout: UI_TIMEOUT });
    await expect(cell(page, propertyB, stableTypeId), '0 shows empty').toHaveText('', { timeout: UI_TIMEOUT });
    await expect(cell(page, propertyB, roomTypeId)).toHaveText('', { timeout: UI_TIMEOUT });
    await expect(matrixRow(page, propertyB).locator('.area-matrix-untyped')).toHaveText('', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaMatrixShown')).toHaveText('2 af 2 ejendomme', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r5-area-matrix');

    const narrowed = await search(page, PROPERTY_B);
    expect(narrowed.rows.map((r: any) => r.propertyId)).toEqual([propertyB]);
    await expect(page.locator('.area-matrix-row')).toHaveCount(1, { timeout: UI_TIMEOUT });

    await search(page, `${rand}-ingen`);
    await expect(page.locator('#complianceAreaMatrixEmpty')).toHaveText('Ingen ejendomme matcher søgningen.',
      { timeout: UI_TIMEOUT });
  });
});
