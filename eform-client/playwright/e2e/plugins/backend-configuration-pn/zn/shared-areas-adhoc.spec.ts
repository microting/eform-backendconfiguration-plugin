import { Locator, Page, expect, test } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk } from '../archive-api-helpers';
import { BackendConfigurationAdhocPage } from '../BackendConfigurationAdhoc.page';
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
 * "Brug fælles områder i Adhoc og flydelag" (roadmap step R4, Compliance part 6, release 6c), shard zn: an Adhoc area
 * made in the Adhoc area dialog while the switch is off becomes a shared area once "Fælles områder" (reached from
 * "Områder") is turned on through its confirm dialog. It then shows in "Compliance (ny)" › "Områder" with "Adhoc"
 * ticked, and the Adhoc area picker still lists it.
 *
 * Setup turns the "Compliance (ny)" module on, makes sure the shared areas switch starts off and makes a property
 * through the Properties page. Teardown turns the switch off and then the module (the switch answers 404 without the
 * module), with a fresh token. Off is lossless: the areas stay, and no later spec of the shard reads this property.
 * This file sorts after the compliance-* specs of the shard, so the -off ones have already run with the module off.
 * The tests build on each other, so they run serially. Names carry a random suffix: the shard shares one database.
 * Texts are Danish, the admin's language.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute; API_TIMEOUT 30 s;
// SLOW_API_TIMEOUT 60 s for SDK-backed calls), so a hang is named by its own wait long before the budget ends.
const BUDGET = {
  // The module switch (SLOW_API_TIMEOUT) and its read-back, the shared areas switch off, sign-in 1 min, a property
  // through its dialog and list 2 min: 5 min.
  SETUP: 300000,
  // A token, the shared areas switch off and the module off (SLOW_API_TIMEOUT each) and the read-back: 3 min.
  TEARDOWN: 180000,
  // Sign-in 1 min, the Adhoc page, the property pick, the dialog and its POST: 3 min.
  ADHOC_TEST: 180000,
  // Sign-in 1 min, "Områder" and its reads, the settings page, the preview, and the run (SWITCH_RUN_TIMEOUT): 5 min.
  SWITCH_TEST: 300000,
  // Sign-in 1 min, a page and its reads (or the Adhoc panel and its area read): 3 min.
  UI_TEST: 180000,
} as const;

/**
 * Turning the switch on links every live property's Adhoc areas and slurry tanks inside the request (no SDK call),
 * and the shard's database holds the properties of every spec before this one: twice SLOW_API_TIMEOUT.
 */
const SWITCH_RUN_TIMEOUT = 2 * SLOW_API_TIMEOUT;

const PLUGIN_URL = '/plugins/backend-configuration-pn';
const AREAS_URL = `${PLUGIN_URL}/compliance-module/areas`;
const ADHOC_URL = `${PLUGIN_URL}/adhoc-tasks`;
const SWITCH_API = `${MODULE_API}/shared-areas/switch`;
const PREVIEW_API = `${SWITCH_API}/preview`;
const ADHOC_AREAS_API = '/api/backend-configuration-pn/adhoc/areas';

/** LocationModule.Adhoc (Microting.EformBackendConfigurationBase). */
const MODULE_ADHOC = 5;

const TEXT = {
  sharedAreas: 'Fælles områder',
  toggle: 'Brug fælles områder i Adhoc og flydelag',
  help: 'Adhoc-områder og gyllebeholdere bliver til ejendommens fælles områder. Eksisterende opgaver beholder deres ' +
    'område og navn.',
  onTitle: 'Slå fælles områder til?',
  turnOn: 'Slå til',
  cancel: 'Annullér',
  adhoc: 'Adhoc',
};

