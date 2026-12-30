import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { propertyLocationsApi } from '../zn/compliance-control-sets.helpers';
import { MODULE_API, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { ENSURE_API } from './compliance-grupper.helpers';
import { DEFAULT_ROLE_KEY, createWorkerViaApi, workerRoles } from './compliance-medarbejdere.helpers';

/**
 * Steps EM-1 and EM-7 of the Ejendomme/Medarbejdere design plan (shard zp).
 *
 * EM-1, Ejendomme › Oversigt: the search, the postcodes and "Viser x af y" in one row without labels; Ejendom sorted
 * A–Å with an arrow that turns the order around; a bold name, and the whole row opens the card; the green "Klar" on a
 * property that meets all five items. Setup makes that property through the API: stamdata (address, CHR, CVR), one
 * typed area, a worker with access who is in Miljøteam, and a rollout of an empty control set that covers it.
 *
 * EM-7, Ejendomme › Områder: plural headings, one header row, the add row inside the table frame.
 *
 * Screenshots go to the shard's artifact (captureNewPage) for the before/after page.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, the property, Miljøteam and the worker (SDK-backed, 60 s each), and five plain calls: 7 min.
  SETUP: 420000,
  // Sign-in, the page (one read) and one search or one click: 3 min.
  PAGE: 180000,
  // Token and two plain deletes: 3 min.
  TEARDOWN: 180000,
} as const;

const PROPERTIES_API = `${MODULE_API}/properties`;
const AREA_TYPES_API = `${MODULE_API}/area-types`;
const SETS_API = `${MODULE_API}/sets`;
const ROLLOUTS_API = `${MODULE_API}/rollouts`;
const PROPERTIES_PATH = `/plugins/${PLUGIN}/compliance-module/properties`;
const AREAS_PATH = `/plugins/${PLUGIN}/compliance-module/areas`;
const KIND_STABLE = 1;
const MODULE_COMPLIANCE = 1;
const KINDS = [1, 2, 3];

// This run's own numbers and names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const digits = (n: number) => Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
// A five-digit CHR: no CHR lookup is made.
const PROPERTY = { street: `Klarvej ${STAMP}`, zipCode: '6600', city: 'Vejen', chr: digits(5), cvr: digits(8) };
const NAME = `${PROPERTY.street}, ${PROPERTY.zipCode} ${PROPERTY.city}`;
const TYPE_NAME = `EM1 stald ${STAMP}`;

let propertyId = 0;
let typeId = 0;
let areaId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/** Opens the overview and waits for its list; returns the list's items. */
async function openOverview(page: Page): Promise<any[]> {
  await leaveCurrentDocument(page);
  const list = waitForApiResponse(page, 'GET compliance-module/properties (the page opens)',
    r => isApi(r, 'GET', PROPERTIES_API), API_TIMEOUT);
  ignoreUnhandledRejections(list);
  await page.goto(`${BASE_URL}${PROPERTIES_PATH}`, { timeout: API_TIMEOUT });
  return (await okBody(await list, 'the properties')).model.items;
}

const shownIds = async (page: Page) => (await page.locator('#compliancePropertiesTable tbody tr[data-property-id]')
  .evaluateAll(rows => rows.map(r => Number((r as HTMLElement).dataset.propertyId))));

test.describe.serial('Ejendomme Oversigt and Områder (EM-1, EM-7)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    // Stamdata.
    propertyId = (await callOk(request, 'POST', PROPERTIES_API, token, 'creating the ready property', {
      data: { street: PROPERTY.street, zipCode: PROPERTY.zipCode, city: PROPERTY.city, name: NAME, chr: PROPERTY.chr,
        cvr: PROPERTY.cvr, ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    })).model.id;
    // Stalde og områder: one typed area.
    typeId = (await callOk(request, 'POST', AREA_TYPES_API, token, `creating the area type ${TYPE_NAME}`, {
      data: { name: TYPE_NAME, kind: KIND_STABLE, color: null, modules: [MODULE_COMPLIANCE] },
    })).model;
    areaId = (await callOk(request, 'POST', propertyLocationsApi(propertyId), token, `creating the area ${TYPE_NAME}`, {
      data: { parentId: null, kind: KIND_STABLE, name: TYPE_NAME, areaTypeId: typeId },
    })).model;
    // Medarbejdere and Miljøteam: one worker with access, in Miljøteam.
    const miljoeteam = (await callOk(request, 'POST', ENSURE_API, token, 'ensuring Miljøteam', {
      data: { repair: false },
      timeout: SLOW_API_TIMEOUT,
    })).model?.tagId;
    expect(miljoeteam, 'Miljøteam exists').toBeGreaterThan(0);
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    await createWorkerViaApi(request, token, {
      firstName: 'Klara', lastName: `Klar ${STAMP}`, employeeNo: `7${STAMP}`, phoneNumber: `6${digits(7)}`, email: '',
      languageCode: 'da', roleId, hireDate: '2026-02-01', referencePeriodMonths: 12, propertyIds: [propertyId],
      tagIds: [miljoeteam],
    });
    // Kontroller: a rollout of an empty set that covers the property (no run: nothing is sent to a device).
    const setId = (await callOk(request, 'POST', SETS_API, token, 'creating the control set', {
      data: { name: `EM1 kontrol ${STAMP}`, description: null },
    })).model;
    await callOk(request, 'POST', ROLLOUTS_API, token, 'creating the rollout', {
      data: { controlSetId: setId, name: `EM1 udrulning ${STAMP}`, defaultStartDate: new Date().toISOString().slice(0, 10),
        defaultWorkerTagId: miljoeteam, startHour: 8, duration: 1, properties: [{ propertyId, workerTagId: null }] },
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // The area type is customer-wide: take it and its area away, so other zp specs do not see them. The property, the
    // worker, the set and the rollout are this run's own (stamped names) and stay, as in the other zp specs.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    if (areaId) {
      await callOk(request, 'DELETE', `${MODULE_API}/locations/${areaId}?closeControls=false`, token,
        `deleting the area ${TYPE_NAME}`);
    }
    if (typeId) {
      await callOk(request, 'DELETE', `${AREA_TYPES_API}/${typeId}`, token, `deleting the area type ${TYPE_NAME}`);
    }
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('EM-1: one toolbar row without labels; Ejendom sorted A–Å, and the arrow turns it around', async ({ page }) => {
    test.setTimeout(BUDGET.PAGE);
    const items = await openOverview(page);

    const filters = page.locator('#compliancePropertiesFilters');
    await expect(filters.locator('label'), 'no labels above the fields').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertiesSearch')).toHaveAttribute('placeholder', 'Søg adresse, CHR eller CVR',
      { timeout: UI_TIMEOUT });
    await expect(filters.locator('#compliancePropertiesShowing'), 'the counter is in the same row')
      .toHaveText(`Viser ${items.length} af ${items.length} ejendomme`, { timeout: UI_TIMEOUT });
    const header = page.locator('#compliancePropertiesTable th[aria-sort]');
    await expect(header).toHaveAttribute('aria-sort', 'ascending', { timeout: UI_TIMEOUT });
    await expect.poll(() => shownIds(page), { timeout: UI_TIMEOUT }).toEqual(items.map(x => x.id));
    await captureNewPage(page, 'em1-01-oversigt');

    await page.locator('#compliancePropertiesSortName').click({ timeout: UI_TIMEOUT });
    await expect(header).toHaveAttribute('aria-sort', 'descending', { timeout: UI_TIMEOUT });
    await expect.poll(() => shownIds(page), { timeout: UI_TIMEOUT }).toEqual(items.map(x => x.id).reverse());
  });

  test('EM-1: a property that meets all five items shows the green "Klar"; a click on its row opens the card',
    async ({ page }) => {
      test.setTimeout(BUDGET.PAGE);
      await openOverview(page);
      const searched = waitForApiResponse(page, `GET compliance-module/properties (search ${STAMP})`,
        r => isApi(r, 'GET', PROPERTIES_API) && new URL(r.url()).searchParams.get('search') === PROPERTY.street,
        API_TIMEOUT);
      ignoreUnhandledRejections(searched);
      await page.locator('#compliancePropertiesSearch').fill(PROPERTY.street, { timeout: UI_TIMEOUT });
      const row = (await okBody(await searched, `the properties matching ${PROPERTY.street}`)).model.items
        .find((x: any) => x.id === propertyId);
      expect(row, 'the run\'s property is listed').toBeTruthy();
      expect([row.readyCount, row.readyTotal], 'the property meets all five items').toEqual([5, 5]);

      const tr = page.locator(`#compliancePropertiesTable tbody tr[data-property-id="${propertyId}"]`);
      const chip = tr.locator('.compliancePropertyReady');
      await expect(chip).toHaveText('Klar', { timeout: UI_TIMEOUT });
      await expect(chip).toHaveClass(/\btag-green\b/, { timeout: UI_TIMEOUT });
      await expect(tr.locator('.compliancePropertyName')).toHaveText(NAME, { timeout: UI_TIMEOUT });
      await expect(tr.locator('a.compliancePropertyName'), 'the name is not a link').toHaveCount(0, { timeout: UI_TIMEOUT });
      await captureNewPage(page, 'em1-02-klar');

      await tr.locator('.compliancePropertyCvr').click({ timeout: UI_TIMEOUT });
      await expect(page).toHaveURL(new RegExp(`${PROPERTIES_PATH}/${propertyId}$`), { timeout: UI_TIMEOUT });
    });

  test('EM-7: Områder has plural headings, one header row and the add row inside the frame', async ({ page }) => {
    test.setTimeout(BUDGET.PAGE);
    await leaveCurrentDocument(page);
    const types = waitForApiResponse(page, 'GET compliance-module/area-types', r => isApi(r, 'GET', AREA_TYPES_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(types);
    await page.goto(`${BASE_URL}${AREAS_PATH}`, { timeout: API_TIMEOUT });
    await okBody(await types, 'the area types');

    const headings = KINDS.map(kind => page.locator(`#complianceAreaTypes-${kind} h3`));
    for (const [i, text] of ['Stalde', 'Rum', 'Udendørs'].entries()) {
      await expect(headings[i]).toHaveText(text, { timeout: UI_TIMEOUT });
    }
    for (const kind of KINDS) {
      const frame = page.locator(`#complianceAreaTypes-${kind} .table-scroll`);
      await expect(frame.locator('thead tr'), `one header row (kind ${kind})`).toHaveCount(1, { timeout: UI_TIMEOUT });
      await expect(frame.locator(`#complianceAreaTypeNewName-${kind}`), `the add row is in the frame (kind ${kind})`)
        .toBeVisible({ timeout: UI_TIMEOUT });
      // René, 30.12.2026 (OMR-tilfoej): Tilføj is always enabled, as Skallen.
      await expect(frame.locator(`#complianceAreaTypeAdd-${kind}`)).toBeEnabled({ timeout: UI_TIMEOUT });
    }
    await expect(page.locator(`tr[data-area-type-id="${typeId}"]`), 'the run\'s type is listed under Stalde')
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em7-01-omraader');

    // An empty name and a taken one (compared without case) are answered next to Tilføj, in the browser.
    const add = page.locator(`#complianceAreaTypeAdd-${KIND_STABLE}`);
    const message = page.locator(`#complianceAreaTypeAddMessage-${KIND_STABLE}`);
    await add.click({ timeout: UI_TIMEOUT });
    await expect(message).toHaveText('Skriv et navn.', { timeout: UI_TIMEOUT });
    await expect(message).toHaveClass(/compliance-area-types__msg--error/, { timeout: UI_TIMEOUT });
    await page.locator(`#complianceAreaTypeNewName-${KIND_STABLE}`).fill(TYPE_NAME.toUpperCase(), { timeout: UI_TIMEOUT });
    await add.click({ timeout: UI_TIMEOUT });
    await expect(message).toHaveText(`Findes allerede: ${TYPE_NAME}`, { timeout: UI_TIMEOUT });
    const style = await message.evaluate(e => ({ size: getComputedStyle(e).fontSize }));
    expect(style.size, "Skallen's 12.5px message").toBe('12.5px');
    await captureNewPage(page, 'em7-02-tilfoej-findes');
  });
});
