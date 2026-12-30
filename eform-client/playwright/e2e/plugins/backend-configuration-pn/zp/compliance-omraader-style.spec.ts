import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, PLUGIN, STATUS_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * Ejendomme › Områder in Skallen's look (adm/omraader.html), shard zp. The page's own behaviour is covered by
 * zn/compliance-shared-area-types.spec.ts; this spec reads the computed styles only:
 * - the headers: sentence case, a 2px primary line under them;
 * - the module columns: 80px wide, at the same x in Stalde, Rum and Udendørs;
 * - the module tick 18px and blue when ticked, the colour swatches 16px round ("Ingen farve" one of them);
 * - Slet outlined in the alert colour, Tilføj filled primary with its icon, the add row on --bg.
 *
 * Screenshots go to the shard's artifact (captureNewPage) for the before/after page.
 */

const BUDGET = {
  // Token, the switch and one plain create: 2 min.
  SETUP: 120000,
  // Sign-in, the page (one read) and the reads of the styles: 3 min.
  PAGE: 180000,
  // Token and one plain delete: 2 min.
  TEARDOWN: 120000,
} as const;

const AREA_TYPES_API = `${MODULE_API}/area-types`;
const AREAS_PATH = `/plugins/${PLUGIN}/compliance-module/areas`;
const KIND_STABLE = 1;
const KINDS = [1, 2, 3];
const MODULE_COMPLIANCE = 1;
const PRIMARY = 'rgb(11, 87, 208)';
const ALERT = 'rgb(179, 38, 30)';
const BG = 'rgb(248, 250, 253)';
const SURFACE = 'rgb(255, 255, 255)';

// This run's own name: the shard's database is shared by every zp spec.
const TYPE_NAME = `Omr stil ${`${Date.now()}`.slice(-6)}`;
let typeId = 0;

async function openAreas(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
  await leaveCurrentDocument(page);
  const types = waitForApiResponse(page, 'GET compliance-module/area-types', r => isApi(r, 'GET', AREA_TYPES_API),
    API_TIMEOUT);
  ignoreUnhandledRejections(types);
  await page.goto(`${BASE_URL}${AREAS_PATH}`, { timeout: API_TIMEOUT });
  await okBody(await types, 'the area types');
  await expect(page.locator(`tr[data-area-type-id="${typeId}"]`), 'the run\'s type is listed under Stalde')
    .toHaveCount(1, { timeout: UI_TIMEOUT });
}

