import { test, expect, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import {
  ADMIN_EMAIL,
  ADMIN_PASSWORD,
  BASE_URL,
  apiToken,
  call,
  callOk,
  createUserInNewGroup,
  loginAs,
} from '../archive-api-helpers';
import { openRowActionMenu, clickMenuItem } from '../row-action-menu';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import {
  ACTION_CREATE_FOLLOW_UP,
  CONDITION_ABOVE_MAX,
  DANISH_LANGUAGE_ID,
  ENGLISH_LANGUAGE_ID,
  FOLDERS_API,
  FREQUENCY_MONTH,
  MODULE_MENU_ID,
  MODULE_MENU_LABEL,
  MY_EFORMS_API,
  PLUGIN,
  REPORT_MENU_HREF,
  REPORT_MENU_ID,
  REPORT_MENU_LABEL,
  SCHEDULED_CONTROL,
  STATUS_API,
  TEMPLATES_API,
  TEMPLATES_URL,
  TEXT,
  VANDSYSTEM,
  VISUAL_EDITOR_API,
  checkListIdOf,
  ciEnglish,
  fieldLabel,
  isApi,
  okBody,
  openMyEforms,
  openTemplateEditor,
  openTemplatesPage,
  readTemplate,
  selectedOption,
  setComplianceModule,
  sidebarEntries,
  templateRow,
  templatesNamed,
  waitForSidebar,
} from './compliance-module.helpers';

/**
 * The new Compliance module switched ON (shard zn, after compliance-module-off.spec.ts): the menu entry, "Skabeloner"
 * and its editor, the CI translation, the preview, the form lists that must not show template forms, Microting's
 * locked "Vandsystem", and a frequency surviving the host's own eForm editor.
 *
 * Setup turns the switch on through the API as the first user; teardown turns it off again. The tests share one
 * template, built in the second test, so they run serially.
 */

// Signing in (up to a minute on a cold app) plus up to four page calls (API_TIMEOUT / SLOW_API_TIMEOUT): 4 minutes.
// Tests doing more set their own budget below.
const LOGIN_AND_PAGE_TIMEOUT = 240000;

const rand = generateRandmString(6);
const folderName = `Egen mappe ${rand}`;
const templateName = `Tjekliste ${rand}`;
const numberLabel = `Vandmåler ${rand}`;
const checkBoxLabel = `Ingen utætheder ${rand}`;
const unit = 'm³';
const minValue = '0';
const maxValue = '300';
const followUpDays = '3';

// A non-administrator in a group of its own, with access to the plugin (as zm/compliance-existing-pages EP06).
const plainUser = {
  groupName: `zn-${rand.toLowerCase()}`,
  email: `zn-${rand.toLowerCase()}@example.com`,
  // Generated at run time: secret scanners flag a committed password-shaped literal. "Aa1" meets the password policy.
  password: `Aa1${generateRandmString(12)}`,
  firstName: 'Jane',
  lastName: `Doe ${rand}`,
  coreClaims: ['eforms_read', 'cases_read', 'case_read'],
  pluginClaims: { 'eform-backend-configuration-plugin': ['backend_configuration_plugin_access', 'properties_get'] },
  redirectLink: '/plugins/backend-configuration-pn/files',
};

/** Set by the build test; the later tests need it. */
let folderId = 0;
let templateId = 0;

/** Matches an element whose whole text is `label`. */
function exactLabel(label: string): RegExp {
  return new RegExp(`^\\s*${label.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\s*$`);
}

function built(): void {
  expect(templateId, 'the build test must have saved the template').toBeGreaterThan(0);
}

/** Clicks Gem in the module's editor and waits for the save, the reload and the new preview. Returns the reload. */
async function saveInEditor(page: Page, id: number): Promise<any> {
  const put = waitForApiResponse(page, `PUT compliance-module/templates/${id}`,
    r => isApi(r, 'PUT', `${TEMPLATES_API}/${id}`), SLOW_API_TIMEOUT);
  const reload = waitForApiResponse(page, `GET compliance-module/templates/${id} after Gem`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}`), SLOW_API_TIMEOUT);
  const preview = waitForApiResponse(page, `GET compliance-module/templates/${id}/preview after Gem`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}/preview`), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(put, reload, preview);
  await page.locator('#complianceEditorSaveBtn').click({ timeout: UI_TIMEOUT });
  await okBody(await put, `saving template ${id}`);
  const model = (await okBody(await reload, `template ${id} after Gem`)).model;
  await okBody(await preview, `the preview of template ${id} after Gem`);
  return model;
}