const rand = generateRandmString(6);
const property = {
  name: `SA-Adhoc-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '1234567',
};
/** Made in the Adhoc area dialog while the switch is off. */
const ADHOC_AREA = `Vaerksted-${rand}`;

let propertyId = 0;
let adhocAreaMade = false;
let switchedOn = false;

async function login(page: Page): Promise<void> {
  await page.goto(BASE_URL, { timeout: API_TIMEOUT });
  await new LoginPage(page).login();
}

/**
 * The "Adhoc overblik" page by URL, with the property picked in its filter, and the names of the property's Adhoc
 * areas as that pick read them (ListAreas). The page reads them once per property and the task panel reuses them.
 */
async function openAdhoc(page: Page): Promise<{ adhoc: BackendConfigurationAdhocPage; areaNames: string[] }> {
  await leaveCurrentDocument(page);
  await page.goto(`${BASE_URL}${ADHOC_URL}`, { timeout: API_TIMEOUT });
  const adhoc = new BackendConfigurationAdhocPage(page);
  await expect(adhoc.mainListView()).toBeVisible({ timeout: API_TIMEOUT });
  const areasRead = waitForApiResponse(page, `GET adhoc/areas of ${property.name}`,
    r => isApi(r, 'GET', ADHOC_AREAS_API) && new URL(r.url()).searchParams.get('propertyId') === String(propertyId),
    API_TIMEOUT);
  ignoreUnhandledRejections(areasRead);
  await adhoc.selectPropertyFilter(property.name);
  const body = await okBody(await areasRead, `the Adhoc areas of ${property.name}`);
  return { adhoc, areaNames: (body.model ?? []).map((a: { name: string }) => a.name) };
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

test.describe('Shared areas in Adhoc, switched on from "Fælles områder"', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      // The switch starts off, so the area below is made the way an Adhoc user makes one today.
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

  test('an Adhoc area is made in the Adhoc area dialog while the switch is off', async ({ page }) => {
    expect(propertyId, 'the setup made the property').toBeGreaterThan(0);
    test.setTimeout(BUDGET.ADHOC_TEST);
    await login(page);
    const { areaNames } = await openAdhoc(page);
    expect(areaNames, 'the new property has no Adhoc area of that name yet').not.toContain(ADHOC_AREA);
    const create = page.locator('#adhocToolbarAreaCreateBtn');
    await expect(create, 'the area button is enabled once a property is picked').toBeEnabled({ timeout: UI_TIMEOUT });
    await create.click({ timeout: UI_TIMEOUT });
    const textarea = page.locator('mat-dialog-container #adhocAreaCreateTextarea');
    await fillInDialog(page, textarea, ADHOC_AREA);
    const save = page.locator('mat-dialog-container #adhocAreaCreateSaveBtn');
    await expect(save).toBeEnabled({ timeout: UI_TIMEOUT });
    const posted = waitForApiResponse(page, `POST adhoc/areas ${ADHOC_AREA}`,
      r => isApi(r, 'POST', ADHOC_AREAS_API), API_TIMEOUT);
    ignoreUnhandledRejections(posted);
    await save.click({ timeout: UI_TIMEOUT });
    const body = await okBody(await posted, `making the Adhoc area ${ADHOC_AREA}`);
    expect((body.model ?? []).map((a: { name: string }) => a.name), 'the answer lists the new area')
      .toContain(ADHOC_AREA);
    await expect(textarea, 'the dialog closes').toHaveCount(0, { timeout: UI_TIMEOUT });
    adhocAreaMade = true;
  });

  test('"Fælles områder" is reached from "Områder" and turned on through its confirm dialog', async ({ page }) => {
    expect(adhocAreaMade, 'the test before made the Adhoc area').toBe(true);
    test.setTimeout(BUDGET.SWITCH_TEST);
    await login(page);
    await openAreas(page);

    const read = waitForApiResponse(page, 'GET shared-areas/switch', r => isApi(r, 'GET', SWITCH_API), API_TIMEOUT);
    ignoreUnhandledRejections(read);
    await page.locator('#sharedAreasSettingsLink').click({ timeout: UI_TIMEOUT });
    await okBody(await read, 'the shared areas switch');
    await expect(page.locator('#sharedAreasSettingsTitle')).toHaveText(TEXT.sharedAreas, { timeout: UI_TIMEOUT });
    const section = page.locator('#sharedAreasSwitchSection');
    const toggle = section.locator('#sharedAreasSwitchToggle button[role="switch"]');
    await expect(section.locator('#sharedAreasSwitchToggle')).toContainText(TEXT.toggle, { timeout: UI_TIMEOUT });
    await expect(section.locator('#sharedAreasSwitchHelp')).toHaveText(TEXT.help, { timeout: UI_TIMEOUT });
    await expect(toggle, 'the switch starts off').toHaveAttribute('aria-checked', 'false', { timeout: UI_TIMEOUT });
    await expect(toggle).toBeEnabled({ timeout: UI_TIMEOUT });
    await expect(section.locator('#sharedAreasSwitchLastRun'), 'no run yet on this page').toHaveCount(0,
      { timeout: UI_TIMEOUT });
    await captureState(page, '32-shared-areas-switch-off');

    const preview = waitForApiResponse(page, 'GET shared-areas/switch/preview',
      r => isApi(r, 'GET', PREVIEW_API), API_TIMEOUT);
    ignoreUnhandledRejections(preview);
    await toggle.click({ timeout: UI_TIMEOUT });
    await okBody(await preview, 'the switch preview');
    const dialog = page.locator('mat-dialog-container');
    await expect(dialog.locator('#sharedAreasSwitchDialogTitle')).toHaveText(TEXT.onTitle, { timeout: UI_TIMEOUT });
    // A new property with one Adhoc area of a new name and no tanks: nothing to link, one area to make.
    await expect(dialog.locator(`#sharedAreasSwitchPreview li[data-property-id="${propertyId}"]`),
      'the preview names the property').toHaveText(`${property.name}: 0 områder knyttes til eksisterende, 1 oprettes`,
      { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#sharedAreasSwitchCancel')).toHaveText(TEXT.cancel, { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#sharedAreasSwitchConfirm')).toHaveText(TEXT.turnOn, { timeout: UI_TIMEOUT });
    await expect(toggle, 'the switch stays off while it asks').toHaveAttribute('aria-checked', 'false',
      { timeout: UI_TIMEOUT });
    await captureState(page, '33-shared-areas-switch-confirm');

    const put = waitForApiResponse(page, 'PUT shared-areas/switch {enabled: true}',
      r => isApi(r, 'PUT', SWITCH_API), SWITCH_RUN_TIMEOUT);
    ignoreUnhandledRejections(put);
    await dialog.locator('#sharedAreasSwitchConfirm').click({ timeout: UI_TIMEOUT });
    const body = await okBody(await put, 'turning the shared areas switch on');
    expect(body.model?.enabled, 'the switch is on').toBe(true);
    const run = body.model?.lastRun;
    expect(run, 'the answer carries the run').toBeTruthy();
    expect(run.failed, `no property failed: ${run.errorText ?? ''}`).toBe(0);
    expect(run.created, 'at least this property\'s Adhoc area was made').toBeGreaterThanOrEqual(1);
    switchedOn = true;

    await expect(dialog).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(toggle, 'the switch reads on').toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await expect(section.locator('#sharedAreasSwitchLastRun'), 'the run is shown')
      .toHaveText(new RegExp(`^Senest slået til \\d\\d-\\d\\d-\\d{4} \\d\\d:\\d\\d: ${run.linked} knyttet, ` +
        `${run.created} oprettet$`), { timeout: UI_TIMEOUT });
    await expect(section.locator('#sharedAreasSwitchError')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('the Adhoc area shows in "Områder" with "Adhoc" ticked', async ({ page }) => {
    expect(switchedOn, 'the test before turned the switch on').toBe(true);
    test.setTimeout(BUDGET.UI_TEST);
    await login(page);
    const areas = await openAreas(page);
    const row = areas.locator('#complianceLocationsTable tbody tr').filter({
      has: page.locator('.location-name', { hasText: ADHOC_AREA }),
    });
    await expect(row, `one row named ${ADHOC_AREA}`).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(row.locator('.location-name')).toHaveText(ADHOC_AREA, { timeout: UI_TIMEOUT });
    const areaId = await row.getAttribute('data-location-id', { timeout: UI_TIMEOUT });
    expect(Number(areaId), 'the row carries its area id').toBeGreaterThan(0);
    const boxSelector = `#complianceLocationModule-${areaId}-${MODULE_ADHOC}`;
    await expect(row.locator(boxSelector), 'Adhoc is ticked on the area').toBeChecked({ timeout: UI_TIMEOUT });
    // `has` is matched inside each label, so it takes a bare selector, not a locator rooted at the tree.
    await expect(row.locator('label').filter({ has: page.locator(boxSelector) }), 'the box is named "Adhoc"')
      .toHaveText(TEXT.adhoc, { timeout: UI_TIMEOUT });
    await captureState(page, '34-shared-areas-adhoc-in-omraader');
  });

  test('the Adhoc area picker still lists the shared area', async ({ page }) => {
    expect(switchedOn, 'the switch test turned the switch on').toBe(true);
    test.setTimeout(BUDGET.UI_TEST);
    await login(page);
    const { adhoc, areaNames } = await openAdhoc(page);
    expect(areaNames, 'ListAreas returns the shared area').toContain(ADHOC_AREA);
    await adhoc.newTaskBtn().click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#adhocPanel[data-mode="create"]')).toBeVisible({ timeout: UI_TIMEOUT });
    await adhoc.selectPanelProperty(property.name);

    const picker = page.locator('#adhocPanel #adhocPanelArea');
    await picker.locator('.ng-arrow-wrapper').click({ timeout: UI_TIMEOUT });
    const dropdown = page.locator('ng-dropdown-panel');
    await expect(dropdown).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(dropdown.locator('.ng-option').filter({ hasText: ADHOC_AREA }), 'the picker lists the area once')
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await captureState(page, '35-adhoc-picker-shared');
    await picker.locator('.ng-arrow-wrapper').click({ timeout: UI_TIMEOUT });
    await expect(dropdown).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
