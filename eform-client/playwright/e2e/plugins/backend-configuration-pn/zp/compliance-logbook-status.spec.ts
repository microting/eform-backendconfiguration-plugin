import { APIRequestContext, test, expect, Page } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { MODULE_API, PLUGIN, STATUS_API, TEMPLATES_API, isApi, okBody, readTemplate, setComplianceModule, waitForSidebar }
  from '../zn/compliance-module.helpers';
import { CONTROL_STATUS_API, openStatusPage } from '../zn/compliance-status.helpers';
import { RENDER_API, RENDER_TIMEOUT, openReportsPage } from '../zo/compliance-reports.helpers';
import { captureNewPage, sdkLanguageIds } from './compliance-ejendomme.helpers';

/**
 * Roadmap L5 (phase 10e, shard zp): logbook registrations in Status and Rapporter. With the logbook switch on, Status
 * shows the pack "Logbog · navn · udfyldes ved behov" below the sets, with its registrations of the period; a pack opens
 * into one row per registration. Rapporter gets "Logbogsrapport", whose "Gem som PDF" renders the logbook's report.
 * Screenshots (captureNewPage): logbog-status-foer (the switch off: today's page), logbog-status-pakke,
 * logbog-status-raekker and logbog-rapport.
 *
 * The registrations are seeded by SQL (no device sends one in CI): a done SDK case with its answer, by a device user
 * of its own, and the submitted LogbookEntries row, as the app's submit leaves them. The switch row is seeded before and removed after, so the later specs of the
 * shard see today's pages. Each property has its own random CHR/CVR pair (R7 refuses a repeated pair).
 */

// Sign-in (up to a minute and a half on a cold app), Status twice, Rapporter and one render (3 × 60 s): 6 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 360000;
// Token, the switch, a template with a field, two SDK-backed properties and a placement (60 s each): 5 minutes.
const SETUP_TIMEOUT = 300000;

const BC_DB = customerDatabase('eform-backend-configuration-plugin');
const SDK_DB = customerDatabase('SDK');
const SETTING = 'BackendConfigurationSettings:ComplianceLogbooksEnabled';
const LOGBOOKS_API = `${MODULE_API}/logbooks`;
const STATUS_LOGBOOKS_API = `${CONTROL_STATUS_API}/logbooks`;
/** ControlTemplateType.Logbook (compliance-templates.models.ts). */
const LOGBOOK = 2;

const rand = generateRandmString(6);
const logbookName = `L5 Skadedyr ${rand}`;
const placedName = `L5 Nordgården ${rand}`;
const otherName = `L5 Sydgården ${rand}`;
const entryKey = `l5-${rand}`;
/** The device user who made the registrations; "Oprettet af" shows JH. */
const workerName = `Jens L5${rand} Hansen`;

let logbookId = 0;
let placedId = 0;
let otherId = 0;
let siteId = 0;
const caseIds: number[] = [];

async function setLogbooks(on: boolean): Promise<void> {
  await runMariadbSql(
    `DELETE FROM PluginConfigurationValues WHERE Name='${SETTING}';` + (on
      ? ` INSERT INTO PluginConfigurationValues (Name, Value, CreatedAt, UpdatedAt, Version, WorkflowState, CreatedByUserId, UpdatedByUserId)
         VALUES ('${SETTING}', 'true', UTC_TIMESTAMP(), UTC_TIMESTAMP(), 1, 'created', 1, 1);`
      : ''),
    `set ${SETTING} ${on ? 'on' : 'off'}`,
    BC_DB,
  );
}

function digits(n: number): string {
  return Array.from({ length: n }, () => Math.floor(Math.random() * 10)).join('');
}

/** A property through the old create endpoint with its own CHR/CVR pair; returns its id. */
async function createProperty(request: APIRequestContext, token: string, name: string): Promise<number> {
  await callOk(request, 'POST', `/api/${PLUGIN}/properties`, token, `creating property ${name}`, {
    data: {
      address: `Logbogvej ${rand}`, chr: digits(5), cvr: digits(8), isFarm: true,
      languagesIds: await sdkLanguageIds(request, token), mainMailAddress: 'logbog-l5@example.com', name,
      tailBiteEnabled: false, workorderEnable: false,
    },
    timeout: SLOW_API_TIMEOUT,
  });
  return propertyIdByName(request, token, name);
}

/** The one number of a query's tab-separated output (runMariadbSql runs with -N -B). */
function onlyNumber(output: string, what: string): number {
  const value = Number(output.trim().split('\n').pop());
  expect(Number.isInteger(value) && value > 0, `${what}: got "${output.trim()}"`).toBe(true);
  return value;
}

/**
 * Two submitted registrations of the Logbog on the placed property, a minute apart, in this year's period, as the app
 * leaves them: each a done SDK case (Status 100) of the Logbog's form, by a device user of its own, with an answer to
 * "Fælder" (9 on the newest, 3 on the other); and its LogbookEntries row.
 */
