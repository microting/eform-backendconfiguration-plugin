import { APIRequestContext, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk } from '../archive-api-helpers';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { SLOW_API_TIMEOUT } from '../wait-helpers';
import { propertyIdByName } from '../zn/compliance-control-sets.helpers';
import { MODULE_API, PLUGIN, STATUS_API, TEMPLATES_API, readTemplate, setComplianceModule }
  from '../zn/compliance-module.helpers';
import { sdkLanguageIds } from './compliance-ejendomme.helpers';

/**
 * Roadmap L5: the data of the logbook Status and report specs (zp/compliance-logbook-status.spec.ts,
 * zo/compliance-logbook-report.spec.ts). seedLogbookFixture turns the logbook switch on and makes a Logbog with one
 * field ("Fælder"), two properties with their own random CHR/CVR pair (R7 refuses a repeated pair), the Logbog placed
 * on the first, and two registrations there. A registration is seeded by SQL (no device sends one in CI) as the
 * app's submit leaves it: a done SDK case with its answer, by a device user of its own, and the submitted
 * LogbookEntries row. removeLogbookFixture removes all of it and turns the switch off, so later specs of the shard
 * see today's pages.
 */

// Setup: token, the switches, a template with a field, two SDK-backed properties and a placement (60 s each).
// Teardown: two SDK-backed property deletes (60 s each) and a few short calls. 5 minutes each.
const LOGBOOK_SETUP_TIMEOUT = 300000;

const BC_DB = customerDatabase('eform-backend-configuration-plugin');
const SDK_DB = customerDatabase('SDK');
const SETTING = 'BackendConfigurationSettings:ComplianceLogbooksEnabled';
const LOGBOOKS_API = `${MODULE_API}/logbooks`;
/** ControlTemplateType.Logbook (compliance-templates.models.ts). */
const LOGBOOK = 2;

const rand = generateRandmString(6);

/** What the fixture made; the ids are 0 until made. */
export const fixture = {
  logbookName: `L5 Skadedyr ${rand}`,
  placedName: `L5 Nordgården ${rand}`,
  otherName: `L5 Sydgården ${rand}`,
  /** The device user who made the registrations; "Oprettet af" shows JH. */
  workerName: `Jens L5${rand} Hansen`,
  entryKey: `l5-${rand}`,
  logbookId: 0,
  placedId: 0,
  /** The placed property's CHR, as the report form shows it. */
  placedChr: '',
  otherId: 0,
  /** Whether the Compliance module was on before the fixture turned it on (it is put back as it was). */
  moduleWasOn: false,
  siteId: 0,
  caseIds: [] as number[],
};

