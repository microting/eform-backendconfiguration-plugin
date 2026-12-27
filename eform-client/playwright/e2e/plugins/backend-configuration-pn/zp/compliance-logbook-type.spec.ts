import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { dialogReady } from '../dialog-helpers';
import { clickMenuItem, openRowActionMenu } from '../row-action-menu';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { createOwnSet } from '../zn/compliance-shared-calendar.helpers';
import {
  SCHEDULED_CONTROL,
  STATUS_API,
  TEMPLATES_API,
  isApi,
  okBody,
  openTemplateEditor,
  openTemplatesPage,
  readTemplate,
  setComplianceModule,
  templateRow,
  templatesNamed,
  waitForSidebar,
} from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * Roadmap L1 (phase 10a, shard zp): the template type behind the logbook switch. "+ Ny tjekliste" asks the type first
 * ("Hvilken type tjekliste?"), a Logbog opens in the editor with no "Vis feltet", "Kopiér som …" copies a scheduled
 * control into a Logbog, and a template in a set shows the type lock line. Screenshots: logbog-type-dialog,
 * logbog-editor and logbog-kopier-som, written with captureNewPage into the folder the PR workflow uploads.
 *
 * The switch row (BackendConfigurationSettings:ComplianceLogbooksEnabled) is seeded by SQL before and removed after,
 * so the later specs of the shard see today's pages. The names are unique to this spec.
 */

// Sign-in (up to a minute and a half on a cold app) plus the page and the editor (60 s each): 5 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 300000;
// Token, the switch, and two templates and a set, each SDK-backed (60 s): 6 minutes.
const SETUP_TIMEOUT = 360000;

const BC_DB = customerDatabase('eform-backend-configuration-plugin');
const SETTING = 'BackendConfigurationSettings:ComplianceLogbooksEnabled';
/** ControlTemplateType.Logbook (compliance-templates.models.ts). */
const LOGBOOK = 2;

const rand = generateRandmString(6);
const newLogbookName = `L1 Skadedyr ${rand}`;
const sourceName = `L1 Fodersystem ${rand}`;
const sourceField = `Fodertrug tom ${rand}`;
const inSetName = `L1 Vandsystem ${rand}`;

let sourceId = 0;
let inSetId = 0;

async function setLogbooks(on: boolean): Promise<void> {
  await runMariadbSql(
    `DELETE FROM PluginConfigurationValues WHERE Name='${SETTING}';` + (on
      ? ` INSERT INTO PluginConfigurationValues (Name, Value, CreatedAt, UpdatedAt, Version, WorkflowState, CreatedByUserId, UpdatedByUserId)
         VALUES ('${SETTING}', 'true', UTC_TIMESTAMP(), UTC_TIMESTAMP(), 1, 'created', 1, 1);`
      : ''),
    `set ${SETTING} ${on ? 'on' : 'off'}`,
    BC_DB,
  );
}

