import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT, leaveCurrentDocument, settleTransitions } from '../wait-helpers';
import { SCREENSHOT_DIR } from './compliance-control-sets.helpers';
import { PLUGIN, STATUS_API, SidebarEntry, setComplianceModule, sidebarEntries, waitForSidebar } from './compliance-module.helpers';

/**
 * M1 of the correction plan (shard zn, after compliance-module-templates.spec.ts, whose teardown leaves the module
 * off): with the "Compliance (ny)" switch on, the left menu has the module's own entries, Egenkontrol, Tjeklister,
 * Ejendomme ▸ (Oversigt, Opsætning, Områder) and Medarbejdere ▸ (Oversigt, Opsætning), in place of the single
 * "Compliance (ny)" link, and every one of them opens its page. Off, the menu is exactly the one before.
 *
 * The navigation-menu API gives a group's pages the group's E2EId, so the pages are found by their link. Expected
 * values are written out (EformBackendConfigurationPlugin.ComplianceModuleMenuEntries), labels in Danish.
 * Screenshots go to the compliance screenshot artifact for the before/after page.
 */

const ROOT = `/plugins/${PLUGIN}/compliance-module`;
const ID = (name: string) => `${PLUGIN}-compliance-${name}`;
const OLD_LINK_ID = `${PLUGIN}-compliance-module`;

interface MenuPage {
  label: string;
  href: string;
  /** An element only that page renders. */
  ready: string;
}

const EGENKONTROL: MenuPage = { label: 'Egenkontrol', href: `${ROOT}/program`, ready: '#complianceProgramTitle' };
const TJEKLISTER: MenuPage = { label: 'Tjeklister', href: `${ROOT}/templates`, ready: '#complianceTemplatesTitle' };
const GROUPS: { id: string; label: string; pages: MenuPage[] }[] = [
  {
    id: ID('ejendomme'),
    label: 'Ejendomme',
    pages: [
      { label: 'Oversigt', href: `${ROOT}/properties/overview`, ready: '#compliancePropertiesTitle' },
      { label: 'Opsætning', href: `${ROOT}/properties/setup`, ready: '#complianceAreaMatrixTitle' },
      { label: 'Områder', href: `${ROOT}/areas`, ready: '#complianceAreasTitle' },
    ],
  },
  {
    id: ID('medarbejdere'),
    label: 'Medarbejdere',
    pages: [
      { label: 'Oversigt', href: `${ROOT}/workers/overview`, ready: '#complianceWorkersTitle' },
      { label: 'Opsætning', href: `${ROOT}/workers/setup`, ready: '#complianceWorkerFunctionsTitle' },
    ],
  },
];
const ALL_LINKS = [EGENKONTROL, TJEKLISTER, ...GROUPS.flatMap(g => g.pages)].map(p => p.href);

// Sign-in (up to a minute and a half on a cold app), the switch (it publishes templates through the SDK) and seven
// page loads at API_TIMEOUT each: 8 minutes.
const MENU_TEST_TIMEOUT = 480000;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/** The sidebar entry of a group: its header, not its pages (which carry the same id). */
function groupHeader(page: Page, id: string) {
  return page.locator(`app-navigation mat-expansion-panel-header a#${id}`);
}

async function expandGroups(page: Page): Promise<void> {
  for (const group of GROUPS) {
    const firstPage = page.locator(`app-navigation a[href="${group.pages[0].href}"]`);
    // aria-expanded, not the page's visibility: a panel still opening would read as closed and be closed again.
    const header = page.locator(`app-navigation mat-expansion-panel-header:has(a#${group.id})`);
    if ((await header.getAttribute('aria-expanded', { timeout: UI_TIMEOUT })) !== 'true') {
      await groupHeader(page, group.id).click({ timeout: UI_TIMEOUT });
    }
    await expect(firstPage, `${group.label} opens`).toBeVisible({ timeout: UI_TIMEOUT });
  }
}

async function openFromMenu(page: Page, menuPage: MenuPage): Promise<void> {
  if (GROUPS.some(g => g.pages.includes(menuPage))) {
    await expandGroups(page); // a group may close when the page changes
  }
  await page.locator(`app-navigation a[href="${menuPage.href}"]`).click({ timeout: UI_TIMEOUT });
  await expect(page, `${menuPage.label} opens ${menuPage.href}`).toHaveURL(`${BASE_URL}${menuPage.href}`, { timeout: UI_TIMEOUT });
  await expect(page.locator(menuPage.ready), `${menuPage.href} renders its page`).toBeVisible({ timeout: API_TIMEOUT });
}

