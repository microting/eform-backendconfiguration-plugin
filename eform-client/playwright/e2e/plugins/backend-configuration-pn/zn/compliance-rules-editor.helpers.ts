/**
 * Shared by the compliance-rules-editor spec (shard zn): a template made through the page, fields of the three types
 * part 4b added (Underskrift, SOP (PDF), Infotekst), the SOP choice and the rule's "Gruppe" and "Haster". Every wait is
 * bounded (wait-helpers.ts) and every call the page makes is awaited through waitForApiResponse (plugin CLAUDE.md,
 * "Playwright tests fail fast"). Labels are the Danish UI texts (i18n/da.ts); the expected values are written out.
 */
import { expect, Locator, Page } from '@playwright/test';
import * as path from 'path';
import { BASE_URL } from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { TEMPLATES_API, TEMPLATES_URL, isApi, okBody } from './compliance-module.helpers';

export const RULES_TEXT = {
  signature: 'Underskrift',
  sop: 'SOP (PDF)',
  info: 'Infotekst',
  number: 'Tal',
  aboveMax: 'Over maks',
  createFollowUp: 'Opret opfølgning',
};

/** The one-page PDF (583 bytes) the SOP test uploads. */
export const SOP_FIXTURE = path.resolve(__dirname, 'fixtures', 'sop.pdf');
/** The parts of a saved template's field the specs read (GET compliance-module/templates/{id}). */
export interface SavedRule {
  actionValue: string | null;
}
export interface SavedField {
  fieldId: number;
  fieldType: string;
  required: boolean;
  texts: { languageId: number; label: string | null }[];
  rules: SavedRule[];
  sop?: { fileName: string } | null;
}

/** What the field editor shows for the refusal: the host's interceptor drops the 400's body (COMPLIANCE_GENERIC_ERROR). */
export const SOP_REFUSED_UI_TEXT = 'Ændringen blev ikke gemt';
export const SOP_NONE_TEXT = 'Ingen PDF vedhæftet';

/** Creates a template through "+ Ny tjekliste" on the open "Skabeloner" page; returns its id, with the editor open. */
export async function createTemplateViaPage(page: Page, name: string): Promise<number> {
  await page.locator('#complianceNewTemplateBtn').click({ timeout: UI_TIMEOUT });
  await page.locator('#complianceNewTemplateName').fill(name, { timeout: UI_TIMEOUT });
  const create = waitForApiResponse(page, 'POST compliance-module/templates',
    r => isApi(r, 'POST', TEMPLATES_API), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(create);
  await page.locator('#complianceNewTemplateSaveBtn').click({ timeout: UI_TIMEOUT });
  const id: number = (await okBody(await create, 'creating the template')).model;
  expect(id, 'the new template id').toBeGreaterThan(0);
  await expect(page).toHaveURL(`${BASE_URL}${TEMPLATES_URL}/${id}`, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceEditorTitle')).toHaveText(name, { timeout: API_TIMEOUT });
  return id;
}

/** Adds a field of the given type (its Danish label in the type select) with a label; the new field opens. */
export async function addTypedField(page: Page, index: number, typeLabel: string, label: string): Promise<void> {
  await page.locator('#complianceEditorAddField').click({ timeout: UI_TIMEOUT });
  await page.locator(`#complianceField-${index}Type`).selectOption({ label: typeLabel }, { timeout: UI_TIMEOUT });
  await page.locator(`#complianceField-${index}Label`).fill(label, { timeout: UI_TIMEOUT });
}

/** Opens field `index` of the editor when it is closed (a save or a reload may leave it either way). */
export async function expandField(page: Page, index: number): Promise<void> {
  const toggle = page.locator(`#complianceEditorFieldToggle-${index}`);
  await expect(toggle).toBeVisible({ timeout: UI_TIMEOUT });
  if ((await toggle.getAttribute('aria-expanded')) !== 'true') {
    await toggle.click({ timeout: UI_TIMEOUT });
  }
  await expect(toggle, `field ${index} is open`).toHaveAttribute('aria-expanded', 'true', { timeout: UI_TIMEOUT });
  await expect(page.locator(`#complianceField-${index}`), `field ${index}'s editor`).toBeVisible({ timeout: UI_TIMEOUT });
}

/**
 * A mat-checkbox on or off through its own input: the host can fill the row's width, so a click on its centre may land
 * beside the box (as BackendConfigurationAdhocPage.setUrgent explains).
 */
export async function setMatCheckbox(checkbox: Locator, on: boolean): Promise<void> {
  const input = checkbox.locator('input[type="checkbox"]');
  await input.setChecked(on, { timeout: UI_TIMEOUT });
  await expect(input).toBeChecked({ checked: on, timeout: UI_TIMEOUT });
}

/**
 * "Vælg PDF" without the file dialog: the hidden input takes the file. CI's plugin stack has no file storage, so the
 * server refuses the upload by design with a 400 ("Filer kan ikke gemmes på denne installation"); the host's
 * interceptor drops that body, so the editor shows only the generic "Ændringen blev ikke gemt". Returns the status. No preview is awaited: the editor redraws it only after a successful upload.
 */
export async function chooseSopRefused(page: Page, templateId: number, fieldId: number, index: number): Promise<number> {
  const sopPath = `${TEMPLATES_API}/${templateId}/fields/${fieldId}/sop`;
  const upload = waitForApiResponse(page, `POST ${sopPath}`, r => isApi(r, 'POST', sopPath), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(upload);
  await page.locator(`#complianceField-${index}SopInput`).setInputFiles(SOP_FIXTURE, { timeout: UI_TIMEOUT });
  return (await upload).status();
}