async function seedEntries(): Promise<void> {
  const checkListId = onlyNumber(await runMariadbSql(
    `SELECT CheckListId FROM ControlTemplates WHERE Id = ${logbookId};`, 'reading the Logbog\'s form', BC_DB),
  'the Logbog\'s form');
  const fieldId = onlyNumber(await runMariadbSql(
    `SELECT MIN(f.Id) FROM Fields f JOIN CheckLists c ON c.Id = f.CheckListId
     WHERE (c.Id = ${checkListId} OR c.ParentId = ${checkListId}) AND f.WorkflowState = 'created';`,
    'reading the Logbog\'s field', SDK_DB), 'the Logbog\'s field');
  siteId = onlyNumber(await runMariadbSql(
    `INSERT INTO Sites (CreatedAt, UpdatedAt, Name, Version, WorkflowState, LanguageId)
       VALUES (UTC_TIMESTAMP(), UTC_TIMESTAMP(), '${workerName}', 1, 'created', 1);
     SELECT LAST_INSERT_ID();`, 'seeding the device user', SDK_DB), 'the device user');
  for (const [n, value] of [[1, '9'], [2, '3']] as const) {
    const caseId = onlyNumber(await runMariadbSql(
      `INSERT INTO Cases (WorkflowState, Version, Status, CreatedAt, UpdatedAt, DoneAt, SiteId, CheckListId, Type,
         CaseUid, IsArchived, DoneAtUserModifiable)
       VALUES ('created', 1, 100, UTC_TIMESTAMP(), UTC_TIMESTAMP(), UTC_TIMESTAMP() - INTERVAL ${n} MINUTE, ${siteId},
         ${checkListId}, '', '${entryKey}-${n}', 0, UTC_TIMESTAMP() - INTERVAL ${n} MINUTE);
       SELECT LAST_INSERT_ID();`, `seeding the case of registration ${n}`, SDK_DB), `the case of registration ${n}`);
    caseIds.push(caseId);
    await runMariadbSql(
      `INSERT INTO FieldValues (WorkflowState, Version, CreatedAt, UpdatedAt, DoneAt, CaseId, FieldId, CheckListId, Value)
       SELECT 'created', 1, UTC_TIMESTAMP(), UTC_TIMESTAMP(), UTC_TIMESTAMP(), ${caseId}, f.Id, f.CheckListId, '${value}'
       FROM Fields f WHERE f.Id = ${fieldId};`, `seeding the answer of registration ${n}`, SDK_DB);
    await runMariadbSql(
      `INSERT INTO LogbookEntries (ClientKey, ControlTemplateId, LogbookPlacementId, PropertyId, SdkSiteId,
         MicrotingSdkCaseId, CheckListId, State, ClientCreatedAt, SubmittedAt, CreatedAt, UpdatedAt, Version,
         WorkflowState, CreatedByUserId, UpdatedByUserId)
       SELECT '${entryKey}-${n}', t.Id, p.Id, p.PropertyId, ${siteId}, ${caseId}, t.CheckListId, 2,
         UTC_TIMESTAMP() - INTERVAL ${n} MINUTE, UTC_TIMESTAMP() - INTERVAL ${n} MINUTE,
         UTC_TIMESTAMP(), UTC_TIMESTAMP(), 1, 'created', 1, 1
       FROM ControlTemplates t JOIN LogbookPlacements p ON p.ControlTemplateId = t.Id AND p.WorkflowState = 'created'
       WHERE t.Id = ${logbookId} AND p.PropertyId = ${placedId};`, `seeding registration ${n}`, BC_DB);
  }
}

/** Removes what seedEntries made, the plugin rows first. */
async function removeEntries(): Promise<void> {
  await runMariadbSql(`DELETE FROM LogbookEntries WHERE ClientKey LIKE '${entryKey}-%';`,
    'removing the seeded registrations', BC_DB);
  if (caseIds.length > 0) {
    await runMariadbSql(`DELETE FROM FieldValues WHERE CaseId IN (${caseIds.join(',')});
       DELETE FROM Cases WHERE Id IN (${caseIds.join(',')});`, 'removing the seeded cases', SDK_DB);
  }
  if (siteId > 0) {
    await runMariadbSql(`DELETE FROM Sites WHERE Id = ${siteId};`, 'removing the seeded device user', SDK_DB);
  }
}

/** Status with the switch on: the sets, then the logbook packs of the period; returns the packs it read. */
async function openStatusWithLogbooks(page: Page): Promise<any[]> {
  const packs = waitForApiResponse(page, 'GET compliance-module/control-status/logbooks on Status',
    r => isApi(r, 'GET', STATUS_LOGBOOKS_API), API_TIMEOUT);
  ignoreUnhandledRejections(packs);
  await openStatusPage(page);
  const list = (await okBody(await packs, 'the logbook packs')).model ?? [];
  await expect(page.locator('#complianceLogbookStatusTable')).toBeVisible({ timeout: UI_TIMEOUT });
  return list;
}