test.describe.serial('The new Compliance module, switched on', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    // Switching on writes the menu entry and publishes "Vandsystem" through the SDK (SLOW_API_TIMEOUT), then one read.
    test.setTimeout(120000);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
  });

  test.afterAll(async ({ request }) => {
    // The switch off (SLOW_API_TIMEOUT) and its read, then up to five cleanup calls (API_TIMEOUT each): 4 minutes.
    test.setTimeout(240000);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    // Asserted, not logged: a tenant that cannot turn the module off is a defect.
    await setComplianceModule(request, token, false);
    // The user and group are only test data: logged, never thrown, like zm's cleanup.
    try {
      const users = await callOk(request, 'POST', '/api/admin/get-users', token, 'listing users', {
        data: { sort: 'Id', isSortDsc: true, pageIndex: 0, pageSize: 10000, offset: 0 },
      });
      const user = (users.model?.entities ?? []).find((u: any) => u.email === plainUser.email);
      if (user) {
        await callOk(request, 'GET', `/api/admin/delete-user/${user.id}`, token, `deleting ${plainUser.email}`);
      }
      const groups = await callOk(request, 'POST', '/api/security/groups/index', token, 'listing security groups', {
        data: { sort: 'Id', nameFilter: plainUser.groupName, pageIndex: 0, pageSize: 100, isSortDsc: false, offset: 0 },
      });
      const group = (groups.model?.entities ?? []).find((g: any) => g.groupName === plainUser.groupName);
      if (group) {
        await callOk(request, 'DELETE', `/api/security/groups/${group.id}`, token, `deleting ${plainUser.groupName}`);
      }
    } catch (err: any) {
      console.log(`zn cleanup of ${plainUser.email} (non-fatal): ${err?.message ?? err}`);
    }
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('an admin sees "Compliance (ny)" without a restart; a non-admin does not, and the URL redirects them', async ({
    page,
    browser,
  }) => {
    // The admin's login and page (as LOGIN_AND_PAGE_TIMEOUT), the non-admin's setup (about ten API calls, API_TIMEOUT
    // each) and their own login and URL: 7 minutes.
    test.setTimeout(420000);

    // The admin: the entry is there now, last in the root menu, and "Compliance" is still there unchanged.
    const entries = await sidebarEntries(page);
    expect(entries.filter(e => e.id === MODULE_MENU_ID), 'one "Compliance (ny)" entry, with its name and link')
      .toEqual([{ id: MODULE_MENU_ID, label: MODULE_MENU_LABEL, href: TEMPLATES_URL }]);
    expect(entries[entries.findIndex(e => e.id === MODULE_MENU_ID) - 1]?.id, '"Tjeklister" follows "Egenkontrol"')
      .toBe(`${PLUGIN}-compliance-egenkontrol`);
    expect(entries.findIndex(e => e.id === MODULE_MENU_ID), 'the module\'s entries come after "Compliance"')
      .toBeGreaterThan(entries.findIndex(e => e.id === REPORT_MENU_ID));
    // M2: Egenkontrol › Status replaces it, so while the module is on it is marked " (gammel)", in place.
    expect(entries.filter(e => e.id === REPORT_MENU_ID), '"Compliance" stays, marked " (gammel)"')
      .toEqual([{ id: REPORT_MENU_ID, label: `${REPORT_MENU_LABEL} (gammel)`, href: REPORT_MENU_HREF }]);

    const status = waitForApiResponse(page, 'GET compliance-module/status from the guard',
      r => isApi(r, 'GET', STATUS_API), API_TIMEOUT);
    const folders = waitForApiResponse(page, 'GET compliance-module/folders on Skabeloner',
      r => isApi(r, 'GET', FOLDERS_API), API_TIMEOUT);
    ignoreUnhandledRejections(status, folders);
    await page.locator(`app-navigation #${MODULE_MENU_ID}`).click({ timeout: UI_TIMEOUT });
    expect((await okBody(await status, 'the switch')).model?.enabled, 'the guard reads the switch on').toBe(true);
    await okBody(await folders, 'the folder tree');
    await expect(page).toHaveURL(`${BASE_URL}${TEMPLATES_URL}`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceTemplatesTitle')).toHaveText(TEXT.templatesTitle, { timeout: UI_TIMEOUT });

    // The non-admin, in a browser of its own.
    const adminToken = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await createUserInNewGroup(page.request, adminToken, plainUser);
    const userToken = await apiToken(page.request, plainUser.email, plainUser.password);
    const context = await browser.newContext();
    try {
      const userPage = await context.newPage();
      await loginAs(userPage, plainUser.email, plainUser.password);
      await waitForSidebar(userPage);
      await expect(userPage.locator(`app-navigation #${MODULE_MENU_ID}`)).toHaveCount(0, { timeout: UI_TIMEOUT });
      expect((await sidebarEntries(userPage)).filter(e => e.label === MODULE_MENU_LABEL
        || (e.href ?? '').includes('/compliance-module')), 'the non-admin has no entry for the module').toEqual([]);

      // By URL, inside the running app. The host's IsAdminGuard returns false for a non-admin (the route sets no
      // data.redirectTo, common/guards/refused-result.ts), which cancels the navigation; the router's default
      // canceledNavigationResolution 'replace' then puts back the URL of the last page it activated
      // (HistoryStateManager.restoreHistory -> resetUrlToCurrentUrlTree). So the user stays, signed in, on the page
      // they were on. A fresh page.goto would instead cancel the INITIAL navigation: the URL becomes '/' with no page
      // rendered at all, which is not a state worth pinning. The URL is pushed and announced with popstate, the
      // browser's own back/forward signal the router listens to, so no reload happens.
      // The sidebar can render on '/' before the sign-in's redirect to the group's redirectLink has run, and that
      // redirect then lands after the pushState below (seen in CI: expected '/', got '/files'). Wait for the landing
      // page itself, so it is the last page the router activated.
      const landing = `${BASE_URL}${plainUser.redirectLink}`;
      await expect(userPage, 'the non-admin lands on their group\'s redirect page').toHaveURL(landing,
        { timeout: API_TIMEOUT });
      await userPage.evaluate(path => {
        history.pushState(null, '', path);
        window.dispatchEvent(new PopStateEvent('popstate', { state: null }));
      }, TEMPLATES_URL);
      // The URL starts as the module's (pushed above), so only the router's rejection brings it back.
      await expect(userPage, 'the rejected navigation puts the URL back to the page the non-admin was on')
        .toHaveURL(landing, { timeout: UI_TIMEOUT });
      await expect(userPage.locator('#complianceTemplatesWorkspace')).toHaveCount(0, { timeout: UI_TIMEOUT });
      // Still signed in, on a rendered page: the sidebar is there.
      await waitForSidebar(userPage);
    } finally {
      await context.close();
    }
    // And by API: every module controller is admin only.
    await call(page.request, 'GET', STATUS_API, userToken, 'GET compliance-module/status as a non-admin', { status: 403 });
    await call(page.request, 'GET', TEMPLATES_API, userToken, 'GET compliance-module/templates as a non-admin',
      { status: 403 });
  });

  test('build a template with a folder, a frequency, a unit, limits and a condition, and save it', async ({ page }) => {
    // Login, the page, one folder, one template (SDK form), the editor and one save with its translation run,
    // reload and preview (SLOW_API_TIMEOUT each): 6 minutes.
    test.setTimeout(360000);
    await openTemplatesPage(page);

    // A folder of our own.
    await page.locator('#complianceNewFolderBtn').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceNewFolderInput').fill(folderName, { timeout: UI_TIMEOUT });
    const createFolder = waitForApiResponse(page, 'POST compliance-module/folders',
      r => isApi(r, 'POST', FOLDERS_API), API_TIMEOUT);
    const tree = waitForApiResponse(page, 'GET compliance-module/folders after the new folder',
      r => isApi(r, 'GET', FOLDERS_API), API_TIMEOUT);
    ignoreUnhandledRejections(createFolder, tree);
    await page.locator('#complianceNewFolderSaveBtn').click({ timeout: UI_TIMEOUT });
    folderId = (await okBody(await createFolder, 'creating the folder')).model;
    expect(folderId, 'the new folder id').toBeGreaterThan(0);
    await okBody(await tree, 'the folder tree');
    const folderButton = page.locator(`#complianceFolderTree #complianceFolder-${folderId}`);
    await expect(folderButton.locator('.archive-folder-row__name')).toHaveText(folderName, { timeout: UI_TIMEOUT });

    // "+ Ny tjekliste" goes into the selected folder.
    const filtered = waitForApiResponse(page, 'GET compliance-module/templates for the selected folder',
      r => isApi(r, 'GET', TEMPLATES_API) && new URL(r.url()).searchParams.get('folderId') === String(folderId),
      API_TIMEOUT);
    ignoreUnhandledRejections(filtered);
    await folderButton.click({ timeout: UI_TIMEOUT });
    await okBody(await filtered, 'the folder\'s templates');
    await page.locator('#complianceNewTemplateBtn').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceNewTemplateName').fill(templateName, { timeout: UI_TIMEOUT });
    const create = waitForApiResponse(page, 'POST compliance-module/templates',
      r => isApi(r, 'POST', TEMPLATES_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(create);
    await page.locator('#complianceNewTemplateSaveBtn').click({ timeout: UI_TIMEOUT });
    const createdId: number = (await okBody(await create, 'creating the template')).model;
    expect(createdId, 'the new template id').toBeGreaterThan(0);
    await expect(page).toHaveURL(`${BASE_URL}${TEMPLATES_URL}/${createdId}`, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorTitle')).toHaveText(templateName, { timeout: API_TIMEOUT });
    await expect(selectedOption(page, '#complianceEditorFolder')).toHaveText(folderName, { timeout: UI_TIMEOUT });

    // Field 0: a number with a unit, limits, "Hver måned" and "Over maks → Opret opfølgning om 3 dage".
    await page.locator('#complianceEditorAddField').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Type').selectOption({ label: TEXT.number }, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceField-0Number')).toBeVisible({ timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Label').fill(numberLabel, { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Unit').fill(unit, { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Min').fill(minValue, { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Max').fill(maxValue, { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Frequency').selectOption({ label: TEXT.everyMonth }, { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0RuleAdd').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0RuleCondition-0').selectOption({ label: TEXT.aboveMax }, { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0RuleAction-0').selectOption({ label: TEXT.createFollowUp },
      { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0RuleDays-0').fill(followUpDays, { timeout: UI_TIMEOUT });

    // Field 1: a yes/no.
    await page.locator('#complianceEditorAddField').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceField-1Type').selectOption({ label: TEXT.checkpoint }, { timeout: UI_TIMEOUT });
    await page.locator('#complianceField-1Label').fill(checkBoxLabel, { timeout: UI_TIMEOUT });

    const saved = await saveInEditor(page, createdId);
    templateId = createdId;
    await expect(page.locator('#complianceEditorError')).toHaveCount(0, { timeout: UI_TIMEOUT });

    expect(saved.type).toBe(SCHEDULED_CONTROL);
    expect(saved.folderId, 'the template is in our folder').toBe(folderId);
    expect(saved.isLocked).toBe(false);
    expect(saved.fields.map((f: any) => f.fieldType)).toEqual(['Number', 'CheckBox']);
    expect(saved.fields.map((f: any) => fieldLabel(f, DANISH_LANGUAGE_ID))).toEqual([numberLabel, checkBoxLabel]);
    const [number, checkBox] = saved.fields;
    expect({
      unitName: number.unitName,
      minValue: number.minValue,
      maxValue: number.maxValue,
      frequencyUnit: number.frequencyUnit,
      frequencyEvery: number.frequencyEvery,
      rules: number.rules.map((r: any) => ({ condition: r.condition, action: r.action, actionValue: r.actionValue })),
    }, 'the number field as saved').toEqual({
      unitName: unit,
      minValue,
      maxValue,
      frequencyUnit: FREQUENCY_MONTH,
      frequencyEvery: 1,
      rules: [{ condition: CONDITION_ABOVE_MAX, action: ACTION_CREATE_FOLLOW_UP, actionValue: followUpDays }],
    });
    expect({ frequencyUnit: checkBox.frequencyUnit, rules: checkBox.rules }, 'the yes/no keeps "Altid" and no condition')
      .toEqual({ frequencyUnit: null, rules: [] });

    // The editor shows the saved fields with their frequency.
    await expect(page.locator('#complianceEditorFieldToggle-0')).toHaveText(numberLabel, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorField-0')).toContainText(TEXT.everyMonth, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorFieldToggle-1')).toHaveText(checkBoxLabel, { timeout: UI_TIMEOUT });
  });

  test('a text is translated through the CI sentinel key', async ({ page }) => {
    built();
    // The template, read by API, has the English texts the save filled in.
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const model = await readTemplate(page.request, token, templateId);
    expect(model.fields.map((f: any) => fieldLabel(f, ENGLISH_LANGUAGE_ID)), 'the English labels')
      .toEqual([ciEnglish(numberLabel), ciEnglish(checkBoxLabel)]);
    expect(model.texts.find((t: any) => t.languageId === ENGLISH_LANGUAGE_ID)?.name, 'the English name')
      .toBe(ciEnglish(templateName));

    // The editor shows them under Sprog = English, and the preview draws them.
    await openTemplateEditor(page, templateId);
    const preview = waitForApiResponse(page, 'GET the English preview',
      r => isApi(r, 'GET', `${TEMPLATES_API}/${templateId}/preview`)
        && new URL(r.url()).searchParams.get('languageId') === String(ENGLISH_LANGUAGE_ID), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(preview);
    await page.locator('#complianceEditorChangeLanguage').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceEditorLanguage').selectOption({ label: TEXT.english }, { timeout: UI_TIMEOUT });
    await okBody(await preview, 'the English preview');
    await expect(page.locator('#complianceEditorName')).toHaveValue(ciEnglish(templateName), { timeout: UI_TIMEOUT });
    await page.locator('#complianceEditorFieldToggle-0').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceField-0Label')).toHaveValue(ciEnglish(numberLabel), { timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePreview .compliance-preview-label'))
      .toHaveText([`${ciEnglish(numberLabel)} (${unit})`, ciEnglish(checkBoxLabel)], { timeout: UI_TIMEOUT });
  });

  test('the preview shows the saved fields, with "(m³)" on the number', async ({ page }) => {
    built();
    await openTemplateEditor(page, templateId);
    const preview = page.locator('#compliancePreview');
    const cards = preview.locator('[data-field-type]');
    await expect(cards).toHaveCount(2, { timeout: UI_TIMEOUT });
    expect(await cards.evaluateAll(els => els.map(el => el.getAttribute('data-field-type'))), 'the fields\' types')
      .toEqual(['Number', 'CheckBox']);
    await expect(preview.locator('.compliance-preview-label'))
      .toHaveText([`${numberLabel} (${unit})`, checkBoxLabel], { timeout: UI_TIMEOUT });
    await expect(preview.locator('#compliancePreviewEmpty')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('the template is not in the task wizard\'s eForm picker or "Mine eForms"', async ({ page }) => {
    built();
    // Login, Mine eForms, the task wizard, its dialog and three picker searches (SLOW_API_TIMEOUT each): 6 minutes.
    test.setTimeout(360000);
    const hidden = [templateName, VANDSYSTEM.name];

    const myEforms = await openMyEforms(page);
    expect(myEforms.filter(label => hidden.includes(label)), 'Mine eForms lists no template form').toEqual([]);

    await leaveCurrentDocument(page);
    const properties = waitForApiResponse(page, 'GET task-wizard/properties on the task wizard',
      r => r.request().method() === 'GET' && new URL(r.url()).pathname === '/api/backend-configuration-pn/task-wizard/properties',
      API_TIMEOUT);
    ignoreUnhandledRejections(properties);
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/task-wizard`, { timeout: API_TIMEOUT });
    await properties;
    // The new-task dialog loads its default eForm ("Kvittering") when it opens.
    const defaultEform = waitForApiResponse(page, 'POST /api/templates/index for the dialog\'s default eForm',
      r => isApi(r, 'POST', MY_EFORMS_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(defaultEform);
    await page.locator('#createNewTaskBtn').click({ timeout: UI_TIMEOUT });
    const dialog = page.locator('mat-dialog-container');
    await expect(dialog).toBeVisible({ timeout: UI_TIMEOUT });
    await okBody(await defaultEform, 'the dialog\'s default eForm');

    const picker = dialog.locator('#createTemplateSelector');
    const panel = page.locator('ng-dropdown-panel');
    const search = async (term: string): Promise<string[]> => {
      const answer = waitForApiResponse(page, `POST /api/templates/index searching "${term}" in the picker`,
        r => isApi(r, 'POST', MY_EFORMS_API) && r.request().postDataJSON()?.nameFilter === term, SLOW_API_TIMEOUT);
      ignoreUnhandledRejections(answer);
      await picker.locator('input').fill(term, { timeout: UI_TIMEOUT });
      const labels: string[] = ((await okBody(await answer, `the picker's search for "${term}"`)).model?.templates ?? [])
        .map((t: any) => t.label);
      await expect(panel, 'the picker\'s list is open').toBeVisible({ timeout: UI_TIMEOUT });
      return labels;
    };

    // The picker finds an ordinary eForm, so an empty answer below means "left out", not "picker broken".
    const ordinary = await search('Kvittering');
    expect(ordinary, 'the picker finds "Kvittering"').toContain('Kvittering');
    await expect(panel.locator('.ng-option').filter({ hasText: exactLabel('Kvittering') }), 'the picker shows "Kvittering"')
      .toHaveCount(ordinary.filter(label => label === 'Kvittering').length, { timeout: UI_TIMEOUT });

    for (const name of hidden) {
      expect(await search(name), `the picker's search for "${name}" lists no template form`)
        .not.toContain(name);
      await expect(panel.locator('.ng-option').filter({ hasText: exactLabel(name) }),
        `the picker shows no "${name}"`).toHaveCount(0, { timeout: UI_TIMEOUT });
    }
  });

  test('"Vandsystem" is read-only and can be copied to an own folder', async ({ page }) => {
    // Login, the list, the editor, a copy (SDK form and translation run) and a save (SLOW_API_TIMEOUT each): 6 minutes.
    test.setTimeout(360000);
    expect(folderId, 'the build test must have created our folder').toBeGreaterThan(0);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const locked = (await templatesNamed(page.request, token, VANDSYSTEM.name)).filter(t => t.isLocked);
    expect(locked, 'one locked "Vandsystem", published when the module was switched on').toHaveLength(1);
    const vandsystem = locked[0];
    expect(vandsystem.folderName, 'in Microting\'s folder').toBe(VANDSYSTEM.folderPath[VANDSYSTEM.folderPath.length - 1]);

    // In the list: the lock, and no Slet.
    await openTemplatesPage(page);
    const row = templateRow(page, vandsystem.id);
    await expect(row.locator('td b')).toHaveText(VANDSYSTEM.name, { timeout: UI_TIMEOUT });
    await expect(row.locator('[id^="complianceTemplateLocked-"]')).toBeVisible({ timeout: UI_TIMEOUT });
    const menuItem = await openRowActionMenu(page, row, '"Vandsystem"');
    await expect(menuItem('complianceTemplateCopy')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(menuItem('complianceTemplateDelete')).toHaveCount(0, { timeout: UI_TIMEOUT });
    const template = waitForApiResponse(page, `GET compliance-module/templates/${vandsystem.id} from Redigér`,
      r => isApi(r, 'GET', `${TEMPLATES_API}/${vandsystem.id}`), API_TIMEOUT);
    ignoreUnhandledRejections(template);
    await clickMenuItem(page, menuItem('complianceTemplateEdit'), 'Redigér');
    expect((await okBody(await template, '"Vandsystem"')).model?.isLocked, 'the editor reads it locked').toBe(true);

    // The editor: read-only, with the notice and "Kopiér til egen" in place of Gem.
    await expect(page.locator('#complianceEditorLocked')).toHaveText(TEXT.lockedNotice, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorSaveBtn')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorAddField')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorName')).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorFolder')).toBeDisabled({ timeout: UI_TIMEOUT });

    const copy = waitForApiResponse(page, `POST compliance-module/templates/${vandsystem.id}/copy`,
      r => isApi(r, 'POST', `${TEMPLATES_API}/${vandsystem.id}/copy`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(copy);
    await page.locator('#complianceEditorCopyBtn').click({ timeout: UI_TIMEOUT });
    const copyId: number = (await okBody(await copy, 'copying "Vandsystem"')).model;
    expect(copyId, 'the copy is a template of its own').not.toBe(vandsystem.id);
    await expect(page).toHaveURL(`${BASE_URL}${TEMPLATES_URL}/${copyId}`, { timeout: API_TIMEOUT });
    await expect(page.locator('#complianceEditorSaveBtn')).toBeVisible({ timeout: API_TIMEOUT });
    await expect(page.locator('#complianceEditorLocked')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // Into our folder, and saved.
    await page.locator('#complianceEditorFolder').selectOption({ label: folderName }, { timeout: UI_TIMEOUT });
    const saved = await saveInEditor(page, copyId);
    expect(saved.isLocked, 'the copy is editable').toBe(false);
    expect(saved.folderId, 'the copy is in our folder').toBe(folderId);
    expect(saved.fields.map((f: any) => fieldLabel(f, DANISH_LANGUAGE_ID)), 'the copy has Vandsystem\'s fields')
      .toEqual(VANDSYSTEM.fieldLabels);

    // The original is untouched.
    const original = await readTemplate(page.request, token, vandsystem.id);
    expect(original.isLocked, 'the original stays locked').toBe(true);
    expect(original.folderId, 'the original stays in Microting\'s folder').toBe(vandsystem.folderId);
  });

  test('a frequency set in the new editor survives a save in the host\'s editor opened by URL', async ({ page }) => {
    built();
    // Login, the host's editor and its save (SDK-backed, SLOW_API_TIMEOUT each), and the module's editor: 5 minutes.
    test.setTimeout(300000);
    const checkListId = await checkListIdOf(templateId);

    // The host's visual editor, by URL (the form is hidden from Mine eForms, so no link leads there).
    await leaveCurrentDocument(page);
    const load = waitForApiResponse(page, `GET template-visual-editor for form ${checkListId}`,
      r => isApi(r, 'GET', VISUAL_EDITOR_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(load);
    await page.goto(`${BASE_URL}/visual-editor/${checkListId}`, { timeout: API_TIMEOUT });
    await okBody(await load, `the host's editor reading form ${checkListId}`);
    const save = waitForApiResponse(page, `PUT template-visual-editor for form ${checkListId}`,
      r => isApi(r, 'PUT', VISUAL_EDITOR_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(save);
    await page.locator('#saveCreateEformBtn').click({ timeout: API_TIMEOUT });
    await okBody(await save, `the host's editor saving form ${checkListId}`);
    // The host's editor goes back to Mine eForms after a successful save.
    await expect(page).toHaveURL(`${BASE_URL}/`, { timeout: UI_TIMEOUT });

    // Reopened in the new editor: still "Hver måned".
    const model = await openTemplateEditor(page, templateId);
    const number = model.fields[0];
    expect({ label: fieldLabel(number, DANISH_LANGUAGE_ID), unit: number.frequencyUnit, every: number.frequencyEvery },
      'the number field\'s frequency after the host\'s save')
      .toEqual({ label: numberLabel, unit: FREQUENCY_MONTH, every: 1 });
    await expect(page.locator('#complianceEditorField-0')).toContainText(TEXT.everyMonth, { timeout: UI_TIMEOUT });
    await page.locator('#complianceEditorFieldToggle-0').click({ timeout: UI_TIMEOUT });
    await expect(selectedOption(page, '#complianceField-0Frequency')).toHaveText(TEXT.everyMonth, { timeout: UI_TIMEOUT });
  });
});
