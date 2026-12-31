/**
 * Shared by the shard-zo specs of part 4c of the Compliance module: the "Rapporter" tab (control reports per CHR),
 * "Gem som PDF", "Gem i Arkivet" and "Gemt i Arkivet". Every wait is bounded (wait-helpers.ts) and every call the page
 * makes is awaited through waitForApiResponse, so a call that never arrives is named (plugin CLAUDE.md, "Playwright
 * tests fail fast").
 *
 * As in zn/compliance-module.helpers.ts, the expected values are written out, not imported from the app, and the
 * labels are Danish, the test user's language. Seeding goes through the module's own API, as the zn helpers do; the
 * shard's app container has LibreOffice (dotnet-core-*.yml, `matrix.test == 'zo'`), so the PDFs are real soffice
 * output. Every PDF and zip a spec receives is written to {@link REPORT_PDF_DIR}, which the PR workflow uploads as the
 * artifact compliance-report-pdfs for the visual check before merge.
 */
import { mkdirSync, readFileSync, writeFileSync } from 'fs';
import { join } from 'path';
import { inflateRawSync } from 'zlib';
import { APIRequestContext, Download, expect, Locator, Page, Response } from '@playwright/test';
import { BASE_URL, callOk } from '../archive-api-helpers';
import { FILES_PATH, FOLDERS_PATH } from '../BackendConfigurationArchive.page';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';
import { MODULE_API, PLUGIN, isApi, okBody } from '../zn/compliance-module.helpers';

const REPORTS_API = `${MODULE_API}/reports`;
export const FORM_API = `${REPORTS_API}/form`;
export const RENDER_API = `${REPORTS_API}/render`;
export const PREVIEW_API = `${REPORTS_API}/preview`;
export const SAVED_API = `${REPORTS_API}/saved`;
export const REPORTS_URL = `/plugins/${PLUGIN}/compliance-module/reports`;
/** ARCHIVE_FILES_URL (compliance-reports.models.ts): "Åbn i Arkivet" adds `folderId` and `file`. */
export const ARCHIVE_FILES_URL = `/plugins/${PLUGIN}/files`;

/** Where the downloaded reports go; the PR workflow uploads the folder as the artifact compliance-report-pdfs. */
export const REPORT_PDF_DIR = 'playwright-results/compliance-reports';

/**
 * One render or save makes one soffice run per property, one after another inside the request
 * (ControlReportService.RenderAsync, SavedControlReportService.SaveAsync); a cold LibreOffice takes a while to start.
 * Two properties: three SDK-sized budgets.
 */
export const RENDER_TIMEOUT = SLOW_API_TIMEOUT * 3;

/** The Danish UI texts the part 4c specs read (i18n/da.ts). */
export const REPORTS_TEXT = {
  reports: 'Rapporter',
  allProperties: 'Alle ejendomme',
  saveToArchive: 'Gem i Arkivet',
  stopUpdating: 'Stop opdatering',
  updateEveryMonth: 'Opdater hver måned',
  openInArchive: 'Åbn i Arkivet',
  finished: 'Afsluttet',
};

/** "{{name}} – CHR {{chr}}" (Compliance module: {{name}} – CHR {{chr}}). */
export function propertyLabel(name: string, chr: string): string {
  return `${name} – CHR ${chr}`;
}

/** "Gemt i Arkivet ({{count}})". */
export function savedTitle(count: number): string {
  return `Gemt i Arkivet (${count})`;
}

/** "Næste opdatering {{date}}". */
export function nextUpdateText(isoDate: string): string {
  return `Næste opdatering ${danishDate(isoDate)}`;
}

/** "{{year}}: opdateret {{count}} gange, til og med {{date}}". */
export function updatedText(year: number, count: number, isoDate: string): string {
  return `${year}: opdateret ${count} gange, til og med ${danishDate(isoDate)}`;
}

// ---------------------------------------------------------------------------------------------------- names and dates