test.describe.serial('Compliance (ny) switch: the module\'s own menu (M1)', () => {
  test.describe.configure({ timeout: MENU_TEST_TIMEOUT });
  let menuBefore: SidebarEntry[] = [];

  test.beforeAll(async ({ request }) => {
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the module starts off (compliance-module-templates.spec.ts turned it off)').toBe(false);
  });

  test.afterAll(async ({ request }) => {
    // Leave the module off for the specs after this one, also when a test failed half way.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (status.model?.enabled) {
      await setComplianceModule(request, token, false);
    }
  });

  test('off: none of the module\'s entries', async ({ page }) => {
    await signIn(page);
    menuBefore = await sidebarEntries(page);
    expect(menuBefore.filter(e => ALL_LINKS.includes(e.href ?? '')), 'no entry links to a page of the module').toEqual([]);
    expect(menuBefore.filter(e => e.id.startsWith(`${PLUGIN}-compliance-`) && e.id !== `${PLUGIN}-compliance-report`),
      'no entry of the module, old or new').toEqual([]);
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/m1-menu-off-before.png`, fullPage: true, timeout: UI_TIMEOUT });
  });

  test('on: Egenkontrol, Tjeklister, Ejendomme ▸ and Medarbejdere ▸, last, and each opens its page', async ({ page }) => {
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(page.request, token, true);
    await signIn(page);

    const entries = await sidebarEntries(page);
    expect(entries.filter(e => e.id === OLD_LINK_ID || e.label === 'Compliance (ny)'), 'no single "Compliance (ny)" link')
      .toEqual([]);
    // The four roots, in this order, after every entry the menu had before.
    const roots = entries.filter(e => [ID('egenkontrol'), ID('tjeklister')].includes(e.id) || (e.href === null
      && GROUPS.some(g => g.id === e.id)));
    expect(roots, 'the four entries, in order').toEqual([
      { id: ID('egenkontrol'), label: EGENKONTROL.label, href: EGENKONTROL.href },
      { id: ID('tjeklister'), label: TJEKLISTER.label, href: TJEKLISTER.href },
      { id: GROUPS[0].id, label: GROUPS[0].label, href: null },
      { id: GROUPS[1].id, label: GROUPS[1].label, href: null },
    ]);
    const lastEntryBefore = menuBefore.at(-1)!;
    const lastBefore = entries.findIndex(e => e.id === lastEntryBefore.id && e.label === lastEntryBefore.label);
    expect(entries.findIndex(e => e.id === ID('egenkontrol')), 'after every entry of before')
      .toBeGreaterThan(lastBefore);
    for (const group of GROUPS) {
      const groupIndex = entries.findIndex(e => e.id === group.id && e.href === null);
      expect(entries.slice(groupIndex + 1, groupIndex + 1 + group.pages.length).map(e => ({ label: e.label, href: e.href })),
        `the pages of ${group.label}, in order`).toEqual(group.pages.map(p => ({ label: p.label, href: p.href })));
    }

    await openFromMenu(page, EGENKONTROL);
    await openFromMenu(page, TJEKLISTER);
    for (const menuPage of GROUPS.flatMap(g => g.pages)) {
      await openFromMenu(page, menuPage);
    }

    // Each page marks only its own menu link: no link prefixes another.
    await expect(page.locator('app-navigation a.selected-node'), 'one marked entry on Medarbejdere › Opsætning')
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(page.locator('app-navigation a.selected-node')).toHaveAttribute('href', `${ROOT}/workers/setup`);
    await openFromMenu(page, GROUPS[0].pages[1]);
    await expect(page.locator('app-navigation a.selected-node'), 'one marked entry on Ejendomme › Opsætning')
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await openFromMenu(page, GROUPS[0].pages[0]);
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/m1-menu-on.png`, fullPage: true, timeout: UI_TIMEOUT });

    // The old addresses of the two overviews still work: they redirect to the new ones.
    for (const [old, now] of [['properties', 'properties/overview'], ['workers', 'workers/overview']]) {
      await leaveCurrentDocument(page);
      await page.goto(`${BASE_URL}${ROOT}/${old}`, { timeout: API_TIMEOUT });
      await expect(page, `${old} redirects`).toHaveURL(`${BASE_URL}${ROOT}/${now}`, { timeout: API_TIMEOUT });
    }
  });

  test('off again: exactly the menu from before', async ({ page }) => {
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(page.request, token, false);
    await signIn(page);

    expect(await sidebarEntries(page), 'the same entries, names and links, in the same order').toEqual(menuBefore);
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/m1-menu-off-after.png`, fullPage: true, timeout: UI_TIMEOUT });
  });
});
