import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, loginAs } from '../archive-api-helpers';
import { UI_TIMEOUT } from '../wait-helpers';
import { today } from '../zn/compliance-control-sets.helpers';
import { setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import {
  DEFAULT_ROLE_KEY,
  REASON_SEASON_ENDED,
  TEXT,
  createPropertyViaApi,
  createWorkerViaApi,
  openCreateDialog,
  openEditDialog,
  openResignDialog,
  openTab,
  openWorkersPage,
  resignWorkerViaApi,
  workerRoles,
  workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * The CI screenshots of the new "Medarbejdere" view (roadmap step R9, shard zp), for comparing with the Skallen mockup
 * before merge: medarbejdere-aktive, medarbejdere-ophoerte, and the Opret, Redigér and Ophør dialogs. They are written
 * with captureNewPage into playwright-results/compliance-ejendomme/, the folder the PR workflow uploads. The page's own
 * checks decide each test; the screenshots assert nothing.
 *
 * Setup switches the module on and makes, through the API, a property, one active and one resigned worker. The names
 * differ from compliance-medarbejdere.spec.ts (which sorts after this file), so its initials stay as it expects.
 * The dialogs are opened and cancelled: nothing is saved by the tests.
 */

// Sign-in (up to a minute and a half on a cold app) and the page with its four pickers (API_TIMEOUT each, parallel),
// then a tab or a dialog: 3 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 180000;
// Token, the switch (SLOW_API_TIMEOUT), the property and its read-back, the roles, two creates and a resign (each
// SLOW_API_TIMEOUT): 8 minutes.
const SETUP_TIMEOUT = 480000;

const PROPERTY_NAME = 'R9 Skærmbilleder ejendom';
let activeSiteId = 0;
let resignedSiteId = 0;

test.describe('Screenshots of the new Medarbejdere view', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    const propertyId = await createPropertyViaApi(request, token, PROPERTY_NAME);
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    const base = {
      employeeNo: '', email: '', languageCode: 'da', roleId, referencePeriodMonths: 12 as const,
      propertyIds: [propertyId], tagIds: [],
    };
    activeSiteId = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Ivan', lastName: 'Petrenko', employeeNo: '3001', phoneNumber: '33557799',
      hireDate: '2025-04-01',
    });
    resignedSiteId = await createWorkerViaApi(request, token, {
      ...base, firstName: 'Lars', lastName: 'Bjerg', employeeNo: '3002', phoneNumber: '33557711',
      hireDate: '2026-05-01',
    });
    await resignWorkerViaApi(request, token, resignedSiteId, today(), REASON_SEASON_ENDED);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('medarbejdere-aktive', async ({ page }) => {
    const rows = await openWorkersPage(page);
    expect(rows.map(r => r.siteId), 'Aktive has the active worker').toContain(activeSiteId);
    await expect(workerRow(page, activeSiteId)).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-aktive');
  });

  test('medarbejdere-ophoerte', async ({ page }) => {
    await openWorkersPage(page);
    const rows = await openTab(page, 'resigned');
    expect(rows.map(r => r.siteId), 'Ophørte has the resigned worker').toContain(resignedSiteId);
    await expect(workerRow(page, resignedSiteId).locator('.complianceWorkerResignedAt')).toContainText(TEXT.seasonEnded, {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'medarbejdere-ophoerte');
  });

  test('medarbejdere-opret', async ({ page }) => {
    await openWorkersPage(page);
    await openCreateDialog(page);
    await captureNewPage(page, 'medarbejdere-opret');
    await page.locator('#complianceWorkerCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('medarbejdere-rediger', async ({ page }) => {
    await openWorkersPage(page);
    await openEditDialog(page, activeSiteId);
    await expect(page.locator('#complianceWorkerFirstName')).toHaveValue('Ivan', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-rediger');
    await page.locator('#complianceWorkerCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('medarbejdere-ophoer', async ({ page }) => {
    await openWorkersPage(page);
    await openResignDialog(page, activeSiteId);
    await expect(page.locator('#complianceWorkerResignTitle')).toHaveText('Ophør Ivan Petrenko', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'medarbejdere-ophoer');
    await page.locator('#complianceWorkerResignCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