/** ControlReportFileNames.PdfName for År til dato or a calendar year: "Kontrolrapport <set> – CHR <chr> – <year>.pdf". */
export function reportPdfName(setName: string, chr: string, year: number): string {
  return `Kontrolrapport ${setName} – CHR ${chr} – ${year}.pdf`;
}

/** ControlReportFileNames.ZipName: "Kontrolrapporter <set> – <year>.zip". */
export function reportZipName(setName: string, year: number): string {
  return `Kontrolrapporter ${setName} – ${year}.zip`;
}

/** ControlReportFileNames.ArchiveName (the archive adds the extension): "Kontrolrapport <set> – CHR <chr> – <year>". */
export function reportArchiveName(setName: string, chr: string, year: number): string {
  return `Kontrolrapport ${setName} – CHR ${chr} – ${year}`;
}

/** "yyyy-MM-dd" (or a date-time) as the saved list shows it (danishDate): "dd.MM.yyyy". */
export function danishDate(value: string): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(value);
  expect(match, `"${value}" is a date`).not.toBeNull();
  return `${match![3]}.${match![2]}.${match![1]}`;
}

function isoDate(year: number, month: number, day: number): string {
  const d = new Date(Date.UTC(year, month - 1, day));
  return d.toISOString().slice(0, 10);
}

/** ControlReportPeriods.NextRunOn: the 1st of the month after `today` ("yyyy-MM-dd"). */
export function nextRunOn(today: string): string {
  const [year, month] = today.split('-').map(Number);
  return isoDate(year, month + 1, 1);
}

/**
 * The cut-off a new save records (SavedControlReportService.SaveAsync): the last day of the month before `today`
 * (ControlReportPeriods.CutOff), or the period's last day when that is earlier. For År til dato the period ends today,
 * which is never earlier.
 */
export function saveCutOff(today: string): string {
  const [year, month] = today.split('-').map(Number);
  return isoDate(year, month, 0);
}

// ---------------------------------------------------------------------------------------------------- models

interface ReportPropertyOption {
  id: number;
  name: string;
  chr: string | null;
}

export interface ReportForm {
  sets: { id: number; name: string; isLocked: boolean }[];
  setId: number | null;
  properties: ReportPropertyOption[];
}

export interface SavedReportFile {
  chr: string | null;
  year: number;
  fileId: number;
  updateCount: number;
  lastCutOff: string;
  closed: boolean;
  deleted: boolean;
}

export interface SavedReport {
  id: number;
  name: string;
  archiveFolderId: number;
  autoUpdate: boolean;
  mayAutoUpdate: boolean;
  nextRunOn: string | null;
  stopped: boolean;
  files: SavedReportFile[];
}

// ---------------------------------------------------------------------------------------------------- API

/**
 * One API call's status and body text, without any expectation (the switched-off spec reads both). Mirrors
 * zn/compliance-status.helpers.ts `rawAnswer`, which takes GET and POST only; that shared helper is not edited
 * (existing specs and helpers stay as they are), so a change to one belongs in the other too.
 */
export async function rawCall(request: APIRequestContext, method: 'GET' | 'POST' | 'PUT' | 'DELETE', url: string,
  token: string, data?: unknown): Promise<{ status: number; text: string }> {
  const res = await request.fetch(`${BASE_URL}${url}`, {
    method,
    data,
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    timeout: SLOW_API_TIMEOUT,
  });
  return { status: res.status(), text: await res.text() };
}

export async function savedReportsViaApi(request: APIRequestContext, token: string): Promise<SavedReport[]> {
  return (await callOk(request, 'GET', SAVED_API, token, 'listing the saved reports')).model ?? [];
}

export async function deleteSavedReport(request: APIRequestContext, token: string, id: number): Promise<void> {
  await callOk(request, 'DELETE', `${SAVED_API}/${id}`, token, `deleting saved report ${id}`);
}

/** A top-level archive folder (ArchiveFoldersController.Create, admins and Leders); returns its id. */
export async function createArchiveFolder(request: APIRequestContext, token: string, name: string): Promise<number> {
  const id = (await callOk(request, 'POST', FOLDERS_PATH, token, `creating archive folder ${name}`, {
    data: { name, parentId: null },
  })).model?.id;
  expect(id, `the id of archive folder ${name}`).toBeGreaterThan(0);
  return id;
}

