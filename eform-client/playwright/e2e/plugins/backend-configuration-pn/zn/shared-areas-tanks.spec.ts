import { Locator, Page, expect, test } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk } from '../archive-api-helpers';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { fillInDialog } from '../dialog-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, isApi, okBody, setComplianceModule } from './compliance-module.helpers';
import { captureState, propertyIdByName, propertyLocationsApi } from './compliance-control-sets.helpers';

/**
 * Slurry tanks on the shared areas (roadmap step R14, Compliance part 6, release 6c), shard zn. With the shared areas
 * switch on (turned on through "Fælles områder", reached from "Områder"), a tank made in the old screen ("03.
 * Flydelag" on the property, its area rules) is a top-level outdoor area in "Områder" with "Flydelag" ticked. A
 * rename there asks first ("Opgaven '<navn>' omdøbes også for medarbejderne"), and once confirmed the old screen's
 * tank list shows the new name.
 *
 * Setup turns the "Compliance (ny)" module on, makes sure the switch starts off and makes a property through the
 * Properties page. Teardown turns the switch off and then the module (the switch answers 404 without the module), with
 * a fresh token. Off is lossless: the areas and the tank stay, and no later spec of the shard reads this property.
 * The tests build on each other, so they run serially. The property carries a random suffix (the shard shares one
 * database); the tank and its areas are the property's own. Texts are Danish, the admin's language.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute; API_TIMEOUT 30 s;
// SLOW_API_TIMEOUT 60 s for SDK-backed calls), so a hang is named by its own wait long before the budget ends.
const BUDGET = {
  // The module switch (SLOW_API_TIMEOUT) and its read-back, the shared areas switch off, sign-in 1 min, a property
  // through its dialog and list 2 min: 5 min.
  SETUP: 300000,
  // A token, the shared areas switch off and the module off (SLOW_API_TIMEOUT each) and the read-back: 3 min.
  TEARDOWN: 180000,
  // Sign-in 1 min, "Områder" and its read, the settings page, the preview, and the run (SWITCH_RUN_TIMEOUT): 5 min.
  SWITCH_TEST: 300000,
  // Sign-in 1 min, the property's areas, binding "03. Flydelag" (SDK folders, SLOW_API_TIMEOUT), its area rules and
  // the tank's create (SDK-backed, SLOW_API_TIMEOUT): 5 min.
  TANK_TEST: 300000,
  // Sign-in 1 min, "Områder" and its read: 3 min.
  UI_TEST: 180000,
  // Sign-in 1 min, "Områder", the rename (redeployed to the workers, SLOW_API_TIMEOUT) and its reread, the old
  // screen and its list: 5 min.
  RENAME_TEST: 300000,
} as const;

/**
 * Turning the switch on links every live property's Adhoc areas and slurry tanks inside the request (no SDK call),
 * and the shard's database holds the properties of every spec before this one: twice SLOW_API_TIMEOUT.
 */
const SWITCH_RUN_TIMEOUT = 2 * SLOW_API_TIMEOUT;

const PLUGIN_URL = '/plugins/backend-configuration-pn';
const AREAS_URL = `${PLUGIN_URL}/compliance-module/areas`;
const SWITCH_API = `${MODULE_API}/shared-areas/switch`;
const PREVIEW_API = `${SWITCH_API}/preview`;
const PROPERTY_AREAS_API = '/api/backend-configuration-pn/property-areas';
const AREA_RULES_API = '/api/backend-configuration-pn/area-rules';
const AREA_RULES_INDEX_API = `${AREA_RULES_API}/index`;

/** LocationModule.TankTasks and PropertyLocationKind.Outdoor (Microting.EformBackendConfigurationBase). */
const MODULE_TANK_TASKS = 6;
const KIND_OUTDOOR_LABEL = 'Udendørs';

/** The slurry tanks' area of the old screen. */
const TANK_AREA = '03. Flydelag';
const TANK = 'Gylletank PW';
const TANK_RENAMED = 'Gylletank PW Nord';

const TEXT = {
  tankTasks: 'Flydelag',
  confirmRename: `Opgaven '${TANK}' omdøbes også for medarbejderne`,
  cancel: 'Annullér',
  rename: 'Omdøb',
};

