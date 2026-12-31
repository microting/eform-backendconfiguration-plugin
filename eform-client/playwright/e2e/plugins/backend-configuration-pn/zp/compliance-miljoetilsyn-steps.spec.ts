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
 * Setup makes, through the API, two properties of this run's own (the first with one open tank); step 1 is the one
 * matrix with Vandsystem ticked on both. Step 1's "Næste" opens step 2. Microting's published Miljøtilsyn has one task per stall section since
 * S3 (Gylleudslusning), not ticked in step 1 here, so step 2 says so and "Næste: Tjeklister" opens step 3. There Vandsystem gets "Afviger"
 * for one property and back (under "Anden skabelon på enkelte ejendomme"), the tank's checklist follows its type (not chosen), and "Gemmes som Miljøtilsyn" runs the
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

/** Opens step 1 for one property and waits for the setup read. */
async function openStep1(page: Page, propertyId: number, why: string): Promise<void> {
  await leaveCurrentDocument(page);
  const setup = waitForApiResponse(page, `GET miljoetilsyn/setup (${why})`, r => isApi(r, 'GET', SETUP_API), API_TIMEOUT);
  ignoreUnhandledRejections(setup);
  await page.goto(`${BASE_URL}${SETUP_PATH}?propertyIds=${propertyId}`, { timeout: API_TIMEOUT });
  await okBody(await setup, why);
}

/** The Gylleudslusning tick of one property in step 1. */
const gylleudslusning = (page: Page, propertyId: number) => page.locator(
  `.complianceMiljoetilsynProperty[data-property-id="${propertyId}"] .complianceMiljoetilsynElement[aria-label="Gylleudslusning"]`);

// This run's own names: the shard's database is shared by every zp spec.
const STAMP = `${Date.now()}`.slice(-6);
const PROPERTY = { street: `Staldvej ${STAMP}`, zipCode: '6740', city: 'Bramming' };
const NAME = `${PROPERTY.street}, ${PROPERTY.zipCode} ${PROPERTY.city}`;
const PROPERTY_B = { street: `Staldgade ${STAMP}`, zipCode: '6740', city: 'Bramming' };
const NAME_B = `${PROPERTY_B.street}, ${PROPERTY_B.zipCode} ${PROPERTY_B.city}`;

