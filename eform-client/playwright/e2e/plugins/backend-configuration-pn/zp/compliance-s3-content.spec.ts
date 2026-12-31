import { expect, Page, test } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, leaveCurrentDocument, waitForApiResponse } from '../wait-helpers';
import {
  MODULE_API,
  PLUGIN,
  STATUS_API,
  TEMPLATES_API,
  TEXT,
  type TemplateListItem,
  isApi,
  okBody,
  openTemplateEditor,
  openTemplatesPage,
  setComplianceModule,
  waitForSidebar,
} from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * Roadmap step S3: Microting's 16 Miljøtilsyn checklists from Skallen (shard zp), as published when the module is on
 * (plan docs/superpowers/plans/2026-12-29-compliance-s3-miljoetilsyn-content.md).
 *
 * Tjeklister lists the 16 locked checklists in the locked folder tree of plan section 2.1, each folder counting the
 * checklists below it; the page is written to the shard's artifact (s3-01-tjeklister, s3-02-gyllebeholdere). "Åben"
 * opens read-only with its six fields (s3-03-aaben). Miljøtilsyn step 1 groups the set's elements as Kontrolplan (8) and
 * Miljøteknologi (4) (s3-04-step1). Other zp specs add their own folders and checklists to the shard's tenant, so only
 * the locked ones are counted. The content itself is pinned by MiljoetilsynContentDefinitionTests and
 * MiljoetilsynContentTests.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the status read, the switch (SDK-backed, publishes the 16 checklists on a tenant that never had it): 4 min.
  SETUP: 240000,
  // Sign-in, Tjeklister (two reads), a folder selection (one read) and two screenshots: 4 min.
  TREE: 240000,
  // Sign-in, the list read and the editor (two reads, the preview SDK-backed): 4 min.
  EDITOR: 240000,
  // Sign-in, one property create (SDK-backed) and step 1 (one read): 4 min.
  STEP1: 240000,
} as const;

/** Plan section 2.1: Microting's ten folders, each with the checklists below it. */
const FOLDERS: { name: string; count: number }[] = [
  { name: 'Miljøtilsyn', count: 16 },
  { name: 'Kontrolplan', count: 8 },
  { name: 'Foder og vand', count: 5 },
  { name: 'Stald og inventar', count: 3 },
  { name: 'Gyllebeholdere', count: 4 },
  { name: 'Miljøteknologi', count: 4 },
  { name: 'Gylleudslusning', count: 1 },
  { name: 'Gyllekøling', count: 1 },
  { name: 'Forsuring', count: 1 },
  { name: 'Luftrensning', count: 1 },
];

const CHECKLISTS = [
  'Fodersystem', 'Tørfodersystem', 'Vådfodersystem', 'Vandsystem', 'Siloer og rørføring', 'Ventilationssystem',
  'Staldinventar', 'Gyllepumper', 'Åben', 'Åben alarm', 'Lukket', 'Lukket alarm', 'Gylleudslusning', 'Gyllekøling',
  'Forsuring', 'Luftrensning',
];

const AABEN_LABELS = [
  'Kabler', 'Kabelomslutning', 'Fugemassen', 'Advarselsmærkning',
  'Er flydelaget skorpet og fri for sprækker med blank gylleoverflade?', 'Skriv i % flydelagets dækning',
];

const SETUP_API = `${MODULE_API}/miljoetilsyn/setup`;
const SETUP_PATH = `/plugins/${PLUGIN}/compliance-module/program/miljoetilsyn/setup`;

// This run's own names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const PROPERTY = { street: `Indholdsvej ${STAMP}`, zipCode: '6740', city: 'Bramming' };

async function lockedTemplates(page: Page): Promise<TemplateListItem[]> {
  const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
  const body = await callOk(page.request, 'GET', TEMPLATES_API, token, 'listing the checklists');
  return (body.model as TemplateListItem[]).filter(t => t.isLocked);
}

/** The tree's rows of Microting's locked folders. */
function lockedFolderRows(page: Page) {
  return page.locator('#complianceFolderTree .archive-folder-row').filter({ has: page.locator('.archive-lock') });
}

/** The tree's row of a locked folder named `name`. */
function lockedFolder(page: Page, name: string) {
  return lockedFolderRows(page)
    .filter({ has: page.locator('.archive-folder-row__name', { hasText: new RegExp(`^${name}$`) }) });
}

