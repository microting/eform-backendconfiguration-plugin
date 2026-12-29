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
import { MODULE_API, PLUGIN, STATUS_API, VANDSYSTEM, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { waitForRunProperties } from '../zn/compliance-control-sets.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * Plan step E4: Miljøtilsyn setup steps 2 "Staldafsnit" and 3 "Tjeklister" (shard zp).
 *
 * Setup makes, through the API, a property of this run's own and step 1 for it (Vandsystem and one open tank).
 * Step 1's "Næste: Staldafsnit" opens step 2. Microting's published Miljøtilsyn has one task per stall section since
 * S3 (Gylleudslusning), not ticked in step 1 here, so step 2 says so and "Næste: Tjeklister" opens step 3. There Vandsystem gets "Afviger"
 * for the property and back, the tank's checklist follows its type (not chosen), and "Gemmes som Miljøtilsyn" runs the
 * setup and opens Planlægning with it. Screenshots go to the shard's artifact.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls; a run's property 2 min).
const BUDGET = {
  // Token, the switch (SDK-backed), the property, step 1 and its tank (shared-area writes): 5 min.
  SETUP: 300000,
  // Sign-in, step 1 and its save, step 2 and its save, step 3, its save, the run of one property, Planlægning: 8 min.
  STEPS: 480000,
} as const;

const SETUP_API = `${MODULE_API}/miljoetilsyn/setup`;
const SECTIONS_API = `${MODULE_API}/miljoetilsyn/sections`;
const TEMPLATES_API = `${MODULE_API}/miljoetilsyn/templates`;
const SETUP_PATH = `/plugins/${PLUGIN}/compliance-module/program/miljoetilsyn/setup`;
const PLANNING_PATH = `/plugins/${PLUGIN}/compliance-module/planning`;

// This run's own names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const PROPERTY = { street: `Staldvej ${STAMP}`, zipCode: '6740', city: 'Bramming' };
const NAME = `${PROPERTY.street}, ${PROPERTY.zipCode} ${PROPERTY.city}`;

let propertyId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

