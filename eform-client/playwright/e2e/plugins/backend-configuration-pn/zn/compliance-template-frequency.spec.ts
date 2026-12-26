import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, loginAs } from '../archive-api-helpers';
import { UI_TIMEOUT } from '../wait-helpers';
import { saveToForm } from './compliance-control-sets.helpers';
import {
  openTemplateEditor,
  openTemplatesPage,
  selectedOption,
  setComplianceModule,
  waitForSidebar,
} from './compliance-module.helpers';
import { addTypedField, createTemplateViaPage, expandField } from './compliance-rules-editor.helpers';

/**
 * "Vis feltet: Andet …" of the Compliance module switched ON (shard zn): a field shown every N days.
 * "Altid" stays the default, "Andet …" opens the N row, "Hver N. dag" warns that the control becomes daily, an N out of
 * bounds is refused, and the value survives a save and a reload. Setup turns the switch on through the API; teardown
 * turns it off again.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute; API_TIMEOUT 30 s;
// SLOW_API_TIMEOUT 60 s for SDK-backed calls), so a hang is named by its own wait long before the budget ends.
const BUDGET = {
  // Token (API_TIMEOUT), the switch (SLOW_API_TIMEOUT) and its read-back (API_TIMEOUT): 2 min.
  SWITCH: 120000,
  // Sign-in, the page (two calls), the template (SDK form), one save with its reload and preview, the editor again
  // with its two calls (SLOW_API_TIMEOUT each): 8 min.
  EDITOR: 480000,
} as const;

const TEXT = {
  always: 'Altid',
  other: 'Andet …',
  days: 'dage',
  everyThirdDay: 'Hver 3. dag',
  dailyWarning: 'gør hele kontrollen daglig',
  outOfBounds: 'Hver N skal være et helt tal: dage 1-365, uger 1-52, måneder 1-24',
};

/** FieldFrequencyUnit.Day (SDK 11.0.4). */
const FREQUENCY_DAY = 4;

const rand = generateRandmString(6);

test.describe('The template editor: "Vis feltet: Andet …", switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SWITCH);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.SWITCH);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, false);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('a field shown every 3rd day: Altid by default, the daily warning, bounds, and it survives a reload',
    async ({ page }) => {
      test.setTimeout(BUDGET.EDITOR);
      const label = `Hver tredje dag ${rand}`;

      await openTemplatesPage(page);
      const templateId = await createTemplateViaPage(page, `KS Frekvens ${rand}`);
      await addTypedField(page, 0, 'Tekst', label);

      // A new field is "Altid", with the N row closed.
      await expect(selectedOption(page, '#complianceField-0Frequency'), 'a new field is Altid')
        .toHaveText(TEXT.always, { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0FrequencyCustom')).toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0FrequencyDailyWarning')).toHaveCount(0, { timeout: UI_TIMEOUT });

      // "Andet …" → every 3 days, with the warning.
      await page.locator('#complianceField-0FrequencyOther').click({ timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0FrequencyCustom')).toBeVisible({ timeout: UI_TIMEOUT });
      await page.locator('#complianceField-0FrequencyUnit').selectOption({ label: TEXT.days }, { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0FrequencyDailyWarning'), 'the daily warning')
        .toContainText(TEXT.dailyWarning, { timeout: UI_TIMEOUT });

      // Out of bounds: the editor says so.
      await page.locator('#complianceField-0FrequencyEvery').fill('366', { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0').getByRole('alert').filter({ hasText: TEXT.outOfBounds }),
        'an N above 365 days is refused').toBeVisible({ timeout: UI_TIMEOUT });
      await page.locator('#complianceField-0FrequencyEvery').fill('3', { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0').getByRole('alert').filter({ hasText: TEXT.outOfBounds }))
        .toHaveCount(0, { timeout: UI_TIMEOUT });

      const saved = await saveToForm(page, templateId);
      await expect(page.locator('#complianceEditorError')).toHaveCount(0, { timeout: UI_TIMEOUT });
      expect({ unit: saved.fields[0].frequencyUnit, every: saved.fields[0].frequencyEvery }, 'the field as saved')
        .toEqual({ unit: FREQUENCY_DAY, every: 3 });
      await expect(page.locator('#complianceEditorField-0'), 'the field row names the frequency')
        .toContainText(TEXT.everyThirdDay, { timeout: UI_TIMEOUT });

      // Opened again: the N row shows the stored value and the warning stays.
      await openTemplateEditor(page, templateId);
      await expandField(page, 0);
      await expect(page.locator('#complianceField-0FrequencyEvery')).toHaveValue('3', { timeout: UI_TIMEOUT });
      await expect(selectedOption(page, '#complianceField-0FrequencyUnit')).toHaveText(TEXT.days,
        { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceField-0FrequencyDailyWarning')).toBeVisible({ timeout: UI_TIMEOUT });
    });
});