/** Only an empty folder can be deleted. */
export async function deleteArchiveFolder(request: APIRequestContext, token: string, id: number): Promise<void> {
  await callOk(request, 'DELETE', `${FOLDERS_PATH}/${id}`, token, `deleting archive folder ${id}`);
}

export async function deleteArchiveFile(request: APIRequestContext, token: string, fileId: number): Promise<void> {
  await callOk(request, 'DELETE', `${FILES_PATH}/${fileId}`, token, `deleting archive file ${fileId}`);
}

// ---------------------------------------------------------------------------------------------------- files

/** Fails, naming `what`, when `pending` has not settled within `ms`. Not a sleep: it only bounds a wait. */
export async function within<T>(pending: Promise<T>, ms: number, what: string): Promise<T> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  const expired = new Promise<never>((_, reject) => {
    timer = setTimeout(() => reject(new Error(`Timed out after ${ms}ms waiting for ${what}`)), ms);
  });
  try {
    return await Promise.race([pending, expired]);
  } finally {
    clearTimeout(timer);
  }
}

/** Where a received file is kept for the artifact. */
function reportPath(fileName: string): string {
  return join(REPORT_PDF_DIR, fileName);
}

/** Writes bytes under {@link REPORT_PDF_DIR} (for the artifact). */
export function keepForArtifact(fileName: string, bytes: Buffer): void {
  mkdirSync(REPORT_PDF_DIR, { recursive: true });
  writeFileSync(reportPath(fileName), bytes);
}

/** A PDF starts with "%PDF-". */
export function expectPdf(bytes: Buffer, what: string): void {
  expect(bytes.length, `${what} has content`).toBeGreaterThan(0);
  expect(bytes.subarray(0, 5).toString('latin1'), `${what} starts with %PDF-`).toBe('%PDF-');
}

/** A zip starts with the local file header "PK\x03\x04". */
export function expectZip(bytes: Buffer, what: string): void {
  expect(bytes.subarray(0, 4).toString('latin1'), `${what} starts with PK\\x03\\x04`).toBe('PK\x03\x04');
}

interface ZipEntry {
  name: string;
  data: Buffer;
}

/**
 * The entries of a zip, read from its central directory (no zip library is a direct dependency of the host).
 * Handles what System.IO.Compression.ZipArchive writes: stored (0) or deflated (8) entries, no zip64, no encryption.
 */
export function zipEntries(zip: Buffer, what: string): ZipEntry[] {
  const EOCD = 0x06054b50;
  const CENTRAL = 0x02014b50;
  const LOCAL = 0x04034b50;
  // The end-of-central-directory record is the last 22 bytes plus a comment of at most 65535 bytes.
  let eocd = -1;
  for (let i = zip.length - 22; i >= Math.max(0, zip.length - 22 - 0xffff); i--) {
    if (zip.readUInt32LE(i) === EOCD) {
      eocd = i;
      break;
    }
  }
  expect(eocd, `${what} has an end-of-central-directory record`).toBeGreaterThanOrEqual(0);
  const count = zip.readUInt16LE(eocd + 10);
  let offset = zip.readUInt32LE(eocd + 16);
  const entries: ZipEntry[] = [];
  for (let n = 0; n < count; n++) {
    expect(zip.readUInt32LE(offset), `${what}: central directory entry ${n}`).toBe(CENTRAL);
    const method = zip.readUInt16LE(offset + 10);
    const compressedSize = zip.readUInt32LE(offset + 20);
    const nameLength = zip.readUInt16LE(offset + 28);
    const extraLength = zip.readUInt16LE(offset + 30);
    const commentLength = zip.readUInt16LE(offset + 32);
    const localOffset = zip.readUInt32LE(offset + 42);
    const name = zip.subarray(offset + 46, offset + 46 + nameLength).toString('utf8');
    expect(zip.readUInt32LE(localOffset), `${what}: the local header of ${name}`).toBe(LOCAL);
    const dataStart = localOffset + 30 + zip.readUInt16LE(localOffset + 26) + zip.readUInt16LE(localOffset + 28);
    const raw = zip.subarray(dataStart, dataStart + compressedSize);
    expect([0, 8], `${what}: ${name} is stored or deflated`).toContain(method);
    entries.push({ name, data: method === 8 ? inflateRawSync(raw) : Buffer.from(raw) });
    offset += 46 + nameLength + extraLength + commentLength;
  }
  return entries;
}