export async function setLogbooks(on: boolean): Promise<void> {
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
async function createProperty(request: APIRequestContext, token: string, name: string, chr = digits(5)): Promise<number> {
  await callOk(request, 'POST', `/api/${PLUGIN}/properties`, token, `creating property ${name}`, {
    data: {
      address: `Logbogvej ${rand}`, chr, cvr: digits(8), isFarm: true,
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
    `SELECT CheckListId FROM ControlTemplates WHERE Id = ${fixture.logbookId};`, 'reading the Logbog\'s form', BC_DB),
  'the Logbog\'s form');
  const fieldId = onlyNumber(await runMariadbSql(
    `SELECT MIN(f.Id) FROM Fields f JOIN CheckLists c ON c.Id = f.CheckListId
     WHERE (c.Id = ${checkListId} OR c.ParentId = ${checkListId}) AND f.WorkflowState = 'created';`,
    'reading the Logbog\'s field', SDK_DB), 'the Logbog\'s field');
  fixture.siteId = onlyNumber(await runMariadbSql(
    `INSERT INTO Sites (CreatedAt, UpdatedAt, Name, Version, WorkflowState, LanguageId)
       VALUES (UTC_TIMESTAMP(), UTC_TIMESTAMP(), '${fixture.workerName}', 1, 'created', 1);
     SELECT LAST_INSERT_ID();`, 'seeding the device user', SDK_DB), 'the device user');
  for (const [n, value] of [[1, '9'], [2, '3']] as const) {
    const caseId = onlyNumber(await runMariadbSql(
      `INSERT INTO Cases (WorkflowState, Version, Status, CreatedAt, UpdatedAt, DoneAt, SiteId, CheckListId, Type,
         CaseUid, IsArchived, DoneAtUserModifiable)
       VALUES ('created', 1, 100, UTC_TIMESTAMP(), UTC_TIMESTAMP(), UTC_TIMESTAMP() - INTERVAL ${n} MINUTE, ${fixture.siteId},
         ${checkListId}, '', '${fixture.entryKey}-${n}', 0, UTC_TIMESTAMP() - INTERVAL ${n} MINUTE);
       SELECT LAST_INSERT_ID();`, `seeding the case of registration ${n}`, SDK_DB), `the case of registration ${n}`);
    fixture.caseIds.push(caseId);
    await runMariadbSql(
      `INSERT INTO FieldValues (WorkflowState, Version, CreatedAt, UpdatedAt, DoneAt, CaseId, FieldId, CheckListId, Value)
       SELECT 'created', 1, UTC_TIMESTAMP(), UTC_TIMESTAMP(), UTC_TIMESTAMP(), ${caseId}, f.Id, f.CheckListId, '${value}'
       FROM Fields f WHERE f.Id = ${fieldId};`, `seeding the answer of registration ${n}`, SDK_DB);
    await runMariadbSql(
      `INSERT INTO LogbookEntries (ClientKey, ControlTemplateId, LogbookPlacementId, PropertyId, SdkSiteId,
         MicrotingSdkCaseId, CheckListId, State, ClientCreatedAt, SubmittedAt, CreatedAt, UpdatedAt, Version,
         WorkflowState, CreatedByUserId, UpdatedByUserId)
       SELECT '${fixture.entryKey}-${n}', t.Id, p.Id, p.PropertyId, ${fixture.siteId}, ${caseId}, t.CheckListId, 2,
         UTC_TIMESTAMP() - INTERVAL ${n} MINUTE, UTC_TIMESTAMP() - INTERVAL ${n} MINUTE,
         UTC_TIMESTAMP(), UTC_TIMESTAMP(), 1, 'created', 1, 1
       FROM ControlTemplates t JOIN LogbookPlacements p ON p.ControlTemplateId = t.Id AND p.WorkflowState = 'created'
       WHERE t.Id = ${fixture.logbookId} AND p.PropertyId = ${fixture.placedId};`, `seeding registration ${n}`, BC_DB);
  }
}

/** Removes what seedEntries made, the plugin rows first. */
async function removeEntries(): Promise<void> {
  await runMariadbSql(`DELETE FROM LogbookEntries WHERE ClientKey LIKE '${fixture.entryKey}-%';`,
    'removing the seeded registrations', BC_DB);
  if (fixture.caseIds.length > 0) {
    await runMariadbSql(`DELETE FROM FieldValues WHERE CaseId IN (${fixture.caseIds.join(',')});
       DELETE FROM Cases WHERE Id IN (${fixture.caseIds.join(',')});`, 'removing the seeded cases', SDK_DB);
  }
  if (fixture.siteId > 0) {
    await runMariadbSql(`DELETE FROM Sites WHERE Id = ${fixture.siteId};`, 'removing the seeded device user', SDK_DB);
  }
}

/** Makes the fixture (see the file comment). */
async function seedLogbookFixture(request: APIRequestContext): Promise<void> {
  const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
  fixture.moduleWasOn = (await callOk(request, 'GET', STATUS_API, token, 'reading the module switch')).model?.enabled === true;
  await setComplianceModule(request, token, true);
  await setLogbooks(true);
  const status = await callOk(request, 'GET', STATUS_API, token, 'reading the status with logbooks on');
  expect(status.model?.logbooksEnabled, 'the logbook switch reads back on').toBe(true);

  fixture.logbookId = (await callOk(request, 'POST', TEMPLATES_API, token, `creating ${fixture.logbookName}`, {
    data: { name: fixture.logbookName, type: LOGBOOK, folderId: null },
    timeout: SLOW_API_TIMEOUT,
  })).model;
  const template = await readTemplate(request, token, fixture.logbookId);
  template.fields = [{
    fieldId: null, fieldKey: null, fieldType: 'Number', required: false, displayIndex: 0,
    texts: [{ languageId: 1, label: 'Fælder', description: '' }], options: [], unitName: null, minValue: null,
    maxValue: null, decimalCount: null, frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
  }];
  await callOk(request, 'PUT', `${TEMPLATES_API}/${fixture.logbookId}`, token, `adding a field to ${fixture.logbookName}`, {
    data: template,
    timeout: SLOW_API_TIMEOUT,
  });
  fixture.placedChr = digits(5);
  fixture.placedId = await createProperty(request, token, fixture.placedName, fixture.placedChr);
  fixture.otherId = await createProperty(request, token, fixture.otherName);
  await callOk(request, 'PUT', `${LOGBOOKS_API}/${fixture.logbookId}/placements`, token, `placing ${fixture.logbookName}`, {
    data: { propertyIds: [fixture.placedId] },
    timeout: SLOW_API_TIMEOUT,
  });
  await seedEntries();
}

/** Removes the fixture, even a half-made one, turns the logbook switch off and puts the module switch back. */
async function removeLogbookFixture(request: APIRequestContext): Promise<void> {
  const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
  try {
    try {
      await removeEntries();
      if (fixture.logbookId > 0) {
        // Placed, the Logbog cannot be deleted (409 TemplateInUse): unplace it first, while the switch is still on.
        await callOk(request, 'PUT', `${LOGBOOKS_API}/${fixture.logbookId}/placements`, token, 'removing every placement',
          { data: { propertyIds: [] } });
        await callOk(request, 'DELETE', `${TEMPLATES_API}/${fixture.logbookId}`, token, `deleting ${fixture.logbookName}`);
      }
    } finally {
      for (const [id, name] of [[fixture.placedId, fixture.placedName], [fixture.otherId, fixture.otherName]] as const) {
        if (id > 0) {
          await callOk(request, 'DELETE', `/api/${PLUGIN}/properties?propertyId=${id}`, token, `deleting ${name}`,
            { timeout: SLOW_API_TIMEOUT });
        }
      }
    }
  } finally {
    await setLogbooks(false);
    if (!fixture.moduleWasOn) {
      // e.g. zo/compliance-reports-off.spec.ts expects the module off in shard zo.
      await setComplianceModule(request, token, false);
    }
  }
}

/** Registers the fixture's beforeAll and afterAll in the calling describe. */
export function useLogbookFixture(): void {
  test.beforeAll(async ({ request }) => {
    test.setTimeout(LOGBOOK_SETUP_TIMEOUT);
    await seedLogbookFixture(request);
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(LOGBOOK_SETUP_TIMEOUT);
    await removeLogbookFixture(request);
  });
}
