import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, PLUGIN, expectNotFound, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage, expectRouteRefused } from './compliance-ejendomme.helpers';
import { createGroupsPropertyViaApi } from './compliance-grupper.helpers';
import { DEFAULT_ROLE_KEY, createWorkerViaApi, workerRoles } from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R6 (phase 7c): the property card under Compliance (ny), end to end (shard zp).
 *
 * Setup switches the module on and makes, through the API, a property with a stable, a section below it and a room,
 * and one worker with access. The tests run serially: "Afslut" closes the stable (and its section) that "Genåbn"
 * then reopens. The last describe switches the module off and checks that the card and its API are refused; it
 * switches the module on again whatever happens. Screenshots of every tab go to the shard's artifact.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, a property and a worker (SDK-backed, 60 s each), the roles and three areas: 5 min.
  SETUP: 300000,
  // Token, the switch and its read-back: 3 min.
  TEARDOWN: 180000,
  // Sign-in, the card (five reads, 30 s each), a write and its reloads: 6 min.
  PAGE: 360000,
  // Sign-in, the switch off, the route check, three API reads and the switch on: 5 min.
  OFF: 300000,
} as const;

const PROPERTY_NAME = 'R6 Kortgården';
const STABLE = 'R6 Farestald';
const SECTION = 'R6 Sektion A';
const ROOM = 'R6 Kontor';
const KIND = { stable: 1, room: 2 } as const;
const COMPLIANCE = 1;

const CARD_PATH = (id: number) => `/plugins/${PLUGIN}/compliance-module/properties/${id}`;
const CARD_API = (id: number) => `${MODULE_API}/properties/${id}/card`;
const LOCATIONS_API = (id: number) => `${MODULE_API}/properties/${id}/locations`;

let token = '';
let propertyId = 0;
let stableId = 0;
let sectionId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/** Opens the card by URL (with `?tab=`) and waits for every read it makes on load. */
async function openCard(page: Page, tab?: string): Promise<void> {
  await leaveCurrentDocument(page);
  const reads = [
    [CARD_API(propertyId), 'the card'],
    [`${CARD_API(propertyId)}/closed-areas`, 'the closed areas'],
    [`${CARD_API(propertyId)}/controls`, 'the controls'],
    [LOCATIONS_API(propertyId), 'the open areas'],
    [`${MODULE_API}/workers`, 'the workers'],
  ].map(([pathname, what]) => {
    const wait = waitForApiResponse(page, `GET ${pathname} (${what})`, r => isApi(r, 'GET', pathname), API_TIMEOUT);
    ignoreUnhandledRejections(wait);
    return wait.then(r => okBody(r, what));
  });
  await page.goto(`${BASE_URL}${CARD_PATH(propertyId)}${tab ? `?tab=${tab}` : ''}`, { timeout: API_TIMEOUT });
  await Promise.all(reads);
  await expect(page.locator('#compliancePropertyCardName')).toHaveText(PROPERTY_NAME, { timeout: UI_TIMEOUT });
}

function areaRow(page: Page, table: string, id: number) {
  return page.locator(`${table} tbody tr[data-location-id="${id}"]`);
}

