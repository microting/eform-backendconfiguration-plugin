import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT } from '../wait-helpers';
import {
  propertyIdByName,
  saveToForm,
  seedPropertiesAndWorkers,
  workerGroupByName,
} from './compliance-control-sets.helpers';
import {
  DANISH_LANGUAGE_ID,
  fieldLabel,
  openTemplateEditor,
  openTemplatesPage,
  selectedOption,
  setComplianceModule,
  waitForSidebar,
} from './compliance-module.helpers';
import {
  RULES_TEXT,
  SavedField,
  SavedRule,
  SOP_NONE_TEXT,
  SOP_REFUSED_UI_TEXT,
  addTypedField,
  chooseSopRefused,
  createTemplateViaPage,
  expandField,
  setMatCheckbox,
} from './compliance-rules-editor.helpers';

/**
 * Part 4b of the Compliance module switched ON (shard zn): the template editor's new field types (Underskrift,
 * SOP (PDF), Infotekst), the SOP refusal (CI has no file storage), and the "Opret opfølgning" rule's "Gruppe" and "Haster".
 *
 * Setup turns the switch on through the API as the first user and seeds a property with a worker group and a live
 * worker through the pages (so "Gruppe" lists a group with members). No rollout is needed: the rule stores the group's
 * id, and the group is read back by name from the property. Each test makes its own template. Teardown turns the
 * switch off again.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute; API_TIMEOUT 30 s;
// SLOW_API_TIMEOUT 60 s for SDK-backed calls), so a hang is named by its own wait long before the budget ends.
const BUDGET = {
  // Token 30 s, the switch (SLOW_API_TIMEOUT), sign-in 1 min, a property, a group and a worker through the pages 8 min
  // (the seed parts 3 and 4 give the same budget), the two reads: 12 min.
  SETUP: 720000,
  // Token (API_TIMEOUT 30 s), the switch (SLOW_API_TIMEOUT 60 s) and its read-back (API_TIMEOUT 30 s): 2 min, no headroom.
  TEARDOWN: 120000,
  // Sign-in, the page, the template (SDK form), the save with its translation run, reload and preview, the upload and
  // its preview, the reload with the editor's own two calls (SLOW_API_TIMEOUT each): 9 min.
  EDITOR: 540000,
} as const;

const rand = generateRandmString(6);
const property = {
  name: `KS Rules ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
};
const group = `KS-rules-${rand}`;
const worker = {
  name: `KSr${rand}`, surname: 'Medarbejder', language: 'Dansk', workerEmail: `ks-r-${rand.toLowerCase()}@example.com`,
};

/** The field types as the API names them: "None" is the wire type of an Infotekst. */
const NEW_FIELD_TYPES = ['Signature', 'ShowPdf', 'None'];

let token = '';
let groupId = 0;