const rand = generateRandmString(6);
const property = {
  name: `SA-Tank-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '1234567',
};

let propertyId = 0;
let switchedOn = false;
let tankMade = false;
let tankAreaId = 0;

async function login(page: Page): Promise<void> {
  await page.goto(BASE_URL, { timeout: API_TIMEOUT });
  await new LoginPage(page).login();
}

/** "Områder" on the property's "Steder på ejendommen" tab; returns the tree once it is read. */
async function openAreas(page: Page): Promise<Locator> {
  await leaveCurrentDocument(page);
  const tree = waitForApiResponse(page, `GET the places of ${property.name}`,
    r => isApi(r, 'GET', propertyLocationsApi(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(tree);
  await page.goto(`${BASE_URL}${AREAS_URL}?propertyId=${propertyId}&tab=places`, { timeout: API_TIMEOUT });
  await expect(page.locator('#complianceAreasTabPlaces')).toHaveAttribute('aria-selected', 'true',
    { timeout: UI_TIMEOUT });
  await okBody(await tree, 'the places');
  return page.locator('app-compliance-locations-tree');
}

/** The tree's row named `name`, asserted to be the only one. */
async function areaRow(page: Page, name: string): Promise<Locator> {
  const row = page.locator('app-compliance-locations-tree #complianceLocationsTable tbody tr').filter({
    has: page.locator('.location-name', { hasText: name }),
  });
  await expect(row, `one row named ${name}`).toHaveCount(1, { timeout: UI_TIMEOUT });
  await expect(row.locator('.location-name')).toHaveText(name, { timeout: UI_TIMEOUT });
  return row;
}

/** The old screen: the property's "03. Flydelag" area rules (its tank list), once the list is read. */
async function openTankList(page: Page): Promise<Locator> {
  await leaveCurrentDocument(page);
  await page.goto(`${BASE_URL}${PLUGIN_URL}/property-areas/${propertyId}`, { timeout: API_TIMEOUT });
  const tankAreaRow = page.locator('mtx-grid .mat-mdc-row').filter({ hasText: TANK_AREA });
  await expect(tankAreaRow, `"${TANK_AREA}" is bound to the property`).toHaveCount(1, { timeout: API_TIMEOUT });
  const rules = waitForApiResponse(page, `GET area-rules/index of ${TANK_AREA}`,
    r => isApi(r, 'GET', AREA_RULES_INDEX_API), API_TIMEOUT);
  ignoreUnhandledRejections(rules);
  await tankAreaRow.locator('[id^="navigateToPropertyArea"]').click({ timeout: UI_TIMEOUT });
  await okBody(await rules, `the area rules of ${TANK_AREA}`);
  await expect(page.locator('#ruleCreateBtn')).toBeVisible({ timeout: UI_TIMEOUT });
  return page.locator('#mainTable');
}

test.describe('Slurry tanks on the shared areas, switched on from "Fælles områder"', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      // Off at the start, so the UI below is what turns it on.
      await callOk(page.request, 'PUT', SWITCH_API, token, 'turning the shared areas switch off before the tests',
        { data: { enabled: false }, timeout: SLOW_API_TIMEOUT });
      await login(page);
      const properties = new BackendConfigurationPropertiesPage(page);
      await properties.goToProperties();
      await properties.createProperty(property);
      propertyId = await propertyIdByName(page.request, token, property.name);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // A fresh token: the setup's has long expired. Asserted, not logged: a tenant that cannot turn either off is a
    // defect. The switch first: it answers 404 once the module is off.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await callOk(request, 'PUT', SWITCH_API, token, 'turning the shared areas switch off',
      { data: { enabled: false }, timeout: SLOW_API_TIMEOUT });
    await setComplianceModule(request, token, false);
  });

  test('the switch is turned on through "Fælles områder"', async ({ page }) => {
    expect(propertyId, 'the setup made the property').toBeGreaterThan(0);
    test.setTimeout(BUDGET.SWITCH_TEST);
    await login(page);
    await openAreas(page);
    const read = waitForApiResponse(page, 'GET shared-areas/switch', r => isApi(r, 'GET', SWITCH_API), API_TIMEOUT);
    ignoreUnhandledRejections(read);
    await page.locator('#sharedAreasSettingsLink').click({ timeout: UI_TIMEOUT });
    await okBody(await read, 'the shared areas switch');
    const toggle = page.locator('#sharedAreasSwitchSection #sharedAreasSwitchToggle button[role="switch"]');
    await expect(toggle, 'the switch starts off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(toggle).toBeEnabled({ timeout: UI_TIMEOUT });

    const preview = waitForApiResponse(page, 'GET shared-areas/switch/preview',
      r => isApi(r, 'GET', PREVIEW_API), API_TIMEOUT);
    ignoreUnhandledRejections(preview);
    await toggle.click({ timeout: UI_TIMEOUT });
    await okBody(await preview, 'the switch preview');
    const dialog = page.locator('mat-dialog-container');
    const confirm = dialog.locator('#sharedAreasSwitchConfirm');
    await expect(confirm).toBeVisible({ timeout: UI_TIMEOUT });
    const put = waitForApiResponse(page, 'PUT shared-areas/switch {enabled: true}',
      r => isApi(r, 'PUT', SWITCH_API), SWITCH_RUN_TIMEOUT);
    ignoreUnhandledRejections(put);
    await confirm.click({ timeout: UI_TIMEOUT });
    const body = await okBody(await put, 'turning the shared areas switch on');
    expect(body.model?.enabled, 'the switch is on').toBe(true);
    expect(body.model?.lastRun?.failed, `no property failed: ${body.model?.lastRun?.errorText ?? ''}`).toBe(0);
    await expect(dialog).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(toggle, 'the switch reads on').toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    switchedOn = true;
  });

  test(`a tank "${TANK}" is made in the old screen`, async ({ page }) => {
    expect(switchedOn, 'the test before turned the switch on').toBe(true);
    test.setTimeout(BUDGET.TANK_TEST);
    await login(page);
    await leaveCurrentDocument(page);
    await page.goto(`${BASE_URL}${PLUGIN_URL}/property-areas/${propertyId}`, { timeout: API_TIMEOUT });

    // "03. Flydelag" on the property, through its "Tilføj kontrolområder" dialog.
    await page.locator('#configurePropertyAreasBtn').click({ timeout: API_TIMEOUT });
    const bind = page.locator('mat-dialog-container');
    await expect(bind.locator('#editPropertyAreasViewSaveBtn')).toBeVisible({ timeout: UI_TIMEOUT });
    const tankAreaRow = bind.locator('#editPropertyAreasModalTableBody tr').filter({ hasText: TANK_AREA });
    await expect(tankAreaRow, `the dialog lists "${TANK_AREA}" once`).toHaveCount(1, { timeout: UI_TIMEOUT });
    await tankAreaRow.scrollIntoViewIfNeeded({ timeout: UI_TIMEOUT });
    await tankAreaRow.locator('mat-checkbox').click({ timeout: UI_TIMEOUT });
    await expect(tankAreaRow.locator('mat-checkbox input[type="checkbox"]'), `"${TANK_AREA}" is ticked`)
      .toBeChecked({ timeout: UI_TIMEOUT });
    const bound = waitForApiResponse(page, `PUT property-areas (bind ${TANK_AREA})`,
      r => isApi(r, 'PUT', PROPERTY_AREAS_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(bound);
    await bind.locator('#editPropertyAreasViewSaveBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await bound, `binding ${TANK_AREA} to ${property.name}`);
    await expect(bind).toHaveCount(0, { timeout: UI_TIMEOUT });

    // The tank, as an area rule of "03. Flydelag".
    const table = await openTankList(page);
    await page.locator('#ruleCreateBtn').click({ timeout: UI_TIMEOUT });
    const create = page.locator('mat-dialog-container');
    await fillInDialog(page, create.locator('#createAreaRulesString'), TANK);
    await create.locator('#areaRulesGenerateBtn').click({ timeout: UI_TIMEOUT });
    const save = create.locator('#areaRuleCreateSaveBtn');
    await expect(save).toBeEnabled({ timeout: UI_TIMEOUT });
    const created = waitForApiResponse(page, `POST area-rules ${TANK}`,
      r => isApi(r, 'POST', AREA_RULES_API), SLOW_API_TIMEOUT);
    const reread = waitForApiResponse(page, 'GET area-rules/index after the create',
      r => isApi(r, 'GET', AREA_RULES_INDEX_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(created, reread);
    await save.click({ timeout: UI_TIMEOUT });
    await okBody(await created, `making the tank ${TANK}`);
    await okBody(await reread, 'the area rules after the create');
    await expect(create).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(table.locator('.ruleName').filter({ hasText: TANK }), 'the tank list shows the tank')
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    tankMade = true;
  });

  test(`"${TANK}" is an outdoor area in "Områder" with "Flydelag" ticked`, async ({ page }) => {
    expect(tankMade, 'the test before made the tank').toBe(true);
    test.setTimeout(BUDGET.UI_TEST);
    await login(page);
    await openAreas(page);
    const row = await areaRow(page, TANK);
    tankAreaId = Number(await row.getAttribute('data-location-id', { timeout: UI_TIMEOUT }));
    expect(tankAreaId, 'the row carries its area id').toBeGreaterThan(0);
    await expect(row.locator('.location-kind'), 'a tank is an outdoor area').toHaveText(KIND_OUTDOOR_LABEL,
      { timeout: UI_TIMEOUT });
    const boxSelector = `#complianceLocationModule-${tankAreaId}-${MODULE_TANK_TASKS}`;
    await expect(row.locator(boxSelector), 'Flydelag is ticked on the tank\'s area').toBeChecked({ timeout: UI_TIMEOUT });
    // `has` is matched inside each label, so it takes a bare selector, not a locator rooted at the tree.
    await expect(row.locator('label').filter({ has: page.locator(boxSelector) }), 'the box is named "Flydelag"')
      .toHaveText(TEXT.tankTasks, { timeout: UI_TIMEOUT });
    await captureState(page, '36-shared-areas-tank-in-omraader');
  });

  test('a rename in "Områder" asks first and reaches the old screen\'s tank list', async ({ page }) => {
    expect(tankAreaId, 'the test before found the tank\'s area').toBeGreaterThan(0);
    test.setTimeout(BUDGET.RENAME_TEST);
    await login(page);
    const tree = await openAreas(page);
    await tree.locator(`#complianceLocationEdit-${tankAreaId}`).click({ timeout: UI_TIMEOUT });
    const name = tree.locator(`#complianceLocationEditName-${tankAreaId}`);
    await name.fill(TANK_RENAMED, { timeout: UI_TIMEOUT });
    await expect(name).toHaveValue(TANK_RENAMED, { timeout: UI_TIMEOUT });
    await tree.locator(`#complianceLocationEditSave-${tankAreaId}`).click({ timeout: UI_TIMEOUT });

    const confirm = tree.locator('#confirmTaskRenameDialog');
    await expect(confirm, 'a tank\'s rename asks first').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(confirm.locator('#confirmTaskRenameText')).toHaveText(TEXT.confirmRename, { timeout: UI_TIMEOUT });
    await expect(confirm.locator('#confirmTaskRenameCancel')).toHaveText(TEXT.cancel, { timeout: UI_TIMEOUT });
    await expect(confirm.locator('#confirmTaskRenameConfirm')).toHaveText(TEXT.rename, { timeout: UI_TIMEOUT });
    await captureState(page, '37-tank-rename-confirm');

    // The rename redeploys the tank's task to the property's workers: SDK-backed.
    const put = waitForApiResponse(page, `PUT locations/${tankAreaId}`,
      r => isApi(r, 'PUT', `${MODULE_API}/locations/${tankAreaId}`), SLOW_API_TIMEOUT);
    const reread = waitForApiResponse(page, 'GET the places after the rename',
      r => isApi(r, 'GET', propertyLocationsApi(propertyId)), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(put, reread);
    await confirm.locator('#confirmTaskRenameConfirm').click({ timeout: UI_TIMEOUT });
    const response = await put;
    expect(JSON.parse(response.request().postData() ?? '{}'), 'the confirmed rename says so')
      .toEqual({ parentId: null, name: TANK_RENAMED, sortOrder: expect.any(Number), confirmTaskRename: true });
    await okBody(response, `renaming ${TANK} to ${TANK_RENAMED}`);
    await okBody(await reread, 'the places after the rename');
    await expect(confirm).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(tree.locator('#complianceLocationsError')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await areaRow(page, TANK_RENAMED);

    const table = await openTankList(page);
    await expect(table.locator('.ruleName').filter({ hasText: TANK_RENAMED }), 'the tank list shows the new name')
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(table.locator('.ruleName').filter({ hasText: new RegExp(`^\\s*${TANK}\\s*$`) }),
      'and not the old one').toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureState(page, '38-tank-renamed-in-area-rules');
  });
});
