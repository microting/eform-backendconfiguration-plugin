import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { isApi, okBody, selectedOption, waitForSidebar } from '../zn/compliance-module.helpers';
import { CONTROL_STATUS_API, openStatusPage } from '../zn/compliance-status.helpers';
import { openLogbookReport, openReportsPage, propertyLabel } from '../zo/compliance-reports.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { fixture, setLogbooks, useLogbookFixture } from './compliance-logbook.helpers';

/**
 * Roadmap L5 (phase 10e, shard zp): logbook registrations in Status and Rapporter. With the logbook switch on, Status
 * shows the pack "Logbog · navn · udfyldes ved behov" below the sets, with its registrations of the period; a pack opens
 * into one row per registration and a row into its answers. Rapporter gets "Logbogsrapport" (its render needs
 * LibreOffice, which only shard zo has: zo/compliance-logbook-report.spec.ts). The data: compliance-logbook.helpers.
 * Screenshots (captureNewPage): logbog-status-foer (the switch off: today's page), logbog-status-pakke,
 * logbog-status-raekker and logbog-rapport.
 */

// Sign-in (up to a minute and a half on a cold app), then Status or Rapporter and an SDK-backed read (60 s): 4 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 240000;
const STATUS_LOGBOOKS_API = `${CONTROL_STATUS_API}/logbooks`;
const { logbookName, placedName } = fixture;

/** Status with the switch on: the sets, then the logbook packs of the period; returns the packs it read. */
async function openStatusWithLogbooks(page: Page): Promise<any[]> {
  const packs = waitForApiResponse(page, 'GET compliance-module/control-status/logbooks on Status',
    r => isApi(r, 'GET', STATUS_LOGBOOKS_API), API_TIMEOUT);
  ignoreUnhandledRejections(packs);
  await openStatusPage(page);
  const list = (await okBody(await packs, 'the logbook packs')).model ?? [];
  // P5: the logbook rows are a <tbody> of the set table.
  await expect(page.locator('#complianceStatusTable > tbody#complianceLogbookStatus')).toBeVisible({ timeout: UI_TIMEOUT });
  return list;
}

