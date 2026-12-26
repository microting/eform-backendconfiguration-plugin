import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { dialogReady } from '../dialog-helpers';
import { SLOW_API_TIMEOUT, UI_TIMEOUT } from '../wait-helpers';
import { setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { GROUPS_API, createGroupsPropertyViaApi, openGroupsPage, selectGroup } from './compliance-grupper.helpers';
import { DEFAULT_ROLE_KEY, createWorkerViaApi, openWorkersPage, workerRoles } from './compliance-medarbejdere.helpers';

/**
 * The CI screenshots of "Grupper" (roadmap step R11, shard zp), for comparing with the Skallen mockup before merge:
 * grupper-oversigt (a group with a member), grupper-miljoeteam (the locked group), grupper-standard-preview and
 * grupper-ny-gruppe, and on Medarbejdere medarbejdere-miljoeteam-banner and medarbejdere-tildel-miljoeteam. They are
 * written with captureNewPage into playwright-results/compliance-ejendomme/, the folder the PR workflow uploads. The page's own checks decide each test; the screenshots assert nothing.
 *
 * Setup makes, through the API, a property, a worker and a group with the worker in it. The dialogs and Ny gruppe are
 * opened and cancelled. The names differ from compliance-grupper.spec.ts.
 */

// Sign-in (up to a minute and a half on a cold app) and the page (ensure, list and workers, 60 s each): 5 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 300000;
// Token, the switch, a property, a worker, a group and a member (each SDK-backed, 60 s): 7 minutes.
const SETUP_TIMEOUT = 420000;

let groupId = 0;
let propertyId = 0;
let miljoeteamId = 0;

test.describe('Screenshots of Grupper', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    propertyId = await createGroupsPropertyViaApi(request, token, 'R11 Skærmbilleder ejendom', '54312');
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    const siteId = await createWorkerViaApi(request, token, {
      firstName: 'Karen', lastName: 'Holm', employeeNo: '5201', phoneNumber: '55669911', email: '', languageCode: 'da',
      roleId, hireDate: '2025-08-01', referencePeriodMonths: 12, propertyIds: [propertyId], tagIds: [],
    });
    const ensured = await callOk(request, 'POST', `${GROUPS_API}/miljoeteam/ensure`, token, 'ensuring Miljøteam', {
      data: { repair: false }, timeout: SLOW_API_TIMEOUT,
    });
    miljoeteamId = ensured.model?.tagId;
    const created = await callOk(request, 'POST', GROUPS_API, token, 'creating the group', {
      data: { name: 'R11 Vaskehold', description: 'Vask af stalde, hygiejne og desinfektion' }, timeout: SLOW_API_TIMEOUT,
    });
    groupId = created.model?.tagId;
    await callOk(request, 'POST', `${GROUPS_API}/${groupId}/members/${siteId}`, token, 'adding the member', {
      data: {}, timeout: SLOW_API_TIMEOUT,
    });
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('grupper-oversigt', async ({ page }) => {
    await openGroupsPage(page);
    await selectGroup(page, groupId);
    await expect(page.locator('#complianceWorkerGroupMembers li')).toHaveCount(1, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'grupper-oversigt');
  });

  test('grupper-miljoeteam', async ({ page }) => {
    await openGroupsPage(page);
    await selectGroup(page, miljoeteamId);
    await expect(page.locator('#complianceWorkerGroupLockedText')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'grupper-miljoeteam');
  });

  test('grupper-standard-preview', async ({ page }) => {
    await openGroupsPage(page);
    await page.locator('#complianceWorkerGroupsStandard').click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceStandardGroupsCreate'));
    await expect(page.locator('#complianceStandardGroupsList li')).toHaveCount(8, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'grupper-standard-preview');
    await page.locator('#complianceStandardGroupsCancel').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('medarbejdere-miljoeteam-banner', async ({ page }) => {
    await openWorkersPage(page);
    await expect(page.locator('#complianceMiljoeteamBanner')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-miljoeteam-banner');
  });

  test('medarbejdere-tildel-miljoeteam', async ({ page }) => {
    await openWorkersPage(page);
    await page.locator(`#complianceMiljoeteamAssign-${propertyId}`).click({ timeout: UI_TIMEOUT });
    await dialogReady(page, page.locator('#complianceMiljoeteamAssignSave'));
    await captureNewPage(page, 'medarbejdere-tildel-miljoeteam');
    await page.locator('#complianceMiljoeteamAssignCancel').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('grupper-ny-gruppe', async ({ page }) => {
    await openGroupsPage(page);
    await page.locator('#complianceWorkerGroupsCreate').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerGroupName')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'grupper-ny-gruppe');
  });
});