// ---------------------------------------------------------------------------------------------------- the page

/** Arms a call's wait now; awaiting the result gives the response and its OperationDataResult model. */
function armOk<T>(page: Page, what: string, predicate: (r: Response) => boolean,
  timeout: number): () => Promise<{ response: Response; model: T }> {
  const wait = waitForApiResponse(page, what, predicate, timeout);
  ignoreUnhandledRejections(wait);
  return async () => {
    const response = await wait;
    return { response, model: (await okBody(response, what)).model as T };
  };
}

function isForm(r: Response, setId: number | null): boolean {
  if (!isApi(r, 'GET', FORM_API)) {
    return false;
  }
  const asked = new URL(r.url()).searchParams.get('setId');
  return setId == null ? asked == null : asked === String(setId);
}

interface OpenedReportsPage {
  /** The set the page chose (the first: Microting's locked set) with its properties and folders. */
  form: ReportForm;
  saved: SavedReport[];
}

/**
 * Opens "Rapporter" by URL: the page reads the sets, then the first set's properties and folders, and the saved
 * reports. Returns them once the form shows the set and the list its title.
 */
export async function openReportsPage(page: Page): Promise<OpenedReportsPage> {
  await leaveCurrentDocument(page);
  const sets = armOk<ReportForm>(page, 'GET compliance-module/reports/form on Rapporter', r => isForm(r, null),
    API_TIMEOUT);
  const saved = armOk<SavedReport[]>(page, 'GET compliance-module/reports/saved on Rapporter',
    r => isApi(r, 'GET', SAVED_API), API_TIMEOUT);
  // The set's form is asked for once the sets have arrived; any set id is accepted here and checked below.
  const setForm = armOk<ReportForm>(page, 'GET compliance-module/reports/form?setId= for the first set',
    r => isApi(r, 'GET', FORM_API) && new URL(r.url()).searchParams.has('setId'), SLOW_API_TIMEOUT);
  await page.goto(`${BASE_URL}${REPORTS_URL}`, { timeout: API_TIMEOUT });
  const first = (await sets()).model;
  expect(first.sets.length, 'the module has at least its locked set').toBeGreaterThan(0);
  const { response, model: form } = await setForm();
  expect(new URL(response.url()).searchParams.get('setId'), 'the page reads the first set')
    .toBe(String(first.sets[0].id));
  const list = (await saved()).model ?? [];
  await expect(page.locator('#complianceReportsTitle')).toHaveText('Egenkontrol', { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceSavedReportsTitle')).toHaveText(savedTitle(list.length), { timeout: UI_TIMEOUT });
  // P5: Rapporter opens on the list; the first set's row opens its builder (its form is read already).
  await expect(page.locator('#complianceReportsList'), 'Rapporter opens on the list').toBeVisible({ timeout: UI_TIMEOUT });
  await page.locator(`#complianceReportsOpenSet-${first.sets[0].id}`).click({ timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceReportsForm'), 'the row opens the builder').toBeVisible({ timeout: UI_TIMEOUT });
  return { form: { ...form, sets: first.sets }, saved: list };
}

/** P5: from a builder, "Alle kontroller" back to the list, then the logbook's row: "Logbogsrapport" for it. */
export async function openLogbookReport(page: Page, logbookId: number): Promise<Locator> {
  await page.locator('#complianceReportsBack').click({ timeout: UI_TIMEOUT });
  await page.locator(`#complianceReportsOpenLogbook-${logbookId}`).click({ timeout: UI_TIMEOUT });
  const panel = page.locator('#complianceLogbookReport');
  await expect(panel, 'the logbook row opens Logbogsrapport').toBeVisible({ timeout: UI_TIMEOUT });
  return panel;
}

interface ReceivedReport {
  /** The name the browser saved the download under (the server's Content-Disposition name). */
  fileName: string;
  bytes: Buffer;
  /** The spec the page posted. */
  spec: any;
}

/**
 * Clicks "Gem som PDF" and waits for the render and the download it starts (file-saver's blob link). The bytes are
 * the download's own, saved under its suggested name in {@link REPORT_PDF_DIR}.
 */
export async function savePdf(page: Page, what: string): Promise<ReceivedReport> {
  const button = page.locator('#complianceReportsPdfBtn');
  await expect(button, '"Gem som PDF" is enabled').toBeEnabled({ timeout: UI_TIMEOUT });
  const render = waitForApiResponse(page, `POST compliance-module/reports/render for ${what}`,
    r => isApi(r, 'POST', RENDER_API), RENDER_TIMEOUT);
  const download = page.waitForEvent('download', { timeout: RENDER_TIMEOUT });
  ignoreUnhandledRejections(render, download);
  await button.click({ timeout: UI_TIMEOUT });
  const response = await render;
  // A refusal answers its status with the server's reason as plain text (ComplianceReportsController.Render).
  if (response.status() !== 200) {
    expect(response.status(), `the render of ${what}: HTTP ${response.status()} ${await response.text()}`).toBe(200);
  }
  const spec = response.request().postDataJSON();
  const file: Download = await download;
  const fileName = file.suggestedFilename();
  const path = reportPath(fileName);
  // A blob download is complete when the event fires; the bound only names a stuck one.
  await within(file.saveAs(path), UI_TIMEOUT, `saving the download of ${what}`);
  // The button is enabled again once the render has finished (finalize).
  await expect(button, '"Gem som PDF" is enabled again after the render').toBeEnabled({ timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceReportsError'), 'no error after the render').toHaveCount(0,
    { timeout: UI_TIMEOUT });
  return { fileName, bytes: readFileSync(path), spec };
}

/** The card of a saved report in "Gemt i Arkivet". */
export function savedCard(page: Page, id: number): Locator {
  return page.locator(`#complianceSavedReports [data-report-id="${id}"]`);
}

/** A file's row in a saved report's card. */
export function savedFileRow(card: Locator, fileId: number): Locator {
  return card.locator(`.complianceSavedReportFile[data-file-id="${fileId}"]`);
}

/**
 * Clicks the card's "Stop opdatering" / "Opdater hver måned" and waits for the PUT and the list the page reads after
 * it; returns the report as that list has it.
 */
export async function toggleAutoUpdate(page: Page, id: number, on: boolean): Promise<SavedReport> {
  const card = savedCard(page, id);
  const button = card.locator('.complianceSavedReportToggle');
  await expect(button, 'the toggle shows what it will do')
    .toHaveText(on ? REPORTS_TEXT.updateEveryMonth : REPORTS_TEXT.stopUpdating, { timeout: UI_TIMEOUT });
  const put = waitForApiResponse(page, `PUT reports/saved/${id}/auto-update (${on})`,
    r => isApi(r, 'PUT', `${SAVED_API}/${id}/auto-update`), API_TIMEOUT);
  const list = armOk<SavedReport[]>(page, `GET reports/saved after the toggle to ${on}`,
    r => isApi(r, 'GET', SAVED_API), API_TIMEOUT);
  ignoreUnhandledRejections(put);
  await button.click({ timeout: UI_TIMEOUT });
  const answered = await put;
  await okBody(answered, `auto-update ${on} of report ${id}`);
  expect(answered.request().postDataJSON(), 'the toggle sends the new state').toEqual({ on });
  const reports = (await list()).model ?? [];
  const report = reports.find(r => r.id === id);
  expect(report, `report ${id} is still listed after the toggle`).toBeTruthy();
  return report!;
}
