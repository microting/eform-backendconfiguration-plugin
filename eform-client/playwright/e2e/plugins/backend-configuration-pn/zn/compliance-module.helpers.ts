/**
 * Shared by the shard-zn specs of the new Compliance module ("Compliance (ny)"): the switch, the sidebar, the
 * "Skabeloner" page and its editor, and "Mine eForms". Every wait is bounded (wait-helpers.ts) and every call the
 * page makes is awaited through waitForApiResponse, so a call that never arrives is named (plugin CLAUDE.md,
 * "Playwright tests fail fast").
 *
 * The expected values are written out, not imported from the app: the specs run from the host checkout, and a value
 * read from the product would follow its changes. Labels are Danish, the test user's language.
 */
import { APIRequestContext, expect, Page, Response } from '@playwright/test';
import { BASE_URL, call, callOk } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import {
  API_TIMEOUT,
  SLOW_API_TIMEOUT,
  UI_TIMEOUT,
  ignoreUnhandledRejections,
  leaveCurrentDocument,
  waitForApiResponse,
} from '../wait-helpers';

export const PLUGIN = 'backend-configuration-pn';
export const MODULE_API = `/api/${PLUGIN}/compliance-module`;
export const STATUS_API = `${MODULE_API}/status`;
export const TEMPLATES_API = `${MODULE_API}/templates`;
export const FOLDERS_API = `${MODULE_API}/folders`;
/** The host's "Mine eForms" list, also the task wizard's eForm picker (EFormService.getAll). */
export const MY_EFORMS_API = '/api/templates/index';
export const VISUAL_EDITOR_API = '/api/template-visual-editor/';

export const TEMPLATES_URL = `/plugins/${PLUGIN}/compliance-module/templates`;

/**
 * The module's menu entry for "Skabeloner": "Tjeklister" (EformBackendConfigurationPlugin.ComplianceModuleMenuEntries,
 * M1 replaced the single "Compliance (ny)" link with the module's own entries).
 */
export const MODULE_MENU_ID = `${PLUGIN}-compliance-tjeklister`;
export const MODULE_MENU_LABEL = 'Tjeklister';
/** The existing "Compliance" entry, which the module must leave alone. */
export const REPORT_MENU_ID = `${PLUGIN}-compliance-report`;
export const REPORT_MENU_LABEL = 'Compliance';
export const REPORT_MENU_HREF = `/plugins/${PLUGIN}/compliance-report`;
/** The entry before "Compliance" today (zm/compliance-existing-pages.spec.ts PLUGIN_MENU). */
export const ENTRY_BEFORE_REPORT_ID = `${PLUGIN}-adhoc`;

/** applicationLanguages / the SDK's Languages: Dansk 1, English 2 (code en-US). */
export const DANISH_LANGUAGE_ID = 1;
export const ENGLISH_LANGUAGE_ID = 2;
/**
 * The CI host runs the translation service with the sentinel key FAKE_TRANSLATE_E2E (dotnet-core-*.yml,
 * ALLOW_FAKE_TRANSLATE), which answers "[<target code>] <source text>", e.g. "[de-DE] Tank 4"
 * (m/calendar-translation.spec.ts). English is en-US.
 */
export function ciEnglish(danish: string): string {
  return `[en-US] ${danish}`;
}

/** ControlTemplateType / FieldFrequencyUnit / FieldRuleCondition / FieldRuleAction (compliance-templates.models.ts). */
export const SCHEDULED_CONTROL = 1;
export const FREQUENCY_MONTH = 2;
export const CONDITION_ABOVE_MAX = 4;
export const ACTION_CREATE_FOLLOW_UP = 3;

/** Microting's locked template (Resources/ComplianceTemplates/vandsystem.json). */
export const VANDSYSTEM = {
  name: 'Vandsystem',
  folderPath: ['Miljøtilsyn', 'Kontrolplan', 'Foder og vand'],
  fieldLabels: ['Drikkenipler virker', 'Vandmåler aflæst', 'Ingen utætheder'],
};

