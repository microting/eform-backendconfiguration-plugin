import { test, expect, Page } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { SLOW_API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';
import { GROUPS_API, createGroupsPropertyViaApi, groupsViaApi } from './compliance-grupper.helpers';
import {
  DEFAULT_ROLE_KEY,
  WORKERS_API,
  createWorkerViaApi,
  openWorkersPage,
  waitForWorkersList,
  workerRoles,
  workerRow,
} from './compliance-medarbejdere.helpers';

/**
 * Roadmap step N6 (phase 8g): "Importér medarbejdere" on "Medarbejdere" in Compliance (ny), end to end (shard zp).
 * A CSV made in the test goes through the three steps: "1 Vælg fil", "2 Tjek rækker" (the server's dry run, which
 * writes nothing) and "3 Færdig" (the commit, R9's Opret per row). A row without a group is Klar with a warning (M8);
 * an unknown group offers "Opret ‹gruppe›", which checks the rows again; a known mobile is "Findes allerede". No SMS.
 *
 * Setup switches the module on and makes, through the API, two properties, one group and one worker whose mobile the
 * file repeats. Names, CHR values and mobiles (6679xxxx) are N6's own, so no other zp spec collides with them. The
 * test writes import-vaelg-fil, import-tjek, import-faerdig and import-liste into the zp screenshot folder.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute and a half on a
// cold app; SLOW_API_TIMEOUT 60 s for SDK-backed calls).
const BUDGET = {
  // Token, the switch, two properties, one group, one worker (SDK-backed, 60 s each) and the roles: 7 min.
  SETUP: 420000,
  // Token and the switch: 2 min.
  TEARDOWN: 120000,
  // Sign-in, the page (five pickers, 60 s each), two dry runs, one group, the commit (two Opret calls, 60 s each, plus
  // the call itself) and the list refresh: 13 min.
  TEST: 780000,
} as const;

const PROPERTY_A = 'N6 Import Engvej';
const PROPERTY_B = 'N6 Import Mosevej';
const GROUP = 'N6 Malkning';
const UNKNOWN_GROUP = 'N6 Kalve';
const EXISTING_PHONE = '66790019';

let token = '';
let existing = 0;

async function signIn(page: Page): Promise<void> {
  await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
  await waitForSidebar(page);
}

/** Four rows: Klar with a group, Klar with an unknown group (a warning), Fejl (bad mobile), Findes allerede. */
function csv(): Buffer {
  const rows = [
    'Fornavn;Efternavn;Mobilnummer;E-mail;Lønnummer;Ansættelsesdato;Rolle;Medarbejdergruppe;Sprog;Ejendomme;Timeregistrering;48 t-periode',
    `Signe;Krag;+45 66 79 00 11;;7201;01-02-2026;Medarbejder;${GROUP};da;${PROPERTY_A};Nej;4`,
    // Two properties in one cell: ";" inside quotes, as Excel writes it.
    `Tomasz;Nowak;66790012;;7202;15-01-2026;;${UNKNOWN_GROUP};da;"${PROPERTY_A}; ${PROPERTY_B}";Nej;12`,
    `Per;Dal;4433;;7203;01-03-2026;Medarbejder;${GROUP};da;${PROPERTY_B};Nej;4`,
    `Jens;Holm;${EXISTING_PHONE};;7204;01-02-2019;Medarbejder;${GROUP};da;${PROPERTY_A};Nej;4`,
  ];
  return Buffer.from('﻿' + rows.join('\r\n') + '\r\n', 'utf-8');
}

function importRow(page: Page, rowNumber: number) {
  return page.locator(`#complianceWorkerImportRows .complianceWorkerImportRow[data-row="${rowNumber}"]`);
}

/** Waits for the dry run the action sends; returns its rows. */
async function dryRun(page: Page, what: string, action: () => Promise<void>): Promise<any[]> {
  const sent = waitForApiResponse(page, `POST workers/import/dry-run (${what})`,
    r => isApi(r, 'POST', `${WORKERS_API}/import/dry-run`), SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(sent);
  await action();
  return (await okBody(await sent, `the dry run (${what})`)).model.rows;
}

test.describe('Medarbejdere Importér medarbejdere (Compliance (ny))', () => {
  test.describe.configure({ mode: 'serial', timeout: BUDGET.TEST });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(BUDGET.SETUP);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
    const propertyA = await createGroupsPropertyViaApi(request, token, PROPERTY_A, '54361');
    await createGroupsPropertyViaApi(request, token, PROPERTY_B, '54362');
    const body = await callOk(request, 'POST', GROUPS_API, token, `creating the group ${GROUP}`, {
      data: { name: GROUP, description: '' },
      timeout: SLOW_API_TIMEOUT,
    });
    expect(body.model?.tagId, `the group ${GROUP} is made`).toBeGreaterThan(0);
    const roleId = (await workerRoles(request, token)).find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
    expect(roleId, 'the default role "Medarbejder" is seeded').not.toBeNull();
    existing = await createWorkerViaApi(request, token, {
      firstName: 'Jens', lastName: 'Holm', email: '', employeeNo: '7200', phoneNumber: EXISTING_PHONE,
      languageCode: 'da', roleId, hireDate: '2019-02-01', referencePeriodMonths: 4, propertyIds: [propertyA],
      tagIds: [],
    });
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    // Leave the module as the setup found it for the shard: on.
    await setComplianceModule(request, await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD), true);
  });

  test('Vælg fil, Tjek rækker with Opret ‹gruppe›, then Færdig and the list marks the imported workers', async ({ page, request }) => {
    await signIn(page);
    await openWorkersPage(page);

    // 1 Vælg fil.
    await page.locator('#complianceWorkersImport').click({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerImportTitle')).toHaveText('Importér medarbejdere', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerImportDialog')).toHaveAttribute('data-step', 'file', { timeout: UI_TIMEOUT });
    await expect(page.locator('.complianceWorkerImportStep')).toHaveText(['1 Vælg fil', '2 Tjek rækker', '3 Færdig'], {
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('#complianceWorkerImportDialog'), 'no welcome SMS (X4)').not.toContainText(/sms/i, {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'import-vaelg-fil');

    // 2 Tjek rækker: the dry run writes nothing.
    const rows = await dryRun(page, 'the chosen file', () => page.locator('#complianceWorkerImportFile').setInputFiles({
      name: 'medarbejdere.csv', mimeType: 'text/csv', buffer: csv(),
    }, { timeout: UI_TIMEOUT }));
    expect(rows.map((r: any) => [r.rowNumber, r.status]), 'Klar, Klar (unknown group), Fejl, Findes allerede')
      .toEqual([[2, 'ok'], [3, 'ok'], [4, 'error'], [5, 'exists']]);
    await expect(page.locator('#complianceWorkerImportDialog')).toHaveAttribute('data-step', 'check', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerImportCounts .badge'))
      .toHaveText(['2 klar', '1 med fejl', '1 findes allerede'], { timeout: UI_TIMEOUT });
    await expect(importRow(page, 3).locator('.complianceWorkerImportIssue'))
      .toHaveText(`Medarbejdergruppen "${UNKNOWN_GROUP}" findes ikke`, { timeout: UI_TIMEOUT });
    await expect(importRow(page, 4).locator('.complianceWorkerImportIssue'))
      .toHaveText('Dansk mobilnummer skal have 8 cifre. Udenlandsk skal starte med + og landekode', { timeout: UI_TIMEOUT });
    await expect(importRow(page, 5).locator('.complianceWorkerImportIssue'))
      .toHaveText('Mobilnummeret findes. Rækken springes over.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerImportCommit')).toHaveText('Importér 2 medarbejdere', { timeout: UI_TIMEOUT });
    const listed = await callOk(request, 'GET', `${WORKERS_API}?tab=active`, token, 'the workers after the dry run');
    expect(listed.model.rows.some((r: any) => r.firstName === 'Signe' && r.lastName === 'Krag'), 'the dry run wrote nothing')
      .toBe(false);
    await captureNewPage(page, 'import-tjek');

    // "Opret ‹gruppe›": R11's "Ny gruppe", then the same file is checked again and the warning is gone.
    const createGroup = waitForApiResponse(page, `POST worker-groups (${UNKNOWN_GROUP})`,
      r => isApi(r, 'POST', GROUPS_API), SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(createGroup);
    const again = await dryRun(page, 'after Opret gruppe', () =>
      page.locator(`#complianceWorkerImportUnknownGroups .complianceWorkerImportCreateGroup[data-group="${UNKNOWN_GROUP}"]`)
        .click({ timeout: UI_TIMEOUT }));
    await okBody(await createGroup, `creating ${UNKNOWN_GROUP}`);
    expect(again.find((r: any) => r.rowNumber === 3).issues, 'the group is found now').toEqual([]);
    await expect(page.locator('#complianceWorkerImportUnknownGroups')).toHaveCount(0, { timeout: UI_TIMEOUT });

    // 3 Færdig.
    const commit = waitForApiResponse(page, 'POST workers/import/commit',
      r => isApi(r, 'POST', `${WORKERS_API}/import/commit`), 4 * SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(commit);
    await page.locator('#complianceWorkerImportCommit').click({ timeout: UI_TIMEOUT });
    const result = (await okBody(await commit, 'the commit')).model;
    expect(result.results.map((r: any) => [r.rowNumber, r.outcome]), 'two imported, two skipped')
      .toEqual([[2, 'imported'], [3, 'imported'], [4, 'skipped'], [5, 'skipped']]);
    await expect(page.locator('#complianceWorkerImportDone'))
      .toHaveText('2 medarbejdere er importeret. De er markeret med grønt i listen.', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceWorkerImportDialog'), 'no welcome SMS (X4)').not.toContainText(/sms/i, {
      timeout: UI_TIMEOUT,
    });
    await captureNewPage(page, 'import-faerdig');

    // "Luk": the list reloads with the imported workers marked "Importeret".
    const list = waitForWorkersList(page, 'active', 'the list after the import');
    await page.locator('#complianceWorkerImportCloseBtn').click({ timeout: UI_TIMEOUT });
    const after = await list;
    const imported = result.results.filter((r: any) => r.outcome === 'imported').map((r: any) => r.siteId);
    for (const siteId of imported) {
      await expect(workerRow(page, siteId).locator('.complianceWorkerImported')).toHaveText('Importeret', { timeout: UI_TIMEOUT });
    }
    await expect(workerRow(page, existing).locator('.complianceWorkerImported'), 'the existing worker is untouched')
      .toHaveCount(0, { timeout: UI_TIMEOUT });
    const signe = after.find((r: any) => r.siteId === imported[0]);
    expect(signe.tags.map((t: any) => t.name), 'Signe is in the group').toEqual([GROUP]);
    expect(signe.properties.map((p: any) => p.name), 'Signe has the property').toEqual([PROPERTY_A]);
    expect(signe.phone, 'the mobile is stored as E.164').toBe('+4566790011');
    const tomasz = after.find((r: any) => r.siteId === imported[1]);
    expect(tomasz.tags.map((t: any) => t.name), 'Tomasz is in the group Opret made').toEqual([UNKNOWN_GROUP]);
    expect(tomasz.properties.map((p: any) => p.name).sort(), 'Tomasz has both properties').toEqual([PROPERTY_A, PROPERTY_B]);
    expect((await groupsViaApi(request, token)).some((g: any) => g.name === UNKNOWN_GROUP), 'the group exists').toBe(true);
    await captureNewPage(page, 'import-liste');
  });
});