test.describe.serial('Logbog: Status and Rapporter (L5)', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    await setLogbooks(true);
    const status = await callOk(request, 'GET', STATUS_API, token, 'reading the status with logbooks on');
    expect(status.model?.logbooksEnabled, 'the logbook switch reads back on').toBe(true);

    logbookId = (await callOk(request, 'POST', TEMPLATES_API, token, `creating ${logbookName}`, {
      data: { name: logbookName, type: LOGBOOK, folderId: null },
      timeout: SLOW_API_TIMEOUT,
    })).model;
    const template = await readTemplate(request, token, logbookId);
    template.fields = [{
      fieldId: null, fieldKey: null, fieldType: 'Number', required: false, displayIndex: 0,
      texts: [{ languageId: 1, label: 'Fælder', description: '' }], options: [], unitName: null, minValue: null,
      maxValue: null, decimalCount: null, frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
    }];
    await callOk(request, 'PUT', `${TEMPLATES_API}/${logbookId}`, token, `adding a field to ${logbookName}`, {
      data: template,
      timeout: SLOW_API_TIMEOUT,
    });
    placedId = await createProperty(request, token, placedName);
    otherId = await createProperty(request, token, otherName);
    await callOk(request, 'PUT', `${LOGBOOKS_API}/${logbookId}/placements`, token, `placing ${logbookName}`, {
      data: { propertyIds: [placedId] },
      timeout: SLOW_API_TIMEOUT,
    });
    await seedEntries();
  });

  test.afterAll(async ({ request }) => {
    // Two SDK-backed property deletes (60 s each) and four short calls: 5 minutes.
    test.setTimeout(SETUP_TIMEOUT);
    try {
      const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
      try {
        await removeEntries();
        if (logbookId > 0) {
          // Placed, the Logbog cannot be deleted (409 TemplateInUse): unplace it first, while the switch is still on.
          await callOk(request, 'PUT', `${LOGBOOKS_API}/${logbookId}/placements`, token, 'removing every placement',
            { data: { propertyIds: [] } });
          await callOk(request, 'DELETE', `${TEMPLATES_API}/${logbookId}`, token, `deleting ${logbookName}`);
        }
      } finally {
        for (const [id, name] of [[placedId, placedName], [otherId, otherName]] as const) {
          if (id > 0) {
            await callOk(request, 'DELETE', `/api/${PLUGIN}/properties?propertyId=${id}`, token, `deleting ${name}`,
              { timeout: SLOW_API_TIMEOUT });
          }
        }
      }
    } finally {
      await setLogbooks(false);
    }
  });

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
    const mine = packs.find((x: any) => x.templateId === logbookId);
    expect(mine, 'the packs list the new Logbog').toBeTruthy();
    expect([mine.propertyCount, mine.entryCount, mine.deviationCount, mine.openFollowUps],
      'one property, two registrations, no deviation').toEqual([1, 2, 0, 0]);

    const toggle = page.locator(`#complianceLogbookStatusToggle-${logbookId}`);
    await expect(toggle).toHaveText(`Logbog · ${logbookName} · udfyldes ved behov`, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#complianceLogbookStatusEntries-${logbookId}`)).toHaveText('2', { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-status-pakke');

    const entries = waitForApiResponse(page, `GET control-status/logbooks/${logbookId}/entries`,
      r => isApi(r, 'GET', `${STATUS_LOGBOOKS_API}/${logbookId}/entries`), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(entries);
    await toggle.click({ timeout: UI_TIMEOUT });
    const rows = (await okBody(await entries, 'the registrations')).model ?? [];
    expect(rows.map((x: any) => [x.propertyId, x.workerInitials, x.answers.map((a: any) => a.value)]),
      'both registrations, newest first, with their initials and answers')
      .toEqual([[placedId, 'JH', ['9']], [placedId, 'JH', ['3']]]);
    await expect(toggle).toHaveAttribute('aria-expanded', 'true', { timeout: UI_TIMEOUT });
    const table = page.locator(`#complianceLogbookStatusRows-${logbookId}`);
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

  test('Rapporter: Logbogsrapport renders the logbook\'s report as a PDF', async ({ page }) => {
    const { form } = await openReportsPage(page);
    const mine = (form as any).logbooks?.find((x: any) => x.id === logbookId);
    expect(mine?.properties.map((p: any) => p.id), 'the report offers the placed property only').toEqual([placedId]);

    const panel = page.locator('#complianceLogbookReport');
    await expect(panel.locator('#complianceLogbookReportTitle')).toHaveText('Logbogsrapport', { timeout: UI_TIMEOUT });
    await panel.locator('#complianceLogbookReportLogbook').selectOption({ label: logbookName }, { timeout: UI_TIMEOUT });
    await captureNewPage(page, 'logbog-rapport');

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
    expect(response.request().postDataJSON()?.logbookTemplateId, 'the page asks for the Logbog').toBe(logbookId);
    expect(response.headers()['content-type'], 'one property gives one PDF').toContain('application/pdf');
    expect((await download).suggestedFilename(), 'the file is named after the Logbog')
      .toMatch(new RegExp(`^Logbog ${logbookName} – `));
    await expect(button, '"Gem som PDF" is enabled again after the render').toBeEnabled({ timeout: UI_TIMEOUT });
    await expect(panel.locator('#complianceLogbookReportError'), 'no error after the render').toHaveCount(0,
      { timeout: UI_TIMEOUT });
  });
});
