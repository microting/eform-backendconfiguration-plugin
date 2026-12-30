import { test, expect, Locator, Page } from '@playwright/test';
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
 * - Afslut outlined (no Slet: René, 30.12.2026), Tilføj filled primary with its icon, the add row on --bg.
 * And René's decisions of 30.12.2026 against Skallen: the intro ends with the "Bruges i" sentence (OMR-lead), a saved
 * rename shows "Gemt – slår igennem alle steder" for 2 s (OMR-gemt), and each category has its own fold-out
 * "Afsluttede (n)" with one line and Genåbn per closed type (OMR-afsluttede).
 *
 * Screenshots go to the shard's artifact (captureNewPage) for the before/after page.
 */

const BUDGET = {
  // Token, the switch and one plain create: 2 min.
  SETUP: 120000,
  // Sign-in, the page (one read) and the reads of the styles: 3 min.
  PAGE: 180000,
  // Sign-in, the page, a rename, Afslut and Genåbn (three writes, each read again): 4 min.
  CHANGES: 240000,
  // Token and one plain delete: 2 min.
  TEARDOWN: 120000,
} as const;

const AREA_TYPES_API = `${MODULE_API}/area-types`;
const AREAS_PATH = `/plugins/${PLUGIN}/compliance-module/areas`;
const KIND_STABLE = 1;
const KINDS = [1, 2, 3];
const MODULE_COMPLIANCE = 1;
const PRIMARY = 'rgb(11, 87, 208)';
const BG = 'rgb(248, 250, 253)';
const SURFACE = 'rgb(255, 255, 255)';

// This run's own name: the shard's database is shared by every zp spec.
const TYPE_NAME = `Omr stil ${`${Date.now()}`.slice(-6)}`;
const RENAMED = `${TYPE_NAME} B`;
const LEAD = 'Jeres liste over stalde, rum og udendørs områder. Navnene her er dem, ejendommene vælger imellem på '
  + 'ejendomskortet – så hedder det samme sted det samme overalt. Bruges i er standard for alle ejendomme; en ejendom '
  + 'kan afvige. Kategorierne og listen over, hvor områder kan bruges, vedligeholdes af Microting.';
let typeId = 0;
/** The type Tilføj adds in the browser; deleted with the run's own type. */
const ADDED_NAME = `${TYPE_NAME} ny`;
let addedId = 0;

/** An outlined 32px button: Afslut and Genåbn. */
const OUTLINED = { height: 32, color: PRIMARY, bg: SURFACE, border: '1px' };
function outlined(button: Locator) {
  return button.evaluate(e => {
    const s = getComputedStyle(e);
    return { height: Math.round(e.getBoundingClientRect().height), color: s.color, bg: s.backgroundColor,
      border: s.borderTopWidth };
  });
}

