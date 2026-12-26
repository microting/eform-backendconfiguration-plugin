import { test, expect, APIRequestContext, Page, Response } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, call, callOk, loginAs } from '../archive-api-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  waitForApiResponse,
} from '../wait-helpers';
import { propertyIdByName, seedPropertiesAndWorkers, workerGroupByName } from '../zn/compliance-control-sets.helpers';
import {
  DANISH_LANGUAGE_ID,
  FOLDERS_API,
  SCHEDULED_CONTROL,
  TEMPLATES_API,
  VANDSYSTEM,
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
import { lockedSetId, rollOut } from '../zn/compliance-status.helpers';

/**
 * Roadmap S2 on "Skabeloner" of the Compliance module switched ON (shard zo, after compliance-reports.spec.ts, which
 * turns the switch off in its teardown): three folder levels, deleting an empty folder tree, "Uden mappe", moving
 * many templates, search in the points, the "Ja / Nej" preset, and "Bruges på N ejendomme".
 *
 * Setup turns the switch on as the first user, seeds one property with one worker in one group, rolls Microting's
 * locked set "Miljøtilsyn" out to it (so the locked "Vandsystem" is used there), and makes the spec's folders and two
 * templates through the API. Teardown deletes the templates and folders (logged, never thrown) and turns the switch
 * off again (asserted). The property, worker and rollout stay, as the other compliance specs leave theirs.
 */

const rand = generateRandmString(6);
const property = {
  name: `S2 Ejendom ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
};
const group = `S2-${rand}`;
const worker = {
  property: property.name,
  group,
  worker: {
    name: `S2w${rand}`, surname: 'Medarbejder', language: 'Dansk', workerEmail: `s2-${rand.toLowerCase()}@example.com`,
  },
};
const pointLabel = `Punkt ${rand}`;
const presetLabel = `Utætheder ${rand}`;
const firstName = `S2 Første ${rand}`;
const secondName = `S2 Anden ${rand}`;

let token = '';
/** Egne › Stalde › Stald (three levels), made in setup. */
const folders = { top: 0, middle: 0, third: 0 };
let firstId = 0;
let secondId = 0;
/** Every folder this spec made, deepest last, for the teardown. */
const madeFolders: number[] = [];
let switchedOn = false;

function folderRow(page: Page, id: number) {
  return page.locator(`#complianceFolderTree [data-folder-id="${id}"]`);
}

function isTemplateList(r: Response, param: string, value: string): boolean {
  return isApi(r, 'GET', TEMPLATES_API) && new URL(r.url()).searchParams.get(param) === value;
}

/** Picks the "Flyt til mappe …" option whose text ends with `label` (folders are indented by their depth). */
async function moveTicked(page: Page, label: string, expected: { templateIds: number[]; folderId: number | null }) {
  const option = page.locator('#complianceMoveTarget option').filter({ hasText: new RegExp(`${label}\\s*$`) });
  await expect(option, `one "Flyt til mappe" option ${label}`).toHaveCount(1, { timeout: UI_TIMEOUT });
  const value = await option.getAttribute('value', { timeout: UI_TIMEOUT });
  const move = waitForApiResponse(page, 'POST compliance-module/templates/move',
    r => isApi(r, 'POST', `${TEMPLATES_API}/move`), API_TIMEOUT);
  const folderReload = waitForApiResponse(page, 'GET compliance-module/folders after the move',
    r => isApi(r, 'GET', FOLDERS_API), API_TIMEOUT);
  ignoreUnhandledRejections(move, folderReload);
  await page.locator('#complianceMoveTarget').selectOption(value!, { timeout: UI_TIMEOUT });
  const response = await move;
  const sent = response.request().postDataJSON();
  expect({ templateIds: [...sent.templateIds].sort((a: number, b: number) => a - b), folderId: sent.folderId },
    'the move sends the ticked templates and the folder').toEqual(expected);
  await okBody(response, `moving to ${label}`);
  await okBody(await folderReload, 'the folder tree after the move');
  await expect(page.locator('#complianceMoveBar'), 'the selection is cleared after the move')
    .toHaveCount(0, { timeout: UI_TIMEOUT });
}

let requestContext: APIRequestContext | null = null;

async function folderOfTemplate(id: number): Promise<number | null> {
  return (await readTemplate(requestContext!, token, id)).folderId;
}

test.describe.serial('Skabeloner small items (S2), switched on', () => {
  // Signing in (up to a minute on a cold app) plus a few page calls (API_TIMEOUT / SLOW_API_TIMEOUT): 4 minutes.
  test.describe.configure({ timeout: 240000 });

  test.beforeAll(async ({ browser, playwright }) => {
    // The switch (SLOW_API_TIMEOUT), one property and one worker through their pages (the worker goes through the
    // SDK: about two minutes), the rollout's run (SLOW_API_TIMEOUT * 3), and seven API calls: 8 minutes.
    test.setTimeout(480000);
    requestContext = await playwright.request.newContext();
    token = await apiToken(requestContext, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(requestContext, token, true);
    switchedOn = true;

    const page = await browser.newPage();
    try {
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, [property], [worker]);
    } finally {
      await page.close();
    }
    const propertyId = await propertyIdByName(requestContext, token, property.name);
    const groupId = (await workerGroupByName(requestContext, token, group, propertyId)).id;
    await rollOut(requestContext, token, {
      setId: await lockedSetId(requestContext, token), propertyId, propertyName: property.name, groupId,
      rolloutName: `S2 Udrulning ${rand}`,
    });

    const folder = async (name: string, parentId: number | null) => {
      const id = (await callOk(requestContext!, 'POST', FOLDERS_API, token, `creating folder ${name}`,
        { data: { name, parentId } })).model as number;
      madeFolders.push(id);
      return id;
    };
    folders.top = await folder(`S2 Egne ${rand}`, null);
    folders.middle = await folder(`S2 Stalde ${rand}`, folders.top);
    folders.third = await folder(`S2 Stald ${rand}`, folders.middle);

    const template = async (name: string) => (await callOk(requestContext!, 'POST', TEMPLATES_API, token,
      `creating template ${name}`, { data: { name, type: SCHEDULED_CONTROL, folderId: null }, timeout: SLOW_API_TIMEOUT }))
      .model as number;
    firstId = await template(firstName);
    secondId = await template(secondName);
    // The first template gets one point, so "Søg" can find it by that point alone.
    const model = await readTemplate(requestContext, token, firstId);
    model.fields = [{
      fieldId: null, fieldKey: null, fieldType: 'Text', required: false, displayIndex: 0,
      texts: [{ languageId: DANISH_LANGUAGE_ID, label: pointLabel, description: '' }], options: [],
      unitName: null, minValue: null, maxValue: null, decimalCount: null, frequencyUnit: null, frequencyEvery: null,
      retired: false, rules: [],
    }];
    await callOk(requestContext, 'PUT', `${TEMPLATES_API}/${firstId}`, token, `adding ${pointLabel}`,
      { data: model, timeout: SLOW_API_TIMEOUT });
  });

  test.afterAll(async () => {
    // Up to eight cleanup calls (API_TIMEOUT each) and the switch off (SLOW_API_TIMEOUT) with its read: 6 minutes.
    test.setTimeout(360000);
    if (!requestContext) {
      return;
    }
    try {
      for (const id of [firstId, secondId].filter(x => x > 0)) {
        await callOk(requestContext, 'DELETE', `${TEMPLATES_API}/${id}`, token, `deleting template ${id}`,
          { timeout: SLOW_API_TIMEOUT });
      }
      // The tops of the spec's trees, as far as they are still there; deleting a tree removes its subfolders.
      const live = await callOk(requestContext, 'GET', FOLDERS_API, token, 'the folder tree before cleanup');
      const tops = (live.model ?? []).map((n: { id: number }) => n.id).filter((id: number) => madeFolders.includes(id));
      for (const id of tops) {
        await callOk(requestContext, 'DELETE', `${FOLDERS_API}/${id}/tree`, token, `deleting folder tree ${id}`);
      }
    } catch (err: any) {
      console.log(`zo S2 cleanup (non-fatal): ${err?.message ?? err}`);
    }
    if (switchedOn) {
      // Asserted, not logged: a tenant that cannot turn the module off is a defect.
      await setComplianceModule(requestContext, token, false);
    }
    await requestContext.dispose();
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('three folder levels: "+ Ny mappe" on the third level goes beside it, and a fourth level is refused', async ({
    page,
  }) => {
    await call(page.request, 'POST', FOLDERS_API, token, 'a folder on a fourth level',
      { data: { name: `S2 For dybt ${rand}`, parentId: folders.third }, status: 400 });

    await openTemplatesPage(page);
    await page.locator(`#complianceFolder-${folders.third}`).click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceNewFolderBtn').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceNewFolderInput').fill(`S2 Ved siden af ${rand}`, { timeout: UI_TIMEOUT });
    const create = waitForApiResponse(page, 'POST compliance-module/folders', r => isApi(r, 'POST', FOLDERS_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(create);
    await page.locator('#complianceNewFolderSaveBtn').click({ timeout: UI_TIMEOUT });
    const response = await create;
    expect(response.request().postDataJSON().parentId, 'beside "Stald": under "Stalde"').toBe(folders.middle);
    const id = (await okBody(response, 'the new folder')).model as number;
    madeFolders.push(id);
    await expect(folderRow(page, id), 'the new folder is in the tree').toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(folderRow(page, id)).toHaveAttribute('style', /--adhoc-folder-depth: 2/, { timeout: UI_TIMEOUT });
  });

  test('moves two ticked templates into a folder, then one to "Uden mappe", which lists it', async ({ page }) => {
    await openTemplatesPage(page);
    for (const id of [firstId, secondId]) {
      await templateRow(page, id).locator('mat-checkbox input').check({ timeout: UI_TIMEOUT });
    }
    await expect(page.locator('#complianceSelectedCount')).toHaveText('2 valgt', { timeout: UI_TIMEOUT });
    await moveTicked(page, `S2 Stald ${rand}`,
      { templateIds: [firstId, secondId].sort((a, b) => a - b), folderId: folders.third });
    expect([await folderOfTemplate(firstId), await folderOfTemplate(secondId)], 'both are in "Stald"')
      .toEqual([folders.third, folders.third]);
    await expect(folderRow(page, folders.third).locator('.archive-folder-row__count')).toHaveText('2',
      { timeout: UI_TIMEOUT });

    await templateRow(page, secondId).locator('mat-checkbox input').check({ timeout: UI_TIMEOUT });
    await moveTicked(page, 'Uden mappe', { templateIds: [secondId], folderId: null });
    expect(await folderOfTemplate(secondId), 'out of every folder').toBeNull();

    const list = waitForApiResponse(page, 'GET compliance-module/templates?withoutFolder=true',
      r => isTemplateList(r, 'withoutFolder', 'true'), API_TIMEOUT);
    ignoreUnhandledRejections(list);
    await page.locator('#complianceFolderNone button').click({ timeout: UI_TIMEOUT });
    const shown = (await okBody(await list, '"Uden mappe"')).model as { id: number; folderName: string | null }[];
    expect(shown.every(t => t.folderName === null), 'only templates without a folder').toBe(true);
    await expect(templateRow(page, secondId), '"Anden" is under "Uden mappe"').toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(templateRow(page, firstId), '"Første" is not').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceFolderNone .archive-folder-row__count'))
      .toHaveText(String(shown.length), { timeout: UI_TIMEOUT });
  });

  test('"Søg" finds a template by one of its points', async ({ page }) => {
    await openTemplatesPage(page);
    const list = waitForApiResponse(page, `GET compliance-module/templates?search=${pointLabel}`,
      r => isTemplateList(r, 'search', pointLabel), API_TIMEOUT);
    ignoreUnhandledRejections(list);
    await page.locator('#complianceTemplateSearch').fill(pointLabel, { timeout: UI_TIMEOUT });
    const found = (await okBody(await list, 'the search')).model as { id: number }[];
    expect(found.map(t => t.id), 'only the template with that point').toEqual([firstId]);
    await expect(page.locator('#complianceTemplatesTable tbody tr[data-template-id]'))
      .toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(templateRow(page, firstId)).toHaveCount(1, { timeout: UI_TIMEOUT });
  });

  test('"+ Ja / Nej" adds a single choice with the answers Ja and Nej, saved in Danish', async ({ page }) => {
    await openTemplateEditor(page, secondId);
    await page.locator('#complianceEditorAddPreset-yesNo').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceField-0Option-0')).toHaveValue('Ja', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceField-0Option-1')).toHaveValue('Nej', { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Label').fill(presetLabel, { timeout: UI_TIMEOUT });

    const put = waitForApiResponse(page, `PUT compliance-module/templates/${secondId}`,
      r => isApi(r, 'PUT', `${TEMPLATES_API}/${secondId}`), SLOW_API_TIMEOUT);
    const reload = waitForApiResponse(page, `GET compliance-module/templates/${secondId} after Gem`,
      r => isApi(r, 'GET', `${TEMPLATES_API}/${secondId}`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(put, reload);
    await page.locator('#complianceEditorSaveBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await put, 'saving the preset field');
    const saved = (await okBody(await reload, 'the template after Gem')).model;

    const field = saved.fields.find((f: any) => f.texts.some((t: any) => t.label === presetLabel));
    expect(field?.fieldType, 'a single choice').toBe('SingleSelect');
    expect(field.options.map((o: any) => o.texts.find((t: any) => t.languageId === DANISH_LANGUAGE_ID)?.text),
      'its Danish answers').toEqual(['Ja', 'Nej']);
  });

  test('deletes an empty folder tree after confirmation', async ({ page }) => {
    const top = (await callOk(page.request, 'POST', FOLDERS_API, token, 'an empty folder',
      { data: { name: `S2 Tom ${rand}`, parentId: null } })).model as number;
    const below = (await callOk(page.request, 'POST', FOLDERS_API, token, 'its empty subfolder',
      { data: { name: `S2 Tom under ${rand}`, parentId: top } })).model as number;
    madeFolders.push(top, below);

    await openTemplatesPage(page);
    await expect(folderRow(page, folders.third), '"Stald" is drawn').toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(folderRow(page, folders.third).locator('.adhoc-folder-row__delete'),
      'a folder with templates has no "Slet"').toHaveCount(0, { timeout: UI_TIMEOUT });
    await page.locator(`#complianceFolderDelete-${top}`).click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceFolderDeleteConfirm'))
      .toContainText(`Slet mappen S2 Tom ${rand} og dens tomme undermapper? Den er tom.`, { timeout: UI_TIMEOUT });
    const remove = waitForApiResponse(page, `DELETE compliance-module/folders/${top}/tree`,
      r => isApi(r, 'DELETE', `${FOLDERS_API}/${top}/tree`), API_TIMEOUT);
    ignoreUnhandledRejections(remove);
    await page.locator('#complianceFolderDeleteConfirmBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await remove, 'deleting the folder tree');

    await expect(folderRow(page, top), 'the folder is gone').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(folderRow(page, below), 'and its subfolder').toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('"Bruges på N ejendomme" on the locked "Vandsystem" opens the properties, the seeded one among them', async ({
    page,
  }) => {
    const locked = (await templatesNamed(page.request, token, VANDSYSTEM.name)).filter(t => t.isLocked);
    expect(locked, 'Microting\'s one "Vandsystem"').toHaveLength(1);
    const [vandsystem] = locked;
    const count = (vandsystem as any).propertyCount as number;
    expect(count, 'the rollout in setup put "Vandsystem" on the seeded property').toBeGreaterThanOrEqual(1);

    await openTemplatesPage(page);
    const chip = templateRow(page, vandsystem.id).locator('[id^="complianceTemplateUsage-"]');
    await expect(chip).toHaveText(new RegExp(`^\\s*Bruges på ${count} ${count === 1 ? 'ejendom' : 'ejendomme'}\\b`),
      { timeout: UI_TIMEOUT });

    const usage = waitForApiResponse(page, `GET compliance-module/templates/${vandsystem.id}/usage`,
      r => isApi(r, 'GET', `${TEMPLATES_API}/${vandsystem.id}/usage`), API_TIMEOUT);
    ignoreUnhandledRejections(usage);
    await chip.click({ timeout: UI_TIMEOUT });
    const properties = (await okBody(await usage, 'the properties of "Vandsystem"')).model as { propertyName: string }[];
    expect(properties, 'one row per counted property').toHaveLength(count);
    const items = page.locator('#complianceUsageProperties li[data-property-id]');
    await expect(items).toHaveCount(count, { timeout: UI_TIMEOUT });
    await expect(items.filter({ hasText: property.name }), 'the seeded property').toHaveCount(1, { timeout: UI_TIMEOUT });
    await page.locator('#complianceUsageCloseBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceUsageProperties')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