/** The Danish UI texts the specs read (i18n/da.ts). */
export const TEXT = {
  templatesTitle: 'Tjeklister',
  lockedNotice: 'Microting-skabelon, kan ikke redigeres',
  number: 'Tal',
  checkpoint: 'Tjekpunkt',
  everyMonth: 'Hver måned',
  aboveMax: 'Over maks',
  createFollowUp: 'Opret opfølgning',
  english: 'English',
};

// ---------------------------------------------------------------------------------------------------- API

/** The switch, as the first user (PUT status is [FirstUserOnly]). Switching on publishes "Vandsystem": SDK-backed. */
export async function setComplianceModule(request: APIRequestContext, token: string, enabled: boolean): Promise<void> {
  await callOk(request, 'PUT', STATUS_API, token, `turning the compliance module ${enabled ? 'on' : 'off'}`, {
    data: { enabled },
    timeout: SLOW_API_TIMEOUT,
  });
  const status = await callOk(request, 'GET', STATUS_API, token, 'reading the compliance module status');
  expect(status.model?.enabled, 'the switch reads back as it was set').toBe(enabled);
}

export interface TemplateListItem {
  id: number;
  type: number;
  name: string;
  folderId: number | null;
  folderName: string | null;
  fieldCount: number;
  isLocked: boolean;
}

/** The templates whose Danish name is exactly `name`, through the list's server-side search. */
export async function templatesNamed(request: APIRequestContext, token: string, name: string): Promise<TemplateListItem[]> {
  const body = await callOk(request, 'GET', `${TEMPLATES_API}?search=${encodeURIComponent(name)}`, token,
    `listing templates named ${name}`);
  return (body.model ?? []).filter((t: TemplateListItem) => t.name === name);
}

export async function readTemplate(request: APIRequestContext, token: string, id: number): Promise<any> {
  return (await callOk(request, 'GET', `${TEMPLATES_API}/${id}`, token, `reading template ${id}`)).model;
}

/** The label of a template field in a language, or undefined. */
export function fieldLabel(field: any, languageId: number): string | undefined {
  return (field.texts ?? []).find((t: any) => t.languageId === languageId)?.label ?? undefined;
}

/** "Mine eForms" as the host lists it, with the page's own request (TemplateRequestModel's defaults). */
export async function myEformsLabelsViaApi(request: APIRequestContext, token: string): Promise<string[]> {
  const body = await callOk(request, 'POST', MY_EFORMS_API, token, 'listing Mine eForms', {
    data: { sort: 'Id', nameFilter: '', tagIds: [], pageIndex: 0, pageSize: 10000, isSortDsc: true, offset: 0 },
    timeout: SLOW_API_TIMEOUT,
  });
  return (body.model?.templates ?? []).map((t: any) => t.label as string);
}

/**
 * The SDK form of a template. The API never exposes it (the module's models carry the ControlTemplate id only), so
 * it is read from the plugin database; `templateId` is validated as an integer before it goes into the SQL.
 */
export async function checkListIdOf(templateId: number): Promise<number> {
  expect(Number.isInteger(templateId) && templateId > 0, `template id ${templateId} is a positive integer`).toBe(true);
  const out = await runMariadbSql(`SELECT CheckListId FROM ControlTemplates WHERE Id = ${templateId};`,
    `read the SDK form of template ${templateId}`, customerDatabase('eform-backend-configuration-plugin'));
  const checkListId = Number(out.trim());
  expect(checkListId, `the SDK form of template ${templateId}`).toBeGreaterThan(0);
  return checkListId;
}

/** Fails with the status when a call answers anything but 404 (ComplianceModuleFilter while the module is off). */
export async function expectNotFound(request: APIRequestContext, token: string, url: string, what: string): Promise<void> {
  await call(request, 'GET', url, token, what, { status: 404 });
}

// ---------------------------------------------------------------------------------------------------- UI

export interface SidebarEntry {
  id: string;
  label: string;
  href: string | null;
}

/** Every link and group in the sidebar, in DOM order, without its icon and badge (as zm reads it). */
export async function sidebarEntries(page: Page): Promise<SidebarEntry[]> {
  return page.locator('app-navigation mat-tree a').evaluateAll(anchors =>
    anchors.map(anchor => {
      const copy = anchor.cloneNode(true) as HTMLElement;
      copy.querySelectorAll('mat-icon, .mat-badge-content').forEach(el => el.remove());
      return {
        id: anchor.id,
        label: (copy.textContent ?? '').replace(/\s+/g, ' ').trim(),
        href: anchor.getAttribute('href'),
      };
    })
  );
}

