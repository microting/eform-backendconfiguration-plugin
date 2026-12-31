import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, loginAs } from '../archive-api-helpers';
import { BackendConfigurationArchivePage, FILES_PATH, FOLDERS_PATH } from '../BackendConfigurationArchive.page';
import { todayCopenhagen } from '../compliance-history-fixture';
import { fillInDialog } from '../dialog-helpers';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import {
  MILJOETILSYN,
  expectTimeLeftBefore,
  propertyIdByName,
  seedPropertiesAndWorkers,
  workerGroupByName,
} from '../zn/compliance-control-sets.helpers';
import { isApi, okBody, selectedOption, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { expectRunnerDayIsCopenhagenDay, nextDayBoundary } from '../zn/compliance-shared-calendar.helpers';
import { pickRounds, registerRoundViaApi, seedRunningControl } from '../zn/compliance-status.helpers';
import {
  ARCHIVE_FILES_URL,
  PREVIEW_API,
  REPORTS_TEXT,
  RENDER_TIMEOUT,
  REPORT_PDF_DIR,
  SAVED_API,
  SavedReport,
  createArchiveFolder,
  deleteArchiveFile,
  deleteArchiveFolder,
  deleteSavedReport,
  expectPdf,
  expectZip,
  keepForArtifact,
  nextRunOn,
  nextUpdateText,
  openReportsPage,
  propertyLabel,
  reportArchiveName,
  reportPdfName,
  reportZipName,
  saveCutOff,
  savePdf,
  savedCard,
  savedFileRow,
  savedReportsViaApi,
  savedTitle,
  toggleAutoUpdate,
  updatedText,
  zipEntries,
} from './compliance-reports.helpers';

/**
 * Part 4c of the Compliance module switched ON (shard zo): the "Rapporter" tab with real PDFs (the shard's app
 * container has LibreOffice, dotnet-core-*.yml).
 *
 * Setup turns the switch on through the API as the first user, seeds two properties with a CHR each (one worker
 * group, one worker per property), rolls Microting's locked set "Miljøtilsyn" out to both and starts its control
 * "Vandsystem" with past rounds there (zn/compliance-status.helpers seedRunningControl), registers one round of the
 * first property from the office (so its report has a done round with initials), and makes an archive folder for "Gem
 * i Arkivet". Teardown removes the saved reports this spec made, their archive files and the folder, and turns the
 * switch off again, each only when the spec got as far as making it. The properties, workers and rollout stay, as the zn compliance specs leave theirs.
 *
 * Every PDF and zip received is kept in playwright-results/compliance-reports/ (artifact compliance-report-pdfs).
 *
 * The names, the cut-off and the next update count from today in Copenhagen (ComplianceFutureTaskGuard
 * .TodayInCopenhagen), and the seed's rollout and start go out on the runner's date: the setup refuses to start when
 * those two days differ, or when the day would end before the file is done.
 */

// Each budget is the larger of about 10x its measured share (with a generous floor) and its single largest wait bound
// plus 1 minute, so the slowest one wait can still name itself before the budget ends.
// Measured basis: CI run 50929245315 (job 157224934090, after midnight UTC) ran the whole zo shard, both specs and
// this setup hook included, in 36.0 s; the reporter prints dots only, so there is no per-test split. This spec's
// part (setup, the two tests, teardown) came after the off spec's dot, in about 20 s, so each share below is at most
// that. The waits: sign-in up to a minute, API_TIMEOUT 30 s, SLOW_API_TIMEOUT 60 s, RENDER_TIMEOUT 3 min.
const BUDGET = {
  // Share at most 20 s (10x: under 4 min); largest wait SLOW_API_TIMEOUT or the sign-in, 1 min (+1 min: 2 min). The
  // seeding through the pages is the most variable part, so the floor is generous: 6 min.
  SETUP: 360000,
  // Share a few seconds (10x: under 1 min); largest wait SLOW_API_TIMEOUT for the switch, 1 min (+1 min: 2 min). Floor:
  // 3 min. Not part of the time-left gate.
  TEARDOWN: 180000,
  // Share at most 20 s (10x: under 4 min); largest wait one render, RENDER_TIMEOUT 3 min (+1 min): 4 min.
  PDF: 240000,
  // Share at most 20 s (10x: under 4 min); largest wait the save's POST, RENDER_TIMEOUT 3 min (+1 min): 4 min.
  ARCHIVE: 240000,
} as const;
// The time-left gate is SETUP + PDF + ARCHIVE = 14 min, well under the job's timeout-minutes of 45.

const rand = generateRandmString(6);
const properties = [
  { name: `KS Rapport A ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111' },
  { name: `KS Rapport B ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111' },
];
const group = `KS-rapport-${rand}`;
const workers = properties.map((p, i) => ({
  property: p.name,
  group,
  worker: {
    name: `KSr${i}${rand}`, surname: 'Medarbejder', language: 'Dansk',
    workerEmail: `ks-r${i}-${rand.toLowerCase()}@example.com`,
  },
}));
const folderName = `KS Rapporter ${rand}`;
const reportName = `KS Kontrolrapport ${rand}`;

let token = '';
let folderId = 0;
const propertyIds: number[] = [];
/**
 * What this spec actually made, so the teardown undoes only that: a beforeAll that fails early made less, and
 * listing saved reports while the switch is still off answers 404. Each flag is set before its call, because a call
 * that fails (a timeout, a lost answer) may still have done its work on the server.
 */
const made = { switchOn: false, savedReport: false };

/** Copenhagen's today and its year: the server's for every date of a report. */
function cph(): { today: string; year: number } {
  const today = todayCopenhagen();
  return { today, year: Number(today.slice(0, 4)) };
}

test.describe('The Rapporter tab, switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    expectRunnerDayIsCopenhagenDay();
    expectTimeLeftBefore(nextDayBoundary(), BUDGET.SETUP + BUDGET.PDF + BUDGET.ARCHIVE,
      'the reports are named, cut off and planned from today in Copenhagen and must be made before midnight there');
    const page = await browser.newPage();
    try {
      token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      made.switchOn = true;
      await setComplianceModule(page.request, token, true);
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, properties, workers);
      for (const property of properties) {
        const propertyId = await propertyIdByName(page.request, token, property.name);
        const groupId = (await workerGroupByName(page.request, token, group, propertyId)).id;
        const seed = await seedRunningControl(page.request, token,
          { propertyId, propertyName: property.name, groupId, rolloutName: `KS Rapport ${rand}` });
        propertyIds.push(propertyId);
        if (propertyIds.length === 1) {
          await registerRoundViaApi(page.request, token, pickRounds(seed.dueRounds).done.complianceId);
        }
      }
      folderId = await createArchiveFolder(page.request, token, folderName);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // Every step runs whatever an earlier one did, and only for what the spec made; the failures are reported
    // together at the end.
    const failures: string[] = [];
    const step = async (what: string, run: () => Promise<void>) => {
      try {
        await run();
      } catch (error) {
        failures.push(`${what}: ${error instanceof Error ? error.message : String(error)}`);
      }
    };
    if (made.savedReport) {
      await step('the saved reports and their archive files', async () => {
        token ||= await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
        // By name: a save that answered too late for the test to read its id is removed too.
        const mine = (await savedReportsViaApi(request, token)).filter(r => r.name === reportName);
        for (const report of mine) {
          // The delete keeps the files (SavedControlReportService.DeleteAsync), so they go one by one.
          await deleteSavedReport(request, token, report.id);
          for (const file of report.files.filter(f => !f.deleted)) {
            await deleteArchiveFile(request, token, file.fileId);
          }
        }
      });
    }
    if (folderId) {
      await step('the archive folder', () => deleteArchiveFolder(request, token, folderId));
    }
    if (made.switchOn) {
      await step('the switch', () => setComplianceModule(request, token, false));
    }
    expect(failures, 'the teardown removed everything the spec made').toEqual([]);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('Gem som PDF for one property downloads "Kontrolrapport … – CHR … .pdf" starting with %PDF; two properties download a zip with two entries',
    async ({ page }) => {
      test.setTimeout(BUDGET.PDF);
      const { year } = cph();
      const { form } = await openReportsPage(page);
      await expect(page.locator('#complianceModuleTab-reports'), 'the "Rapporter" tab is the active one')
        .toHaveAttribute('aria-selected', 'true', { timeout: UI_TIMEOUT });
      expect(form.sets[0], 'the locked set is listed first').toMatchObject({ name: MILJOETILSYN, isLocked: true });
      await expect(selectedOption(page, '#complianceReportsSet'), 'the page opens on Miljøtilsyn')
        .toHaveText(MILJOETILSYN, { timeout: UI_TIMEOUT });
      // propertyIds is filled in creation order, and Properties.Id is an identity column: it ascends.
      expect(form.properties.map(p => p.id).sort((a, b) => a - b),
        'the set holds exactly the two seeded properties (shard zo starts from a fresh database)').toEqual(propertyIds);
      await expect(selectedOption(page, '#complianceReportsProperty'), '"Alle ejendomme" is the default')
        .toHaveText(REPORTS_TEXT.allProperties, { timeout: UI_TIMEOUT });

      await test.step('one property: one PDF named after the set, the CHR and the year', async () => {
        const [first] = properties;
        // The live preview reads after a rest and shows one document per CHR: the chosen property's heading.
        const preview = waitForApiResponse(page, 'POST compliance-module/reports/preview for the chosen property',
          r => isApi(r, 'POST', PREVIEW_API) && r.request().postDataJSON()?.propertyIds?.[0] === propertyIds[0], API_TIMEOUT);
        ignoreUnhandledRejections(preview);
        await page.locator('#complianceReportsProperty').selectOption({ label: propertyLabel(first.name, first.chrNumber) },
          { timeout: UI_TIMEOUT });
        await okBody(await preview, 'the preview of the chosen property');
        await expect(page.locator('#complianceReportsPreview .compliance-rap-doc h3'),
          'one preview document, headed by the property and its CHR')
          .toHaveText(propertyLabel(first.name, first.chrNumber), { timeout: UI_TIMEOUT });
        const pdf = await savePdf(page, first.name);
        expect(pdf.spec, 'the page posts the one property, År til dato and every content box').toMatchObject({
          setId: form.sets[0].id, propertyIds: [propertyIds[0]], periodKind: 1, content: 31,
        });
        expect(pdf.fileName, 'the download keeps the server\'s name').toBe(reportPdfName(MILJOETILSYN, first.chrNumber, year));
        expectPdf(pdf.bytes, pdf.fileName);
      });

      await test.step('every property: a zip with one PDF per property', async () => {
        await page.locator('#complianceReportsProperty').selectOption({ label: REPORTS_TEXT.allProperties },
          { timeout: UI_TIMEOUT });
        const zip = await savePdf(page, 'every property');
        expect(zip.spec.propertyIds, '"Alle ejendomme" posts no property list').toBeNull();
        expect(zip.fileName, 'the zip is named after the set and the year').toBe(reportZipName(MILJOETILSYN, year));
        expectZip(zip.bytes, zip.fileName);
        const entries = zipEntries(zip.bytes, zip.fileName);
        expect(entries.map(e => e.name).sort(), 'one entry per property, each named after its CHR')
          .toEqual(properties.map(p => reportPdfName(MILJOETILSYN, p.chrNumber, year)).sort());
        for (const entry of entries) {
          expectPdf(entry.data, `${zip.fileName} › ${entry.name}`);
          keepForArtifact(`zip – ${entry.name}`, entry.data);
        }
      });
    });

  test('Gem i Arkivet with Opdater automatisk: the list shows next update on the 1st, the year with 0 updates; Stop opdatering and back; Åbn i Arkivet opens the file panel',
    async ({ page }) => {
      test.setTimeout(BUDGET.ARCHIVE);
      const { today, year } = cph();
      const expectedNext = nextRunOn(today);
      const { saved: before } = await openReportsPage(page);
      const dialog = page.locator('mat-dialog-container');
      let saved!: SavedReport;

      await test.step('save every property to the folder, updating every month', async () => {
        const tree = waitForApiResponse(page, 'GET archive-folders in the save dialog',
          r => isApi(r, 'GET', FOLDERS_PATH), API_TIMEOUT);
        ignoreUnhandledRejections(tree);
        await page.locator('#complianceReportsArchiveBtn').click({ timeout: UI_TIMEOUT });
        await okBody(await tree, 'the archive folder tree');
        await expect(dialog.locator('#complianceReportSaveTitle')).toHaveText(REPORTS_TEXT.saveToArchive,
          { timeout: UI_TIMEOUT });
        await fillInDialog(page, dialog.locator('#complianceReportSaveName'), reportName);
        await new BackendConfigurationArchivePage(page).chooseInSelect('complianceReportSaveFolder', folderName);
        await expect(dialog.locator('#complianceReportSaveAutoUpdate'), 'År til dato updates every month by default')
          .toBeChecked({ timeout: UI_TIMEOUT });

        // One POST: one soffice run and one archive file per property, inside the request.
        const post = waitForApiResponse(page, 'POST compliance-module/reports/saved',
          r => isApi(r, 'POST', SAVED_API), RENDER_TIMEOUT);
        ignoreUnhandledRejections(post);
        made.savedReport = true;
        await dialog.locator('#complianceReportSaveBtn').click({ timeout: UI_TIMEOUT });
        const response = await post;
        expect(response.request().postDataJSON(), 'the save posts the name, the folder and auto-update').toMatchObject({
          name: reportName, archiveFolderId: folderId, autoUpdate: true, propertyIds: null, periodKind: 1,
        });
        saved = (await okBody(response, 'saving the report')).model;
        await expect(dialog, 'the dialog closes').toHaveCount(0, { timeout: UI_TIMEOUT });
      });

      await test.step('the list shows the next update on the 1st and each property\'s year with 0 updates', async () => {
        const cutOff = saveCutOff(today);
        expect({ autoUpdate: saved.autoUpdate, next: saved.nextRunOn?.slice(0, 10), stopped: saved.stopped,
          folder: saved.archiveFolderId }, 'the saved report').toEqual({
          autoUpdate: true, next: expectedNext, stopped: false, folder: folderId,
        });
        const byChr = (a: { chr: string }, b: { chr: string }) => a.chr.localeCompare(b.chr);
        expect(saved.files.map(f => ({ chr: f.chr ?? '', year: f.year, updates: f.updateCount,
          cutOff: f.lastCutOff.slice(0, 10), closed: f.closed, deleted: f.deleted })).sort(byChr),
        'one file per property for this year, not updated yet').toEqual(properties.map(p => ({
          chr: p.chrNumber, year, updates: 0, cutOff, closed: false, deleted: false,
        })).sort(byChr));

        await expect(page.locator('#complianceSavedReportsTitle')).toHaveText(savedTitle(before.length + 1),
          { timeout: UI_TIMEOUT });
        const card = savedCard(page, saved.id);
        await expect(card.locator('.complianceSavedReportName')).toHaveText(reportName, { timeout: UI_TIMEOUT });
        await expect(card.locator('.complianceSavedReportNextRun')).toHaveText(nextUpdateText(expectedNext),
          { timeout: UI_TIMEOUT });
        await expect(card.locator('.complianceSavedReportFile')).toHaveCount(properties.length, { timeout: UI_TIMEOUT });
        for (const file of saved.files) {
          const property = properties.find(p => p.chrNumber === file.chr)!;
          const text = savedFileRow(card, file.fileId).locator('.complianceSavedReportFileText');
          await expect(text).toContainText(propertyLabel(property.name, property.chrNumber), { timeout: UI_TIMEOUT });
          await expect(text).toContainText(updatedText(year, 0, cutOff), { timeout: UI_TIMEOUT });
          await expect(text, 'this year is not finished').not.toContainText(REPORTS_TEXT.finished, { timeout: UI_TIMEOUT });
        }
      });

      await test.step('Stop opdatering, then Opdater hver måned', async () => {
        const card = savedCard(page, saved.id);
        const stopped = await toggleAutoUpdate(page, saved.id, false);
        expect({ autoUpdate: stopped.autoUpdate, next: stopped.nextRunOn, may: stopped.mayAutoUpdate },
          'stopped: no next update, and it may be turned on again').toEqual({ autoUpdate: false, next: null, may: true });
        await expect(card.locator('.complianceSavedReportNextRun'), 'no next update while stopped')
          .toHaveCount(0, { timeout: UI_TIMEOUT });
        await expect(card.locator('.complianceSavedReportToggle')).toHaveText(REPORTS_TEXT.updateEveryMonth,
          { timeout: UI_TIMEOUT });

        const resumed = await toggleAutoUpdate(page, saved.id, true);
        expect({ autoUpdate: resumed.autoUpdate, next: resumed.nextRunOn?.slice(0, 10) },
          'back on: the next update is the 1st again').toEqual({ autoUpdate: true, next: expectedNext });
        await expect(card.locator('.complianceSavedReportNextRun')).toHaveText(nextUpdateText(expectedNext),
          { timeout: UI_TIMEOUT });
        await expect(card.locator('.complianceSavedReportToggle')).toHaveText(REPORTS_TEXT.stopUpdating,
          { timeout: UI_TIMEOUT });
      });

      await test.step('Åbn i Arkivet opens the file\'s panel through the ?file= deep link', async () => {
        const [first] = properties;
        const file = saved.files.find(f => f.chr === first.chrNumber)!;
        const link = savedFileRow(savedCard(page, saved.id), file.fileId).locator('.complianceSavedReportOpen');
        await expect(link).toHaveText(REPORTS_TEXT.openInArchive, { timeout: UI_TIMEOUT });
        const opened = waitForApiResponse(page, `GET files/${file.fileId} from the deep link`,
          r => isApi(r, 'GET', `${FILES_PATH}/${file.fileId}`), API_TIMEOUT);
        ignoreUnhandledRejections(opened);
        await link.click({ timeout: UI_TIMEOUT });
        const document = (await okBody(await opened, `archive file ${file.fileId}`)).model;
        expect(document?.folderId, 'the file lies in the chosen folder').toBe(folderId);
        await page.waitForURL(url => url.pathname === ARCHIVE_FILES_URL
          && url.searchParams.get('folderId') === String(folderId) && url.searchParams.get('file') === String(file.fileId),
        { timeout: UI_TIMEOUT });
        const panel = new BackendConfigurationArchivePage(page).panel();
        await expect(panel, 'the file panel is open').toBeVisible({ timeout: API_TIMEOUT });
        await expect(panel.locator('#archivePanelTitle')).toContainText(reportArchiveName(MILJOETILSYN, first.chrNumber, year),
          { timeout: UI_TIMEOUT });
        await expect(panel.locator('#archivePanelPath')).toContainText(folderName, { timeout: UI_TIMEOUT });
        expect(new URL(page.url()).origin, 'still inside the app').toBe(BASE_URL);
      });
    });

  test('P5: Rapporter opens on the list, Miljøtilsyn first with its properties (one report per CHR); its row opens the builder',
    async ({ page }) => {
      // Share a few seconds; largest wait SLOW_API_TIMEOUT for the set's form (+1 min): the PDF budget covers it.
      test.setTimeout(BUDGET.PDF);
      const { form } = await openReportsPage(page);
      await page.locator('#complianceReportsBack').click({ timeout: UI_TIMEOUT });
      const list = page.locator('#complianceReportsList');
      await expect(list, '"Alle kontroller" goes back to the list').toBeVisible({ timeout: UI_TIMEOUT });
      const count = (form.sets[0] as any).propertyCount;
      expect(count, 'Miljøtilsyn is rolled out to this spec\'s two properties at least').toBeGreaterThanOrEqual(2);
      const first = list.locator('tr.complianceReportsRow').nth(0);
      await expect(first.locator('td'), 'Kontroller, Ejendomme, Rapporter, Periode, the chevron').toHaveText([
        `lock${MILJOETILSYN}`,
        String(count),
        new RegExp(`^${count}\\s*\\(én pr\\. CHR\\)$`),
        /^År til dato \(1\. jan\. \d{4} – \d{1,2}\. \S+ \d{4}\)$/,
        'chevron_right',
      ], { timeout: UI_TIMEOUT });
      await expect(list.locator('tr.complianceReportsRow[data-set-id]'), 'one row per set').toHaveCount(form.sets.length,
        { timeout: UI_TIMEOUT });
      await page.screenshot({ path: `${REPORT_PDF_DIR}/p5-rapporter-liste.png`, fullPage: true, timeout: UI_TIMEOUT });

      await first.locator('button.status-name').click({ timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceReportsForm'), 'the row opens the builder').toBeVisible({ timeout: UI_TIMEOUT });
      await expect(selectedOption(page, '#complianceReportsSet'), 'for Miljøtilsyn').toHaveText(MILJOETILSYN,
        { timeout: UI_TIMEOUT });
      await page.screenshot({ path: `${REPORT_PDF_DIR}/p5-rapporter-bygger.png`, fullPage: true, timeout: UI_TIMEOUT });
    });
});