/** One change on the panel: waits for its answer and for the list read again after it. */
async function panelChange(page: Page, what: string, method: string, path: string, act: () => Promise<void>) {
  const change = waitForApiResponse(page, what, r => isApi(r, method, path), API_TIMEOUT);
  const reread = waitForApiResponse(page, `GET area-types after ${what}`, r => isApi(r, 'GET', AREA_TYPES_API),
    API_TIMEOUT);
  ignoreUnhandledRejections(change, reread);
  await act();
  await okBody(await change, what);
  await okBody(await reread, `the area types after ${what}`);
}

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
    // No property uses it: before 30.12.2026 its row had Slet as well as Afslut.
    typeId = (await callOk(request, 'POST', AREA_TYPES_API, token, `creating the area type ${TYPE_NAME}`, {
      data: { name: TYPE_NAME, kind: KIND_STABLE, color: null, modules: [MODULE_COMPLIANCE] },
    })).model;
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    if (typeId) {
      await callOk(request, 'DELETE', `${AREA_TYPES_API}/${typeId}`, token, `deleting the area type ${TYPE_NAME}`);
    }
    if (addedId) {
      await callOk(request, 'DELETE', `${AREA_TYPES_API}/${addedId}`, token, `deleting the area type ${ADDED_NAME}`);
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

    // Afslut: outlined, 32px. René, 30.12.2026 (OMR-slet): no Slet, also on a type no property uses.
    expect(await outlined(row.locator(`#complianceAreaTypeClose-${typeId}`))).toEqual(OUTLINED);
    await expect(row.locator('td.actions-cell button'), 'Afslut is the only action of the row')
      .toHaveText([/Afslut/], { timeout: UI_TIMEOUT });
    await expect(panel.locator('[id^="complianceAreaTypeDelete-"]'), 'no Slet on the page').toHaveCount(0,
      { timeout: UI_TIMEOUT });

    // The add row on --bg; Tilføj filled primary with its icon.
    const addRow = await panel.locator(`#complianceAreaTypeAddRow-${KIND_STABLE}`)
      .evaluate(e => getComputedStyle(e).backgroundColor);
    expect(addRow).toBe(BG);
    const add = panel.locator(`#complianceAreaTypeAdd-${KIND_STABLE}`);
    await expect(add.locator('mat-icon')).toHaveText('add', { timeout: UI_TIMEOUT });
    expect(await add.evaluate(e => getComputedStyle(e).backgroundColor)).toBe(PRIMARY);

    // OMR-lead: Skallen's intro, ending with the "Bruges i" sentence.
    await expect(page.locator('#complianceAreasLead')).toHaveText(LEAD, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreasLead b'), 'the bold words as Skallen')
      .toHaveText(['stalde, rum og udendørs områder', 'Bruges i'], { timeout: UI_TIMEOUT });

    await captureNewPage(page, 'omr-01-omraader');
    await panel.locator(`#complianceAreaTypes-${KIND_STABLE}`).screenshot({
      path: 'playwright-results/compliance-ejendomme/omr-02-stalde.png', timeout: UI_TIMEOUT });
  });

  test('a saved rename shows "Gemt" for 2 s; Afslut moves the type to its category\'s "Afsluttede", Genåbn back',
    async ({ page }) => {
      test.setTimeout(BUDGET.CHANGES);
      await openAreas(page);
      const panel = page.locator('#complianceAreaTypesPanel');
      const stables = panel.locator(`#complianceAreaTypes-${KIND_STABLE}`);
      const row = stables.locator(`tr[data-area-type-id="${typeId}"]`);

      // OMR-gemt: "✓ Gemt – slår igennem alle steder" under the name, in Skallen's ok colour, gone after 2 s.
      const name = row.locator(`#complianceAreaTypeName-${typeId}`);
      await name.fill(RENAMED, { timeout: UI_TIMEOUT });
      const saved = row.locator(`#complianceAreaTypeSaved-${typeId}`);
      // "Gemt" shows on the PUT's answer and lasts 2 s: read it then, before waiting for the list read again.
      const renamed = waitForApiResponse(page, `PUT area-types/${typeId}`,
        r => isApi(r, 'PUT', `${AREA_TYPES_API}/${typeId}`), API_TIMEOUT);
      const reread = waitForApiResponse(page, 'GET area-types after the rename', r => isApi(r, 'GET', AREA_TYPES_API),
        API_TIMEOUT);
      ignoreUnhandledRejections(renamed, reread);
      await name.press('Enter', { timeout: UI_TIMEOUT });
      await okBody(await renamed, 'the rename');
      // Text and styles in one read of the page while "Gemt" is there: it lasts only 2 s, so a separate read could
      // find it gone. Null until it shows.
      const readSaved = () => page.evaluate(id => {
        const e = document.getElementById(id);
        if (!e) {
          return null;
        }
        const s = getComputedStyle(e);
        const probe = document.createElement('span');
        probe.style.color = 'color-mix(in srgb, var(--status-aktiv-bg) 75%, var(--md-on-surface))';
        e.appendChild(probe);
        const ok = getComputedStyle(probe).color;
        probe.remove();
        return { text: (e.textContent ?? '').replace(/\s+/g, ' ').trim(), size: s.fontSize, color: s.color, ok,
          icon: getComputedStyle(e.querySelector('mat-icon')!).fontSize };
      }, `complianceAreaTypeSaved-${typeId}`);
      let savedStyle: Awaited<ReturnType<typeof readSaved>> = null;
      await expect.poll(async () => (savedStyle = await readSaved()) !== null, {
        message: '"Gemt" shows after the rename', timeout: UI_TIMEOUT,
      }).toBe(true);
      expect(savedStyle!.text).toBe('check Gemt – slår igennem alle steder');
      expect(savedStyle!.size, 'Skallen .ok: 12.5px').toBe('12.5px');
      expect(savedStyle!.color, 'Skallen .ok colour').toBe(savedStyle!.ok);
      expect(savedStyle!.icon, 'a 15px check').toBe('15px');
      await row.screenshot({ path: 'playwright-results/compliance-ejendomme/omr-03-gemt.png', timeout: UI_TIMEOUT });
      await okBody(await reread, 'the area types after the rename');
      await expect(saved, '"Gemt" goes after 2 s').toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(name).toHaveValue(RENAMED, { timeout: UI_TIMEOUT });

      // OMR-afsluttede: Afslut puts the type in the fold-out under Stalde, one line with its date and Genåbn.
      await panelChange(page, `PUT area-types/${typeId}/close`, 'PUT', `${AREA_TYPES_API}/${typeId}/close`,
        () => row.locator(`#complianceAreaTypeClose-${typeId}`).click({ timeout: UI_TIMEOUT }));
      await expect(row, 'a closed type leaves the table').toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(panel.locator('#complianceAreaTypesClosedToggle'), 'no shared toggle any more').toHaveCount(0,
        { timeout: UI_TIMEOUT });
      const foldOut = stables.locator(`#complianceAreaTypesClosed-${KIND_STABLE}`);
      await expect(foldOut, 'folded in').not.toHaveAttribute('open', '', { timeout: UI_TIMEOUT });
      await expect(foldOut.locator('summary')).toHaveText(/^\s*Afsluttede \(\d+\)\s*$/, { timeout: UI_TIMEOUT });
      expect(await foldOut.evaluate(e => e.previousElementSibling?.classList.contains('table-scroll')),
        'the fold-out is under the Stalde table').toBe(true);
      const summary = await foldOut.locator('summary').evaluate(e => {
        const s = getComputedStyle(e);
        return { size: s.fontSize, cursor: s.cursor };
      });
      expect(summary, 'Skallen details.af summary').toEqual({ size: '13px', cursor: 'pointer' });
      await foldOut.locator('summary').click({ timeout: UI_TIMEOUT });
      const line = foldOut.locator(`[data-closed-area-type-id="${typeId}"]`);
      await expect(line.locator('b')).toHaveText(RENAMED, { timeout: UI_TIMEOUT });
      await expect(line.locator('.compliance-area-types__lille')).toHaveText(/^\s*afsluttet \d{2}-\d{2}-\d{4}\s*$/,
        { timeout: UI_TIMEOUT });
      const reopen = line.locator(`#complianceAreaTypeReopen-${typeId}`);
      await expect(reopen.locator('mat-icon')).toHaveText('undo', { timeout: UI_TIMEOUT });
      await expect(line.locator('button'), 'Genåbn is the only button: no Slet').toHaveText([/Genåbn/],
        { timeout: UI_TIMEOUT });
      expect(await outlined(reopen)).toEqual(OUTLINED);
      expect(await line.evaluate(e => getComputedStyle(e).display), 'one line').toBe('flex');
      await captureNewPage(page, 'omr-04-afsluttede');

      await panelChange(page, `PUT area-types/${typeId}/reopen`, 'PUT', `${AREA_TYPES_API}/${typeId}/reopen`,
        () => reopen.click({ timeout: UI_TIMEOUT }));
      await expect(row.locator(`#complianceAreaTypeName-${typeId}`), 'Genåbn puts it back in the table')
        .toHaveValue(RENAMED, { timeout: UI_TIMEOUT });
      await expect(line, 'and out of the fold-out').toHaveCount(0, { timeout: UI_TIMEOUT });
    });

  // René, 30.12.2026 (OMR-tilfoej): what was added is said next to Tilføj, as Skallen.
  test('Tilføj says "<navn> er tilføjet og kan nu vælges på ejendommene."', async ({ page }) => {
    test.setTimeout(BUDGET.CHANGES);
    await openAreas(page);
    const panel = page.locator('#complianceAreaTypesPanel');
    await panel.locator(`#complianceAreaTypeNewName-${KIND_STABLE}`).fill(ADDED_NAME, { timeout: UI_TIMEOUT });
    const created = waitForApiResponse(page, 'POST area-types', r => isApi(r, 'POST', AREA_TYPES_API), API_TIMEOUT);
    ignoreUnhandledRejections(created);
    await panel.locator(`#complianceAreaTypeAdd-${KIND_STABLE}`).click({ timeout: UI_TIMEOUT });
    addedId = (await okBody(await created, 'the add')).model;
    const message = panel.locator(`#complianceAreaTypeAddMessage-${KIND_STABLE}`);
    await expect(message).toHaveText(`${ADDED_NAME} er tilføjet og kan nu vælges på ejendommene.`,
      { timeout: UI_TIMEOUT });
    await expect(message).toHaveClass(/compliance-area-types__msg--added/, { timeout: UI_TIMEOUT });
    await expect(panel.locator(`#complianceAreaTypeName-${addedId}`)).toHaveValue(ADDED_NAME, { timeout: UI_TIMEOUT });
    await expect(panel.locator(`#complianceAreaTypeNewName-${KIND_STABLE}`)).toHaveValue('', { timeout: UI_TIMEOUT });
    const style = await message.evaluate(e => {
      const probe = document.createElement('span');
      probe.style.color = 'color-mix(in srgb, var(--status-aktiv-bg) 75%, var(--md-on-surface))';
      e.appendChild(probe);
      const ok = getComputedStyle(probe).color;
      probe.remove();
      return { size: getComputedStyle(e).fontSize, color: getComputedStyle(e).color, ok };
    });
    expect(style.size, 'Skallen .ok: 12.5px').toBe('12.5px');
    expect(style.color, 'Skallen .ok colour').toBe(style.ok);
    await captureNewPage(page, 'omr-05-tilfoejet');
  });
});
