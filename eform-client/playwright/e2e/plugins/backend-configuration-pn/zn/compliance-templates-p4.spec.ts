import { test, expect, APIRequestContext, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  waitForApiResponse,
} from '../wait-helpers';
import { captureState } from './compliance-control-sets.helpers';
import {
  ENGLISH_LANGUAGE_ID,
  FOLDERS_API,
  SCHEDULED_CONTROL,
  TEMPLATES_API,
  checkListIdOf,
  ciEnglish,
  isApi,
  okBody,
  openTemplatesPage,
  setComplianceModule,
  templateRow,
  waitForSidebar,
} from './compliance-module.helpers';

/**
 * P4 "Tjeklister polish" of the Compliance module switched ON (shard zn): type chips and rows with their icons, the
 * shown count, "Fold alle ud" / "Fold alle sammen" with the drag hint, dragging a checklist onto a folder and a folder
 * into another, and "Oversæt N skabeloner" (every active language; the CI translator answers "[<code>] <text>").
 *
 * Setup turns the switch on and makes, through the API, one template and two top folders. The template's English
 * name row is then removed in the SDK database, so the button has at least that template to translate; the run only
 * fills missing rows, so no other spec's texts change. Teardown deletes the template and folders (logged, never
 * thrown) and turns the switch off again (asserted).
 */

const BUDGET = {
  // Token (API_TIMEOUT), the switch (SLOW_API_TIMEOUT), a template (SDK form, SLOW_API_TIMEOUT), two folders and two
  // SQL calls (API_TIMEOUT each): 5 min.
  SETUP: 300000,
  // Sign-in (up to a minute), the page (two calls), a few page calls (SLOW_API_TIMEOUT at most each): 4 min.
  PAGE: 240000,
} as const;

const TEXT = {
  expandAll: 'Fold alle ud',
  collapseAll: 'Fold alle sammen',
  dragHint: 'Træk en mappe eller tjekliste for at flytte den.',
  searchPlaceholder: 'Søg tjekliste eller punkt',
};

const rand = generateRandmString(6);
const templateName = `P4 Tjek ${rand}`;
const parentName = `P4 Egne ${rand}`;
const childName = `P4 Andre ${rand}`;

let token = '';
let templateId = 0;
let formId = 0;
const folders = { parent: 0, child: 0 };
let switchedOn = false;
let requestContext: APIRequestContext | null = null;

const SDK = customerDatabase('SDK');

function folderRow(page: Page, id: number) {
  return page.locator(`#complianceFolderTree [data-folder-id="${id}"]`);
}

async function englishName(): Promise<string> {
  return (await runMariadbSql(
    `SELECT Text FROM CheckListTranslations WHERE CheckListId = ${formId} AND LanguageId = ${ENGLISH_LANGUAGE_ID} `
      + `AND WorkflowState <> 'removed' ORDER BY Id LIMIT 1;`,
    `read the English name of template ${templateId}`, SDK)).trim();
}

