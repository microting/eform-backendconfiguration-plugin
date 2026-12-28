import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT, settleTransitions } from '../wait-helpers';
import { SCREENSHOT_DIR } from './compliance-control-sets.helpers';
import { PLUGIN, STATUS_API, SidebarEntry, setComplianceModule, sidebarEntries, waitForSidebar } from './compliance-module.helpers';

/**
 * M2 of the correction plan (shard zn, after compliance-module-toggle-menu.spec.ts, which leaves the module off):
 * while the "Compliance (ny)" switch is on, the old entries the module covers keep their place and link and are named
 * "Medarbejdere (gammel)", "Ejendomme (gammel)" and "Compliance (gammel)". Off, the menu is exactly the one before.
 * Every other entry keeps its name. Labels in Danish, the test user's language. Screenshots go to the compliance
 * screenshot artifact for the before/after page.
 */

const COVERED: { id: string; label: string }[] = [
  { id: `${PLUGIN}-property-workers`, label: 'Medarbejdere' },
  { id: `${PLUGIN}-properties`, label: 'Ejendomme' },
  { id: `${PLUGIN}-compliance-report`, label: 'Compliance' },
];
const SUFFIX = ' (gammel)';

// Sign-in (up to a minute and a half on a cold app) and the switch (it publishes templates through the SDK): 5 minutes.
const NAMES_TEST_TIMEOUT = 300000;

async function signIn(page: Page): Promise<SidebarEntry[]> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
  return sidebarEntries(page);
}

/** The entries of today's menu, the module's own left out: what M2 may change is only the covered names. */
function withoutModuleEntries(entries: SidebarEntry[]): SidebarEntry[] {
  const own = ['egenkontrol', 'tjeklister', 'ejendomme', 'medarbejdere'].map(x => `${PLUGIN}-compliance-${x}`);
  return entries.filter(e => !own.includes(e.id) && !(e.href ?? '').includes('/compliance-module'));
}

test.describe.serial('Compliance (ny) switch: the old entries get " (gammel)" (M2)', () => {
  test.describe.configure({ timeout: NAMES_TEST_TIMEOUT });
  let menuBefore: SidebarEntry[] = [];

  test.beforeAll(async ({ request }) => {
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the module starts off (compliance-module-toggle-menu.spec.ts turned it off)').toBe(false);
  });

  test.afterAll(async ({ request }) => {
    // Leave the module off for the specs after this one, also when a test failed half way.
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (status.model?.enabled) {
      await setComplianceModule(request, token, false);
    }
  });

  test('off: today\'s names', async ({ page }) => {
    menuBefore = await signIn(page);
    for (const entry of COVERED) {
      expect(menuBefore.filter(e => e.id === entry.id).map(e => e.label), `${entry.label} as today`).toEqual([entry.label]);
    }
  });

  test('on: the covered entries are named " (gammel)", in place; nothing else changes', async ({ page }) => {
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(page.request, token, true);
    const entries = await signIn(page);

    const expected = menuBefore.map(e => COVERED.some(c => c.id === e.id && c.label === e.label)
      ? { ...e, label: `${e.label}${SUFFIX}` } : e);
    expect(withoutModuleEntries(entries), 'the same entries in the same places; only the covered names changed')
      .toEqual(expected);
    expect(entries.filter(e => e.label.endsWith(`${SUFFIX}${SUFFIX}`)), 'never a second suffix').toEqual([]);
    await expect(page.locator(`app-navigation a#${COVERED[0].id}`), 'the renamed entry is shown')
      .toContainText(`Medarbejdere${SUFFIX}`, { timeout: UI_TIMEOUT });
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/m2-menu-on.png`, fullPage: true, timeout: UI_TIMEOUT });

    // Switching on again (a repeated request) adds no second suffix.
    await setComplianceModule(page.request, token, true);
    // Already signed in: reload so the app reads the menu again.
    await page.reload({ timeout: API_TIMEOUT });
    await waitForSidebar(page);
    expect(withoutModuleEntries(await sidebarEntries(page)), 'on twice: the same names').toEqual(expected);
  });

  test('off again: the names from before, exactly', async ({ page }) => {
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(page.request, token, false);

    expect(await signIn(page), 'the menu from before').toEqual(menuBefore);
    await settleTransitions(page);
    await page.screenshot({ path: `${SCREENSHOT_DIR}/m2-menu-off.png`, fullPage: true, timeout: UI_TIMEOUT });
  });
});