test.describe.serial('Miljøtilsyn steps 2 and 3 (Compliance (ny), E4)', () => {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
    if (!status.model?.enabled) {
      await setComplianceModule(request, token, true);
    }
    const created = await callOk(request, 'POST', `${MODULE_API}/properties`, token, 'creating the property', {
      data: { street: PROPERTY.street, zipCode: PROPERTY.zipCode, city: PROPERTY.city, name: NAME, chr: null,
        cvr: null, ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    propertyId = created.model.id;
    await callOk(request, 'POST', `${MODULE_API}/properties/${propertyId}/tanks`, token, 'adding the tank', {
      data: { name: 'Gyllebeholder 1', isOpen: true, hasAlarm: false },
      timeout: SLOW_API_TIMEOUT,
    });
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('step 1 opens step 2, step 2 opens step 3, and "Gemmes som Miljøtilsyn" runs it into Planlægning', async ({ page }) => {
    test.setTimeout(BUDGET.STEPS);

    // Step 1: Vandsystem ticked; its button now leads on.
    await leaveCurrentDocument(page);
    const setup = waitForApiResponse(page, 'GET miljoetilsyn/setup (step 1 opens)',
      r => isApi(r, 'GET', SETUP_API), API_TIMEOUT);
    ignoreUnhandledRejections(setup);
    await page.goto(`${BASE_URL}${SETUP_PATH}?propertyIds=${propertyId}`, { timeout: API_TIMEOUT });
    await okBody(await setup, 'step 1');
    await expect(page.locator('#complianceMiljoetilsynSetupTitle')).toHaveText(`Miljøtilsyn · ${NAME}`, {
      timeout: UI_TIMEOUT,
    });
    const block = page.locator(`.complianceMiljoetilsynProperty[data-property-id="${propertyId}"]`);
    await block.locator('.complianceMiljoetilsynGroup', { hasText: 'Kontrolplan' })
      .locator('label', { hasText: VANDSYSTEM.name }).locator('input').check({ timeout: UI_TIMEOUT });
    await expect(block.locator('.complianceMiljoetilsynTank')).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynSetupSave')).toHaveText('Næste: Staldafsnit', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e4-01-step1');

    const saved = waitForApiResponse(page, 'PUT miljoetilsyn/setup (Næste: Staldafsnit)',
      r => isApi(r, 'PUT', SETUP_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(saved);
    const sections = waitForApiResponse(page, 'GET miljoetilsyn/sections (step 2 opens)',
      r => isApi(r, 'GET', SECTIONS_API), API_TIMEOUT);
    ignoreUnhandledRejections(sections);
    await page.locator('#complianceMiljoetilsynSetupSave').click({ timeout: UI_TIMEOUT });
    await okBody(await saved, 'Næste: Staldafsnit');
    const step2 = (await okBody(await sections, 'step 2')).model;
    await expect(page).toHaveURL(new RegExp(`${SETUP_PATH}/sections\\?propertyIds=${propertyId}$`), { timeout: UI_TIMEOUT });

    // Step 2: step 1 is done, the lead; the published set's task per stall section (S3) is not ticked here.
    await expect(page.locator('#complianceMiljoetilsynStep1')).toHaveClass(/complianceMiljoetilsynStepDone/, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynStep2')).toHaveAttribute('aria-current', 'step', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynSectionsLead')).toHaveText(
      'Staldafsnit med gylleudslusning får kontrollen af udslusningen. Opret mange på én gang.', { timeout: UI_TIMEOUT });
    expect(step2.sectionElements.map((x: any) => x.name), 'the published Miljøtilsyn\'s task per stall section (S3)')
      .toEqual(['Gylleudslusning']);
    await expect(page.locator('#complianceMiljoetilsynNoSectionProperties')).toHaveText(
      'Ingen af ejendommene har Gylleudslusning valgt i trin 1', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e4-02-step2');

    const sectionsSaved = waitForApiResponse(page, 'PUT miljoetilsyn/sections (Næste: Tjeklister)',
      r => isApi(r, 'PUT', SECTIONS_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(sectionsSaved);
    const templates = waitForApiResponse(page, 'GET miljoetilsyn/templates (step 3 opens)',
      r => isApi(r, 'GET', TEMPLATES_API), API_TIMEOUT);
    ignoreUnhandledRejections(templates);
    await page.locator('#complianceMiljoetilsynSectionsNext').click({ timeout: UI_TIMEOUT });
    await okBody(await sectionsSaved, 'Næste: Tjeklister');
    await okBody(await templates, 'step 3');
    await expect(page).toHaveURL(new RegExp(`${SETUP_PATH}/templates\\?propertyIds=${propertyId}$`), { timeout: UI_TIMEOUT });

    // Step 3: Vandsystem with its own checklist, "Afviger" when the property differs, the tank fixed by its type.
    await expect(page.locator('#complianceMiljoetilsynTemplatesLead')).toHaveText(
      'Vælg tjekliste pr. opgave. En ejendom kan afvige fra standarden. Beholdernes tjekliste følger beholdertypen.',
      { timeout: UI_TIMEOUT });
    const task = page.locator('#complianceMiljoetilsynTemplateTable .complianceMiljoetilsynTask', { hasText: VANDSYSTEM.name });
    await expect(task).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(task.locator('.complianceMiljoetilsynForAll option:checked')).toHaveText(VANDSYSTEM.name, { timeout: UI_TIMEOUT });
    const thisProperty = task.locator('.complianceMiljoetilsynThisProperty');
    await expect(thisProperty.locator('option:checked')).toHaveText('Standard', { timeout: UI_TIMEOUT });
    const tank = page.locator('#complianceMiljoetilsynTemplateTable .complianceMiljoetilsynTankTask');
    await expect(tank).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(tank.locator('td').first()).toHaveText('Gyllebeholder 1 (åben)', { timeout: UI_TIMEOUT });
    await expect(tank.locator('select'), 'the tank\'s checklist is not chosen').toHaveCount(0, { timeout: UI_TIMEOUT });

    await thisProperty.selectOption({ label: 'Ingen skabelon – opgaven oprettes ikke her' }, { timeout: UI_TIMEOUT });
    await expect(task.locator('.complianceMiljoetilsynDiffers')).toHaveText('Afviger', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e4-03-step3');
    await thisProperty.selectOption({ label: 'Standard' }, { timeout: UI_TIMEOUT });
    await expect(task.locator('.complianceMiljoetilsynDiffers')).toHaveCount(0, { timeout: UI_TIMEOUT });

    const templatesSaved = waitForApiResponse(page, 'PUT miljoetilsyn/templates (Gemmes som Miljøtilsyn)',
      r => isApi(r, 'PUT', TEMPLATES_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(templatesSaved);
    const [ran] = waitForRunProperties(page, [propertyId]);
    await page.locator('#complianceMiljoetilsynTemplatesSave').click({ timeout: UI_TIMEOUT });
    const rolloutId = (await okBody(await templatesSaved, 'Gemmes som Miljøtilsyn')).model;
    expect(rolloutId, 'the save answers the Miljøtilsyn setup').toBeGreaterThan(0);
    const result = (await okBody(await ran, 'the run of the property')).model;
    expect(result.failed, (result.messages ?? []).join('; ')).toBe(0);
    await expect(page).toHaveURL(new RegExp(`${PLANNING_PATH}\\?propertyId=${propertyId}&rolloutId=${rolloutId}$`), {
      timeout: SLOW_API_TIMEOUT,
    });
  });
});