test.describe.serial('Tjeklister polish (P4), switched on', () => {
  test.describe.configure({ timeout: BUDGET.PAGE });

  test.beforeAll(async ({ playwright }) => {
    test.setTimeout(BUDGET.SETUP);
    requestContext = await playwright.request.newContext();
    token = await apiToken(requestContext, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(requestContext, token, true);
    switchedOn = true;

    templateId = (await callOk(requestContext, 'POST', TEMPLATES_API, token, `creating template ${templateName}`,
      { data: { name: templateName, type: SCHEDULED_CONTROL, folderId: null }, timeout: SLOW_API_TIMEOUT }))
      .model as number;
    folders.parent = (await callOk(requestContext, 'POST', FOLDERS_API, token, `creating folder ${parentName}`,
      { data: { name: parentName, parentId: null } })).model as number;
    folders.child = (await callOk(requestContext, 'POST', FOLDERS_API, token, `creating folder ${childName}`,
      { data: { name: childName, parentId: null } })).model as number;

    // No English row for the name, as when English is turned on after the template was made.
    formId = await checkListIdOf(templateId);
    await runMariadbSql(
      `DELETE FROM CheckListTranslations WHERE CheckListId = ${formId} AND LanguageId = ${ENGLISH_LANGUAGE_ID};`,
      `remove the English name of template ${templateId}`, SDK);
    expect(await englishName(), 'arrange: no English name').toBe('');
  });

  test.afterAll(async () => {
    // A template delete (SLOW_API_TIMEOUT), two folder deletes (API_TIMEOUT each) and the switch off: 4 min.
    test.setTimeout(240000);
    if (!requestContext) {
      return;
    }
    try {
      if (templateId) {
        await callOk(requestContext, 'DELETE', `${TEMPLATES_API}/${templateId}`, token, `deleting template ${templateId}`,
          { timeout: SLOW_API_TIMEOUT });
      }
      const live = await callOk(requestContext, 'GET', FOLDERS_API, token, 'the folder tree before cleanup');
      const tops = (live.model ?? []).map((n: { id: number }) => n.id)
        .filter((id: number) => id === folders.parent || id === folders.child);
      for (const id of tops) {
        await callOk(requestContext, 'DELETE', `${FOLDERS_API}/${id}/tree`, token, `deleting folder tree ${id}`);
      }
    } catch (err: any) {
      console.log(`zn P4 cleanup (non-fatal): ${err?.message ?? err}`);
    }
    if (switchedOn) {
      await setComplianceModule(requestContext, token, false);
    }
    await requestContext.dispose();
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('type chips and rows carry their icons; the count and the search placeholder are as in Skallen', async ({
    page,
  }) => {
    await openTemplatesPage(page);
    await expect(page.locator('#complianceTypeChip-1 mat-icon')).toHaveText('event_repeat', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceTypeChip-2 mat-icon')).toHaveText('edit_note', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceTypeChip-3 mat-icon')).toHaveText('view_kanban', { timeout: UI_TIMEOUT });
    await expect(templateRow(page, templateId).locator('.tag mat-icon')).toHaveText('event_repeat',
      { timeout: UI_TIMEOUT });
    const rows = await page.locator('#complianceTemplatesTable tbody tr[data-template-id]').count();
    await expect(page.locator('#complianceTemplateCount'))
      .toHaveText(rows === 1 ? '1 tjekliste' : `${rows} tjeklister`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceTemplateSearch'))
      .toHaveAttribute('placeholder', TEXT.searchPlaceholder, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceFolderExpandAll')).toContainText(TEXT.expandAll, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceFolderCollapseAll')).toContainText(TEXT.collapseAll, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceFolderDragHint')).toHaveText(TEXT.dragHint, { timeout: UI_TIMEOUT });
    await captureState(page, 'p4-tjeklister-before-translate');
  });

  test('"Oversæt N skabeloner" translates the template in English and the button counts down', async ({ page }) => {
    const status = waitForApiResponse(page, 'GET compliance-module/templates/translation-status',
      r => isApi(r, 'GET', `${TEMPLATES_API}/translation-status`), API_TIMEOUT);
    ignoreUnhandledRejections(status);
    await openTemplatesPage(page);
    const before = (await okBody(await status, 'the translation status')).model as
      { templateCount: number; available: boolean };
    expect(before.available, 'CI runs the fake translator').toBe(true);
    expect(before.templateCount, 'at least the arranged template misses a translation').toBeGreaterThanOrEqual(1);
    const button = page.locator('#complianceTranslateAllBtn');
    await expect(button).toContainText(before.templateCount === 1
      ? 'Oversæt 1 skabelon' : `Oversæt ${before.templateCount} skabeloner`, { timeout: UI_TIMEOUT });

    const run = waitForApiResponse(page, 'POST compliance-module/templates/translate',
      r => isApi(r, 'POST', `${TEMPLATES_API}/translate`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(run);
    await button.click({ timeout: UI_TIMEOUT });
    const result = (await okBody(await run, 'translating the first batch')).model as
      { templates: number; untranslated: number };
    expect(result.templates, 'the first batch filled templates').toBeGreaterThanOrEqual(1);
    expect(result.untranslated, 'the CI translator answers every text').toBe(0);

    // The page repeats the call per batch until nothing is missing.
    await expect(button, 'no button once nothing misses a translation').toHaveCount(0, { timeout: SLOW_API_TIMEOUT });
    await expect(page.locator('#complianceTranslateResult')).toBeVisible({ timeout: UI_TIMEOUT });
    expect(await englishName(), 'the English name is translated').toBe(ciEnglish(templateName));
    await captureState(page, 'p4-tjeklister-after-translate');
  });

  test('drags a checklist onto a folder, then that folder into another', async ({ page }) => {
    await openTemplatesPage(page);
    await expect(folderRow(page, folders.parent)).toHaveCount(1, { timeout: UI_TIMEOUT });

    const move = waitForApiResponse(page, 'POST compliance-module/templates/move',
      r => isApi(r, 'POST', `${TEMPLATES_API}/move`), API_TIMEOUT);
    ignoreUnhandledRejections(move);
    await templateRow(page, templateId).dragTo(folderRow(page, folders.child), { timeout: UI_TIMEOUT });
    const moved = await move;
    expect(moved.request().postDataJSON(), 'the dragged checklist into the folder')
      .toEqual({ templateIds: [templateId], folderId: folders.child });
    await okBody(moved, 'moving the checklist');
    await expect(folderRow(page, folders.child).locator('.archive-folder-row__count')).toHaveText('1',
      { timeout: UI_TIMEOUT });

    const update = waitForApiResponse(page, `PUT compliance-module/folders/${folders.child}`,
      r => isApi(r, 'PUT', `${FOLDERS_API}/${folders.child}`), API_TIMEOUT);
    ignoreUnhandledRejections(update);
    await folderRow(page, folders.child).dragTo(folderRow(page, folders.parent), { timeout: UI_TIMEOUT });
    const updated = await update;
    expect(updated.request().postDataJSON(), 'the folder under the other one')
      .toMatchObject({ name: childName, parentId: folders.parent });
    await okBody(updated, 'moving the folder');
    await expect(folderRow(page, folders.child), 'the folder is one level down')
      .toHaveAttribute('style', /--adhoc-folder-depth: 1/, { timeout: UI_TIMEOUT });

    // "Fold alle sammen" hides it under its parent; "Fold alle ud" shows it again.
    await page.locator('#complianceFolderCollapseAll').click({ timeout: UI_TIMEOUT });
    await expect(folderRow(page, folders.child)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await page.locator('#complianceFolderExpandAll').click({ timeout: UI_TIMEOUT });
    await expect(folderRow(page, folders.child)).toHaveCount(1, { timeout: UI_TIMEOUT });
    await captureState(page, 'p4-tjeklister-folders');
  });
});
