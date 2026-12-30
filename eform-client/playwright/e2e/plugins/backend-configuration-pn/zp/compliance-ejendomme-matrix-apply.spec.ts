import { APIRequestContext, Locator, Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, settleTransitions, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { propertyIdByName, propertyLocationsApi } from '../zn/compliance-control-sets.helpers';
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';

/**
 * Roadmap step N3 (phase 7b, shard zp): "Ejendomme › Opsætning" bulk apply with a browser draft and the shared
 * "Godkend og overfør".
 *
 * Two properties and two area types (a stable type and a room type) through the existing endpoints; property B starts
 * with one room area. The test drafts two stables on A (tick, then "+" in the cell dialog) and unticks B's room. The
 * draft must survive a reload of the tab and be absent in a new tab. Before approving, a second room area is added to
 * B through the API, so that cell's count no longer is the one the draft saw: the result must add A's two stables
 * ("<type>" and "<type> 2") and name B's room cell as refused, closing nothing on B. Screenshots go to the zp artifact.
 * Names carry a random suffix (a type is customer-wide), and the teardown removes everything it made.
 */

// Setup and teardown: the module switch (SDK-backed, up to a minute) and two properties through the old create endpoint
// (SDK-backed, up to a minute each), then about ten calls: 5 min. The UI test: a sign-in (up to a minute and a half on
// a cold app), five matrix loads, one cell read and one apply (API_TIMEOUT each): 6 min.
const BUDGET = { SETUP: 300000, TEARDOWN: 300000, UI_TEST: 360000 } as const;

const rand = generateRandmString(6);
const PROPERTY_A = `N3 Apply ${rand} A`;
const PROPERTY_B = `N3 Apply ${rand} B`;
const STABLE_TYPE = `N3 Slagtesvin ${rand}`;
const ROOM_TYPE = `N3 Vaskerum ${rand}`;

/** PropertyLocationKind and LocationModule (Microting.EformBackendConfigurationBase). */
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

function digits(n: number): string {
  return Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
}

async function createProperty(request: APIRequestContext, token: string, name: string): Promise<number> {
  await callOk(request, 'POST', `/api/${PLUGIN}/properties`, token, `creating property ${name}`, {
    data: {
      address: `Kladdevej ${rand}`, chr: digits(5), cvr: digits(8), isFarm: true,
      languagesIds: await sdkLanguageIds(request, token), mainMailAddress: 'ejendomme-n3@example.com', name,
      tailBiteEnabled: false, workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, name);
}

async function createType(request: APIRequestContext, token: string, name: string, kind: number): Promise<number> {
  const body = await callOk(request, 'POST', AREA_TYPES_API, token, `creating the area type ${name}`, {
    data: { name, kind, color: null, modules: [MODULE_COMPLIANCE] },
  });
  return body.model;
}

async function createArea(request: APIRequestContext, token: string, propertyId: number, name: string, kind: number,
  areaTypeId: number): Promise<number> {
  const body = await callOk(request, 'POST', propertyLocationsApi(propertyId), token, `creating the area ${name}`,
    { data: { parentId: null, kind, name, areaTypeId } });
  return body.model;
}

/** The areas a matrix cell counts, through the cell endpoint. */
async function cellAreas(request: APIRequestContext, token: string, propertyId: number,
  typeId: number): Promise<{ id: number; name: string }[]> {
  const body = await callOk(request, 'GET', `${AREA_MATRIX_API}/cell?propertyId=${propertyId}&typeId=${typeId}`, token,
    `reading the cell ${propertyId}|${typeId}`);
  return body.model ?? [];
}

/** Arms the wait for the page's matrix call with `search`; returns its model. Arm it before the action that sends it. */
function waitForMatrix(page: Page, search: string, what: string): Promise<any> {
  const response = waitForApiResponse(page, `GET compliance-module/area-matrix?search=${search} (${what})`,
    (r: Response) => isApi(r, 'GET', AREA_MATRIX_API) && (new URL(r.url()).searchParams.get('search') ?? '') === search,
    API_TIMEOUT);
  ignoreUnhandledRejections(response);
  return response.then(async r => (await okBody(r, `the matrix (${what})`)).model);
}

function cell(page: Page, propertyId: number, typeId: number): Locator {
  return page.locator(`#complianceAreaMatrixRow-${propertyId} .area-matrix-cell[data-type-id="${typeId}"]`);
}

/** Opens Opsætning in `page` and narrows it to this spec's two properties. */
async function openMatrix(page: Page): Promise<void> {
  await leaveCurrentDocument(page);
  const loaded = waitForMatrix(page, '', 'opening Opsætning');
  await page.goto(`${BASE_URL}${MATRIX_URL}`, { timeout: API_TIMEOUT });
  await loaded;
  const narrowed = waitForMatrix(page, rand, `searching "${rand}"`);
  await page.locator('#complianceAreaMatrixSearch').fill(rand, { timeout: UI_TIMEOUT });
  const matrix = await narrowed;
  expect(matrix.rows.map((r: any) => r.propertyId), 'the search finds both properties').toEqual([propertyA, propertyB]);
  expect(matrix.draftScope, 'the matrix names whose draft it is').toMatch(/^[0-9a-f]{16}$/);
}

test.describe('Ejendomme › Opsætning (N3), draft and Godkend og overfør', () => {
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
    stableTypeId = await createType(request, token, STABLE_TYPE, KIND_STABLE);
    roomTypeId = await createType(request, token, ROOM_TYPE, KIND_ROOM);
    await createArea(request, token, propertyB, ROOM_TYPE, KIND_ROOM, roomTypeId);
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    /** Test data only: each step is logged, never thrown, so one refusal does not skip the steps after it. */
    const step = async (what: string, work: () => Promise<unknown>) => {
      try {
        await work();
      } catch (err: any) {
        console.log(`zp N3 matrix apply cleanup, ${what} (non-fatal): ${err?.message ?? err}`);
      }
    };
    for (const propertyId of [propertyA, propertyB].filter(id => id > 0)) {
      for (const typeId of [stableTypeId, roomTypeId].filter(id => id > 0)) {
        await step(`deleting the areas ${propertyId}|${typeId}`, async () => {
          for (const area of await cellAreas(request, token, propertyId, typeId)) {
            await callOk(request, 'DELETE', `${MODULE_API}/locations/${area.id}?closeControls=false`, token,
              `deleting the area ${area.id}`);
          }
        });
      }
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

  test('keeps the draft in the tab, then applies it and names the cell whose count changed', async ({ page, request }) => {
    test.setTimeout(BUDGET.UI_TEST);
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await openMatrix(page);
    await expect(page.locator('#complianceDraftBarEmpty')).toBeVisible({ timeout: UI_TIMEOUT });

    // Two stables on A: tick the empty cell, then "+" once in its dialog.
    await cell(page, propertyA, stableTypeId).locator('input.area-matrix-tick').click({ timeout: UI_TIMEOUT });
    await expect(cell(page, propertyA, stableTypeId)).toHaveText('1', { timeout: UI_TIMEOUT });
    const areas = waitForApiResponse(page, 'GET area-matrix/cell (the cell dialog)',
      (r: Response) => isApi(r, 'GET', `${AREA_MATRIX_API}/cell`), API_TIMEOUT);
    ignoreUnhandledRejections(areas);
    await cell(page, propertyA, stableTypeId).locator('.area-matrix-count').click({ timeout: UI_TIMEOUT });
    await okBody(await areas, 'the cell dialog');
    // "Nye områder" counts the draft's new areas: the tick already made one, so "+" makes it two.
    await expect(page.locator('#complianceAreaMatrixCellAdding')).toHaveText('1', { timeout: UI_TIMEOUT });
    await page.locator('#complianceAreaMatrixCellMore').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaMatrixCellAdding')).toHaveText('2', { timeout: UI_TIMEOUT });
    await page.locator('#complianceAreaMatrixCellDone').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaMatrixCellDone')).toBeHidden({ timeout: UI_TIMEOUT });
    await expect(cell(page, propertyA, stableTypeId)).toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(cell(page, propertyA, stableTypeId)).toHaveAttribute('data-change', 'add', { timeout: UI_TIMEOUT });

    // B's room: a cell of one is unticked with one click.
    await cell(page, propertyB, roomTypeId).locator('input.area-matrix-tick').click({ timeout: UI_TIMEOUT });
    await expect(cell(page, propertyB, roomTypeId)).toHaveAttribute('data-change', 'remove', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarTotals')).toContainText('+2 · −1 på 2 ejendomme',
      { timeout: UI_TIMEOUT });

    // A reload of the tab keeps the draft (sessionStorage).
    await openMatrix(page);
    await expect(cell(page, propertyA, stableTypeId), 'the draft survives a reload').toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarTotals')).toContainText('+2 · −1', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'n3-area-matrix-draft');

    // A new tab has a session of its own: no draft there.
    const other = await page.context().newPage();
    try {
      await openMatrix(other);
      await expect(cell(other, propertyA, stableTypeId), 'no draft in a new tab').toHaveText('', { timeout: UI_TIMEOUT });
      await expect(other.locator('#complianceDraftBarEmpty')).toBeVisible({ timeout: UI_TIMEOUT });
    } finally {
      await other.close();
    }

    // Meanwhile B gets a second room: the draft saw 1, so the server must refuse that cell.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await createArea(request, token, propertyB, `${ROOM_TYPE} 2`, KIND_ROOM, roomTypeId);

    await page.locator('#complianceDraftBarApprove').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceApproveTransferTitle')).toHaveText('Godkend og overfør til ejendommene',
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceApproveTransferDiff')).toContainText(`+ ${STABLE_TYPE} ×2`,
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceApproveTransferDiff')).toContainText(`− ${ROOM_TYPE}`, { timeout: UI_TIMEOUT });
    // The dialog and its backdrop fade in: wait for the open animation and the transitions to end, or the capture
    // shows them half transparent.
    await dialogReady(page, page.locator('#complianceApproveTransferApprove'));
    await settleTransitions(page);
    await captureNewPage(page, 'n3-approve-transfer');

    const applied = waitForApiResponse(page, 'PUT compliance-module/area-matrix (Godkend og overfør)',
      (r: Response) => isApi(r, 'PUT', AREA_MATRIX_API), API_TIMEOUT);
    ignoreUnhandledRejections(applied);
    await page.locator('#complianceApproveTransferApprove').click({ timeout: UI_TIMEOUT });
    const result = (await okBody(await applied, 'the apply')).model;
    expect(result.refused.map((x: any) => [x.propertyId, x.typeId, x.reason]), 'B\'s room is refused').toEqual(
      [[propertyB, roomTypeId, 'AreaMatrixCountChanged']]);
    await expect(page.locator('#complianceApproveTransferSummary'))
      .toHaveText('Overført til ejendommene: 2 tilføjet, 0 afsluttet.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceApproveTransferRefused')).toContainText(`${ROOM_TYPE} på ${PROPERTY_B}`,
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'n3-approve-transfer-result');

    const reloaded = waitForMatrix(page, rand, 'after Godkend og overfør');
    await page.locator('#complianceApproveTransferClose').click({ timeout: UI_TIMEOUT });
    await reloaded;
    await expect(cell(page, propertyA, stableTypeId)).toHaveText('2', { timeout: UI_TIMEOUT });
    await expect(cell(page, propertyA, stableTypeId)).not.toHaveAttribute('data-change', /.+/, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarEmpty'), 'the draft is cleared').toBeVisible({ timeout: UI_TIMEOUT });

    expect((await cellAreas(request, token, propertyA, stableTypeId)).map(x => x.name),
      'named by the Betegnelse helper').toEqual([STABLE_TYPE, `${STABLE_TYPE} 2`]);
    expect((await cellAreas(request, token, propertyB, roomTypeId)).map(x => x.name), 'nothing closed on B')
      .toEqual([ROOM_TYPE, `${ROOM_TYPE} 2`]);
  });

  // EM-6: runs after the apply above (A has two stables, B two rooms); it drafts one cell and undoes it again.
  test('EM-6: title summary, the bar stuck to the bottom, the copy icon on row hover and a frame that fits', async ({ page }) => {
    test.setTimeout(BUDGET.UI_TEST);
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    await openMatrix(page);
    await expect(page.locator('#complianceAreaMatrixShown')).toHaveText('2 af 2 ejendomme', { timeout: UI_TIMEOUT });
    await expect(page.locator('label[for="complianceAreaMatrixSearch"]'), 'a placeholder, no label').toHaveCount(0);
    await expect(page.locator('#complianceAreaMatrixDraftSummary'), 'no summary without a draft').toHaveCount(0);

    await cell(page, propertyB, stableTypeId).locator('input.area-matrix-tick').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaMatrixDraftSummary')).toContainText('+1 · −0 i kladden', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarTotals'))
      .toHaveText(/\+1 · −0 på 1 ejendomme · kladde, ikke overført endnu/, { timeout: UI_TIMEOUT });

    // The copy icon: no border, hidden until its row is hovered.
    const copy = page.locator(`#complianceAreaMatrixCopy-${propertyA}`);
    await page.mouse.move(0, 0);
    await expect(copy).toHaveCSS('opacity', '0', { timeout: UI_TIMEOUT });
    await expect(copy).toHaveCSS('border-top-width', '0px');
    await page.locator(`#complianceAreaMatrixRow-${propertyA}`).hover({ timeout: UI_TIMEOUT });
    await expect(copy).toHaveCSS('opacity', '1', { timeout: UI_TIMEOUT });

    // The frame is as wide as the matrix, not the card.
    const frame = await page.locator('#complianceAreaMatrix').boundingBox();
    const table = await page.locator('#complianceAreaMatrix table').boundingBox();
    expect(frame && table && frame.width - table.width, 'the frame fits the matrix').toBeLessThanOrEqual(4);

    // A short window: the page scrolls and the bar stays on the bottom edge.
    await page.setViewportSize({ width: 1440, height: 420 });
    const bar = page.locator('app-compliance-draft-bar');
    await expect(bar).toHaveCSS('position', 'sticky', { timeout: UI_TIMEOUT });
    const barBottom = async () => {
      const box = await bar.boundingBox();
      return box ? Math.round(box.y + box.height) : -1;
    };
    // The bar's normal place is below the window (the page is taller than 420 px), so only sticky keeps it in view.
    await expect.poll(async () => {
      const box = await page.locator('#complianceAreaMatrixPage').boundingBox();
      return box ? Math.round(box.y + box.height) : -1;
    }, { message: 'the page is taller than the window', timeout: UI_TIMEOUT }).toBeGreaterThan(440);
    await expect.poll(barBottom, { message: 'the bar sits on the bottom of the window', timeout: UI_TIMEOUT })
      .toBeLessThanOrEqual(420);
    await expect.poll(barBottom, { timeout: UI_TIMEOUT }).toBeGreaterThan(300);
    await page.setViewportSize({ width: 1440, height: 900 });
    await captureNewPage(page, 'em6-area-matrix-draft');

    await page.locator('#complianceDraftBarUndo').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceDraftBarEmpty')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreaMatrixDraftSummary')).toHaveCount(0);
  });
});
