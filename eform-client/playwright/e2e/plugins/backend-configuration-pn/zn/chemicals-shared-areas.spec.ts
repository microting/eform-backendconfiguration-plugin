import { Page, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk } from '../archive-api-helpers';
import { BackendConfigurationChemicalsPage, kemiProperty } from '../BackendConfigurationChemicals.page';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { seedRegisterChemical } from '../chemical-register-seed';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, isApi, okBody, setComplianceModule } from './compliance-module.helpers';
import { captureState, openPlanning, propertyIdByName, propertyLocationsApi } from './compliance-control-sets.helpers';

/**
 * Kemi on the shared areas (roadmap step R15, Kemi 6b), switched ON (shard zn): a place made on the Kemi page shows in
 * "Områder" with "Kemi" ticked, a rename there reaches the Kemi page, deleting it while a product stands there is
 * refused with the server's text, a nested area shows its path on the Kemi page, and a place another module also uses
 * keeps its name locked in the Kemi dialog.
 *
 * Setup turns the "Compliance (ny)" switch on (the "Områder" page lives there), makes a property through the
 * Properties page and seeds one register product by SQL (no API writes the register; as h/chemicals-inventory.spec.ts).
 * Teardown turns the switch off with a fresh token: this file sorts before the compliance-* specs of the shard, and
 * the -off ones expect it off. The tests build on each other, so they run serially. Every name carries a random suffix:
 * the shard shares one database. Texts are Danish, the admin's language.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute; API_TIMEOUT 30 s;
// SLOW_API_TIMEOUT 60 s for SDK-backed calls), so a hang is named by its own wait long before the budget ends.
const BUDGET = {
  // The switch (SLOW_API_TIMEOUT) and its read-back, sign-in 1 min, a property through its dialog and list 2 min,
  // one SQL seed: 5 min.
  SETUP: 300000,
  // A token and the switch off (SLOW_API_TIMEOUT) and its read-back: 3 min.
  TEARDOWN: 180000,
  // Sign-in 1 min, the Kemi page (property pick, one or two writes and reads) and the planning and "Områder" pages
  // (four reads, one write and its reread): 5 min.
  UI_TEST: 300000,
} as const;

const rand = generateRandmString(6);
const property = kemiProperty('KS-Kemi-omr', rand);
const product = `KemiSA${rand}`;
/** Made on the Kemi page, then renamed in "Områder". */
const KEMI_PLACE = `Kemirum-${rand}`;
const KEMI_PLACE_RENAMED = `Kemirum-nyt-${rand}`;
/** A Compliance area with a child used in Compliance and Kemi, both made through part 3's route. */
const PARENT_AREA = `Stald-${rand}`;
const CHILD_AREA = `Kemiskab-${rand}`;
const CHILD_PATH = `${PARENT_AREA} › ${CHILD_AREA}`;

/** LocationModule (Microting.EformBackendConfigurationBase) and PropertyLocationKind.Room. */
const MODULE_COMPLIANCE = 1;
const MODULE_CHEMICALS = 3;
const KIND_ROOM = 2;

const LIVE_CHEMICALS = 'Der står stadig kemi i området. Flyt eller fjern produkterne i Kemi først.';
const NAME_LOCKED = 'Navnet rettes under Ejendomme › Områder, fordi området også bruges i Compliance.';

let propertyId = 0;
let kemiPlaceId = 0;
let childAreaId = 0;

/** The live area called `name` anywhere in the property's "Områder" tree, as the API returns it. */
async function areaIdByName(page: Page, name: string): Promise<number> {
  const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
  const tree = await callOk(page.request, 'GET', propertyLocationsApi(propertyId), token,
    `reading the places of ${property.name}`);
  const flat: any[] = [];
  const walk = (areas: any[]) => areas.forEach(a => { flat.push(a); walk(a.children ?? []); });
  walk(tree.model ?? []);
  const matches = flat.filter(a => a.name === name);
  expect(matches, `one area named ${name} in "Områder"`).toHaveLength(1);
  return matches[0].id;
}