test.describe.serial('Logbog: Status and Rapporter (L5)', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  useLogbookFixture();

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('the switch off: Status is today\'s page, with no logbook packs', async ({ page }) => {
    await setLogbooks(false);
    try {
      let asked = false;
      page.on('request', r => {
        if (new URL(r.url()).pathname === STATUS_LOGBOOKS_API) {
          asked = true;
        }
      });
      await openStatusPage(page);
      await expect(page.locator('#complianceLogbookStatus')).toHaveCount(0, { timeout: UI_TIMEOUT });
      await captureNewPage(page, 'logbog-status-foer');
      expect(asked, 'the page never asks for logbook packs').toBe(false);
    } finally {
      await setLogbooks(true);
    }
  });

  test('Status: the pack with its registrations of the period', async ({ page }) => {
    const packs = await openStatusWithLogbooks(page);
    const mine = packs.find((x: any) => x.templateId === fixture.logbookId);
    expect(mine, 'the packs list the new Logbog').toBeTruthy();
    expect([mine.propertyCount, mine.entryCount, mine.deviationCount, mine.openFollowUps],
      'one property, two registrations, no deviation').toEqual([1, 2, 0, 0]);

    const toggle = page.locator(`#complianceLogbookStatusToggle-${fixture.logbookId}`);
    await expect(toggle).toHaveText(logbookName, { timeout: UI_TIMEOUT });
    await expect(page.locator(`tr[data-logbook-id="${fixture.logbookId}"] .complianceLogbookStatusChip`))
      .toHaveText(/Logbog · udfyldes ved behov/, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceLogbookStatusEntries-${fixture.logbookId}`)).toHaveText('2 registreringer',
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-status-pakke');

    const entries = waitForApiResponse(page, `GET control-status/logbooks/${fixture.logbookId}/entries`,
      r => isApi(r, 'GET', `${STATUS_LOGBOOKS_API}/${fixture.logbookId}/entries`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(entries);
    await toggle.click({ timeout: UI_TIMEOUT });
    const rows = (await okBody(await entries, 'the registrations')).model ?? [];
    expect(rows.map((x: any) => [x.propertyId, x.workerInitials, x.answers.map((a: any) => a.value)]),
      'both registrations, newest first, with their initials and answers')
      .toEqual([[fixture.placedId, 'JH', ['9']], [fixture.placedId, 'JH', ['3']]]);
    await expect(toggle).toHaveAttribute('aria-expanded', 'true', { timeout: UI_TIMEOUT });
    const table = page.locator(`#complianceLogbookStatusRows-${fixture.logbookId}`);
    await expect(table.locator('tr.complianceLogbookEntry')).toHaveCount(2, { timeout: UI_TIMEOUT });
    const newest = rows[0].entryId;
    await expect(table.locator(`tr.complianceLogbookEntry[data-entry-id="${newest}"] td`).nth(2))
      .toHaveText(placedName, { timeout: UI_TIMEOUT });
    await expect(table.locator(`tr.complianceLogbookEntry[data-entry-id="${newest}"] td`).nth(3))
      .toHaveText('JH', { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceLogbookEntryStatus-${newest}`)).toHaveText('Registreret',
      { timeout: UI_TIMEOUT });
    await page.locator(`#complianceLogbookEntryToggle-${newest}`).click({ timeout: UI_TIMEOUT });
    const answers = page.locator(`#complianceLogbookEntryAnswers-${newest}`);
    await expect(answers.locator('.complianceLogbookAnswer')).toHaveCount(1, { timeout: UI_TIMEOUT });
    await expect(answers.locator('.complianceLogbookAnswer > span')).toHaveText(['Fælder', '9'], { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-status-raekker');
  });

  test('Rapporter: Logbogsrapport offers the logbook and its placed property', async ({ page }) => {
    const { form } = await openReportsPage(page);
    const mine = (form as any).logbooks?.find((x: any) => x.id === fixture.logbookId);
    expect(mine?.properties.map((p: any) => p.id), 'the report offers the placed property only')
      .toEqual([fixture.placedId]);

    const panel = await openLogbookReport(page, fixture.logbookId);
    await expect(panel.locator('#complianceLogbookReportTitle')).toHaveText('Logbogsrapport', { timeout: UI_TIMEOUT });
    await panel.locator('#complianceLogbookReportLogbook').selectOption({ label: logbookName }, { timeout: UI_TIMEOUT });
    await expect(panel.locator('#complianceLogbookReportProperty option'))
      .toHaveText(['Alle ejendomme', propertyLabel(placedName, fixture.placedChr)], { timeout: UI_TIMEOUT });
    await expect(panel.locator('#complianceLogbookReportPdfBtn'), '"Gem som PDF" is enabled').toBeEnabled(
      { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-rapport');
  });

  test('P5: Status has the logbook row in the set table; Rapporter opens on the list with the logbook row',
    async ({ page }) => {
      await openStatusWithLogbooks(page);
      const statusRow = page.locator(`#complianceStatusTable tr[data-logbook-id="${fixture.logbookId}"]`);
      await expect(statusRow.locator('td'), 'the logbook row has the set table\'s columns')
        .toHaveCount(await page.locator('#complianceStatusTable thead th').count(), { timeout: UI_TIMEOUT });
      await expect(page.locator(`#complianceLogbookStatusDrill-${fixture.logbookId}`)).toHaveAttribute(
        'aria-expanded', 'false', { timeout: UI_TIMEOUT });
      await captureNewPage(page, 'p5-status');

      await openReportsPage(page);
      await page.locator('#complianceReportsBack').click({ timeout: UI_TIMEOUT });
      const list = page.locator('#complianceReportsList');
      await expect(list, '"Alle kontroller" goes back to the list').toBeVisible({ timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceReportsForm')).toHaveCount(0, { timeout: UI_TIMEOUT });
      const row = list.locator(`tr[data-logbook-id="${fixture.logbookId}"]`);
      await expect(row.locator('td'), 'Kontroller, Ejendomme, Rapporter, Periode, the chevron').toHaveText([
        new RegExp(`^${logbookName.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\s*menu_book\\s*Logbog · udfyldes ved behov$`),
        '1',
        /^1\s*\(én pr\. CHR\)$/,
        /^År til dato \(1\. jan\. \d{4} – \d{1,2}\. \S+ \d{4}\)$/,
        'chevron_right',
      ], { timeout: UI_TIMEOUT });
      await captureNewPage(page, 'p5-rapporter-liste');

      // Already on the list: the logbook's row opens Logbogsrapport directly.
      await page.locator(`#complianceReportsOpenLogbook-${fixture.logbookId}`).click({ timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceLogbookReport'), 'the logbook row opens Logbogsrapport').toBeVisible(
        { timeout: UI_TIMEOUT });
      await expect(selectedOption(page, '#complianceLogbookReportLogbook'), 'the row\'s logbook is chosen')
        .toHaveText(logbookName, { timeout: UI_TIMEOUT });
      await captureNewPage(page, 'p5-rapporter-logbog');
    });
});