test.describe('The template editor: field types, SOP and rule options, switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, [property], [{ property: property.name, group, worker }]);
      const propertyId = await propertyIdByName(page.request, token, property.name);
      groupId = (await workerGroupByName(page.request, token, group, propertyId)).id;
      expect(groupId, 'the worker group has an id').toBeGreaterThan(0);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    const freshToken = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, freshToken, false);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('a template gets a required Underskrift, an SOP (PDF) with the uploaded file and an Infotekst, and keeps them after reload',
    async ({ page }) => {
      test.setTimeout(BUDGET.EDITOR);
      const name = `KS Felttyper ${rand}`;
      const labels = { signature: `Underskrift ${rand}`, sop: `Instruks ${rand}`, info: `Bemærk ${rand}` };

      await openTemplatesPage(page);
      const templateId = await createTemplateViaPage(page, name);

      await addTypedField(page, 0, RULES_TEXT.signature, labels.signature);
      await setMatCheckbox(page.locator('#complianceField-0Required'), true);
      await addTypedField(page, 1, RULES_TEXT.sop, labels.sop);
      // Not saved yet, so there is no field id to attach a PDF to.
      await expect(page.locator('#complianceField-1SopUnsaved'), 'the SOP asks to save first')
        .toBeVisible({ timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-1SopChoose'), 'no PDF can be chosen before the save')
        .toHaveCount(0, { timeout: UI_TIMEOUT });
      await addTypedField(page, 2, RULES_TEXT.info, labels.info);
      await expect(page.locator('#complianceField-2InfoHint'), 'the info text explains itself')
        .toBeVisible({ timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-2Required'), 'an info text is never required')
        .toHaveCount(0, { timeout: UI_TIMEOUT });

      const saved = await saveToForm(page, templateId);
      await expect(page.locator('#complianceEditorError')).toHaveCount(0, { timeout: UI_TIMEOUT });
      expect(saved.fields.map((f: SavedField) => f.fieldType), 'the types as saved').toEqual(NEW_FIELD_TYPES);
      expect(saved.fields.map((f: SavedField) => fieldLabel(f, DANISH_LANGUAGE_ID)), 'the labels as saved')
        .toEqual([labels.signature, labels.sop, labels.info]);
      expect(saved.fields[0].required, 'the Underskrift is required').toBe(true);
      const sopFieldId: number = saved.fields[1].fieldId;
      expect(sopFieldId, 'the SOP field has an id once saved').toBeGreaterThan(0);

      // The PDF is refused (CI has no file storage): the error line says so and the field stays without a PDF.
      await expandField(page, 1);
      await expect(page.locator('#complianceField-1SopNone'), 'no PDF yet').toHaveText(SOP_NONE_TEXT,
        { timeout: UI_TIMEOUT });
      expect(await chooseSopRefused(page, templateId, sopFieldId, 1), 'the upload is refused').toBe(400);
      await expect(page.locator('#complianceField-1SopError'), 'the refusal is shown in the SOP error line')
        .toContainText(SOP_REFUSED_UI_TEXT, { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-1SopNone'), 'still no PDF').toHaveText(SOP_NONE_TEXT,
        { timeout: UI_TIMEOUT });

      // A reload keeps all three fields and still no file.
      const reloaded = await openTemplateEditor(page, templateId);
      expect(reloaded.fields.map((f: SavedField) => f.fieldType), 'the types after reload').toEqual(NEW_FIELD_TYPES);
      expect(reloaded.fields[0].required, 'still required after reload').toBe(true);
      expect(reloaded.fields[1].sop ?? null, 'no SOP after reload').toBeNull();

      await expandField(page, 0);
      await expect(page.locator('#complianceField-0Required input[type="checkbox"]'), 'the Underskrift is shown required')
        .toBeChecked({ timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0Label')).toHaveValue(labels.signature, { timeout: UI_TIMEOUT });
      await expandField(page, 1);
      await expect(page.locator('#complianceField-1SopNone'), 'still no PDF after reload')
        .toHaveText(SOP_NONE_TEXT, { timeout: UI_TIMEOUT });
      await expandField(page, 2);
      await expect(page.locator('#complianceField-2Label')).toHaveValue(labels.info, { timeout: UI_TIMEOUT });
    });

  test('an opret opfølgning rule with Gruppe and Haster is saved, shown after reload, and GET templates/{id} has actionValue "7;g=<id>;u=1"',
    async ({ page }) => {
      test.setTimeout(BUDGET.EDITOR);
      const name = `KS Regler ${rand}`;
      const label = `Vandtryk ${rand}`;

      await openTemplatesPage(page);
      const templateId = await createTemplateViaPage(page, name);

      await addTypedField(page, 0, RULES_TEXT.number, label);
      await page.locator('#complianceField-0Max').fill('10', { timeout: UI_TIMEOUT });
      await page.locator('#complianceField-0RuleAdd').click({ timeout: UI_TIMEOUT });
      await page.locator('#complianceField-0RuleCondition-0')
        .selectOption({ label: RULES_TEXT.aboveMax }, { timeout: UI_TIMEOUT });
      await page.locator('#complianceField-0RuleAction-0')
        .selectOption({ label: RULES_TEXT.createFollowUp }, { timeout: UI_TIMEOUT });
      await page.locator('#complianceField-0RuleDays-0').fill('7', { timeout: UI_TIMEOUT });
      // The group list is loaded by the editor on open: the select waits for the option.
      await expect(page.locator('#complianceField-0RuleGroup-0 option', { hasText: group }),
        `the Gruppe select lists ${group}`).toHaveCount(1, { timeout: API_TIMEOUT });
      await page.locator('#complianceField-0RuleGroup-0').selectOption({ label: group }, { timeout: API_TIMEOUT });
      await setMatCheckbox(page.locator('#complianceField-0RuleUrgent-0'), true);

      const expected = `7;g=${groupId};u=1`;
      const saved = await saveToForm(page, templateId);
      await expect(page.locator('#complianceEditorError')).toHaveCount(0, { timeout: UI_TIMEOUT });
      expect(saved.fields[0].rules.map((r: SavedRule) => r.actionValue), 'the rule as saved').toEqual([expected]);

      // The editor shows the rule after a reload, from the server's value.
      const reloaded = await openTemplateEditor(page, templateId);
      expect(reloaded.fields[0].rules.map((r: SavedRule) => r.actionValue), 'the rule after reload').toEqual([expected]);
      await expandField(page, 0);
      await expect(page.locator('#complianceField-0RuleDays-0')).toHaveValue('7', { timeout: UI_TIMEOUT });
      await expect(selectedOption(page, '#complianceField-0RuleGroup-0'), 'the group is shown by name')
        .toHaveText(group, { timeout: API_TIMEOUT });
      await expect(page.locator('#complianceField-0RuleUrgent-0 input[type="checkbox"]'), 'Haster is on')
        .toBeChecked({ timeout: UI_TIMEOUT });
    });
});