let propertyId = 0;
let propertyIdB = 0;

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
    const createdB = await callOk(request, 'POST', `${MODULE_API}/properties`, token, 'creating the second property', {
      data: { street: PROPERTY_B.street, zipCode: PROPERTY_B.zipCode, city: PROPERTY_B.city, name: NAME_B, chr: null,
        cvr: null, ownerName: null, languageIds: [] },
      timeout: SLOW_API_TIMEOUT,
    });
    propertyIdB = createdB.model.id;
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

    // Step 1: one matrix, Vandsystem ticked on both properties; its button now leads on.
    await leaveCurrentDocument(page);
    const setup = waitForApiResponse(page, 'GET miljoetilsyn/setup (step 1 opens)',
      r => isApi(r, 'GET', SETUP_API), API_TIMEOUT);
    ignoreUnhandledRejections(setup);
    await page.goto(`${BASE_URL}${SETUP_PATH}?propertyIds=${propertyId},${propertyIdB}`, { timeout: API_TIMEOUT });
    await okBody(await setup, 'step 1');
    await expect(page.locator('#complianceMiljoetilsynSetupTitle')).toHaveText('Miljøtilsyn · 2 ejendomme', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceMiljoetilsynSetupMatrix th.complianceMiljoetilsynGroup', { hasText: 'Kontrolplan' }))
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    for (const id of [propertyId, propertyIdB]) {
      await page.locator(`.complianceMiljoetilsynProperty[data-property-id="${id}"] ` +
        `.complianceMiljoetilsynElement[aria-label="${VANDSYSTEM.name}"]`).check({ timeout: UI_TIMEOUT });
    }
    const block = page.locator(`.complianceMiljoetilsynProperty[data-property-id="${propertyId}"]`);
    await expect(block.locator('.complianceMiljoetilsynTank')).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynSetupNextLabel')).toHaveText('Næste', { timeout: UI_TIMEOUT });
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
    await expect(page).toHaveURL(new RegExp(`${SETUP_PATH}/sections\\?propertyIds=${propertyId}(,|%2C)${propertyIdB}$`), { timeout: UI_TIMEOUT });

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
    await expect(page).toHaveURL(new RegExp(`${SETUP_PATH}/templates\\?propertyIds=${propertyId}(,|%2C)${propertyIdB}$`), { timeout: UI_TIMEOUT });

    // Step 3: Vandsystem with its own checklist, "Afviger" when the property differs, the tank fixed by its type.
    await expect(page.locator('#complianceMiljoetilsynTemplatesLead')).toHaveText(
      'Vælg tjekliste pr. opgave. En ejendom kan afvige fra standarden. Beholdernes tjekliste følger beholdertypen.',
      { timeout: UI_TIMEOUT });
    // Matched on the task's own sub-line ("Vandsystem · 1 ejendom"), not on hasText over the whole block: every task's
    // checklist select lists the other checklists too, so the name alone would match more than one task.
    const task = page.locator('#complianceMiljoetilsynTemplatesPage .complianceMiljoetilsynTaskGroup .complianceMiljoetilsynTask')
      .filter({ has: page.locator('.complianceMiljoetilsynTaskCount', { hasText: `${VANDSYSTEM.name} ·` }) });
    await expect(task).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(task.locator('.complianceMiljoetilsynForAll option:checked')).toHaveText(VANDSYSTEM.name, { timeout: UI_TIMEOUT });
    // "Anden skabelon på enkelte ejendomme": a row per property, "Som alle" until one differs.
    await task.locator('.complianceMiljoetilsynExpand').click({ timeout: UI_TIMEOUT });
    const thisProperty = task.locator(`.complianceMiljoetilsynExceptionRow[data-property-id="${propertyId}"] ` +
      '.complianceMiljoetilsynThisProperty');
    await expect(thisProperty.locator('option:checked')).toHaveText(`Som alle (${VANDSYSTEM.name})`, { timeout: UI_TIMEOUT });
    const tank = page.locator('#complianceMiljoetilsynTankGroup .complianceMiljoetilsynTankTask');
    await expect(tank).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(tank.locator('.complianceMiljoetilsynTankLabel')).toHaveText('Gyllebeholder 1 (åben)', { timeout: UI_TIMEOUT });
    await expect(tank.locator('select'), 'the tank\'s checklist is not chosen').toHaveCount(0, { timeout: UI_TIMEOUT });

    await thisProperty.selectOption({ label: 'Ingen skabelon – opgaven oprettes ikke her' }, { timeout: UI_TIMEOUT });
    await expect(task.locator('.complianceMiljoetilsynDiffers')).toHaveText('1 afviger', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'e4-03-step3');
    await thisProperty.selectOption({ label: `Som alle (${VANDSYSTEM.name})` }, { timeout: UI_TIMEOUT });
    await expect(task.locator('.complianceMiljoetilsynDiffers')).toHaveCount(0, { timeout: UI_TIMEOUT });

    const templatesSaved = waitForApiResponse(page, 'PUT miljoetilsyn/templates (Gemmes som Miljøtilsyn)',
      r => isApi(r, 'PUT', TEMPLATES_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(templatesSaved);
    const [ran, ranB] = waitForRunProperties(page, [propertyId, propertyIdB]);
    await page.locator('#complianceMiljoetilsynTemplatesSave').click({ timeout: UI_TIMEOUT });
    const rolloutId = (await okBody(await templatesSaved, 'Gemmes som Miljøtilsyn')).model;
    expect(rolloutId, 'the save answers the Miljøtilsyn setup').toBeGreaterThan(0);
    for (const [response, label] of [[ran, 'the first property'], [ranB, 'the second property']] as const) {
      const result = (await okBody(await response, `the run of ${label}`)).model;
      expect(result.failed, (result.messages ?? []).join('; ')).toBe(0);
    }
    await expect(page).toHaveURL(new RegExp(`${PLANNING_PATH}\\?propertyId=${propertyId}&rolloutId=${rolloutId}$`), {
      timeout: SLOW_API_TIMEOUT,
    });
  });
  test('step 2: the Navn / Fra / Til tool makes numbered sections, "Slet alle oprettede" removes them, "Næste" asks while there are none', async ({ page }) => {
    test.setTimeout(BUDGET.STEPS);
    await openStep1(page, propertyIdB, 'step 1');
    await gylleudslusning(page, propertyIdB).check({ timeout: UI_TIMEOUT });
    const saved = waitForApiResponse(page, 'PUT miljoetilsyn/setup (Næste)',
      r => isApi(r, 'PUT', SETUP_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(saved);
    const sections = waitForApiResponse(page, 'GET miljoetilsyn/sections (step 2 opens)',
      r => isApi(r, 'GET', SECTIONS_API), API_TIMEOUT);
    ignoreUnhandledRejections(sections);
    await page.locator('#complianceMiljoetilsynSetupSave').click({ timeout: UI_TIMEOUT });
    await okBody(await saved, 'Næste');
    await okBody(await sections, 'step 2');

    // No sections yet: the page says so, and "Næste" asks before it goes on.
    await expect(page.locator('#complianceMiljoetilsynSectionsEmptyWarning')).toHaveText(
      `Gylleudslusning er valgt, men ingen staldafsnit – der oprettes ingen kontrol: ${NAME_B}`, { timeout: UI_TIMEOUT });
    await page.locator('#complianceMiljoetilsynSectionsNext').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynSectionsConfirmEmpty')).toContainText(
      `Der oprettes ingen kontrol for: ${NAME_B}. Fortsæt alligevel?`, { timeout: UI_TIMEOUT });
    await page.locator('#complianceMiljoetilsynSectionsConfirmNo').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynSectionsConfirmEmpty')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // Klima 1-3 on the marked property.
    await page.locator('#complianceMiljoetilsynBulkName').fill('Klima', { timeout: UI_TIMEOUT });
    await page.locator('#complianceMiljoetilsynBulkFrom').fill('1', { timeout: UI_TIMEOUT });
    await page.locator('#complianceMiljoetilsynBulkTo').fill('3', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynBulkCreateLabel')).toHaveText('Opret 3 på 1', { timeout: UI_TIMEOUT });
    // Skallen's msVis: two names in full, else the first two, "…" and the last, even for three.
    await expect(page.locator('#complianceMiljoetilsynBulkPreview')).toHaveText(
      'Bliver til: Klima 1, Klima 2 … Klima 3. Navne, der findes i forvejen, springes over.', { timeout: UI_TIMEOUT });
    const created = waitForApiResponse(page, 'POST miljoetilsyn/properties/{id}/sections (Opret 3 på 1)',
      r => isApi(r, 'POST', `${MODULE_API}/miljoetilsyn/properties/${propertyIdB}/sections`), SLOW_API_TIMEOUT * 2);
    ignoreUnhandledRejections(created);
    await page.locator('#complianceMiljoetilsynBulkCreate').click({ timeout: UI_TIMEOUT });
    await okBody(await created, 'Opret 3 på 1');
    const row = page.locator(`.complianceMiljoetilsynSectionsProperty[data-property-id="${propertyIdB}"]`);
    await expect(row.locator('.complianceMiljoetilsynSectionTick')).toHaveText(['Klima 1', 'Klima 2', 'Klima 3'], {
      timeout: SLOW_API_TIMEOUT,
    });
    await expect(page.locator('#complianceMiljoetilsynSectionsEmptyWarning')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'egk-mt-step2-bulk');

    // "Slet alle oprettede" asks first.
    await page.locator('#complianceMiljoetilsynBulkDelete').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynBulkDeleteYes')).toContainText('Ja, slet 3 på 1', { timeout: UI_TIMEOUT });
    await page.locator('#complianceMiljoetilsynBulkDeleteYes').click({ timeout: UI_TIMEOUT });
    await expect(row.locator('.complianceMiljoetilsynSection')).toHaveCount(0, { timeout: SLOW_API_TIMEOUT * 3 });
    await expect(row.locator('.complianceMiljoetilsynNoSections')).toHaveText('Ingen endnu', { timeout: UI_TIMEOUT });

    // Leave the tenant as found: Gylleudslusning is a version-2 row, and the version banner spec (which runs next) shows
    // only while no property has a version-2 row switched on.
    await openStep1(page, propertyIdB, 'step 1 (cleanup)');
    await gylleudslusning(page, propertyIdB).uncheck({ timeout: UI_TIMEOUT });
    const cleaned = waitForApiResponse(page, 'PUT miljoetilsyn/setup (cleanup)',
      r => isApi(r, 'PUT', SETUP_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(cleaned);
    await page.locator('#complianceMiljoetilsynSetupSave').click({ timeout: UI_TIMEOUT });
    await okBody(await cleaned, 'Gylleudslusning unticked again');
  });
});