test.describe.serial('Ejendomme › Områder in Skallen\'s look', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    // No property uses it, so its row has Slet as well as Afslut.
    typeId = (await callOk(request, 'POST', AREA_TYPES_API, token, `creating the area type ${TYPE_NAME}`, {
      data: { name: TYPE_NAME, kind: KIND_STABLE, color: null, modules: [MODULE_COMPLIANCE] },
    })).model;
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    if (typeId) {
      const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await callOk(request, 'DELETE', `${AREA_TYPES_API}/${typeId}`, token, `deleting the area type ${TYPE_NAME}`);
    }
  });

  test('headers, module columns, ticks, swatches and buttons have Skallen\'s styles', async ({ page }) => {
    test.setTimeout(BUDGET.PAGE);
    await openAreas(page);
    const panel = page.locator('#complianceAreaTypesPanel');

    // Headers: sentence case, 2px primary line.
    const headers = await panel.locator('.compliance-area-types__table thead th').evaluateAll(ths => ths.map(th => {
      const s = getComputedStyle(th);
      return { transform: s.textTransform, width: s.borderBottomWidth, style: s.borderBottomStyle,
        color: s.borderBottomColor };
    }));
    expect(headers.length, 'six header cells in each of the three tables').toBe(18);
    for (const h of headers) {
      expect(h).toEqual({ transform: 'none', width: '2px', style: 'solid', color: PRIMARY });
    }

    // Module columns: 80px, the same x in every table.
    const columns = await Promise.all(KINDS.map(kind => panel
      .locator(`#complianceAreaTypes-${kind} thead th.compliance-area-types__app`)
      .evaluateAll(ths => ths.map(th => {
        const r = th.getBoundingClientRect();
        return { x: Math.round(r.x), width: Math.round(r.width) };
      }))));
    for (const [i, kind] of KINDS.entries()) {
      expect(columns[i].length, `two module columns (kind ${kind})`).toBe(2);
      expect(columns[i].map(c => c.width), `80px module columns (kind ${kind})`).toEqual([80, 80]);
      expect(columns[i].map(c => c.x), `the module columns line up with Stalde's (kind ${kind})`)
        .toEqual(columns[0].map(c => c.x));
    }
    const icon = await panel.locator(`#complianceAreaTypes-${KIND_STABLE} thead th.compliance-area-types__app`)
      .nth(0).locator('.compliance-area-types__app-icon')
      .evaluate(e => { const s = getComputedStyle(e); return { display: s.display, size: s.fontSize, color: s.color }; });
    expect(icon, 'the module icon sits on its own line above the label').toEqual({ display: 'block', size: '18px',
      color: PRIMARY });

    // Tick (the shared .compliance-tick): 18px here, primary when ticked.
    const row = panel.locator(`tr[data-area-type-id="${typeId}"]`);
    const tick = await row.locator(`#complianceAreaTypeModule-${typeId}-${MODULE_COMPLIANCE}`).evaluate(e => {
      const r = e.getBoundingClientRect();
      return { width: Math.round(r.width), height: Math.round(r.height), checked: (e as HTMLInputElement).checked,
        bg: getComputedStyle(e).backgroundColor };
    });
    expect(tick).toEqual({ width: 18, height: 18, checked: true, bg: PRIMARY });

    // Swatches: 16px round, "Ingen farve" among them.
    const swatches = await row.locator('.compliance-area-types__swatch').evaluateAll(els => els.map(e => {
      const r = e.getBoundingClientRect();
      return { id: e.id, width: Math.round(r.width), height: Math.round(r.height),
        radius: getComputedStyle(e).borderRadius };
    }));
    expect(swatches.length, 'eight colours and Ingen farve').toBe(9);
    expect(swatches.at(-1)!.id).toBe(`complianceAreaTypeColor-${typeId}-none`);
    for (const s of swatches) {
      expect({ width: s.width, height: s.height, radius: s.radius }, s.id).toEqual({ width: 16, height: 16,
        radius: '50%' });
    }
    await expect(row.locator(`#complianceAreaTypeColor-${typeId}-none`), 'the type has no colour: Ingen farve is chosen')
      .toHaveClass(/compliance-area-types__swatch--selected/, { timeout: UI_TIMEOUT });

    // Afslut and Slet: outlined, 32px; Slet in the alert colour.
    const button = (selector: string) => row.locator(selector).evaluate(e => {
      const s = getComputedStyle(e);
      return { height: Math.round(e.getBoundingClientRect().height), color: s.color, bg: s.backgroundColor,
        border: s.borderTopWidth };
    });
    const close = await button(`#complianceAreaTypeClose-${typeId}`);
    const del = await button(`#complianceAreaTypeDelete-${typeId}`);
    expect(close).toEqual({ height: 32, color: PRIMARY, bg: SURFACE, border: '1px' });
    expect(del).toEqual({ height: 32, color: ALERT, bg: SURFACE, border: '1px' });

    // The add row on --bg; Tilføj filled primary with its icon.
    const addRow = await panel.locator(`#complianceAreaTypeAddRow-${KIND_STABLE}`)
      .evaluate(e => getComputedStyle(e).backgroundColor);
    expect(addRow).toBe(BG);
    const add = panel.locator(`#complianceAreaTypeAdd-${KIND_STABLE}`);
    await expect(add.locator('mat-icon')).toHaveText('add', { timeout: UI_TIMEOUT });
    expect(await add.evaluate(e => getComputedStyle(e).backgroundColor)).toBe(PRIMARY);

    await captureNewPage(page, 'omr-01-omraader');
    await panel.locator(`#complianceAreaTypes-${KIND_STABLE}`).screenshot({
      path: 'playwright-results/compliance-ejendomme/omr-02-stalde.png', timeout: UI_TIMEOUT });
  });
});