test.describe.serial('Logbog: the template type (L1)', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    await setLogbooks(true);
    const status = await callOk(request, 'GET', STATUS_API, token,
      'reading the status with logbooks on');
    expect(status.model?.logbooksEnabled, 'the logbook switch reads back on').toBe(true);

    // A scheduled control with a monthly field, for "Kopiér som …".
    sourceId = (await callOk(request, 'POST', TEMPLATES_API, token, `creating ${sourceName}`, {
      data: { name: sourceName, type: SCHEDULED_CONTROL, folderId: null },
      timeout: SLOW_API_TIMEOUT,
    })).model;
    const source = await readTemplate(request, token, sourceId);
    source.fields = [{
      fieldId: null, fieldKey: null, fieldType: 'CheckBox', required: false, displayIndex: 0,
      texts: [{ languageId: 1, label: sourceField, description: '' }], options: [], unitName: null, minValue: null,
      maxValue: null, decimalCount: null, frequencyUnit: 2, frequencyEvery: 1, retired: false, rules: [],
    }];
    await callOk(request, 'PUT', `${TEMPLATES_API}/${sourceId}`, token, `adding a field to ${sourceName}`, {
      data: source,
      timeout: SLOW_API_TIMEOUT,
    });

    // A template in a set: its type is locked.
    await createOwnSet(request, token, `L1 Sæt ${rand}`, inSetName, `Drikkenipler ${rand}`);
    const inSet = await templatesNamed(request, token, inSetName);
    expect(inSet, `one template named ${inSetName}`).toHaveLength(1);
    inSetId = inSet[0].id;
  });

  test.afterAll(async () => {
    await setLogbooks(false);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('Ny tjekliste › Logbog opens the editor with no Vis feltet', async ({ page }) => {
    await openTemplatesPage(page);
    await page.locator('#complianceNewTemplateBtn').click({ timeout: UI_TIMEOUT });
    const logbookCard = page.locator(`#complianceTypeCard-${LOGBOOK}`);
    await dialogReady(page, logbookCard);
    await expect(page.locator('#complianceTypeDialogTitle')).toHaveText('Hvilken type tjekliste?', { timeout: UI_TIMEOUT });
    await expect(logbookCard).toContainText('Udfyldes ved behov via + i appen, når noget sker. Ingen frekvens.',
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-type-dialog');

    await logbookCard.click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceTypeDialogTitle')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await page.locator('#complianceNewTemplateName').fill(newLogbookName, { timeout: UI_TIMEOUT });
    const created = waitForApiResponse(page, 'POST compliance-module/templates (Logbog)',
      r => isApi(r, 'POST', TEMPLATES_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(created);
    await page.locator('#complianceNewTemplateSaveBtn').click({ timeout: UI_TIMEOUT });
    const id = (await okBody(await created, 'creating the Logbog')).model;
    expect(id, 'the Logbog has an id').toBeGreaterThan(0);

    await expect(page.locator('#complianceEditorTypeChip')).toContainText('Logbog', { timeout: API_TIMEOUT });
    await expect(page.locator('#complianceEditorTypeText')).toContainText(
      'Medarbejderen finder den under + › Opret logbog.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorType'), 'no type select while logbooks are on').toHaveCount(0,
      { timeout: UI_TIMEOUT });
    await page.locator('#complianceEditorAddField').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceField-0Type')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceField-0Frequency'), 'a Logbog has no Vis feltet').toHaveCount(0,
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-editor');
  });

  test('Kopiér som › Logbog copies the scheduled control into a Logbog', async ({ page }) => {
    await openTemplatesPage(page);
    const row = templateRow(page, sourceId);
    await expect(row).toBeVisible({ timeout: UI_TIMEOUT });
    const menuItem = await openRowActionMenu(page, row, sourceName);
    const template = waitForApiResponse(page, `GET compliance-module/templates/${sourceId} in Kopiér som`,
      r => isApi(r, 'GET', `${TEMPLATES_API}/${sourceId}`), API_TIMEOUT);
    ignoreUnhandledRejections(template);
    await clickMenuItem(page, menuItem('complianceTemplateCopyAs'), 'Kopiér som …');
    await okBody(await template, 'the source in Kopiér som');
    const logbookCard = page.locator(`#complianceTypeCard-${LOGBOOK}`);
    await dialogReady(page, logbookCard);
    await expect(page.locator('#complianceTypeDialogTitle')).toHaveText(`Kopiér "${sourceName}" som …`,
      { timeout: UI_TIMEOUT });
    await expect(logbookCard).toBeEnabled({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-kopier-som');

    const copied = waitForApiResponse(page, `POST compliance-module/templates/${sourceId}/copy`,
      r => isApi(r, 'POST', `${TEMPLATES_API}/${sourceId}/copy`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(copied);
    await logbookCard.click({ timeout: UI_TIMEOUT });
    const copyId = (await okBody(await copied, 'copying as Logbog')).model;
    await expect(page.locator('#complianceEditorTypeChip')).toContainText('Logbog', { timeout: API_TIMEOUT });

    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const copy = await readTemplate(page.request, token, copyId);
    expect(copy.type, 'the copy is a Logbog').toBe(LOGBOOK);
    expect(copy.fields.map((f: any) => [f.frequencyUnit, f.frequencyEvery]), 'the copy has no frequency')
      .toEqual([[null, null]]);
    expect((await readTemplate(page.request, token, sourceId)).type, 'the original is untouched').toBe(SCHEDULED_CONTROL);
  });

  test('a template in a set shows the type lock line', async ({ page }) => {
    const model = await openTemplateEditor(page, inSetId);
    expect(model.typeLocked, 'the read says the type is locked').toBe(true);
    await expect(page.locator('#complianceEditorTypeLocked')).toContainText(
      'Typen kan ikke skiftes, når skabelonen er taget i brug. Brug Kopiér som anden type.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorChangeType')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
