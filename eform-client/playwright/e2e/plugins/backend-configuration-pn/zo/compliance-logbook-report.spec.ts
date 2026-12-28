import { test, expect } from '@playwright/test';
import { mkdirSync, readFileSync } from 'fs';
import { join } from 'path';
import { ADMIN_EMAIL, ADMIN_PASSWORD, loginAs } from '../archive-api-helpers';
import { UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { isApi, waitForSidebar } from '../zn/compliance-module.helpers';
import { fixture, useLogbookFixture } from '../zp/compliance-logbook.helpers';
import { RENDER_API, RENDER_TIMEOUT, REPORT_PDF_DIR, openLogbookReport, openReportsPage, within } from './compliance-reports.helpers';

/**
 * Roadmap L5 (phase 10e, shard zo: the shard with LibreOffice): "Logbogsrapport" on Rapporter renders the logbook's
 * report for its placed property as one PDF, through the render endpoint with logbookTemplateId. The PDF is saved in
 * REPORT_PDF_DIR, which the PR workflow uploads. The data (a Logbog with two registrations on one property):
 * zp/compliance-logbook.helpers; the Status side and the form's screenshot: zp/compliance-logbook-status.spec.ts.
 */

// Sign-in (up to a minute and a half on a cold app), Rapporter (60 s) and one render (RENDER_TIMEOUT, 3 minutes):
// 6 minutes.
const LOGIN_AND_RENDER_TIMEOUT = 360000;

test.describe.serial('Logbog: the logbook report as a PDF (L5)', () => {
  test.describe.configure({ timeout: LOGIN_AND_RENDER_TIMEOUT });

  useLogbookFixture();

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('Gem som PDF renders the Logbog for its property', async ({ page }) => {
    await openReportsPage(page);
    const panel = await openLogbookReport(page, fixture.logbookId);
    await panel.locator('#complianceLogbookReportLogbook').selectOption({ label: fixture.logbookName },
      { timeout: UI_TIMEOUT });

    const button = panel.locator('#complianceLogbookReportPdfBtn');
    await expect(button, '"Gem som PDF" is enabled').toBeEnabled({ timeout: UI_TIMEOUT });
    const render = waitForApiResponse(page, 'POST compliance-module/reports/render for the Logbog',
      r => isApi(r, 'POST', RENDER_API), RENDER_TIMEOUT);
    const download = page.waitForEvent('download', { timeout: RENDER_TIMEOUT });
    ignoreUnhandledRejections(render, download);
    await button.click({ timeout: UI_TIMEOUT });
    const response = await render;
    if (response.status() !== 200) {
      expect(response.status(), `the logbook render: HTTP ${response.status()} ${await response.text()}`).toBe(200);
    }
    expect(response.request().postDataJSON()?.logbookTemplateId, 'the page asks for the Logbog')
      .toBe(fixture.logbookId);
    expect(response.headers()['content-type'], 'one property gives one PDF').toContain('application/pdf');

    const file = await download;
    const fileName = file.suggestedFilename();
    expect(fileName, 'the file is named after the Logbog and the CHR')
      .toMatch(new RegExp(`^Logbog ${fixture.logbookName} – CHR ${fixture.placedChr} – .+\\.pdf$`));
    mkdirSync(REPORT_PDF_DIR, { recursive: true });
    const path = join(REPORT_PDF_DIR, fileName);
    // A blob download is complete when the event fires; the bound only names a stuck one.
    await within(file.saveAs(path), UI_TIMEOUT, 'saving the logbook report');
    expect(readFileSync(path).subarray(0, 5).toString('latin1'), 'the download is a PDF').toBe('%PDF-');
    await expect(button, '"Gem som PDF" is enabled again after the render').toBeEnabled({ timeout: UI_TIMEOUT });
    await expect(panel.locator('#complianceLogbookReportError'), 'no error after the render').toHaveCount(0,
      { timeout: UI_TIMEOUT });
  });
});
