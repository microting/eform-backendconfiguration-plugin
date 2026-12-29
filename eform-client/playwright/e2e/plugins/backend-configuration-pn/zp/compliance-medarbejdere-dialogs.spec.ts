import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, loginAs } from '../archive-api-helpers';
import { SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { createGroupsPropertyViaApi } from './compliance-grupper.helpers';
import {
  DEFAULT_ROLE_KEY,
  WORKERS_API,
  createWorkerViaApi,
  openEditDialog,
  openWorkersPage,
  workerRoles,
} from './compliance-medarbejdere.helpers';

/**
 * Steps MM-3 and MM-4 of the Ejendomme/Medarbejdere design plan (shard zp): "Redigér medarbejder" in Skallen's shape
 * (720 px, hire date dd-mm-åååå, group pills, "n af m valgt", "Fravælg alle", Ophør as a red outline on the left) and
 * "Importér medarbejdere" with the dashed drop zone and "Prøv med eksempelfilen", which only runs the dry run.
 *
 * Setup switches the module on and makes, through the API, one property and one worker (mobile 66793401, this spec's
 * own). Writes mm3-rediger and mm4-eksempel into the zp screenshot folder.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, one property and one worker (SDK-backed, 60 s each) and the roles: 5 min.
  SETUP: 300000,
  // Sign-in, the page (five pickers, 60 s each) and the dialog: 8 min.
  REDIGER: 480000,
  // Sign-in, the page, the properties read and the dry run: 9 min.
  EXAMPLE: 540000,
} as const;

const PROPERTY = 'MM3 Dialog Kærvej';
const WORKER = { firstName: 'Karen', lastName: 'Bøgh', phone: '66793401' };

let siteId = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

test.describe('Medarbejdere dialogs in Skallen\'s shape (Compliance (ny), MM-3 and MM-4)', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    const propertyId = await createGroupsPropertyViaApi(request, token, PROPERTY, '54393');
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    siteId = await createWorkerViaApi(request, token, {
      firstName: WORKER.firstName, lastName: WORKER.lastName, email: '', employeeNo: '', phoneNumber: WORKER.phone,
      languageCode: 'da', roleId, hireDate: '2026-03-01', referencePeriodMonths: 4, propertyIds: [propertyId],
      tagIds: [],
    });
  });

  test('Redigér: 720 px, Danish hire date, pills, the property counter and Skallen\'s footer', async ({ page }) => {
    test.setTimeout(BUDGET.REDIGER);
    await signIn(page);
    await openWorkersPage(page);
    await openEditDialog(page, siteId);

    const width = await page.locator('mat-dialog-container [mat-dialog-content]').evaluate(e => e.getBoundingClientRect().width);
    expect(width, 'the content is 720 px wide, not the whole screen').toBeLessThanOrEqual(720);
    await expect(page.locator('#complianceWorkerHireDate')).toHaveValue('01-03-2026', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPropertyCount')).toHaveText(/^\s*1 af \d+ valgt\s*$/, { timeout: UI_TIMEOUT });

    // Ophør medarbejder is on the left of Annuller and Gem.
    const x = async (id: string) => (await page.locator(id).boundingBox())!.x;
    expect(await x('#complianceWorkerResignBtn')).toBeLessThan(await x('#complianceWorkerCancelBtn'));
    expect(await x('#complianceWorkerCancelBtn')).toBeLessThan(await x('#complianceWorkerSaveBtn'));
    await captureNewPage(page, 'mm3-rediger');

    // The datepicker opens and a picked day is written as dd-mm-åååå.
    await page.locator('#complianceWorkerHireDateToggle button').click({ timeout: UI_TIMEOUT });
    await page.locator('.mat-calendar-body-cell', { hasText: /^\s*15\s*$/ }).click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerHireDate')).toHaveValue('15-03-2026', { timeout: UI_TIMEOUT });

    await page.locator('#complianceWorkerPropertyDeselectAll').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerPropertyCount')).toHaveText(/^\s*0 af \d+ valgt\s*$/, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerSaveBtn'), 'no property: Gem is off').toBeDisabled({ timeout: UI_TIMEOUT });

    await page.locator('#complianceWorkerCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('Importér: "Prøv med eksempelfilen" shows eight rows in Tjek rækker and imports nothing', async ({ page }) => {
    test.setTimeout(BUDGET.EXAMPLE);
    await signIn(page);
    await openWorkersPage(page);
    let committed = false;
    page.on('request', r => {
      if (r.url().includes(`${WORKERS_API}/import/commit`)) {
        committed = true;
      }
    });

    await page.locator('#complianceWorkersImport').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerImportDrop')).toContainText('Træk filen hertil, eller', { timeout: UI_TIMEOUT });
    const example = page.locator('#complianceWorkerImportExample');
    await expect(example).toHaveText(/Prøv med eksempelfilen \(8 rækker\)/, { timeout: UI_TIMEOUT });

    const sent = waitForApiResponse(page, 'POST workers/import/dry-run (the example)',
      r => isApi(r, 'POST', `${WORKERS_API}/import/dry-run`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(sent);
    await example.click({ timeout: UI_TIMEOUT });
    const body = await okBody(await sent, 'the dry run of the example');
    expect(body.model.fileName).toBe('medarbejdere-eksempel.csv');
    expect(body.model.rows.map((r: any) => r.rowNumber)).toEqual([2, 3, 4, 5, 6, 7, 8, 9]);

    await expect(page.locator('#complianceWorkerImportDialog')).toHaveAttribute('data-step', 'check', { timeout: UI_TIMEOUT });
    const rows = page.locator('#complianceWorkerImportRows .complianceWorkerImportRow');
    await expect(rows).toHaveCount(8, { timeout: UI_TIMEOUT });
    // Row 8 has a wrong mobile and row 9 no hire date; the others are on a property the tenant has.
    for (const row of [8, 9]) {
      await expect(rows.and(page.locator(`[data-row="${row}"]`))).toHaveAttribute('data-status', 'error', {
        timeout: UI_TIMEOUT,
      });
    }
    for (const row of [2, 3, 4, 5, 6, 7]) {
      await expect(rows.and(page.locator(`[data-row="${row}"]`))).not.toHaveAttribute('data-status', 'error', {
        timeout: UI_TIMEOUT,
      });
    }
    await captureNewPage(page, 'mm4-eksempel');

    await page.locator('#complianceWorkerImportAnotherBtn').click({ timeout: UI_TIMEOUT });
    await page.locator('#complianceWorkerImportCancelBtn').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('mat-dialog-container')).toHaveCount(0, { timeout: UI_TIMEOUT });
    expect(committed, 'the example is never imported by itself').toBe(false);
  });
});
