import { Locator, Page, Response, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { BackendConfigurationPropertiesPage, PropertyCreateUpdate } from '../BackendConfigurationProperties.page';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { PROPERTIES_DICTIONARY_API, propertyIdByName, propertyLocationsApi } from '../zn/compliance-control-sets.helpers';

/**
 * THROWAWAY screenshot-only spec (never merged): captures the "Områder" admin pages before and after R2 (PR #1663)
 * for a before/after comparison. It runs the same steps on both commits and saves full-page and section screenshots
 * into playwright-results/compliance-ejendomme/ (artifact compliance-ejendomme-screenshots).
 */

const SHOT_DIR = 'playwright-results/compliance-ejendomme';
const AREA_TYPES_API = `${MODULE_API}/area-types`;
const AREAS_URL = '/plugins/backend-configuration-pn/compliance-module/areas';
const KIND_STABLE = 1;
const KIND_ROOM = 2;
const KIND_OUTDOOR = 3;

const rand = generateRandmString(6);
const property: PropertyCreateUpdate = {
  name: `Testgård ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
};

let propertyId = 0;
let farestaldId = 0;
const areaIds: number[] = [];

async function shot(target: Page | Locator, name: string): Promise<void> {
  if ('mouse' in target) {
    await target.mouse.move(0, 0);
    await target.screenshot({ path: `${SHOT_DIR}/${name}.png`, fullPage: true, timeout: UI_TIMEOUT });
  } else {
    await target.page().mouse.move(0, 0);
    await target.screenshot({ path: `${SHOT_DIR}/${name}.png`, timeout: UI_TIMEOUT });
  }
}

function waitForGet(page: Page, what: string, pathname: string): Promise<Response> {
  const r = waitForApiResponse(page, what, x => isApi(x, 'GET', pathname), API_TIMEOUT);
  ignoreUnhandledRejections(r);
  return r;
}

async function openTypesTab(page: Page): Promise<Locator> {
  await leaveCurrentDocument(page);
  const props = waitForGet(page, 'properties dictionary', PROPERTIES_DICTIONARY_API);
  const types = waitForGet(page, 'area types', AREA_TYPES_API);
  await page.goto(`${BASE_URL}${AREAS_URL}?propertyId=${propertyId}&tab=types`, { timeout: API_TIMEOUT });
  await okBody(await props, 'properties');
  await okBody(await types, 'area types');
  const panel = page.locator('#complianceAreaTypesPanel');
  await expect(panel.locator(`#complianceAreaTypes-${KIND_STABLE} tbody tr`).first()).toBeVisible({ timeout: UI_TIMEOUT });
  return panel;
}

/** Adds a type through the panel's add row; returns the POST body. */
async function addType(page: Page, panel: Locator, kind: number, name: string): Promise<any> {
  const section = panel.locator(`#complianceAreaTypes-${kind}`);
  await section.locator(`#complianceAreaTypeNewName-${kind}`).fill(name, { timeout: UI_TIMEOUT });
  const post = waitForApiResponse(page, `POST ${name}`, r => isApi(r, 'POST', AREA_TYPES_API), API_TIMEOUT);
  ignoreUnhandledRejections(post);
  await section.locator(`#complianceAreaTypeAdd-${kind}`).click({ timeout: UI_TIMEOUT });
  const res = await post;
  const body = await res.json();
  if (body.success) {
    await expect(section.locator(`tbody tr[data-area-type-id="${body.model}"]`)).toBeVisible({ timeout: UI_TIMEOUT });
  } else {
    await expect(panel.locator('#complianceAreaTypesError')).toBeVisible({ timeout: UI_TIMEOUT });
  }
  return body;
}

test.describe('R2 before/after screenshots of Områder', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(300000);
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      const properties = new BackendConfigurationPropertiesPage(page);
      await properties.goToProperties();
      await properties.createProperty(property);
      await properties.getRowObjectByName(property.name).setTailBite(true);
      propertyId = await propertyIdByName(page.request, token, property.name);
      // The same seeded types on both commits.
      const seed = async (name: string, kind: number, color: string | null, modules: number[]) =>
        (await callOk(page.request, 'POST', AREA_TYPES_API, token, `seeding ${name}`,
          { data: { name, kind, color, modules } })).model as number;
      farestaldId = await seed('Farestald', KIND_STABLE, '#5ba8ff', [1, 2]);
      await seed('Kontor', KIND_ROOM, null, [1]);
      await seed('Gårdsplads', KIND_OUTDOOR, null, [1]);
      areaIds.push((await callOk(page.request, 'POST', propertyLocationsApi(propertyId), token, 'seeding Farestald',
        { data: { parentId: null, kind: KIND_STABLE, name: 'Farestald', areaTypeId: farestaldId } })).model);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(180000);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const step = async (what: string, work: () => Promise<unknown>) => {
      try { await work(); } catch (e: any) { console.log(`r2 shots cleanup ${what}: ${e?.message ?? e}`); }
    };
    for (const id of [...areaIds].reverse()) {
      await step(`area ${id}`, () => callOk(request, 'DELETE', `${MODULE_API}/locations/${id}?closeControls=false`,
        token, `deleting area ${id}`));
    }
    const types = (await callOk(request, 'GET', AREA_TYPES_API, token, 'listing types')).model ?? [];
    for (const t of types) {
      await step(`type ${t.name}`, () => callOk(request, 'DELETE', `${AREA_TYPES_API}/${t.id}`, token, `deleting ${t.name}`));
    }
    await setComplianceModule(request, token, false);
    if (propertyId > 0) {
      await step('property', () => callOk(request, 'DELETE',
        `/api/backend-configuration-pn/properties?propertyId=${propertyId}`, token, 'deleting the property'));
    }
  });

  test.beforeEach(async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 });
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('Typer panel, new stable, name key', async ({ page }) => {
    test.setTimeout(240000);
    let panel = await openTypesTab(page);
    await shot(page, 'r2-01-types-panel');
    await shot(panel, 'r2-01b-types-panel-crop');

    await addType(page, panel, KIND_STABLE, 'Klimastald');
    await shot(panel.locator(`#complianceAreaTypes-${KIND_STABLE}`), 'r2-02-new-stable-section');

    await addType(page, panel, KIND_ROOM, 'Gang');
    await shot(panel.locator(`#complianceAreaTypes-${KIND_ROOM}`), 'r2-03-new-room-section');

    panel = await openTypesTab(page);
    await addType(page, panel, KIND_STABLE, 'Fare_stald');
    await shot(panel, 'r2-04-name-key-fare_stald');
  });

  test('Steder: + Nyt sted from a type', async ({ page }) => {
    test.setTimeout(240000);
    await openTypesTab(page);
    const tree = waitForGet(page, 'places', propertyLocationsApi(propertyId));
    const types = waitForGet(page, 'types on places', AREA_TYPES_API);
    await page.locator('#complianceAreasTabPlaces').click({ timeout: UI_TIMEOUT });
    await okBody(await tree, 'places');
    await okBody(await types, 'types on places');
    const areas = page.locator('app-compliance-locations-tree');
    await expect(areas.locator('#complianceLocationNewBtn')).toBeVisible({ timeout: UI_TIMEOUT });
    await shot(page, 'r2-05-places-tree');

    await areas.locator('#complianceLocationNewBtn').click({ timeout: UI_TIMEOUT });
    const form = areas.locator('#complianceLocationNewBar');
    await expect(form).toBeVisible({ timeout: UI_TIMEOUT });
    await shot(form, 'r2-06-new-place-no-type');
    await form.locator('#complianceLocationNewType').selectOption({ label: 'Farestald' }, { timeout: UI_TIMEOUT });
    await expect(form.locator('#complianceLocationName')).toHaveValue('Farestald 2', { timeout: UI_TIMEOUT });
    await shot(form, 'r2-07-new-place-farestald');
    await shot(page, 'r2-07b-new-place-farestald-page');
  });
});
