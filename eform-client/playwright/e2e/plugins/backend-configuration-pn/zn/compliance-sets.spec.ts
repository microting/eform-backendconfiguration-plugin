import { test, expect, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import {
  ADMIN_EMAIL,
  ADMIN_PASSWORD,
  apiToken,
  call,
  callOk,
  createUserInNewGroup,
  loginAs,
} from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import {
  SCHEDULED_CONTROL,
  TEMPLATES_API,
  VANDSYSTEM,
  isApi,
  okBody,
  openTemplatesPage,
  readTemplate,
  setComplianceModule,
  sidebarEntries,
  templatesNamed,
  waitForSidebar,
} from './compliance-module.helpers';
import {
  APPLIES_TO_EACH_OUTDOOR,
  APPLIES_TO_PROPERTY,
  CONTROLS_API,
  ControlSetListItem,
  LOCATION_OUTDOOR,
  MILJOETILSYN,
  MILJOETILSYN_COPY,
  PLANNING_URL,
  PROGRAM_URL,
  Planning,
  REPEAT_MONTH,
  SETS_API,
  STATE_CLOSED,
  STATE_NOT_STARTED,
  STATE_PAUSED,
  STATE_RUNNING,
  TEXT,
  WORKER_TAGS_API,
  addYesNoField,
  blockTitleText,
  calendarBlocks,
  captureState,
  controlAt,
  danishLabel,
  escapeRegExp,
  exactText,
  expectPartThreeStatus,
  expectRefusedByRouter,
  expectTimeLeftBefore,
  hasPath,
  isPlanningOf,
  nextUtcMidnight,
  openCalendarOn,
  openEditorWithDraft,
  openPlanning,
  openControlEditor,
  openProgram,
  openTaskListOn,
  ownPointsLabel,
  planningOf,
  planningRow,
  propertyIdByName,
  propertyLocationsApi,
  recordBrowserErrors,
  runPlanningAction,
  saveToForm,
  seedPropertiesAndWorkers,
  selectControl,
  selectSet,
  selectedOption,
  taskListOf,
  taskListRow,
  today,
  withBrowserErrors,
  workerGroupByName,
} from './compliance-control-sets.helpers';
import {
  RUN_TEXT,
  expectAllTaskDates,
  nextToPlan,
  openRunPage,
  planAllTasks,
  runPropertyCheck,
  saveInPlanning,
} from './compliance-run.helpers';

/**
 * Part 3 of the Compliance module switched ON (shard zn): Microting's locked set "Miljøtilsyn" and an own copy of it,
 * its rollout to two properties (one whose group has no members there), a second run that changes nothing, a
 * control's start, pause and close on "Planlægning", a place and own points, and a template in use going out through
 * "Kladde" and "Udgiv".
 *
 * Setup turns the switch on through the API as the first user and seeds two properties, each with a worker in a group
 * of its own, an outdoor place on the first, and an own scheduled template with one field. Teardown turns the switch
 * off again. The tests build on each other (the copied set, its rollout, its controls), so they run serially.
 *
 * The file name sorts last in the shard, after part 2's compliance-module-templates spec: both switched-off specs
 * (compliance-control-sets-off, compliance-module-off) must run on a tenant that never had the module.
 *
 * What the rollout makes: "Vandsystem" (the property itself) on both properties and the own template "Hver udendørs"
 * on the first property's outdoor place: three controls, all "Ikke startet" and so dimmed in the calendar.
 */

// Signing in (up to a minute on a cold app) plus up to five page calls (API_TIMEOUT / SLOW_API_TIMEOUT): 5 minutes.
// Tests doing more set their own budget below.
const LOGIN_AND_PAGE_TIMEOUT = 300000;

// Each hook's and test's own budget (test.setTimeout), named so the date guard below adds up the same values. Why each
// is that size is said where it is used.
const BUDGET = {
  SETUP: 720000,
  TEARDOWN: 240000,
  LOCKED_AND_COPY: 360000,
  NON_ADMIN: 420000,
  ROLLOUT: 360000,
  RUN: 540000,
  RUN_AGAIN: 480000,
  PLANNING: 540000,
  PLACES_AND_OWN_POINTS: 480000,
  DRAFT_AND_PUBLISH: 420000,
} as const;

const rand = generateRandmString(6);
const newProperty = (name: string) => ({
  name, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
});
const property1 = newProperty(`KS Hovedgård ${rand}`);
const property2 = newProperty(`KS Nørremark ${rand}`);
const group1 = `KS-staldfolk-${rand}`;
const group2 = `KS-marken-${rand}`;
const worker1 = { name: `KSa${rand}`, surname: 'Medarbejder', language: 'Dansk',
  workerEmail: `ks-a-${rand.toLowerCase()}@example.com` };
const worker2 = { name: `KSb${rand}`, surname: 'Medarbejder', language: 'Dansk',
  workerEmail: `ks-b-${rand.toLowerCase()}@example.com` };
const outdoorPlace = `Gylle ${rand}`;
const stablePlace = `Stald ${rand}`;
const templateName = `Tjek ${rand}`;
const fieldLabel = `Låg lukket ${rand}`;
const editedLabel = `Låg lukket og tæt ${rand}`;
const ownPointLabel = `Rist ren ${rand}`;

// A non-administrator in a group of its own, with access to the plugin (as part 2's compliance-module-templates spec).
const plainUser = {
  groupName: `zn-sets-${rand.toLowerCase()}`,
  email: `zn-sets-${rand.toLowerCase()}@example.com`,
  // Generated at run time: secret scanners flag a committed password-shaped literal. "Aa1" meets the password policy.
  password: `Aa1${generateRandmString(12)}`,
  firstName: 'Jane',
  lastName: `Doe ${rand}`,
  coreClaims: ['eforms_read', 'cases_read', 'case_read'],
  pluginClaims: { 'eform-backend-configuration-plugin': ['backend_configuration_plugin_access', 'properties_get'] },
  redirectLink: '/plugins/backend-configuration-pn/files',
};

/** Set by the setup. */
let p1 = 0;
let p2 = 0;
let g1 = 0;
let g2 = 0;
let templateId = 0;
/** Set by the tests that make them; the later tests need them. */
let copySetId = 0;
let rolloutId = 0;

function seeded(): void {
  expect(p1 * p2 * g1 * g2 * templateId, 'the setup seeded the properties, groups and template').toBeGreaterThan(0);
}

function copied(): void {
  expect(copySetId, 'the first test must have copied "Miljøtilsyn"').toBeGreaterThan(0);
}

function rolledOut(): void {
  expect(rolloutId, 'the rollout test must have saved the rollout').toBeGreaterThan(0);
}

/** The controls a rollout of the copied set makes, as "<property>:<control name>". */
function expectedControls(): string[] {
  return [`${p1}:${VANDSYSTEM.name}`, `${p1}:${templateName} – ${outdoorPlace}`, `${p2}:${VANDSYSTEM.name}`].sort();
}

/** Opens "Program" on the copied set. */
async function openCopiedSet(page: Page): Promise<void> {
  copied();
  const sets: ControlSetListItem[] = await openProgram(page);
  await selectSet(page, sets, copySetId);
}

test.describe.serial('Control sets, rollouts and "Planlægning", switched on', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ browser }) => {
    // The switch (SLOW_API_TIMEOUT, it publishes Microting's templates and sets), sign-in (a minute), two properties,
    // two worker groups and two workers provisioned through the SDK (SLOW_API_TIMEOUT plus two list calls each), then
    // eight API calls, one of them a template save with its translation run (SLOW_API_TIMEOUT): 12 minutes.
    test.setTimeout(BUDGET.SETUP);
    // Tests 3 to 5 must run within one UTC day: they plan the tasks from today, and when test 5 reruns on a later day
    // the run page clears the saved start date (it is in the past), which the rerun's "kept" check and its "Uændret"
    // need. The budget from here to the end of test 5: this setup and tests 1 to 5, 48 minutes.
    expectTimeLeftBefore(nextUtcMidnight(),
      BUDGET.SETUP + BUDGET.LOCKED_AND_COPY + BUDGET.NON_ADMIN + BUDGET.ROLLOUT + BUDGET.RUN + BUDGET.RUN_AGAIN,
      'tests 3 to 5 plan from today and rerun that plan, so they must run within one UTC day');
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);

      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, [property1, property2], [
        { property: property1.name, group: group1, worker: worker1 },
        { property: property2.name, group: group2, worker: worker2 },
      ]);
      p1 = await propertyIdByName(page.request, token, property1.name);
      p2 = await propertyIdByName(page.request, token, property2.name);
      g1 = (await workerGroupByName(page.request, token, group1, p1)).id;
      g2 = (await workerGroupByName(page.request, token, group2, p2)).id;

      // The first property's outdoor place, where the own template goes "Hver udendørs".
      await callOk(page.request, 'POST', propertyLocationsApi(p1), token, `adding ${outdoorPlace}`, {
        data: { parentId: null, kind: LOCATION_OUTDOOR, name: outdoorPlace },
      });

      // The own template: a scheduled control with one yes/no field that is always shown ("Altid"), so the set asks
      // for a fallback rhythm.
      templateId = (await callOk(page.request, 'POST', TEMPLATES_API, token, `creating ${templateName}`, {
        data: { name: templateName, type: SCHEDULED_CONTROL, folderId: null },
        timeout: SLOW_API_TIMEOUT,
      })).model;
      const template = await readTemplate(page.request, token, templateId);
      template.fields = [{
        fieldId: null, fieldKey: null, fieldType: 'CheckBox', required: false, displayIndex: 0,
        texts: [{ languageId: 1, label: fieldLabel, description: '' }], options: [], unitName: null, minValue: null,
        maxValue: null, decimalCount: null, frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
      }];
      await callOk(page.request, 'PUT', `${TEMPLATES_API}/${templateId}`, token, `adding a field to ${templateName}`, {
        data: template,
        timeout: SLOW_API_TIMEOUT,
      });
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    // The switch off (SLOW_API_TIMEOUT) and its read, then up to five cleanup calls (API_TIMEOUT each): 4 minutes.
    test.setTimeout(BUDGET.TEARDOWN);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    // Asserted, not logged: a tenant that cannot turn the module off is a defect.
    await setComplianceModule(request, token, false);
    // The user and group are only test data: logged, never thrown. The properties, workers and controls stay: no
    // later spec of the shard reads them, and the module is off for those that follow.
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
      console.log(`zn control sets cleanup of ${plainUser.email} (non-fatal): ${err?.message ?? err}`);
    }
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('"Miljøtilsyn" is locked; copy it to an own control, add a template in Redigér, "Hver udendørs" shown read only', async ({ page }) => {
    seeded();
    // Login, Program (one call), a refused save, the copy with its list read, Redigér (three reads), the save with
    // its list read, one API save and Redigér again (three reads) (API_TIMEOUT each): 6 minutes.
    test.setTimeout(BUDGET.LOCKED_AND_COPY);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const vandsystem = (await templatesNamed(page.request, token, VANDSYSTEM.name)).filter(t => t.isLocked);
    expect(vandsystem, 'one locked "Vandsystem"').toHaveLength(1);

    const sets = await openProgram(page);
    const locked = sets.filter(s => s.name === MILJOETILSYN);
    expect(locked.map(s => ({ isLocked: s.isLocked, templateCount: s.templateCount, kind: s.kind })),
      'one "Miljøtilsyn", locked, with its 16 checklists').toEqual([{ isLocked: true, templateCount: 16, kind: 'miljoetilsyn' }]);
    const lockedId = locked[0].id;
    expect(sets[0].id, 'Miljøtilsyn is the first row').toBe(lockedId);
    const lockedRow = await selectSet(page, sets, lockedId);

    // Locked: Start and Nulstil kørsel (disabled until it has a setup), but no Kopiér til egen, Redigér or Slet. As in Skallen
    // the row has no lock: the missing Redigér and Slet say it, and the icon sits in a primary-tinted tile.
    await expect(lockedRow.locator('.archive-lock'), 'the row has no lock').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(lockedRow.locator('.compliance-tile'), 'the row\'s icon sits in a tile').toHaveCount(1,
      { timeout: UI_TIMEOUT });
    await expect(lockedRow).toContainText('Gemmes i Planlægning som Miljøtilsyn', { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceControlStart-${lockedId}`)).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceControlReset-${lockedId}`)).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceControlEdit-${lockedId}, #complianceControlDelete-${lockedId}`))
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    // Not even by API: a locked set answers 409.
    await call(page.request, 'PUT', `${SETS_API}/${lockedId}/templates`, token, 'changing "Miljøtilsyn" (expecting 409)',
      { data: [], status: 409 });

    // Program has no "Kopiér til egen" on Miljøtilsyn (copying is a Tjeklister task): no button, but the API still copies.
    await expect(page.locator(`#complianceControlCopy-${lockedId}`)).toHaveCount(0, { timeout: UI_TIMEOUT });
    const copyAnswer = await callOk(page.request, 'POST', `${SETS_API}/${lockedId}/copy`, token, 'copying "Miljøtilsyn"',
      { data: {} });
    copySetId = copyAnswer.model;
    expect(copySetId, 'the copy is a set of its own').not.toBe(lockedId);
    const list = waitForApiResponse(page, 'GET compliance-module/sets after the copy', r => isApi(r, 'GET', SETS_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(list);
    await page.reload({ timeout: API_TIMEOUT });
    const afterCopy: ControlSetListItem[] = (await okBody(await list, 'the set list after the copy')).model ?? [];
    expect(afterCopy.filter(s => s.id === copySetId).map(s => ({ name: s.name, isLocked: s.isLocked, kind: s.kind })),
      'the copy is listed, unlocked and own').toEqual([{ name: MILJOETILSYN_COPY, isLocked: false, kind: 'own' }]);
    await selectSet(page, afterCopy, copySetId);
    await expect(page.locator(`#complianceControlEdit-${copySetId}`)).toBeVisible({ timeout: UI_TIMEOUT });

    // "Redigér": Vandsystem (in Microting's folder) is shown ticked; the own template is ticked too and saved with
    // the name in one call.
    let editor = await openControlEditor(page, copySetId);
    // The copy carries Miljøtilsyn's 16 checklists (S3); the save below checks they are all on the property.
    const copied: number[] = editor.set.templates.map((t: any) => t.controlTemplateId);
    expect(copied, 'the copy has the 16 Miljøtilsyn checklists, Vandsystem among them').toHaveLength(16);
    expect(copied, 'Vandsystem is in the copy').toContain(vandsystem[0].id);
    await expect(editor.root.locator(`#complianceControlTemplate-${vandsystem[0].id}`)).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(editor.root.locator(`#complianceControlTemplate-${templateId}`)).not.toBeChecked({ timeout: UI_TIMEOUT });
    await expect(editor.root.locator('#complianceControlEditorNote')).toContainText('Skabelonerne i Miljøtilsyn vises ikke her',
      { timeout: UI_TIMEOUT });
    await editor.root.locator(`#complianceControlTemplate-${templateId}`).check({ timeout: UI_TIMEOUT });
    const save = waitForApiResponse(page, `PUT compliance-module/sets/${copySetId}`,
      r => isApi(r, 'PUT', `${SETS_API}/${copySetId}`), API_TIMEOUT);
    const relist = waitForApiResponse(page, 'GET compliance-module/sets after the save', r => isApi(r, 'GET', SETS_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(save, relist);
    await editor.root.locator('#complianceControlEditorSaveBtn').click({ timeout: UI_TIMEOUT });
    const sent = (await save).request().postDataJSON();
    await okBody(await save, 'saving the control');
    const sentRows: [number, number][] = sent.templates.map((t: any) => [t.controlTemplateId, t.appliesTo]);
    expect(sentRows.at(-1), 'the own template is added last, on the property')
      .toEqual([templateId, APPLIES_TO_PROPERTY]);
    expect(sentRows.slice(0, -1), 'one request with the 16 copied checklists, all on the property')
      .toEqual(expect.arrayContaining(copied.map(id => [id, APPLIES_TO_PROPERTY])));
    expect(sentRows, 'the 16 copied checklists and the own template, nothing else').toHaveLength(17);
    await expect(page).toHaveURL(new RegExp(`${escapeRegExp(PROGRAM_URL)}$`), { timeout: UI_TIMEOUT });
    await okBody(await relist, 'the set list after the save');
    // 17 tasks: the list names the first 4 and says "og 13 mere".
    const creates = page.locator(`#complianceControlCreates-${copySetId}`);
    await expect(creates).toContainText('Egen kontrol · 17 opgaver', { timeout: UI_TIMEOUT });
    await expect(creates).toContainText('og 13 mere', { timeout: UI_TIMEOUT });
    await captureState(page, '03a-program-kontroller');

    // "Gælder for" is not in the editor (E0, R2 = A); a per-area row made by API still works and is shown read only.
    // The rollout tests below need the own template on each outdoor place.
    await callOk(page.request, 'PUT', `${SETS_API}/${copySetId}/templates`, token, 'the own template "Hver udendørs"', {
      data: [
        { controlTemplateId: vandsystem[0].id, appliesTo: APPLIES_TO_PROPERTY, fallbackRepeatType: null,
          fallbackRepeatEvery: null },
        { controlTemplateId: templateId, appliesTo: APPLIES_TO_EACH_OUTDOOR, fallbackRepeatType: null,
          fallbackRepeatEvery: null },
      ],
    });
    editor = await openControlEditor(page, copySetId);
    expect(editor.set.templates.map((t: any) => ({
      controlTemplateId: t.controlTemplateId, appliesTo: t.appliesTo, fallbackRepeatType: t.fallbackRepeatType,
      fallbackRepeatEvery: t.fallbackRepeatEvery,
    })), 'Vandsystem on the property, then the own template on each outdoor place with "Hver måned" as fallback')
      .toEqual([
        { controlTemplateId: vandsystem[0].id, appliesTo: APPLIES_TO_PROPERTY, fallbackRepeatType: null,
          fallbackRepeatEvery: null },
        { controlTemplateId: templateId, appliesTo: APPLIES_TO_EACH_OUTDOOR, fallbackRepeatType: REPEAT_MONTH,
          fallbackRepeatEvery: 1 },
      ]);
    await expect(editor.root.locator(`[data-applies-to-readonly="${templateId}"]`)).toHaveText(exactText(TEXT.eachOutdoor),
      { timeout: UI_TIMEOUT });
    await expect(editor.root.locator(`[data-applies-to-readonly="${vandsystem[0].id}"], select`)).toHaveCount(0,
      { timeout: UI_TIMEOUT });
    await captureState(page, '03b-program-edit');
    await editor.root.locator('#complianceControlEditorCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page).toHaveURL(new RegExp(`${escapeRegExp(PROGRAM_URL)}$`), { timeout: UI_TIMEOUT });
  });

  test('a non-admin cannot reach "Program" or "Planlægning"; the URLs redirect', async ({ page, browser }) => {
    seeded();
    // The non-admin's setup (about ten API calls, API_TIMEOUT each), their own login and two URLs, and four API
    // calls: 7 minutes.
    test.setTimeout(BUDGET.NON_ADMIN);
    const adminToken = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await createUserInNewGroup(page.request, adminToken, plainUser);
    const userToken = await apiToken(page.request, plainUser.email, plainUser.password);

    const context = await browser.newContext();
    try {
      const userPage = await context.newPage();
      await loginAs(userPage, plainUser.email, plainUser.password);
      await waitForSidebar(userPage);
      expect((await sidebarEntries(userPage)).filter(e => (e.href ?? '').includes('/compliance-module')),
        'the non-admin has no entry for the module').toEqual([]);
      for (const path of [PROGRAM_URL, PLANNING_URL]) {
        await expectRefusedByRouter(userPage, path);
        // Still signed in, on a rendered page.
        await waitForSidebar(userPage);
      }
    } finally {
      await context.close();
    }

    // And by API: every part 3 controller is admin only.
    await expectPartThreeStatus(page.request, userToken, p1, 403);
  });

  test('the run of the set: step 1 needs a property; step 2 lists the tasks and warns where a group has no worker', async ({
    page,
  }) => {
    seeded();
    // Login, Program (two calls), the run page (three calls), the plan (API_TIMEOUT), and UI steps: 6 minutes.
    test.setTimeout(BUDGET.ROLLOUT);
    await openCopiedSet(page);
    const { rollout } = await openRunPage(page, copySetId, false);
    expect(rollout, 'the copied set has no rollout yet').toBeNull();
    await expect(page.locator('#complianceRunTitle')).toHaveText(MILJOETILSYN_COPY, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceRunStep2')).toHaveText(RUN_TEXT.step2, { timeout: UI_TIMEOUT });

    // "Næste" without a property is refused, and asks nothing.
    await page.locator('#complianceRunNextBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceRunError')).toHaveText(RUN_TEXT.noProperty, { timeout: UI_TIMEOUT });

    await runPropertyCheck(page, p1).check({ timeout: UI_TIMEOUT });
    await runPropertyCheck(page, p2).check({ timeout: UI_TIMEOUT });
    await captureState(page, '04-run-step1');
    const { sent, plan } = await nextToPlan(page);
    expect([...sent.propertyIds].sort(), 'the plan asks for the two properties').toEqual([p1, p2].sort());
    expect(sent.rolloutId, 'a first run').toBe(0);
    expect(plan.tasks.map((t: any) => t.name), 'the set\'s tasks, Vandsystem and the own template')
      .toEqual(expect.arrayContaining([VANDSYSTEM.name, templateName]));
    const groups = Object.fromEntries(plan.groups.map((g: any) => [g.id, g.propertyIdsWithout]));
    expect(groups[g1], `${group1} has no worker on ${property2.name}`).toEqual([p2]);
    expect(groups[g2], `${group2} has no worker on ${property1.name}`).toEqual([p1]);
    await expect(page.locator('#complianceRunRerunInfo')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // "Gem i Planlægning" with nothing set is refused, and saves nothing.
    await page.locator('#complianceRunSaveBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceRunError')).toHaveText(RUN_TEXT.missingBoth, { timeout: UI_TIMEOUT });

    // A group without a worker on a chosen property: every task row says it has no access to 1 of 2 properties.
    await planAllTasks(page, today(), `${group1} (1 af 2)`);
    const taskCount = await page.locator('#complianceRunTasksTable .complianceRunTaskRow').count();
    expect(taskCount, 'step 2 lists tasks').toBeGreaterThan(0);
    await expect(page.locator('#complianceRunTasksTable .complianceRunTaskNoAccess'))
      .toHaveText(Array(taskCount).fill(RUN_TEXT.taskNoAccessOneOfTwo), { timeout: UI_TIMEOUT });
    await expect(page.locator('.complianceRunNoAccess'), 'no alert per property above the table')
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureState(page, '05-run-step2');

    // "Tilbage" keeps the ticked properties.
    await page.locator('#complianceRunBackBtn').click({ timeout: UI_TIMEOUT });
    await expect(runPropertyCheck(page, p1)).toBeChecked({ timeout: UI_TIMEOUT });
    await expect(runPropertyCheck(page, p2)).toBeChecked({ timeout: UI_TIMEOUT });

    // Nothing is saved before "Gem i Planlægning".
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    for (const id of [p1, p2]) {
      expect((await planningOf(page.request, token, id)).controls, `no control on ${id} before a run`).toEqual([]);
    }
  });

  test('"Gem i Planlægning" saves the plan per task, runs both properties and opens Planlægning; the calendar shows the controls dimmed', async ({
    page,
  }) => {
    seeded();
    // Login, Program, the run page (three calls), the plan, the save, the run and its two property requests (each
    // creates its controls' tasks: up to 2 x SLOW_API_TIMEOUT), Planlægning and the calendar: 9 minutes.
    test.setTimeout(BUDGET.RUN);
    await openCopiedSet(page);
    await openRunPage(page, copySetId, false);
    await runPropertyCheck(page, p1).check({ timeout: UI_TIMEOUT });
    await runPropertyCheck(page, p2).check({ timeout: UI_TIMEOUT });
    const { plan } = await nextToPlan(page);
    // Today, so the controls show in this week's calendar. The first property's group, which has no worker on the
    // second: its Vandsystem goes out unassigned ("Ikke tildelt") and is assigned there in Planlægning.
    await planAllTasks(page, today(), `${group1} (1 af 2)`);

    const saved = await saveInPlanning(page, 0, [p1, p2]);
    rolloutId = saved.rolloutId;
    expect({
      startDate: saved.sent.defaultStartDate, group: saved.sent.defaultWorkerTagId,
      properties: saved.sent.properties.map((p: any) => p.propertyId).sort(),
      templates: saved.sent.templates.map((t: any) => `${t.controlSetTemplateId}:${t.startDate}:${t.workerTagId}`).sort(),
    }, 'the rollout as the run page saved it').toEqual({
      startDate: today(), group: g1, properties: [p1, p2].sort(),
      templates: plan.tasks.map((t: any) => `${t.controlSetTemplateId}:${today()}:${g1}`).sort(),
    });
    const [result1, result2] = saved.results;
    expect(result1?.new, `two new controls on ${property1.name}`).toBe(2);
    expect(result2?.new, `one new control on ${property2.name}`).toBe(1);

    // The controls exist, not started; the second property's has no group.
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const planning1 = await planningOf(page.request, token, p1);
    const planning2 = await planningOf(page.request, token, p2);
    expect([
      ...planning1.controls.map(c => `${p1}:${c.name}`), ...planning2.controls.map(c => `${p2}:${c.name}`),
    ].sort(), 'the run made the three controls').toEqual(expectedControls());
    expect([...planning1.controls, ...planning2.controls].map(c => c.state), 'every control is "Ikke startet"')
      .toEqual([STATE_NOT_STARTED, STATE_NOT_STARTED, STATE_NOT_STARTED]);

    // The calendar of the first property: both controls, dimmed (inactive).
    const week = await openCalendarOn(page, p1, property1.name);
    for (const control of planning1.controls) {
      expect(week.filter(t => t.title === control.name).map(t => t.status),
        `the calendar reads "${control.name}" this week, inactive`).toEqual([false]);
      const block = calendarBlocks(page).filter({ has: page.locator('.task-title', { hasText: blockTitleText(control.name) }) });
      await expect(block, `the calendar shows "${control.name}" once`).toHaveCount(1, { timeout: UI_TIMEOUT });
      await expect(block, `"${control.name}" is dimmed`).toHaveClass(/\bgcal-task--inactive\b/, { timeout: UI_TIMEOUT });
    }
  });

  test('run again: the last run\'s properties and plan are kept, the rerun is explained, nothing new is created', async ({
    page,
  }) => {
    rolledOut();
    // Login, Program, the run page (four calls), the plan, the save, the run and its two property requests
    // (SLOW_API_TIMEOUT each) and six API reads: 8 minutes.
    test.setTimeout(BUDGET.RUN_AGAIN);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const linksBefore = [
      ...(await planningOf(page.request, token, p1)).controls, ...(await planningOf(page.request, token, p2)).controls,
    ].map(c => c.linkId).sort();
    const tasksBefore = (await taskListOf(page.request, token, [p1, p2])).map(t => t.id).sort();

    await openCopiedSet(page);
    const { rollout } = await openRunPage(page, copySetId, true);
    expect(rollout?.id, 'the run page opens the set\'s rollout').toBe(rolloutId);
    expect(rollout?.runCount, 'it has run once').toBe(1);
    await expect(runPropertyCheck(page, p1), 'the last run\'s properties are ticked').toBeChecked({ timeout: UI_TIMEOUT });
    await expect(runPropertyCheck(page, p2)).toBeChecked({ timeout: UI_TIMEOUT });
    const { sent } = await nextToPlan(page);
    expect(sent.rolloutId, 'the plan of the set\'s rollout').toBe(rolloutId);
    await expect(page.locator('#complianceRunRerunInfo')).toContainText(RUN_TEXT.rerun, { timeout: UI_TIMEOUT });
    // The saved start date is kept.
    await expectAllTaskDates(page, today());
    await captureState(page, '05b-run-rerun');

    const saved = await saveInPlanning(page, rolloutId, [p1, p2]);
    expect(saved.results.map(r => r?.new), 'nothing new on the second run').toEqual([0, 0]);
    expect(saved.results.reduce((n, r) => n + (r?.unchanged ?? 0), 0), 'the three controls are unchanged').toBe(3);

    const linksAfter = [
      ...(await planningOf(page.request, token, p1)).controls, ...(await planningOf(page.request, token, p2)).controls,
    ].map(c => c.linkId).sort();
    expect(linksAfter, 'the same controls').toEqual(linksBefore);
    expect((await taskListOf(page.request, token, [p1, p2])).map(t => t.id).sort(), 'the same tasks')
      .toEqual(tasksBefore);
  });

  test('start a control on "Planlægning", then pause and close it; the task list shows it inactive', async ({ page }) => {
    rolledOut();
    // Login, the page (three calls), the start dialog's groups, three actions with their reloads (SLOW_API_TIMEOUT
    // each: start and pause deploy and retract the task's rounds) and the task list (two calls): 9 minutes.
    test.setTimeout(BUDGET.PLANNING);
    const planning: Planning = await openPlanning(page, p1, property1.name);
    const control = controlAt(planning, null);
    expect(control.name).toBe(VANDSYSTEM.name);
    const row = planningRow(page, control.linkId);
    const state = row.locator('.planning-state');
    await expect(state).toHaveText(exactText(TEXT.notStarted), { timeout: UI_TIMEOUT });
    await captureState(page, '06-planning');

    // "Start valgte": the dialog offers the property's groups with members and keeps the control's own.
    await selectControl(page, control.linkId);
    const groups = waitForApiResponse(page, `GET worker-tags for ${property1.name} in the start dialog`,
      r => isApi(r, 'GET', WORKER_TAGS_API) && new URL(r.url()).searchParams.get('propertyId') === String(p1),
      API_TIMEOUT);
    ignoreUnhandledRejections(groups);
    // CI run 50317771989: after this click no dialog appeared and the dialog never asked for its groups, while the
    // same dialog opens in a TestBed with the real MatDialog. A failure here names the browser's errors.
    const browserErrors = recordBrowserErrors(page);
    await page.locator('#compliancePlanningStartBtn').click({ timeout: UI_TIMEOUT });
    const dialog = page.locator('mat-dialog-container');
    await withBrowserErrors(browserErrors, 'after "Start valgte"', async () => {
      await expect(dialog, 'the start dialog opens').toHaveCount(1, { timeout: UI_TIMEOUT });
      await expect(dialog.locator('#complianceStartControls li')).toHaveText([VANDSYSTEM.name], { timeout: UI_TIMEOUT });
    });
    await okBody(await groups, 'the groups with members on the property');
    await expect(selectedOption(page, 'mat-dialog-container #complianceStartGroup')).toHaveText(exactText(group1),
      { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#complianceStartDate')).toHaveValue(today(), { timeout: UI_TIMEOUT });
    await captureState(page, '07-start-dialog');
    let after = await runPlanningAction(page, p1, async () => {
      await dialog.locator('#complianceStartConfirmBtn').click({ timeout: UI_TIMEOUT });
    }, 'starting the control');
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
    expect(controlAt(after, null).state, 'the control runs').toBe(STATE_RUNNING);
    await expect(state).toHaveText(exactText(TEXT.running), { timeout: UI_TIMEOUT });

    // "Sæt på pause".
    await selectControl(page, control.linkId);
    after = await runPlanningAction(page, p1, async () => {
      await page.locator('#compliancePlanningPauseBtn').click({ timeout: UI_TIMEOUT });
    }, 'pausing the control');
    expect(controlAt(after, null).state, 'the control is paused').toBe(STATE_PAUSED);
    await expect(state).toHaveText(exactText(TEXT.paused), { timeout: UI_TIMEOUT });

    // "Luk" asks "Luk kontrollerne?" first.
    await selectControl(page, control.linkId);
    await page.locator('#compliancePlanningCloseBtn').click({ timeout: UI_TIMEOUT });
    const confirm = page.locator('#compliancePlanningCloseConfirm');
    await expect(confirm.locator('.confirm-title')).toHaveText(TEXT.closeTitle, { timeout: UI_TIMEOUT });
    await expect(confirm.locator('.confirm-text')).toHaveText(TEXT.closeOne, { timeout: UI_TIMEOUT });
    await captureState(page, '09-close-confirm');
    after = await runPlanningAction(page, p1, async () => {
      await confirm.locator('#compliancePlanningCloseConfirmBtn').click({ timeout: UI_TIMEOUT });
    }, 'closing the control');
    await expect(confirm).toHaveCount(0, { timeout: UI_TIMEOUT });
    expect(controlAt(after, null).state, 'the control is closed').toBe(STATE_CLOSED);
    await expect(state).toHaveText(exactText(TEXT.closed), { timeout: UI_TIMEOUT });

    // The task list keeps the task, inactive.
    const tasks = await openTaskListOn(page, p1, property1.name);
    expect(tasks.filter(t => t.title === VANDSYSTEM.name).map(t => t.status), 'the task list reads the task inactive')
      .toEqual([false]);
    await expect(taskListRow(page, VANDSYSTEM.name).locator('.mat-column-status .badge.nej'),
      'the task list shows the task inactive').toHaveCount(1, { timeout: UI_TIMEOUT });
  });

  test('add a place under "Områder" and an own point; "+ Egne punkter (1)" appears', async ({ page }) => {
    rolledOut();
    // Login, the page (three calls) twice, the "Områder" page (properties, places and types) with the add and its
    // reread, the way back (properties and planning), the own-points template and its editor (four calls) and one save with its translation run, reload and
    // preview (SLOW_API_TIMEOUT each): 8 minutes.
    test.setTimeout(BUDGET.PLACES_AND_OWN_POINTS);
    const planning = await openPlanning(page, p1, property1.name);
    const control = controlAt(planning, outdoorPlace);
    expect(control.ownPointsCount, 'the control has no own points yet').toBe(0);

    // "Områder": the button opens the property card on "Stalde og områder" (P3); a stable at the top of its table.
    const tree = waitForApiResponse(page, `GET the places of ${property1.name}`,
      r => isApi(r, 'GET', propertyLocationsApi(p1)), API_TIMEOUT);
    ignoreUnhandledRejections(tree);
    await page.locator('#compliancePlanningLocationsBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePropertyCardName')).toHaveText(property1.name, { timeout: UI_TIMEOUT });
    // EM-4: Skallen's table on the tab, with "+ Nyt område" above it.
    const areas = page.locator('app-compliance-property-areas-tab');
    const places = (await okBody(await tree, 'the places')).model ?? [];
    expect(places.map((p: any) => p.name), 'the tree holds the outdoor place').toContain(outdoorPlace);
    await areas.locator('#compliancePropertyAreasNewBtn').click({ timeout: UI_TIMEOUT });
    await areas.locator('#compliancePropertyAreasNewKind').selectOption({ label: TEXT.stable }, { timeout: UI_TIMEOUT });
    const name = areas.locator('#compliancePropertyAreasNewName');
    await name.fill(stablePlace, { timeout: UI_TIMEOUT });
    await expect(name).toHaveValue(stablePlace, { timeout: UI_TIMEOUT });
    const create = waitForApiResponse(page, `POST the place ${stablePlace}`,
      r => isApi(r, 'POST', propertyLocationsApi(p1)), API_TIMEOUT);
    const reread = waitForApiResponse(page, 'GET the places after the add',
      r => isApi(r, 'GET', propertyLocationsApi(p1)), API_TIMEOUT);
    ignoreUnhandledRejections(create, reread);
    await areas.locator('#compliancePropertyAreasNewSaveBtn').click({ timeout: UI_TIMEOUT });
    const placeId = (await okBody(await create, `adding ${stablePlace}`)).model;
    await okBody(await reread, 'the places after the add');
    await expect(areas.locator(`#compliancePropertyCardAreasTable tr[data-location-id="${placeId}"] .location-name`))
      .toHaveValue(stablePlace, { timeout: UI_TIMEOUT });
    await captureState(page, '08-places');

    // Back on "Planlægning" (P3: from the property card, through Back; the page wrote the property to its address
    // first): the page opens on it and reads its controls.
    const back = waitForApiResponse(page, `GET compliance-module/planning for ${property1.name} after "Områder"`,
      r => isPlanningOf(r, p1), API_TIMEOUT);
    ignoreUnhandledRejections(back);
    await page.goBack({ timeout: API_TIMEOUT });
    await expect(page.locator('#compliancePlanningTitle')).toHaveText('Egenkontrol', { timeout: UI_TIMEOUT });
    await okBody(await back, 'the controls after "Områder"');

    // "+ Egne punkter (0)" makes the control's own-points template and opens it in the template editor.
    const button = page.locator(`#complianceOwnPoints-${control.linkId}`);
    await expect(button).toHaveText(exactText(ownPointsLabel(0)), { timeout: UI_TIMEOUT });
    const ownPoints = waitForApiResponse(page, `POST compliance-module/controls/${control.linkId}/own-points`,
      r => isApi(r, 'POST', `${CONTROLS_API}/${control.linkId}/own-points`), SLOW_API_TIMEOUT);
    const editor = waitForApiResponse(page, 'GET compliance-module/templates/{own points} in the editor',
      r => hasPath(r, 'GET', new RegExp(`^${escapeRegExp(TEMPLATES_API)}/\\d+$`)),
      API_TIMEOUT);
    const preview = waitForApiResponse(page, 'GET compliance-module/templates/{own points}/preview in the editor',
      r => hasPath(r, 'GET', new RegExp(`^${escapeRegExp(TEMPLATES_API)}/\\d+/preview$`)),
      SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(ownPoints, editor, preview);
    await button.click({ timeout: UI_TIMEOUT });
    const ownId: number = (await okBody(await ownPoints, 'making the own points')).model;
    expect(ownId, 'the own points are a template of their own').not.toBe(templateId);
    const ownTemplate = (await okBody(await editor, 'the own-points template')).model;
    expect(ownTemplate?.id, 'the editor opens the own-points template').toBe(ownId);
    await okBody(await preview, 'the preview of the own points');
    await expect(page.locator('#complianceEditorTitle')).toBeVisible({ timeout: UI_TIMEOUT });

    // One own point, saved straight to its form.
    const index = ownTemplate.fields.length;
    expect(index, 'the own-points template starts without fields').toBe(0);
    await addYesNoField(page, index, ownPointLabel);
    const saved = await saveToForm(page, ownId);
    expect(saved.fields.map((f: any) => danishLabel(f)), 'the own point is saved').toEqual([ownPointLabel]);
    await expect(page.locator('#complianceEditorError')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // Back on "Planlægning": "+ Egne punkter (1)".
    const after = await openPlanning(page, p1, property1.name);
    expect(controlAt(after, outdoorPlace).ownPointsCount, 'the control has one own point').toBe(1);
    await expect(page.locator(`#complianceOwnPoints-${control.linkId}`)).toHaveText(exactText(ownPointsLabel(1)),
      { timeout: UI_TIMEOUT });
  });

  test('a template in use saves as "Kladde" and goes out on "Udgiv"', async ({ page }) => {
    rolledOut();
    // Login, the editor (three calls), the draft save, and the publish with its draft save, form save (translation
    // run), reload and preview (SLOW_API_TIMEOUT each), and four API reads: 7 minutes.
    test.setTimeout(BUDGET.DRAFT_AND_PUBLISH);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const { template, draftState } = await openEditorWithDraft(page, templateId);
    expect({ inUse: draftState.inUse, draft: draftState.draft }, 'the control on the outdoor place uses the template')
      .toEqual({ inUse: true, draft: null });
    expect(template.fields.map((f: any) => danishLabel(f))).toEqual([fieldLabel]);
    await expect(page.locator('#complianceEditorDraftBadge')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await captureState(page, '02-template-editor');

    // Gem writes the draft, not the form.
    await page.locator('#complianceEditorFieldToggle-0').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceField-0Label').fill(editedLabel, { timeout: UI_TIMEOUT });
    const draftSave = waitForApiResponse(page, `PUT compliance-module/templates/${templateId}/draft`,
      r => isApi(r, 'PUT', `${TEMPLATES_API}/${templateId}/draft`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(draftSave);
    await page.locator('#complianceEditorSaveBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await draftSave, 'saving the draft');
    await expect(page.locator('#complianceEditorNotice')).toHaveText(exactText(TEXT.savedAsDraft), { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorDraftBadge')).toHaveText(exactText(TEXT.draft), { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorPublishBtn')).toBeVisible({ timeout: UI_TIMEOUT });
    expect((await readTemplate(page.request, token, templateId)).fields.map((f: any) => danishLabel(f)),
      'the form keeps the old label while the change is a draft').toEqual([fieldLabel]);
    const stored = (await callOk(page.request, 'GET', `${TEMPLATES_API}/${templateId}/draft`, token,
      'reading the draft')).model;
    expect(stored.draft?.fields?.map((f: any) => danishLabel(f)), 'the draft holds the new label').toEqual([editedLabel]);

    // "Udgiv": the draft goes to the form and is gone.
    const publishDraft = waitForApiResponse(page, `PUT compliance-module/templates/${templateId}/draft from Udgiv`,
      r => isApi(r, 'PUT', `${TEMPLATES_API}/${templateId}/draft`), SLOW_API_TIMEOUT);
    const publish = waitForApiResponse(page, `POST compliance-module/templates/${templateId}/publish`,
      r => isApi(r, 'POST', `${TEMPLATES_API}/${templateId}/publish`), SLOW_API_TIMEOUT * 2);
    const reload = waitForApiResponse(page, `GET compliance-module/templates/${templateId} after Udgiv`,
      r => isApi(r, 'GET', `${TEMPLATES_API}/${templateId}`), SLOW_API_TIMEOUT * 2);
    const draftAfter = waitForApiResponse(page, `GET compliance-module/templates/${templateId}/draft after Udgiv`,
      r => isApi(r, 'GET', `${TEMPLATES_API}/${templateId}/draft`), SLOW_API_TIMEOUT * 2);
    ignoreUnhandledRejections(publishDraft, publish, reload, draftAfter);
    await page.locator('#complianceEditorPublishBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await publishDraft, 'storing the draft before Udgiv');
    await okBody(await publish, 'publishing the draft');
    const published = (await okBody(await reload, 'the template after Udgiv')).model;
    const state = (await okBody(await draftAfter, 'the draft state after Udgiv')).model;
    expect(published.fields.map((f: any) => danishLabel(f)), 'the form has the new label').toEqual([editedLabel]);
    expect({ inUse: state.inUse, draft: state.draft }, 'the draft is gone, the template still in use')
      .toEqual({ inUse: true, draft: null });
    await expect(page.locator('#complianceEditorDraftBadge')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorPublishBtn')).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceEditorError')).toHaveCount(0, { timeout: UI_TIMEOUT });
    expect((await readTemplate(page.request, token, templateId)).fields.map((f: any) => danishLabel(f)),
      'the API reads the published label').toEqual([editedLabel]);
  });

  test('screenshots (CI artifact compliance-screenshots): "Skabeloner"', async ({ page }) => {
    // The other states are captured where the tests above reach them (02 to 09); "Skabeloner" is not on their path.
    // Login and the page's two calls (API_TIMEOUT each): the default 5 minutes.
    // openTemplatesPage waits for the page's calls and its title (part 2's helper); nothing else is asserted here.
    await openTemplatesPage(page);
    await captureState(page, '01-templates');
  });
});