test.describe('Miljøtilsyn content (Compliance (ny), S3)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('Tjeklister lists the 16 checklists in Microting\'s locked folder tree', async ({ page }) => {
    test.setTimeout(BUDGET.TREE);
    const locked = await lockedTemplates(page);
    expect(locked.map(t => t.name).sort(), 'the 16 locked checklists').toEqual([...CHECKLISTS].sort());

    await openTemplatesPage(page);
    await page.locator('#complianceFolderExpandAll').click({ timeout: UI_TIMEOUT });
    await expect(lockedFolderRows(page).locator('.archive-folder-row__name'), 'the ten folders in Skallen\'s order')
      .toHaveText(FOLDERS.map(f => f.name), { timeout: UI_TIMEOUT });
    for (const folder of FOLDERS) {
      await expect(lockedFolder(page, folder.name).locator('.archive-folder-row__count'),
        `${folder.name} counts the checklists below it`).toHaveText(`${folder.count}`, { timeout: UI_TIMEOUT });
    }
    await captureNewPage(page, 's3-01-tjeklister');

    const gyllebeholdere = lockedFolder(page, 'Gyllebeholdere');
    const filtered = waitForApiResponse(page, 'GET compliance-module/templates for Gyllebeholdere',
      r => isApi(r, 'GET', TEMPLATES_API) && new URL(r.url()).searchParams.has('folderId'), API_TIMEOUT);
    ignoreUnhandledRejections(filtered);
    await gyllebeholdere.locator('.archive-folder-row__main').click({ timeout: UI_TIMEOUT });
    await okBody(await filtered, 'the checklists of Gyllebeholdere');
    const names = page.locator('#complianceTemplatesTable tbody tr td b');
    await expect(names, 'the four tank types').toHaveCount(4, { timeout: UI_TIMEOUT });
    expect((await names.allTextContents()).map(x => x.trim()).sort(), 'the four tank types')
      .toEqual(['Åben', 'Åben alarm', 'Lukket', 'Lukket alarm'].sort());
    await captureNewPage(page, 's3-02-gyllebeholdere');
  });

  test('"Åben" opens read-only with its six fields', async ({ page }) => {
    test.setTimeout(BUDGET.EDITOR);
    const aaben = (await lockedTemplates(page)).find(t => t.name === 'Åben');
    expect(aaben, 'the locked "Åben"').toBeDefined();

    await openTemplateEditor(page, aaben!.id);

    await expect(page.locator('#complianceEditorLocked')).toHaveText(TEXT.lockedNotice, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorSaveBtn')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorName')).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorFields > li')).toHaveCount(AABEN_LABELS.length, { timeout: UI_TIMEOUT });
    for (const [i, label] of AABEN_LABELS.entries()) {
      await expect(page.locator(`#complianceEditorField-${i}`)).toContainText(label, { timeout: UI_TIMEOUT });
    }
    await captureNewPage(page, 's3-03-aaben');
  });

  test('Miljøtilsyn step 1 shows 7 Kontrolplan and 4 Miljøteknologi elements, without the general Fodersystem', async ({ page }) => {
    test.setTimeout(BUDGET.STEP1);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const name = `${PROPERTY.street}, ${PROPERTY.zipCode} ${PROPERTY.city}`;
    const created = await callOk(page.request, 'POST', `${MODULE_API}/properties`, token, 'creating the property', {
      data: { street: PROPERTY.street, zipCode: PROPERTY.zipCode, city: PROPERTY.city, name, chr: null, cvr: null,
        ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    const propertyId: number = created.model.id;

    await leaveCurrentDocument(page);
    const setup = waitForApiResponse(page, 'GET miljoetilsyn/setup (step 1 opens)',
      r => isApi(r, 'GET', SETUP_API), API_TIMEOUT);
    ignoreUnhandledRejections(setup);
    await page.goto(`${BASE_URL}${SETUP_PATH}?propertyIds=${propertyId}`, { timeout: API_TIMEOUT });
    await okBody(await setup, 'step 1');

    const block = page.locator(`.complianceMiljoetilsynProperty[data-property-id="${propertyId}"]`);
    const groups = page.locator('#complianceMiljoetilsynSetupMatrix th.complianceMiljoetilsynGroup');
    await expect(groups).toHaveText(['Kontrolplan', 'Miljøteknologi'], { timeout: UI_TIMEOUT });
    await expect(groups.nth(0)).toHaveAttribute('colspan', '7', { timeout: UI_TIMEOUT });
    await expect(groups.nth(1)).toHaveAttribute('colspan', '4', { timeout: UI_TIMEOUT });
    await expect(block.locator('.complianceMiljoetilsynElement')).toHaveCount(11, { timeout: UI_TIMEOUT });
    await expect(block.locator('.complianceMiljoetilsynElement[aria-label="Fodersystem"]'), 'the general Fodersystem is not offered')
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 's3-04-step1');
  });
});
