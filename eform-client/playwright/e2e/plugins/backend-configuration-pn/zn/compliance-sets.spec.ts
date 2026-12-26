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
  CHANGE_NEW,
  CHANGE_UNCHANGED,
  CONTROLS_API,
  ControlSetListItem,
  LOCATION_OUTDOOR,
  MILJOETILSYN,
  MILJOETILSYN_COPY,
  PLANNING_URL,
  PROGRAM_URL,
  Planning,
  REPEAT_MONTH,
  GROUP_CHECK_API,
  ROLLOUTS_API,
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
  closeRolloutDialog,
  controlAt,
  danishLabel,
  escapeRegExp,
  exactText,
  expectPartThreeStatus,
  expectRefusedByRouter,
  expectRunFinished,
  expectTimeLeftBefore,
  fillDialogField,
  hasPath,
  isPlanningOf,
  nextUtcMidnight,
  openCalendarOn,
  openEditorWithDraft,
  openPlanning,
  openProgram,
  openRolloutDialog,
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
  tickRolloutProperty,
  today,
  waitForRunProperties,
  withBrowserErrors,
  workerGroupByName,
} from './compliance-control-sets.helpers';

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
const rolloutName = `Udrulning ${rand}`;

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
    // Tests 3 to 5 must run within one UTC day: test 3 saves the rollout from today, and when tests 4 and 5 reopen it
    // on a later day the dialog moves its past start date to next Monday, which changes the calendar week and the
    // preview's "Uændret". The budget from here to the end of test 5: this setup and tests 1 to 5, 48 minutes.
    expectTimeLeftBefore(nextUtcMidnight(),
      BUDGET.SETUP + BUDGET.LOCKED_AND_COPY + BUDGET.NON_ADMIN + BUDGET.ROLLOUT + BUDGET.RUN + BUDGET.RUN_AGAIN,
      'tests 3 to 5 reopen the rollout saved today and must run within one UTC day');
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

  test('"Miljøtilsyn" is locked; copy it to an own set and add a template with "Hver udendørs"', async ({ page }) => {
    seeded();
    // Login, Program (two calls), a refused save, the copy with the three reads after it, and one list save with
    // its two reads (API_TIMEOUT each): 6 minutes.
    test.setTimeout(BUDGET.LOCKED_AND_COPY);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const vandsystem = (await templatesNamed(page.request, token, VANDSYSTEM.name)).filter(t => t.isLocked);
    expect(vandsystem, 'one locked "Vandsystem"').toHaveLength(1);

    const sets = await openProgram(page);
    const locked = sets.filter(s => s.name === MILJOETILSYN);
    expect(locked.map(s => ({ isLocked: s.isLocked, templateCount: s.templateCount })),
      'one "Miljøtilsyn", locked, with Vandsystem').toEqual([{ isLocked: true, templateCount: 1 }]);
    const lockedId = locked[0].id;
    await selectSet(page, sets, lockedId);

    // Read-only: the lock, the rows without edit controls, no add bar and no Slet.
    await expect(page.locator(`#complianceSet-${lockedId} mat-icon.archive-lock[aria-label="${TEXT.lockedSet}"]`),
      'the list marks the set locked').toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceSetLocked')).toHaveAttribute('aria-label', TEXT.lockedSet,
      { timeout: UI_TIMEOUT });
    const lockedRow = page.locator('#complianceSetTable #complianceSetRow-0');
    await expect(lockedRow).toHaveAttribute('data-template-id', String(vandsystem[0].id), { timeout: UI_TIMEOUT });
    await expect(lockedRow.locator('td').nth(0)).toHaveText(exactText(VANDSYSTEM.name), { timeout: UI_TIMEOUT });
    await expect(lockedRow.locator('td').nth(1)).toHaveText(exactText(TEXT.theProperty), { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceSetTable tbody tr')).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceSetAppliesTo-0, #complianceSetRemove-0, #complianceSetAddBar, #complianceSetDeleteBtn'))
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    // Not even by API: a locked set answers 409.
    await call(page.request, 'PUT', `${SETS_API}/${lockedId}/templates`, token, 'changing "Miljøtilsyn" (expecting 409)',
      { data: [], status: 409 });

    // "Kopiér til egen": the copy is selected and editable.
    const copy = waitForApiResponse(page, `POST compliance-module/sets/${lockedId}/copy`,
      r => isApi(r, 'POST', `${SETS_API}/${lockedId}/copy`), API_TIMEOUT);
    const list = waitForApiResponse(page, 'GET compliance-module/sets after the copy', r => isApi(r, 'GET', SETS_API),
      API_TIMEOUT);
    const copyRead = waitForApiResponse(page, 'GET compliance-module/sets/{copy}',
      r => hasPath(r, 'GET', new RegExp(`^${escapeRegExp(SETS_API)}/\\d+$`))
        && !new URL(r.url()).pathname.endsWith(`/sets/${lockedId}`), API_TIMEOUT);
    const available = waitForApiResponse(page, 'GET compliance-module/templates?type=1 for "+ Skabelon"',
      r => isApi(r, 'GET', TEMPLATES_API) && new URL(r.url()).searchParams.get('type') === String(SCHEDULED_CONTROL),
      API_TIMEOUT);
    ignoreUnhandledRejections(copy, list, copyRead, available);
    await page.locator('#complianceSetCopyBtn').click({ timeout: UI_TIMEOUT });
    copySetId = (await okBody(await copy, 'copying "Miljøtilsyn"')).model;
    expect(copySetId, 'the copy is a set of its own').not.toBe(lockedId);
    const afterCopy: ControlSetListItem[] = (await okBody(await list, 'the set list after the copy')).model ?? [];
    expect(afterCopy.filter(s => s.id === copySetId).map(s => ({ name: s.name, isLocked: s.isLocked })),
      'the copy is listed, unlocked').toEqual([{ name: MILJOETILSYN_COPY, isLocked: false }]);
    expect((await okBody(await copyRead, 'the copy')).model?.id, 'the editor reads the copy').toBe(copySetId);
    const offered = (await okBody(await available, 'the templates "+ Skabelon" offers')).model ?? [];
    expect(offered.map((t: any) => t.id), '"+ Skabelon" offers the own template').toContain(templateId);
    await expect(page.locator(`#complianceSet-${copySetId}`)).toHaveAttribute('aria-current', 'true',
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceSetTitle')).toContainText(MILJOETILSYN_COPY, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceSetLocked')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // "+ Skabelon": the own template, "Hver udendørs".
    await page.locator('#complianceSetAddTemplate').selectOption({ label: templateName }, { timeout: UI_TIMEOUT });
    await page.locator('#complianceSetAddAppliesTo').selectOption({ label: TEXT.eachOutdoor }, { timeout: UI_TIMEOUT });
    const save = waitForApiResponse(page, `PUT compliance-module/sets/${copySetId}/templates`,
      r => isApi(r, 'PUT', `${SETS_API}/${copySetId}/templates`), API_TIMEOUT);
    const reread = waitForApiResponse(page, `GET compliance-module/sets/${copySetId} after the add`,
      r => isApi(r, 'GET', `${SETS_API}/${copySetId}`), API_TIMEOUT);
    const relist = waitForApiResponse(page, 'GET compliance-module/sets after the add', r => isApi(r, 'GET', SETS_API),
      API_TIMEOUT);
    ignoreUnhandledRejections(save, reread, relist);
    await page.locator('#complianceSetAddBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await save, 'adding the template to the set');
    const model = (await okBody(await reread, 'the set after the add')).model;
    await okBody(await relist, 'the set list after the add');
    expect(model.templates.map((t: any) => ({
      controlTemplateId: t.controlTemplateId, appliesTo: t.appliesTo, fallbackRepeatType: t.fallbackRepeatType,
      fallbackRepeatEvery: t.fallbackRepeatEvery,
    })), 'Vandsystem on the property, then the own template on each outdoor place with "Hver måned" as fallback')
      .toEqual([
        { controlTemplateId: vandsystem[0].id, appliesTo: APPLIES_TO_PROPERTY, fallbackRepeatType: null,
          fallbackRepeatEvery: null },
        { controlTemplateId: templateId, appliesTo: APPLIES_TO_EACH_OUTDOOR, fallbackRepeatType: REPEAT_MONTH,
          fallbackRepeatEvery: 1 },
      ]);
    await expect(page.locator('#complianceSetRow-1')).toHaveAttribute('data-template-id', String(templateId),
      { timeout: UI_TIMEOUT });
    await expect(selectedOption(page, '#complianceSetAppliesTo-1')).toHaveText(exactText(TEXT.eachOutdoor),
      { timeout: UI_TIMEOUT });
    await expect(selectedOption(page, '#complianceSetFallback-1')).toHaveText(exactText(TEXT.everyMonth),
      { timeout: UI_TIMEOUT });
    await captureState(page, '03-program');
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

  test('roll out to two properties: the property whose group has no members is marked and must get another group', async ({
    page,
  }) => {
    seeded();
    // Login, Program (two calls), the dialog (three calls), four group checks, and the save and preview of the
    // rollout (SLOW_API_TIMEOUT each): 6 minutes.
    test.setTimeout(BUDGET.ROLLOUT);
    await openCopiedSet(page);
    const { dialog, rollout } = await openRolloutDialog(page);
    expect(rollout, 'the copied set has no rollout yet').toBeNull();

    await fillDialogField(page, '#complianceRolloutName', rolloutName);
    // Today, so the controls show in this week's calendar (the dialog defaults to next Monday).
    await fillDialogField(page, '#complianceRolloutStartDate', today());
    await dialog.locator('#complianceRolloutGroup').selectOption({ label: group1 }, { timeout: UI_TIMEOUT });

    // The first property: the group has members there.
    expect(await tickRolloutProperty(page, p1, g1), `${group1} has members on ${property1.name}`).toEqual([]);
    await expect(dialog.locator(`#complianceRolloutNoMembers-${p1}`)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#complianceRolloutPreviewBtn')).toBeEnabled({ timeout: UI_TIMEOUT });

    // The second: it has none, so the property is marked and the dialog waits.
    expect(await tickRolloutProperty(page, p2, g1), `${group1} has no members on ${property2.name}`).toEqual([p2]);
    const marked = dialog.locator(`#complianceRolloutNoMembers-${p2}`);
    await expect(marked).toContainText(TEXT.noMembers, { timeout: UI_TIMEOUT });
    await expect(dialog.locator(`#complianceRolloutNoMembers-${p1}`)).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#complianceRolloutPreviewBtn')).toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(dialog.locator('#complianceRolloutRunBtn')).toBeDisabled({ timeout: UI_TIMEOUT });

    // Another group for that property: both groups are checked again, and the mark goes.
    const check1 = waitForApiResponse(page, `GET rollouts/group-check for ${group1} after the property's own group`,
      r => isApi(r, 'GET', GROUP_CHECK_API) && new URL(r.url()).searchParams.get('workerTagId') === String(g1),
      API_TIMEOUT);
    const check2 = waitForApiResponse(page, `GET rollouts/group-check for ${group2}`,
      r => isApi(r, 'GET', GROUP_CHECK_API) && new URL(r.url()).searchParams.get('workerTagId') === String(g2),
      API_TIMEOUT);
    ignoreUnhandledRejections(check1, check2);
    await dialog.locator(`#complianceRolloutPropertyGroup-${p2}`).selectOption({ label: group2 }, { timeout: UI_TIMEOUT });
    expect((await okBody(await check1, `the check of ${group1}`)).model, `${group1} on ${property1.name}`).toEqual([]);
    expect((await okBody(await check2, `the check of ${group2}`)).model, `${group2} on ${property2.name}`).toEqual([]);
    await expect(marked).toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(dialog.locator('#complianceRolloutPreviewBtn')).toBeEnabled({ timeout: UI_TIMEOUT });
    await captureState(page, '04-rollout-dialog');

    // "Forhåndsvisning" saves the rollout and shows three new controls; it writes nothing else.
    const create = waitForApiResponse(page, 'POST compliance-module/rollouts', r => isApi(r, 'POST', ROLLOUTS_API),
      SLOW_API_TIMEOUT);
    const preview = waitForApiResponse(page, 'POST compliance-module/rollouts/{id}/preview',
      r => hasPath(r, 'POST', new RegExp(`^${escapeRegExp(ROLLOUTS_API)}/\\d+/preview$`)),
      SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(create, preview);
    await dialog.locator('#complianceRolloutPreviewBtn').click({ timeout: UI_TIMEOUT });
    const created = await create;
    rolloutId = (await okBody(created, 'saving the rollout')).model;
    expect(rolloutId, 'the new rollout id').toBeGreaterThan(0);
    const sent = created.request().postDataJSON();
    expect({
      name: sent.name, startDate: sent.defaultStartDate, group: sent.defaultWorkerTagId,
      properties: sent.properties.map((p: any) => ({ propertyId: p.propertyId, workerTagId: p.workerTagId }))
        .sort((a: any, b: any) => a.propertyId - b.propertyId),
    }, 'the rollout as the dialog saved it').toEqual({
      name: rolloutName, startDate: today(), group: g1,
      properties: [{ propertyId: p1, workerTagId: null }, { propertyId: p2, workerTagId: g2 }]
        .sort((a, b) => a.propertyId - b.propertyId),
    });
    const rows = (await okBody(await preview, 'the preview')).model ?? [];
    expect(rows.map((r: any) => `${r.propertyId}:${r.name}:${r.change}`).sort(), 'the preview: three new controls')
      .toEqual(expectedControls().map(c => `${c}:${CHANGE_NEW}`));
    await expect(dialog.locator('#compliancePreviewCount-new')).toHaveText('3', { timeout: UI_TIMEOUT });
    for (const group of ['changed', 'unchanged', 'leftOut', 'skipped']) {
      await expect(dialog.locator(`#compliancePreviewCount-${group}`)).toHaveText('0', { timeout: UI_TIMEOUT });
    }
    await captureState(page, '05-rollout-preview');

    // Nothing is made by the preview.
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    for (const id of [p1, p2]) {
      expect((await planningOf(page.request, token, id)).controls, `no control on ${id} before a run`).toEqual([]);
    }
  });

  test('the run shows "Ejendom 2 af 2"; the calendar shows the new controls dimmed', async ({ page }) => {
    rolledOut();
    // Login, Program, the dialog with two group checks, the save, the run and its two property requests (each
    // creates its controls' tasks: up to 2 x SLOW_API_TIMEOUT), and the calendar: 9 minutes.
    test.setTimeout(BUDGET.RUN);
    await openCopiedSet(page);
    const { dialog, rollout } = await openRolloutDialog(page, [g1, g2]);
    expect(rollout?.id, 'the dialog opens the set\'s rollout').toBe(rolloutId);

    const update = waitForApiResponse(page, `PUT compliance-module/rollouts/${rolloutId}`,
      r => isApi(r, 'PUT', `${ROLLOUTS_API}/${rolloutId}`), SLOW_API_TIMEOUT);
    const run = waitForApiResponse(page, `POST compliance-module/rollouts/${rolloutId}/runs`,
      r => isApi(r, 'POST', `${ROLLOUTS_API}/${rolloutId}/runs`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(update, run);
    const properties = waitForRunProperties(page, [p1, p2]);
    await dialog.locator('#complianceRolloutRunBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await update, 'saving the rollout');
    const started = (await okBody(await run, 'starting the run')).model;
    expect([...started.propertyIds].sort(), 'the run covers both properties').toEqual([p1, p2].sort());
    const [result1, result2] = await Promise.all(properties);
    expect((await okBody(result1, `running ${property1.name}`)).model?.new, `two new controls on ${property1.name}`)
      .toBe(2);
    expect((await okBody(result2, `running ${property2.name}`)).model?.new, `one new control on ${property2.name}`)
      .toBe(1);
    // expectRunFinished also asserts "Ejendom 2 af 2".
    await expectRunFinished(dialog, 2, { new: '3', changed: '0', unchanged: '0', leftOut: '0', skipped: '0', failed: '0' });
    await closeRolloutDialog(page, dialog);

    // The controls exist, not started.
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

  test('run again: preview shows Uændret, nothing new is created', async ({ page }) => {
    rolledOut();
    // Login, Program, the dialog with two group checks, the save and preview, the run and its two property requests
    // (SLOW_API_TIMEOUT each) and six API reads: 8 minutes.
    test.setTimeout(BUDGET.RUN_AGAIN);
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const linksBefore = [
      ...(await planningOf(page.request, token, p1)).controls, ...(await planningOf(page.request, token, p2)).controls,
    ].map(c => c.linkId).sort();
    const tasksBefore = (await taskListOf(page.request, token, [p1, p2])).map(t => t.id).sort();

    await openCopiedSet(page);
    const { dialog } = await openRolloutDialog(page, [g1, g2]);
    const update = waitForApiResponse(page, `PUT compliance-module/rollouts/${rolloutId}`,
      r => isApi(r, 'PUT', `${ROLLOUTS_API}/${rolloutId}`), SLOW_API_TIMEOUT);
    const preview = waitForApiResponse(page, `POST compliance-module/rollouts/${rolloutId}/preview`,
      r => isApi(r, 'POST', `${ROLLOUTS_API}/${rolloutId}/preview`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(update, preview);
    await dialog.locator('#complianceRolloutPreviewBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await update, 'saving the rollout');
    const rows = (await okBody(await preview, 'the preview')).model ?? [];
    expect(rows.map((r: any) => `${r.propertyId}:${r.name}:${r.change}`).sort(), 'the preview: three unchanged controls')
      .toEqual(expectedControls().map(c => `${c}:${CHANGE_UNCHANGED}`));
    await expect(dialog.locator('#compliancePreviewCount-unchanged')).toHaveText('3', { timeout: UI_TIMEOUT });
    for (const group of ['new', 'changed', 'leftOut', 'skipped']) {
      await expect(dialog.locator(`#compliancePreviewCount-${group}`)).toHaveText('0', { timeout: UI_TIMEOUT });
    }

    // "Kør" from the preview: the run changes nothing.
    const run = waitForApiResponse(page, `POST compliance-module/rollouts/${rolloutId}/runs`,
      r => isApi(r, 'POST', `${ROLLOUTS_API}/${rolloutId}/runs`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(run);
    const properties = waitForRunProperties(page, [p1, p2]);
    await dialog.locator('#complianceRolloutRunBtn').click({ timeout: UI_TIMEOUT });
    await okBody(await run, 'starting the second run');
    for (const [i, answer] of (await Promise.all(properties)).entries()) {
      expect((await okBody(answer, `the second run of property ${[p1, p2][i]}`)).model?.new,
        'nothing new on the second run').toBe(0);
    }
    await expectRunFinished(dialog, 2, { new: '0', changed: '0', unchanged: '3', leftOut: '0', skipped: '0', failed: '0' });
    await closeRolloutDialog(page, dialog);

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

    // "Områder": the button opens the "Områder" page on "Steder på ejendommen"; a stable at the top of the tree.
    const tree = waitForApiResponse(page, `GET the places of ${property1.name}`,
      r => isApi(r, 'GET', propertyLocationsApi(p1)), API_TIMEOUT);
    ignoreUnhandledRejections(tree);
    await page.locator('#compliancePlanningLocationsBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreasTitle')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceAreasTabPlaces')).toHaveAttribute('aria-selected', 'true',
      { timeout: UI_TIMEOUT });
    const areas = page.locator('app-compliance-locations-tree');
    const places = (await okBody(await tree, 'the places')).model ?? [];
    expect(places.map((p: any) => p.name), 'the tree holds the outdoor place').toContain(outdoorPlace);
    await areas.locator('#complianceLocationNewBtn').click({ timeout: UI_TIMEOUT });
    await areas.locator('#complianceLocationKind').selectOption({ label: TEXT.stable }, { timeout: UI_TIMEOUT });
    const name = areas.locator('#complianceLocationName');
    await name.fill(stablePlace, { timeout: UI_TIMEOUT });
    await expect(name).toHaveValue(stablePlace, { timeout: UI_TIMEOUT });
    const create = waitForApiResponse(page, `POST the place ${stablePlace}`,
      r => isApi(r, 'POST', propertyLocationsApi(p1)), API_TIMEOUT);
    const reread = waitForApiResponse(page, 'GET the places after the add',
      r => isApi(r, 'GET', propertyLocationsApi(p1)), API_TIMEOUT);
    ignoreUnhandledRejections(create, reread);
    await areas.locator('#complianceLocationSaveBtn').click({ timeout: UI_TIMEOUT });
    const placeId = (await okBody(await create, `adding ${stablePlace}`)).model;
    await okBody(await reread, 'the places after the add');
    await expect(areas.locator(`#complianceLocationsTable tr[data-location-id="${placeId}"] .location-name`))
      .toHaveText(exactText(stablePlace), { timeout: UI_TIMEOUT });
    await captureState(page, '08-places');

    // Back on "Planlægning" through its tab, which carries the property: the page opens on it and reads its controls.
    const back = waitForApiResponse(page, `GET compliance-module/planning for ${property1.name} after "Områder"`,
      r => isPlanningOf(r, p1), API_TIMEOUT);
    ignoreUnhandledRejections(back);
    await page.locator('#complianceModuleTab-planning').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#compliancePlanningTitle')).toHaveText(TEXT.planning, { timeout: UI_TIMEOUT });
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