/** Opens "Planlægning" on the property and clicks "Områder"; returns the card's areas table once it is read. */
async function openAreasPage(page: Page) {
  await openPlanning(page, propertyId, property.name);
  const tree = waitForApiResponse(page, `GET the places of ${property.name}`,
    r => isApi(r, 'GET', propertyLocationsApi(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(tree);
  await page.locator('#compliancePlanningLocationsBtn').click({ timeout: UI_TIMEOUT });
  // P3: "Områder" opens the property card on "Stalde og områder" (Skallen's table since EM-4).
  await okBody(await tree, 'the places');
  const areas = page.locator('app-compliance-property-areas-tab');
  await expect(areas.locator('#compliancePropertyCardAreasTable')).toBeVisible({ timeout: UI_TIMEOUT });
  return areas;
}

const openKemi = (page: Page, screen: 'locations' | 'inventory') =>
  BackendConfigurationChemicalsPage.openLoggedIn(page, screen, property.name);

test.describe('Kemi on the shared areas, switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      await BackendConfigurationChemicalsPage.login(page);
      const properties = new BackendConfigurationPropertiesPage(page);
      await properties.goToProperties();
      await properties.createProperty(property);
      propertyId = await propertyIdByName(page.request, token, property.name);
      await seedRegisterChemical({ name: product, registrationNo: `9-${rand}`, status: 5 });
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // A fresh token: the setup's has long expired. Asserted, not logged: a tenant that cannot turn the module off is a
    // defect. The property and its areas stay: no later spec of the shard reads them.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, false);
  });

  test('a place made on the Kemi page shows in the card\'s "Stalde og områder" table, not in Compliance', async ({ page }) => {
    test.setTimeout(BUDGET.UI_TEST);
    const kemi = await openKemi(page, 'locations');
    await kemi.createLocation(KEMI_PLACE);
    kemiPlaceId = await areaIdByName(page, KEMI_PLACE);

    const areas = await openAreasPage(page);
    const row = areas.locator(`#compliancePropertyCardAreasTable tbody tr[data-location-id="${kemiPlaceId}"]`);
    await expect(row.locator('.location-name')).toHaveValue(KEMI_PLACE, { timeout: UI_TIMEOUT });
    // EM-4: the table's app columns are Compliance and Halebid (as on Områder); Kemi has none.
    await expect(row.locator(`#compliancePropertyAreasModule-${kemiPlaceId}-${MODULE_COMPLIANCE}`),
      'the Kemi place is not used in Compliance').not.toBeChecked({ timeout: UI_TIMEOUT });
    await expect(areas.locator(`#compliancePropertyCardAreasTable thead th[data-module="${MODULE_CHEMICALS}"]`),
      'no Kemi column').toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureState(page, '30-kemi-areas-tree');
  });

  test('a rename in the card\'s table shows on the Kemi page', async ({ page }) => {
    expect(kemiPlaceId, 'the first test made the Kemi place').toBeGreaterThan(0);
    test.setTimeout(BUDGET.UI_TEST);
    // Signed in by the Kemi page first: "Områder" is reached from there as in the test before.
    const kemi = await openKemi(page, 'locations');
    const areas = await openAreasPage(page);
    // Betegnelse is the area's name on the property: Enter writes it.
    const name = areas.locator(`#compliancePropertyAreasName-${kemiPlaceId}`);
    await name.fill(KEMI_PLACE_RENAMED, { timeout: UI_TIMEOUT });
    const put = waitForApiResponse(page, `PUT locations/${kemiPlaceId}`,
      r => isApi(r, 'PUT', `${MODULE_API}/locations/${kemiPlaceId}`), API_TIMEOUT);
    ignoreUnhandledRejections(put);
    await name.press('Enter', { timeout: UI_TIMEOUT });
    await okBody(await put, `renaming ${KEMI_PLACE}`);

    // Already signed in: back to the Kemi page without the sign-in form.
    await kemi.openScreenFor('locations', property.name);
    await expect(kemi.locationRow(KEMI_PLACE_RENAMED), 'the Kemi page shows the new name').toHaveCount(1,
      { timeout: API_TIMEOUT });
    await expect(kemi.locationRow(KEMI_PLACE), 'and not the old one').toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('"Afslut" on a place with a product in the card\'s table shows "Der står stadig kemi i området…"', async ({ page }) => {
    expect(kemiPlaceId, 'the first test made the Kemi place').toBeGreaterThan(0);
    test.setTimeout(BUDGET.UI_TEST);
    const kemi = await openKemi(page, 'inventory');
    await kemi.registerPlacement(product, KEMI_PLACE_RENAMED, 'On the shelf');

    const areas = await openAreasPage(page);
    // EM-4: the table removes an area with Afslut (R3's close, history kept); the old tree's delete is gone.
    const closed = waitForApiResponse(page, `PUT shared-locations/${kemiPlaceId}/close`,
      r => isApi(r, 'PUT', `${MODULE_API}/shared-locations/${kemiPlaceId}/close`), API_TIMEOUT);
    const reread = waitForApiResponse(page, 'GET the places after the refused close',
      r => isApi(r, 'GET', propertyLocationsApi(propertyId)), API_TIMEOUT);
    ignoreUnhandledRejections(closed, reread);
    await areas.locator(`#compliancePropertyCardClose-${kemiPlaceId}`).click({ timeout: UI_TIMEOUT });
    const response = await closed;
    await reread;
    // A refusal is HTTP 200 with success false, so the host keeps the message.
    expect(response.status(), 'a refused close answers HTTP 200').toBe(200);
    const body = await response.json();
    expect(body.success, 'the close is refused').toBe(false);
    expect(body.message).toBe(LIVE_CHEMICALS);
    await expect(areas.locator('#compliancePropertyCardAreasError'), 'the page shows the server\'s text')
      .toHaveText(LIVE_CHEMICALS, { timeout: UI_TIMEOUT });
    await expect(areas.locator(`#compliancePropertyCardAreasTable tbody tr[data-location-id="${kemiPlaceId}"]`),
      'the place stays').toHaveCount(1, { timeout: UI_TIMEOUT });
  });

  test('a nested area used in Kemi shows its path on the Kemi page', async ({ page }) => {
    test.setTimeout(BUDGET.UI_TEST);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const parent = await callOk(page.request, 'POST', propertyLocationsApi(propertyId), token,
      `adding the Compliance area ${PARENT_AREA}`,
      { data: { parentId: null, kind: KIND_ROOM, name: PARENT_AREA, modules: [MODULE_COMPLIANCE] } });
    expect(parent.model, 'the parent area has an id').toBeGreaterThan(0);
    const child = await callOk(page.request, 'POST', propertyLocationsApi(propertyId), token,
      `adding ${CHILD_AREA} below ${PARENT_AREA}, in Compliance and Kemi`,
      { data: { parentId: parent.model, kind: KIND_ROOM, name: CHILD_AREA, modules: [MODULE_COMPLIANCE, MODULE_CHEMICALS] } });
    childAreaId = child.model;
    expect(childAreaId, 'the child area has an id').toBeGreaterThan(0);

    const kemi = await openKemi(page, 'locations');
    await expect(page.locator(`#chemicalLocationPath-${childAreaId}`), 'the Kemi page names the place by its path')
      .toHaveText(CHILD_PATH, { timeout: API_TIMEOUT });
    await expect(kemi.locationRow(CHILD_PATH)).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#chemicalLocationAlsoUsedIn-${childAreaId}`), 'it says the other module')
      .toHaveText('Bruges også i Compliance', { timeout: UI_TIMEOUT });
    // The parent is not a Kemi place: it is not listed on its own.
    await expect(kemi.locationRow(PARENT_AREA)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureState(page, '31-kemi-locations-paths');
  });

  test('a place also used in Compliance has its name locked in the Kemi dialog', async ({ page }) => {
    expect(childAreaId, 'the test before made the shared place').toBeGreaterThan(0);
    test.setTimeout(BUDGET.UI_TEST);
    await openKemi(page, 'locations');
    await page.locator(`#chemicalLocationEdit-${childAreaId}`).click({ timeout: UI_TIMEOUT });
    const name = page.locator('mat-dialog-container #chemicalLocationName');
    await expect(name, 'the dialog shows the area\'s own name').toHaveValue(CHILD_AREA, { timeout: UI_TIMEOUT });
    await expect(name, 'a shared place is renamed under "Områder" only').toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container #chemicalLocationNameLocked')).toHaveText(NAME_LOCKED,
      { timeout: UI_TIMEOUT });
    await page.locator('mat-dialog-container #chemicalLocationCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