/** The sidebar has rendered the plugin's entries: the existing "Compliance" link is there for every user. */
export async function waitForSidebar(page: Page): Promise<void> {
  await expect(page.locator(`app-navigation #${REPORT_MENU_ID}`), 'the sidebar shows the plugin menu')
    .toBeVisible({ timeout: API_TIMEOUT });
}

export function isApi(response: Response, method: string, pathname: string): boolean {
  return response.request().method() === method && new URL(response.url()).pathname === pathname;
}

/** A response's OperationResult body, failing with the status when it is not a successful one. */
export async function okBody(response: Response, what: string): Promise<any> {
  const text = await response.text();
  expect(response.ok(), `${what}: HTTP ${response.status()} ${text}`).toBe(true);
  const body = text ? JSON.parse(text) : null;
  expect(body?.success, `${what}: ${body?.message ?? ''}`).toBe(true);
  return body;
}

/** Opens "Skabeloner" by URL and waits for its tree and its list. */
export async function openTemplatesPage(page: Page): Promise<void> {
  await leaveCurrentDocument(page);
  const folders = waitForApiResponse(page, 'GET compliance-module/folders on Skabeloner',
    r => isApi(r, 'GET', FOLDERS_API), API_TIMEOUT);
  const templates = waitForApiResponse(page, 'GET compliance-module/templates on Skabeloner',
    r => isApi(r, 'GET', TEMPLATES_API), API_TIMEOUT);
  ignoreUnhandledRejections(folders, templates);
  await page.goto(`${BASE_URL}${TEMPLATES_URL}`, { timeout: API_TIMEOUT });
  await okBody(await folders, 'the folder tree');
  await okBody(await templates, 'the template list');
  await expect(page.locator('#complianceTemplatesTitle')).toHaveText(TEXT.templatesTitle, { timeout: UI_TIMEOUT });
}

/** Opens a template in the module's editor by URL; returns the template as the editor read it. */
export async function openTemplateEditor(page: Page, id: number): Promise<any> {
  await leaveCurrentDocument(page);
  const template = waitForApiResponse(page, `GET compliance-module/templates/${id} in the editor`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}`), API_TIMEOUT);
  // The preview is drawn by the SDK's ReadeForm.
  const preview = waitForApiResponse(page, `GET compliance-module/templates/${id}/preview in the editor`,
    r => isApi(r, 'GET', `${TEMPLATES_API}/${id}/preview`), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(template, preview);
  await page.goto(`${BASE_URL}${TEMPLATES_URL}/${id}`, { timeout: API_TIMEOUT });
  const model = (await okBody(await template, `template ${id}`)).model;
  await okBody(await preview, `the preview of template ${id}`);
  await expect(page.locator('#complianceEditorTitle')).toBeVisible({ timeout: UI_TIMEOUT });
  return model;
}

/** The row of the template list for template `id`. */
export function templateRow(page: Page, id: number) {
  return page.locator(`#complianceTemplatesTable tbody tr[data-template-id="${id}"]`);
}

/** The text of the selected option of a <select>. */
export function selectedOption(page: Page, selector: string) {
  return page.locator(`${selector} option:checked`);
}

/**
 * Opens "Mine eForms" (the start page) and returns the labels of the page's own list call, after checking that the
 * table shows exactly those rows, in that order.
 */
export async function openMyEforms(page: Page): Promise<string[]> {
  await leaveCurrentDocument(page);
  const list = waitForApiResponse(page, 'POST /api/templates/index on Mine eForms',
    r => isApi(r, 'POST', MY_EFORMS_API), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(list);
  await page.goto(BASE_URL, { timeout: API_TIMEOUT });
  const labels: string[] = ((await okBody(await list, 'Mine eForms')).model?.templates ?? []).map((t: any) => t.label);
  await expect(page.locator('#mainPageEFormsTableBody .eform-label'), 'Mine eForms shows the rows of its list call')
    .toHaveText(labels, { timeout: UI_TIMEOUT });
  return labels;
}
