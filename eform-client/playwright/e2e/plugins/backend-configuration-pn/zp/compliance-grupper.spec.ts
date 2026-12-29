import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
import { SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { expectNotFound, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { expectRouteRefused } from './compliance-ejendomme.helpers';
import {
  ENSURE_API,
  GROUPS_API,
  GROUPS_PATH,
  MILJOETEAM,
  STANDARD_API,
  STANDARD_NAMES,
  TEXT,
  clickAndReload,
  createGroupsPropertyViaApi,
  groupButton,
  groupsViaApi,
  oldWorkerTags,
  openGroupsPage,
  selectGroup,
  workerTagIds,
} from './compliance-grupper.helpers';
import { DEFAULT_ROLE_KEY, createWorkerViaApi, openWorkersPage, workerRoles } from './compliance-medarbejdere.helpers';

/**
 * Roadmap step R11 (phase 8b): "Grupper" of Compliance (ny), end to end (shard zp).
 *
 * Setup switches the module on and makes, through the API, a property and one worker. The tests build on each other
 * (Ny gruppe makes the group that Tilføj, Fjern and Slet then work on), so they run serially. The last test switches
 * the module off and checks that the page and the API are refused; teardown switches it on again.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; API_TIMEOUT 30 s; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, a property and a worker (SDK-backed, 60 s each) and the roles: 5 min.
  SETUP: 300000,
  // Token, the switch and its read-back: 3 min.
  TEARDOWN: 180000,
  // Sign-in, the page (ensure, list and workers: 60 s each), a few saves (SDK-backed) and API reads: 6 min.
  PAGE: 360000,
  // Sign-in, the switch off, the route check and two API reads: 4 min.
  OFF: 240000,
} as const;

const PROPERTY_NAME = 'R11 Grupper ejendom';
const GROUP = { name: 'R11 Fodergruppe', description: 'Fodring, silo og vand' };

let token = '';
let siteId = 0;
let propertyId = 0;
let groupId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

function group(): number {
  expect(groupId, 'the Ny gruppe test made the group').toBeGreaterThan(0);
  return groupId;
}

test.describe('Grupper (Compliance (ny)), switched on', () => {
  test.describe.configure({ mode: 'serial', timeout: BUDGET.PAGE });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    propertyId = await createGroupsPropertyViaApi(request, token, PROPERTY_NAME, '54311');
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    siteId = await createWorkerViaApi(request, token, {
      firstName: 'Signe', lastName: 'Grubbe', employeeNo: '5101', phoneNumber: '55667788', email: '',
      languageCode: 'da', roleId, hireDate: '2026-02-01', referencePeriodMonths: 12, propertyIds: [propertyId],
      tagIds: [],
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    await setComplianceModule(request, await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD), true);
  });

  test.beforeEach(async ({ page }) => {
    await signIn(page);
  });

  test('opening Grupper makes Miljøteam once: first and locked', async ({ page }) => {
    const groups = await openGroupsPage(page);

    const miljoeteam = groups.filter(g => g.kind === 'miljoeteam');
    expect(miljoeteam, 'one Miljøteam').toHaveLength(1);
    expect(groups[0].tagId, 'Miljøteam is listed first').toBe(miljoeteam[0].tagId);
    expect(miljoeteam[0].name).toBe(MILJOETEAM);
    expect(miljoeteam[0].locked).toBe(true);
    await expect(groupButton(page, miljoeteam[0].tagId)).toContainText(TEXT.locked, { timeout: UI_TIMEOUT });
    await expect(groupButton(page, miljoeteam[0].tagId), 'Miljøteam is selected').toHaveAttribute('aria-pressed', 'true', {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceWorkerGroupLockedText')).toContainText('Gruppen er låst', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerGroupName'), 'Miljøteam cannot be renamed').toHaveCount(0, {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceWorkerGroupDelete'), 'Miljøteam cannot be deleted').toHaveCount(0, {
      timeout: UI_TIMEOUT,
    });

    // A second ensure (another visit) finds it by id: still one, the same tag.
    const again = await callOk(page.request, 'POST', ENSURE_API, token, 'ensuring Miljøteam again', { data: { repair: false } });
    expect(again.model?.state).toBe('ok');
    expect(again.model?.tagId, 'the same Miljøteam').toBe(miljoeteam[0].tagId);
  });

  test('Ny gruppe makes an empty group with Ansvarsområde; the same name in other case is refused', async ({ page }) => {
    await openGroupsPage(page);
    await page.locator('#complianceWorkerGroupsCreate').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerGroupNewTitle')).toHaveText(TEXT.newGroup, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerGroupSave'), 'Opret gruppe needs a name').toBeDisabled({ timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerGroupName').fill(GROUP.name, { timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerGroupDescription').fill(GROUP.description, { timeout: UI_TIMEOUT });

    const { body, groups } = await clickAndReload(page, page.locator('#complianceWorkerGroupSave'), 'POST', GROUPS_API,
      'creating the group');
    groupId = body.model?.tagId;
    expect(groupId, 'the create answers the tag id').toBeGreaterThan(0);
    const row = groups.find(g => g.tagId === groupId);
    expect(row, 'the new group is listed while still empty').toBeDefined();
    expect(row.description).toBe(GROUP.description);
    expect(row.members).toEqual([]);
    await expect(groupButton(page, groupId), 'the new group is selected').toHaveAttribute('aria-pressed', 'true', { timeout: UI_TIMEOUT });
    await expect(groupButton(page, groupId)).toContainText('Fodring', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerGroupNoMembers')).toHaveText(TEXT.noMembers, { timeout: UI_TIMEOUT });

    // A second Ny gruppe with the same name in upper case.
    await page.locator('#complianceWorkerGroupsCreate').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerGroupName').fill(GROUP.name.toUpperCase(), { timeout: UI_TIMEOUT });
    await clickAndReload(page, page.locator('#complianceWorkerGroupSave'), 'POST', GROUPS_API, 'a duplicate name', false);
    await expect(page.locator('#complianceWorkerGroupsError')).toHaveText(TEXT.nameInUse, { timeout: UI_TIMEOUT });
  });

  test('Tilføj and Fjern go through the shared save; Slet waits until the group is empty', async ({ page }) => {
    const tagId = group();
    await openGroupsPage(page);
    await selectGroup(page, tagId);

    const added = await clickAndReload(page, page.locator(`#complianceWorkerGroupAdd-${siteId}`), 'POST',
      `${GROUPS_API}/${tagId}/members/${siteId}`, 'adding the worker');
    expect(added.groups.find(g => g.tagId === tagId)?.members.map((m: any) => m.siteId)).toEqual([siteId]);
    await expect(page.locator(`#complianceWorkerGroupMember-${siteId}`)).toContainText('Signe Grubbe', { timeout: UI_TIMEOUT });
    expect(await workerTagIds(page.request, token, siteId), 'the worker carries the tag').toContain(tagId);
    // The old Medarbejdergrupper list shows a tag once it has a live member.
    expect((await oldWorkerTags(page.request, token)).map(t => t.id), 'the old list shows the group').toContain(tagId);
    const remove = page.locator('#complianceWorkerGroupDelete');
    await expect(remove, 'Slet gruppe is off while the group has members').toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(remove).toHaveAttribute('title', TEXT.notEmpty, { timeout: UI_TIMEOUT });

    await clickAndReload(page, page.locator(`#complianceWorkerGroupRemove-${siteId}`), 'DELETE',
      `${GROUPS_API}/${tagId}/members/${siteId}`, 'removing the worker');
    await expect(page.locator('#complianceWorkerGroupNoMembers')).toHaveText(TEXT.noMembers, { timeout: UI_TIMEOUT });
    expect(await workerTagIds(page.request, token, siteId), 'the tag is gone from the worker').not.toContain(tagId);

    await remove.click({ timeout: UI_TIMEOUT });
    const deleted = await clickAndReload(page, page.locator('#complianceWorkerGroupDeleteConfirm'), 'DELETE',
      `${GROUPS_API}/${tagId}`, 'deleting the group');
    expect(deleted.groups.map(g => g.tagId), 'the group is gone from Grupper').not.toContain(tagId);
    await expect(groupButton(page, tagId)).toHaveCount(0, { timeout: UI_TIMEOUT });
    expect((await oldWorkerTags(page.request, token)).map(t => t.id), 'and from the old list').not.toContain(tagId);
  });

  test('Opret standardgrupper adds the missing names only and deletes nothing', async ({ page }) => {
    // "Foder" as an existing group, so the preview shows it as existing and it is not made twice.
    const before = await groupsViaApi(page.request, token);
    if (!before.some(g => g.name === 'Foder')) {
      await callOk(page.request, 'POST', GROUPS_API, token, 'creating Foder', { data: { name: 'Foder', description: null } });
    }
    const existing = await groupsViaApi(page.request, token);
    await openGroupsPage(page);
    await page.locator('#complianceWorkerGroupsStandard').click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceStandardGroupsCreate'));
    const foder = page.locator(`#complianceStandardGroup-${STANDARD_NAMES.indexOf('Foder')}`);
    await expect(foder, 'an existing name cannot be ticked').toBeDisabled({ timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceStandardGroupExists-${STANDARD_NAMES.indexOf('Foder')}`))
      .toHaveText(TEXT.exists, { timeout: UI_TIMEOUT });

    const { body, groups } = await clickAndReload(page, page.locator('#complianceStandardGroupsCreate'), 'POST',
      STANDARD_API, 'creating the standard groups');
    expect(body.model?.created, 'Foder is not made again').not.toContain('Foder');
    await expect(page.locator('mat-dialog-container'), 'the dialog closes').toHaveCount(0, { timeout: UI_TIMEOUT });
    const names = groups.map(g => g.name);
    for (const name of STANDARD_NAMES) {
      expect(names.filter(n => n === name), `one ${name}`).toHaveLength(1);
    }
    expect(groups.map(g => g.tagId), 'nothing is deleted').toEqual(expect.arrayContaining(existing.map(g => g.tagId)));
  });

  test('Medarbejdere shows the Miljøteam rule; Tildel gives the worker Miljøteam and the property leaves it', async ({ page }) => {
    await openWorkersPage(page);
    const banner = page.locator('#complianceMiljoeteamBanner');
    const row = page.locator(`#complianceMiljoeteamWithout-${propertyId}`);
    await expect(banner, 'the property without Miljøteam is listed').toBeVisible({ timeout: UI_TIMEOUT });
    await expect(row).toContainText(PROPERTY_NAME, { timeout: UI_TIMEOUT });

    await row.locator(`#complianceMiljoeteamAssign-${propertyId}`).click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceMiljoeteamAssignSave'));
    await expect(page.locator('#complianceMiljoeteamAssignTitle')).toHaveText(`Tildel Miljøteam på ${PROPERTY_NAME}`, {
      timeout: UI_TIMEOUT,
    });
    // The worker has access to the property, so they are in the first section.
    await page.locator(`#complianceMiljoeteamAssignWithAccess #complianceMiljoeteamAssignWorker-${siteId}`)
      .check({ timeout: UI_TIMEOUT });

    // The assign saves through the SDK; then the page reads its list and the rule again.
    const assigned = waitForApiResponse(page, 'POST worker-groups/miljoeteam/assign',
      r => isApi(r, 'POST', `${GROUPS_API}/miljoeteam/assign`), SLOW_API_TIMEOUT);
    const ensured = waitForApiResponse(page, 'POST worker-groups/miljoeteam/ensure after Tildel',
      r => isApi(r, 'POST', ENSURE_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(assigned, ensured);
    await page.locator('#complianceMiljoeteamAssignSave').click({ timeout: UI_TIMEOUT });
    const body = await okBody(await assigned, 'assigning Miljøteam');
    expect(body.model?.names, 'the answer names the worker').toEqual(['Signe Grubbe']);
    const status = (await okBody(await ensured, 'the rule after Tildel')).model;
    expect(status.without.map((p: any) => p.id), 'the property is covered').not.toContain(propertyId);

    await expect(page.locator('mat-dialog-container'), 'the dialog closes').toHaveCount(0, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkersMessage'))
      .toHaveText(`Signe Grubbe er nu i Miljøteam på ${PROPERTY_NAME}.`, { timeout: UI_TIMEOUT });
    await expect(row, 'the property leaves the banner').toHaveCount(0, { timeout: UI_TIMEOUT });
    const miljoeteamId = (await groupsViaApi(page.request, token)).find(g => g.kind === 'miljoeteam')?.tagId;
    expect(await workerTagIds(page.request, token, siteId), 'the worker carries Miljøteam').toContain(miljoeteamId);
  });
});

test.describe('Grupper (Compliance (ny)), switched off', () => {
  test('the page and the API are refused', async ({ page }) => {
    test.setTimeout(BUDGET.OFF);
    const offToken = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(page.request, offToken, false);
    try {
      await signIn(page);
      await expectRouteRefused(page, GROUPS_PATH);
      await expectNotFound(page.request, offToken, GROUPS_API, 'the groups while off');
      await expectNotFound(page.request, offToken, `${GROUPS_API}/standard/preview`, 'the preview while off');
    } finally {
      await setComplianceModule(page.request, offToken, true);
    }
  });
});