test.describe('Ejendomskort (Compliance (ny)), switched on', () => {
  test.describe.configure({ mode: 'serial', timeout: BUDGET.PAGE });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    // A CHR of its own: the old create refuses a second live property with the same CHR and CVR.
    propertyId = await createGroupsPropertyViaApi(request, token, PROPERTY_NAME, '54361');
    const area = async (parentId: number | null, kind: number, name: string): Promise<number> =>
      (await callOk(request, 'POST', LOCATIONS_API(propertyId), token, `creating area ${name}`, {
        data: { parentId, kind, name, modules: [COMPLIANCE] },
      })).model;
    stableId = await area(null, KIND.stable, STABLE);
    sectionId = await area(stableId, KIND.room, SECTION);
    await area(null, KIND.room, ROOM);
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    await createWorkerViaApi(request, token, {
      firstName: 'Karla', lastName: 'Kortsen', employeeNo: '6601', phoneNumber: '66112233', email: '',
      languageCode: 'da', roleId, hireDate: '2026-03-01', referencePeriodMonths: 12, propertyIds: [propertyId],
      tagIds: [],
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    await setComplianceModule(request, await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD), true);
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('the card shows the four tabs and the areas as a tree', async ({ page }) => {
    await openCard(page);

    await expect(page.locator('#compliancePropertyCardTabs .compliance-property-card-tab__label'))
      .toHaveText(['Stalde og områder', 'Medarbejdere', 'Kontroller', 'Stamdata'], { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardTabAreas')).toHaveAttribute('aria-selected', 'true', {
      timeout: UI_TIMEOUT,
    });
    await expect(areaRow(page, '#compliancePropertyCardAreasTable', stableId)).toHaveAttribute('data-depth', '0', {
      timeout: UI_TIMEOUT,
    });
    await expect(areaRow(page, '#compliancePropertyCardAreasTable', sectionId)).toHaveAttribute('data-depth', '1', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#compliancePropertyCardClosedToggle')).toHaveText('Afsluttede (0)', {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'r6-01-ejendomskort-stalde-og-omraader');
  });

  test('EM-3: the header row, the full-width "Klar til drift" card and underline tabs with counts', async ({ page }) => {
    await openCard(page);

    // "Redigér stamdata" sits on the title row, right of the name.
    const editBtn = page.locator('#compliancePropertyCardEditBtn');
    await expect(editBtn).toBeVisible({ timeout: UI_TIMEOUT });
    const title = await page.locator('#compliancePropertyCardTitle').boundingBox({ timeout: UI_TIMEOUT });
    const edit = await editBtn.boundingBox({ timeout: UI_TIMEOUT });
    expect(title && edit, 'the title and its button are on screen').toBeTruthy();
    expect(Math.abs((edit!.y + edit!.height / 2) - (title!.y + title!.height / 2)), 'one row').toBeLessThan(20);
    expect(edit!.x, 'the button is right of the name').toBeGreaterThan(title!.x + title!.width);
    await expect(page.locator('#compliancePropertyCardIdentity b').first()).toHaveText('54361', { timeout: UI_TIMEOUT });

    // "Klar til drift" is as wide as the tabs below it, not a small centred box.
    const box = page.locator('#compliancePropertyReadinessBox');
    await expect(box.locator('.compliancePropertyReadinessItem')).toHaveCount(5, { timeout: UI_TIMEOUT });
    const boxRect = await box.boundingBox({ timeout: UI_TIMEOUT });
    const tabsRect = await page.locator('#compliancePropertyCardTabs').boundingBox({ timeout: UI_TIMEOUT });
    expect(boxRect && tabsRect, 'the card and the tabs are on screen').toBeTruthy();
    expect(Math.abs(boxRect!.width - tabsRect!.width), 'the card fills the width').toBeLessThan(4);

    // Underline tabs with an icon and a count: 3 areas, 1 worker, 0 controls, nothing on Stamdata.
    const tabs = page.locator('#compliancePropertyCardTabs a');
    await expect(tabs.locator('mat-icon')).toHaveText(['location_on', 'group', 'fact_check', 'info'], {
      timeout: UI_TIMEOUT,
    });
    await expect(tabs.locator('.compliance-property-card-tab__count')).toHaveText(['3', '1', '0'], { timeout: UI_TIMEOUT });
    const current = page.locator('#compliancePropertyCardTabAreas');
    await expect(current).toHaveAttribute('aria-selected', 'true', { timeout: UI_TIMEOUT });
    await expect(current, 'underlined, not a filled pill').toHaveCSS('background-color', 'rgba(0, 0, 0, 0)', {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'em3-01-ejendomskort-header-klar-til-drift-tabs');
  });

  test('EM-5: Medarbejdere has Skallen\'s columns, Kontroller is one card, Stamdata is a grid', async ({ page }) => {
    await openCard(page, 'workers');
    await expect(page.locator('#compliancePropertyCardWorkersTable thead th'))
      .toHaveText(['Medarbejder', 'Initialer', 'Rolle', 'Grupper'], { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardWorkersTable tbody tr').filter({ hasText: 'Karla Kortsen' })
      .locator('td').last()).toHaveText('—', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em5-01-ejendomskort-medarbejdere');

    // Opened by address, so the screenshots show neither the tab's ripple nor its sliding underline.
    await openCard(page, 'controls');
    await expect(page.locator('#compliancePropertyCardControlsTitle')).toHaveText(`Compliance på ${PROPERTY_NAME}`, {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#compliancePropertyCardControls button'))
      .toHaveText(['Åbn Egenkontrol › Program', 'Åbn Status'], { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em5-02-ejendomskort-kontroller');

    await openCard(page, 'master-data');
    await expect(page.locator('#compliancePropertyCardMasterData dt'))
      .toHaveText(['Adresse', 'CHR-nr.', 'CVR-nr.', 'Ejer (organisation)'], { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardMasterData dl')).toHaveCSS('display', 'grid', { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardMasterEditBtn')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'em5-03-ejendomskort-stamdata');
  });

  test('Afslut moves the stable and its section to Afsluttede (2), and Genåbn brings them back', async ({ page }) => {
    await openCard(page);
    const closed = waitForApiResponse(page, `PUT shared-locations/${stableId}/close`,
      r => isApi(r, 'PUT', `${MODULE_API}/shared-locations/${stableId}/close`), API_TIMEOUT);
    const reloaded = waitForApiResponse(page, 'GET closed-areas after Afslut',
      r => isApi(r, 'GET', `${CARD_API(propertyId)}/closed-areas`), API_TIMEOUT);
    ignoreUnhandledRejections(closed, reloaded);
    await page.locator(`#compliancePropertyCardClose-${stableId}`).click({ timeout: UI_TIMEOUT });
    await okBody(await closed, 'Afslut');
    await okBody(await reloaded, 'the closed areas after Afslut');

    await expect(areaRow(page, '#compliancePropertyCardAreasTable', stableId), 'the stable leaves the open list')
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardClosedToggle')).toHaveText('Afsluttede (2)', {
      timeout: UI_TIMEOUT,
    });
    await page.locator('#compliancePropertyCardClosedToggle').click({ timeout: UI_TIMEOUT });
    await expect(page.locator(`#compliancePropertyCardReopen-${stableId}`)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator(`#compliancePropertyCardReopenBlocked-${sectionId}`))
      .toHaveText('Genåbn området ovenover først', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r6-02-ejendomskort-afsluttede');

    const reopened = waitForApiResponse(page, `PUT shared-locations/${stableId}/reopen`,
      r => isApi(r, 'PUT', `${MODULE_API}/shared-locations/${stableId}/reopen`), API_TIMEOUT);
    const after = waitForApiResponse(page, 'GET closed-areas after Genåbn',
      r => isApi(r, 'GET', `${CARD_API(propertyId)}/closed-areas`), API_TIMEOUT);
    ignoreUnhandledRejections(reopened, after);
    await page.locator(`#compliancePropertyCardReopen-${stableId}`).click({ timeout: UI_TIMEOUT });
    await okBody(await reopened, 'Genåbn');
    await okBody(await after, 'the closed areas after Genåbn');
    await expect(page.locator('#compliancePropertyCardNoClosed')).toBeVisible({ timeout: UI_TIMEOUT });
    // EM-4: "Afsluttede (n)" is a fold-out under the table; it counts again, it does not turn into "Åbne områder".
    await expect(page.locator('#compliancePropertyCardClosedToggle')).toHaveText('Afsluttede (0)', {
      timeout: UI_TIMEOUT,
    });
  });

  test('?tab= opens a tab and survives a reload; the other tabs show their data', async ({ page }) => {
    await openCard(page, 'workers');
    await expect(page.locator('#compliancePropertyCardTabWorkers')).toHaveAttribute('aria-selected', 'true', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#compliancePropertyCardWorkersTable tbody tr').filter({ hasText: 'Karla Kortsen' }))
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r6-03-ejendomskort-medarbejdere');

    await page.locator('#compliancePropertyCardTabControls').click({ timeout: UI_TIMEOUT });
    await expect(page).toHaveURL(/[?&]tab=controls\b/, { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardControlsSummary'))
      .toHaveText('0 aktive kontroller. Kontroller sættes op i Egenkontrol.', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r6-04-ejendomskort-kontroller');

    await openCard(page, 'master-data');
    await expect(page.locator('#compliancePropertyCardTabMasterData')).toHaveAttribute('aria-selected', 'true', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#compliancePropertyCardMasterAddress')).toHaveText('Testvej 11, 7200 Grindsted', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#compliancePropertyCardMasterChr')).toHaveText('54361', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r6-05-ejendomskort-stamdata');

    // "Redigér stamdata" is R7's dialog, opened on this property; cancelling it changes nothing.
    await page.locator('#compliancePropertyCardEditBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container #compliancePropertyStreet'), 'the dialog opens on the property')
      .toHaveValue('Testvej 11, 7200 Grindsted', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'r6-06-ejendomskort-rediger-stamdata');
    await page.locator('mat-dialog-container #compliancePropertyCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container'), 'the dialog closes').toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});

test.describe('Ejendomskort (Compliance (ny)), switched off', () => {
  test('the card and its API are refused', async ({ page }) => {
    test.setTimeout(BUDGET.OFF);
    expect(propertyId, 'the switched-on describe made the property').toBeGreaterThan(0);
    const offToken = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(page.request, offToken, false);
    try {
      await signIn(page);
      await expectRouteRefused(page, CARD_PATH(propertyId));
      for (const url of [CARD_API(propertyId), `${CARD_API(propertyId)}/closed-areas`, `${CARD_API(propertyId)}/controls`]) {
        await expectNotFound(page.request, offToken, url, `${url} while off`);
      }
    } finally {
      await setComplianceModule(page.request, offToken, true);
    }
  });
});
