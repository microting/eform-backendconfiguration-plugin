import { expect, Page, Response, test } from '@playwright/test';
import { execFileSync } from 'child_process';
import * as fs from 'fs';
import LoginConstants from '../../../Constants/LoginConstants';
import { generateRandmString } from '../../../helper-functions';
import { LoginPage } from '../../../Page objects/Login.page';
import { BackendConfigurationPropertiesPage, PropertyCreateUpdate } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { API_TIMEOUT, ignoreUnhandledRejections, SLOW_API_TIMEOUT, UI_TIMEOUT, waitForApiResponse } from '../wait-helpers';
import { escapeRegExp, TAIL_BITE_PAGES, TailBitePage } from './tail-bite.page';

/**
 * Tail biting (halebid) web admin, sub-project 3 of spec 2026-10-04-halebid-app-design.
 *
 * Every tail-bite write needs the caller to be a WORKER on the property (spec §7.1): the web user is mapped
 * to an SDK worker by email (GrpcSiteResolver). The admin account cannot be given a worker through the UI
 * (CreateDeviceUser refuses to link a worker to an admin login), so the seed creates a worker with an
 * invented address and then points that SDK worker's email at the admin login with one UPDATE. That is
 * a state no API produces, which is what db-helpers.ts exists for.
 *
 * Shard `za` does not load the shard-a dump, so the suite is serial and seeds what it needs. Outbreaks are
 * only opened by registrations from the app (gRPC); the outbreak tests insert one registration pair and
 * one outbreak directly, the same way.
 */
const BASE_URL = 'http://localhost:4200';
const rand = generateRandmString(6);
const property: PropertyCreateUpdate = {
  name: `Halebid ${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '1111111',
};
const manager: PropertyWorker = {
  name: `Jane${rand}`,
  surname: 'Doe',
  language: 'Dansk',
  properties: [property.name],
  workerEmail: `jane.doe.${rand}@example.org`,
};
const managerName = `${manager.name} ${manager.surname}`;
const API = `${BASE_URL}/api/backend-configuration-pn/tail-bite`;
// The same budget LoginPage.login() gives the app to bootstrap and land.
const APP_LOAD_TIMEOUT = 120000;
// Second admin for the #1425 first-user check. Password generated at runtime ("Aa1" satisfies the Identity policy).
const secondAdminEmail = `second-admin-${rand}@example.org`;
const secondAdminPassword = `Aa1${generateRandmString(12)}`;

// Set by the outbreak seed test, read by the outbreak tests after it (serial suite, one worker).
let outbreakId = 0;
let seededPropertyId = 0;
const registrationIds: number[] = [0, 0];

async function apiToken(page: Page): Promise<string> {
  const res = await page.request.post(`${BASE_URL}/api/auth/token`, {
    form: { username: LoginConstants.username, password: LoginConstants.password, grant_type: 'password' },
  });
  return (await res.json())?.model?.accessToken ?? '';
}

async function apiGet<T>(page: Page, path: string): Promise<T> {
  const res = await page.request.get(`${API}/${path}`, { headers: { Authorization: `Bearer ${await apiToken(page)}` } });
  const body = await res.json();
  expect(body.success, `GET ${path} -> ${body.message}`).toBe(true);
  return body.model as T;
}

function int(value: unknown, what: string): number {
  expect(Number.isInteger(value), `${what} is an integer`).toBe(true);
  return value as number;
}

/** The Rapport's Halebid-section request; start waiting before the action that triggers it. */
function waitForTailBiteSection(page: Page): Promise<Response> {
  const section = waitForApiResponse(page, 'POST compliance-report tail-bite',
    (r) => r.request().method() === 'POST' && new URL(r.url()).pathname.endsWith('/compliance-report/tail-bite'),
    SLOW_API_TIMEOUT);
  ignoreUnhandledRejections(section);
  return section;
}

/** Rapport is open for the seeded property, and its Halebid section lists the outbreak the tests above closed. */
async function expectHalebidRapport(page: Page, section: Response): Promise<void> {
  const body = await section.json();
  expect(body.success, `POST compliance-report/tail-bite -> ${body.message}`).toBe(true);
  await expect(page.locator('#complianceMode-report')).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceFilterProperty')).toContainText(property.name, { timeout: UI_TIMEOUT });
  await expect(page.locator('#complianceTailBiteSection')).toBeVisible({ timeout: UI_TIMEOUT });
  const row = page.locator(`#complianceTailBiteRow-${outbreakId}`);
  await expect(row).toContainText('Stald A', { timeout: UI_TIMEOUT });
  // Feed yes, its one action done.
  await expect(row).toContainText(/1 (of|af) 1/);
}

/** A 1x1 PNG: the smallest image the browser decodes, so the test can tell a shown photo from a broken one. */
const TINY_PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=', 'base64');

/**
 * Puts photo bytes where the running host reads them: the SDK UploadedData row the plugin's TailBitePhotoStorage
 * points at, and the file in LocalAdhocPhotoStorage's folder ($TMPDIR/adhoc-photos, /tmp in the image) inside the
 * workflow's `my-container` (dotnet-core-pr.yml, "Start the newly build Docker container"). Photos reach the server
 * only from the app over gRPC; the za shard has no gRPC client, so it stores one the way StoreAsync does.
 */
async function storeTestPhoto(): Promise<number> {
  const out = await runMariadbSql(`
    INSERT INTO UploadedDatas (WorkflowState, Version, CreatedAt, UpdatedAt, Checksum, Extension, FileLocation, FileName)
      VALUES ('created', 1, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6), 'tail-bite-e2e', '.png', '', 'tail-bite-e2e.png');
    SET @u = LAST_INSERT_ID();
    UPDATE UploadedDatas SET FileName = CONCAT(@u, '_tail-bite-e2e.png') WHERE Id = @u;
    SELECT @u;`, 'add an UploadedData row for a test photo', customerDatabase('SDK'));
  const uploadedDataId = int(Number(out.trim()), 'uploaded data id');
  try {
    execFileSync('docker', ['exec', '-i', 'my-container', 'sh', '-c',
      `mkdir -p /tmp/adhoc-photos && cat > /tmp/adhoc-photos/${uploadedDataId}_tail-bite-e2e.png`],
    { input: TINY_PNG, timeout: API_TIMEOUT });
  } catch (error) {
    throw new Error(`Could not copy the test photo into the app container via docker exec: ${String(error)}`);
  }
  return uploadedDataId;
}

async function liveLocationId(page: Page, propertyId: number, name: string): Promise<number> {
  const tree = await apiGet<{ locations: { id: number; name: string; removed: boolean }[] }>(page, `properties/${propertyId}/tree`);
  return int(tree.locations.find((l) => l.name === name && !l.removed)?.id, `location ${name}`);
}

async function tailBitePropertyId(page: Page): Promise<number> {
  const properties = await apiGet<{ propertyId: number; name: string }[]>(page, 'properties');
  return int(properties.find((p) => p.name === property.name)?.propertyId, 'property id');
}

test.describe.serial('Tail biting web admin', () => {
  // Browser errors are printed when a test fails, so a broken page shows its cause in the CI log.
  let browserErrors: string[] = [];

  test.beforeEach(async ({ page }) => {
    browserErrors = [];
    page.on('pageerror', (error) => browserErrors.push(`pageerror: ${error.message}`));
    page.on('console', (message) => {
      if (message.type() === 'error') {
        browserErrors.push(`console: ${message.text()}`);
      }
    });
    await page.goto(BASE_URL);
    await new LoginPage(page).login();
  });

  // Runs even when the second-admin test fails early; failures are logged, never thrown.
  test.afterAll(async ({ browser }) => {
    test.setTimeout(180000);
    const page = await browser.newPage();
    try {
      await page.goto(BASE_URL, { timeout: APP_LOAD_TIMEOUT });
      await new LoginPage(page).login();
      const headers = { Authorization: `Bearer ${await apiToken(page)}`, 'Content-Type': 'application/json' };
      const users = await page.request.post(`${BASE_URL}/api/admin/get-users`, {
        headers, data: { sort: 'Id', isSortDsc: false, pageIndex: 0, pageSize: 1000, offset: 0 }, timeout: API_TIMEOUT,
      });
      const body = await users.json().catch(() => null);
      // A failed lookup must not read as "the user is absent".
      if (!users.ok() || !body?.success) {
        throw new Error(`get-users failed (HTTP ${users.status()})`);
      }
      const created = (body.model?.entities ?? []).find((u: any) => u.email === secondAdminEmail);
      if (created) {
        const deleted = await page.request.get(`${BASE_URL}/api/admin/delete-user/${created.id}`, { headers, timeout: API_TIMEOUT });
        // The API can answer HTTP 200 with success:false.
        if (!deleted.ok() || !(await deleted.json().catch(() => null))?.success) {
          throw new Error(`delete-user failed (HTTP ${deleted.status()})`);
        }
      }
    } catch (err: any) {
      console.log(`[tail-bite-web-admin] afterAll cleanup of ${secondAdminEmail} failed (non-fatal): ${err?.message ?? err}`);
    } finally {
      await page.close().catch(() => undefined);
    }
  });

  test.afterEach(async ({}, testInfo) => {
    if (testInfo.status !== testInfo.expectedStatus && browserErrors.length > 0) {
      console.log(`Browser errors in "${testInfo.title}":\n${browserErrors.join('\n')}`);
      await testInfo.attach('browser-errors', { body: browserErrors.join('\n'), contentType: 'text/plain' });
    }
  });

  test('seed: property, a worker on it, and the admin login mapped to that worker', async ({ page }) => {
    // Budget: one property create and one SDK-backed worker create (each wait bounded by API_TIMEOUT /
    // SLOW_API_TIMEOUT in the page objects) plus two SQL statements. CI ran the whole za suite in under a minute
    // (seed ~15 s), so 3 minutes covers a slow SDK round-trip with room to spare and still fails fast on a hang.
    test.setTimeout(180000);
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await workersPage.create(manager);
    await expect(workersPage.workerRow(managerName)).toHaveCount(1);

    // generateRandmString is a GUID slice (hex and hyphens), so the address is safe inside the SQL string.
    expect(manager.workerEmail).toMatch(/^[a-z0-9.@-]+$/);
    const sdk = customerDatabase('SDK');
    await runMariadbSql(
      `UPDATE Workers SET Email = '${LoginConstants.username}' WHERE Email = '${manager.workerEmail}' AND WorkflowState <> 'removed'`,
      'map the admin login to the seeded worker', sdk);
    const count = await runMariadbSql(
      `SELECT COUNT(*) FROM Workers WHERE Email = '${LoginConstants.username}' AND WorkflowState <> 'removed'`,
      'count workers with the admin email', sdk);
    // More than one would make every tail-bite call refuse the caller as ambiguous (spec §7.1).
    expect(count.trim()).toBe('1');
  });

  // #1477: tail biting is switched on with the Halebid toggle in the property edit dialog, not in the managers dialog.
  test('managers: switch tail biting on in the property edit dialog and make the worker a manager', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await page.locator('#tailBiteManagersBtn').click();
    await tailBite.pick('tailBiteManagersProperty', property.name);
    await expect(page.locator('#tailBiteNotEnabled')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#tailBiteEnableBtn')).toHaveCount(0);
    await page.locator('#tailBiteManagersCloseBtn').click();

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    const propertyRow = propertiesPage.getRowObjectByName(property.name);
    await propertyRow.setTailBite(true);
    await propertyRow.openEditModal();
    await expect(propertiesPage.propertyEditTailBiteEnableToggle()).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await propertiesPage.propertyEditSaveCancelBtn().click();
    await propertiesPage.propertyEditSaveCancelBtn().waitFor({ state: 'hidden', timeout: UI_TIMEOUT });

    await workersPage.goToPropertyWorkers();
    await page.locator('#tailBiteManagersBtn').click();
    await tailBite.pick('tailBiteManagersProperty', property.name);
    await expect(page.locator('#tailBiteNotEnabled')).toHaveCount(0, { timeout: UI_TIMEOUT });
    const row = page.locator('[id^="tailBiteManagerRow-"]').filter({ hasText: managerName });
    await expect(row).toHaveCount(1, { timeout: API_TIMEOUT });
    await tailBite.expectApi('PUT', /^\/property-workers\/\d+\/manager$/, () => row.locator('mat-slide-toggle button').click());
    await expect(row.locator('mat-slide-toggle button[role="switch"]')).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await tailBite.screenshot('managers-dialog');
    await page.locator('#tailBiteManagersCloseBtn').click();
  });

  // #1425: the managers dialog is first-user only for now. A second admin holds DeviceUsers.Update but is not
  // the first user, so the button must be absent while the property workers page itself is loaded.
  test('managers: an admin who is not the first user is not offered Tail-bite managers', async ({ page, browser }) => {
    test.setTimeout(300000);
    const headers = { Authorization: `Bearer ${await apiToken(page)}`, 'Content-Type': 'application/json' };
    const createRes = await page.request.post(`${BASE_URL}/api/admin/create-user`, {
      headers,
      data: {
        id: 0, firstName: `Second${rand}`, lastName: 'NotFirst', userName: secondAdminEmail, email: secondAdminEmail,
        password: secondAdminPassword, passwordConfimation: secondAdminPassword, role: 'admin', groupId: 0, isDeviceUser: false,
      },
      timeout: API_TIMEOUT,
    });
    expect((await createRes.json().catch(() => null))?.success, 'creating the second admin must succeed').toBe(true);

    const context = await browser.newContext();
    try {
      const secondPage = await context.newPage();
      await secondPage.goto(BASE_URL, { timeout: APP_LOAD_TIMEOUT });
      await secondPage.locator('#loginBtn').waitFor({ state: 'visible', timeout: APP_LOAD_TIMEOUT });
      await secondPage.locator('#username').fill(secondAdminEmail);
      await secondPage.locator('#password').fill(secondAdminPassword);
      await secondPage.locator('#loginBtn').click();
      await secondPage.locator('#newEFormBtn').waitFor({ state: 'visible', timeout: APP_LOAD_TIMEOUT });

      await new BackendConfigurationPropertyWorkersPage(secondPage).goToPropertyWorkers();
      // Gated by the same Update claim as the managers button, so its presence proves the claims are loaded.
      await expect(secondPage.locator('#bulkWorkerTagsBtn')).toBeVisible({ timeout: UI_TIMEOUT });
      await expect(secondPage.locator('#tailBiteManagersBtn')).toHaveCount(0, { timeout: UI_TIMEOUT });
    } finally {
      await context.close();
    }
  });

  test('locations: build the tree, a pen range and a pig count, rename, delete and print QR labels', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    await tailBite.goto('locations', property.name);
    // Enabling created the root, named after the property.
    await expect(tailBite.locationRow(property.name)).toHaveCount(1, { timeout: API_TIMEOUT });

    await tailBite.selectLocation(property.name);
    await page.locator('#tailBiteAddChildBtn').click();
    await tailBite.expectApi('POST', /^\/locations$/, () => tailBite.answerTextDialog('Stald A'));
    await tailBite.selectLocation('Stald A');
    await page.locator('#tailBiteAddChildBtn').click();
    await tailBite.expectApi('POST', /^\/locations$/, () => tailBite.answerTextDialog('Sektion 4'));

    await tailBite.selectLocation('Sektion 4');
    await page.locator('#tailBitePenPrefix').fill('Sti');
    await page.locator('#tailBitePenFrom').fill('301');
    await page.locator('#tailBitePenTo').fill('312');
    await expect(page.locator('#tailBitePenSummary')).toContainText('12');
    await tailBite.expectApi('POST', /^\/locations\/range$/, () => page.locator('#tailBiteCreatePensBtn').click());
    await expect(tailBite.locationRow('Sti 301')).toHaveCount(1, { timeout: API_TIMEOUT });
    await expect(tailBite.locationRow('Sti 312')).toHaveCount(1);

    await tailBite.selectLocation('Sektion 4');
    await page.locator('#tailBitePigCount').fill('360');
    await tailBite.expectApi('PUT', /^\/locations\/\d+\/occupancy$/, () => page.locator('#tailBiteSavePigsBtn').click());
    await expect(tailBite.locationRow('Sektion 4').locator('td.mat-column-pigs')).toContainText('360', { timeout: API_TIMEOUT });
    // Stald A has no count of its own: it shows the sum below it.
    await expect(tailBite.locationRow('Stald A').locator('td.mat-column-pigs')).toContainText('360');

    await tailBite.selectLocation('Sti 312');
    await page.locator('#tailBiteRenameBtn').click();
    await tailBite.expectApi('PUT', /^\/locations\/\d+$/, () => tailBite.answerTextDialog('Sti 312A'));
    await expect(tailBite.locationRow('Sti 312A')).toHaveCount(1, { timeout: API_TIMEOUT });
    await tailBite.selectLocation('Sti 312A');
    await page.locator('#tailBiteDeleteBtn').click();
    await tailBite.expectApi('DELETE', /^\/locations\/\d+$/, () => tailBite.confirm('tailBiteDeleteLocationConfirm'));
    await expect(tailBite.locationRow('Sti 312A')).toHaveCount(0, { timeout: API_TIMEOUT });

    for (const pen of ['Sti 301', 'Sti 302', 'Sti 303']) {
      await tailBite.locationRow(pen).locator('mat-checkbox input[type="checkbox"]').check();
    }
    await tailBite.screenshot('locations');
    const download = page.waitForEvent('download', { timeout: API_TIMEOUT });
    await page.locator('#tailBitePrintQrBtn').click();
    const pdf = await download;
    expect(pdf.suggestedFilename()).toMatch(/^halebid-qr-\d{4}-\d{2}-\d{2}\.pdf$/);
    const bytes = fs.readFileSync(await pdf.path());
    expect(bytes.subarray(0, 5).toString('latin1')).toBe('%PDF-');
  });

  test('rules: the default rule, a new rule with its dry run, and a second version', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    await tailBite.goto('rules', property.name);
    // Enabling seeded the default rule on the root.
    await expect(page.locator('[id^="tailBiteRuleItem-"]')).toHaveCount(1, { timeout: API_TIMEOUT });

    await page.locator('#tailBiteAddRuleBtn').click();
    await tailBite.pick('tailBiteRuleLocation', 'Stald A');
    await page.locator('#tailBiteRuleMinPigs').fill('3');
    // No registrations yet, so the 90-day dry run opens nothing - but it answers.
    await expect(page.locator('#tailBiteRulePreviewCount')).toContainText('0', { timeout: API_TIMEOUT });
    await tailBite.expectApi('POST', /^\/rules$/, () => page.locator('#tailBiteRuleSaveBtn').click());
    await expect(page.locator('[id^="tailBiteRuleItem-"]')).toHaveCount(2, { timeout: API_TIMEOUT });

    await page.locator('#tailBiteRuleMinPigs').fill('4');
    await tailBite.expectApi('PUT', /^\/rules\/\d+$/, () => page.locator('#tailBiteRuleSaveBtn').click());
    await expect(page.locator('#tailBiteRuleHistory [id^="tailBiteRuleVersion-"]')).toHaveCount(2, { timeout: API_TIMEOUT });
    await tailBite.screenshot('rules');
  });

  test('action types: add, rename and delete', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    await tailBite.goto('action-types', property.name);
    const rows = page.locator('[id^="tailBiteActionTypeRow-"]');
    // Enabling seeded the default list (TailBiteDefaults.ActionTypes).
    await expect(rows).toHaveCount(7, { timeout: API_TIMEOUT });

    await page.locator('#tailBiteNewActionTypeName').fill('Ekstra rodemateriale');
    await tailBite.expectApi('POST', /^\/properties\/\d+\/action-types$/, () => page.locator('#tailBiteAddActionTypeBtn').click());
    await expect(rows).toHaveCount(8, { timeout: API_TIMEOUT });

    const added = rows.filter({ hasText: 'Ekstra rodemateriale' });
    await added.locator('[id^="tailBiteActionTypeRename-"]').click();
    await tailBite.expectApi('PUT', /^\/action-types\/\d+$/, () => tailBite.answerTextDialog('Ekstra halm og reb'));
    const renamed = rows.filter({ hasText: 'Ekstra halm og reb' });
    await expect(renamed).toHaveCount(1, { timeout: API_TIMEOUT });

    await renamed.locator('[id^="tailBiteActionTypeDelete-"]').click();
    await tailBite.expectApi('DELETE', /^\/action-types\/\d+$/, () => tailBite.confirm('tailBiteActionTypeDeleteConfirm'));
    await expect(rows).toHaveCount(7, { timeout: API_TIMEOUT });
  });

  test('outbreaks: a seeded outbreak is listed as needing an assessment', async ({ page }) => {
    test.setTimeout(300000);
    const propertyId = await tailBitePropertyId(page);
    seededPropertyId = propertyId;
    const tree = await apiGet<{ locations: { id: number; name: string; removed: boolean }[] }>(page, `properties/${propertyId}/tree`);
    const idOf = (name: string) => int(tree.locations.find((l) => l.name === name && !l.removed)?.id, `location ${name}`);
    const rules = await apiGet<{ id: number; locationId: number; version: number }[]>(page, `properties/${propertyId}/rules`);
    const stableRule = rules.find((r) => r.locationId === idOf('Stald A'));
    // The outbreak page's manager-checked list (the admin login is a manager since the managers test).
    const workers = await apiGet<{ siteId: number; name: string }[]>(page, `properties/${propertyId}/assignable-workers`);
    const siteId = int(workers.find((w) => w.name === managerName)?.siteId, 'manager site id');
    const [ruleId, ruleVersion, stald, pen301, pen302] =
      [int(stableRule?.id, 'rule id'), int(stableRule?.version, 'rule version'), idOf('Stald A'), idOf('Sti 301'), idOf('Sti 302')];

    // Two registrations in Stald A, linked to one open outbreak summed at Stald A (the rule from the rules test).
    const base = "@now, @now, 'created', 0, 0, 1";
    const out = await runMariadbSql(`
      SET @now = UTC_TIMESTAMP(6);
      INSERT INTO TailBiteRegistrations (PropertyId, SiteId, RegisteredAt, ReceivedAt, EffectiveAt, ClientUuid, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (${propertyId}, ${siteId}, @now - INTERVAL 2 DAY, @now - INTERVAL 2 DAY, @now - INTERVAL 2 DAY, UUID(), ${base});
      SET @r1 = LAST_INSERT_ID();
      INSERT INTO TailBiteRegistrationLocations (RegistrationId, PropertyLocationId, MinorCount, SevereCount, CountUnknown, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (@r1, ${pen301}, 2, 0, 0, ${base});
      SET @l1 = LAST_INSERT_ID();
      INSERT INTO TailBiteRegistrations (PropertyId, SiteId, RegisteredAt, ReceivedAt, EffectiveAt, ClientUuid, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (${propertyId}, ${siteId}, @now - INTERVAL 1 HOUR, @now - INTERVAL 1 HOUR, @now - INTERVAL 1 HOUR, UUID(), ${base});
      SET @r2 = LAST_INSERT_ID();
      INSERT INTO TailBiteRegistrationLocations (RegistrationId, PropertyLocationId, MinorCount, SevereCount, CountUnknown, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (@r2, ${pen302}, 2, 1, 0, ${base});
      SET @l2 = LAST_INSERT_ID();
      INSERT INTO TailBiteOutbreaks (PropertyId, PropertyLocationId, RuleId, RuleVersion, OpenedAt, OpenedByRegistrationId, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (${propertyId}, ${stald}, ${ruleId}, ${ruleVersion}, @now - INTERVAL 1 HOUR, @r2, ${base});
      SET @o = LAST_INSERT_ID();
      INSERT INTO TailBiteOutbreakLinks (OutbreakId, RegistrationLocationId, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (@o, @l1, ${base}), (@o, @l2, ${base});
      SELECT @o, @r1, @r2;`, 'seed two registrations and an open outbreak', customerDatabase('eform-backend-configuration-plugin'));
    [outbreakId, registrationIds[0], registrationIds[1]] = out.trim().split('\t').map((v) => int(Number(v), 'seeded id'));

    const tailBite = new TailBitePage(page);
    await tailBite.goto('outbreaks', property.name);
    await expect(page.locator(`#tailBiteOutbreakRow-${outbreakId}`)).toContainText('Stald A', { timeout: API_TIMEOUT });
    await expect(page.locator(`#tailBiteOutbreakStatus-${outbreakId}`)).toHaveClass(/badge-error/);
    await tailBite.screenshot('outbreaks');
    // The Outbreaks page title carries the open count, announced as "1 open".
    const badge = page.locator('#tailBiteTitle #tailBiteOpenOutbreaksBadge');
    await expect(badge).toHaveText('1', { timeout: API_TIMEOUT });
    await expect(badge).toHaveClass(/badge-error/);
    await expect(badge).toHaveAttribute('aria-label', /^1 (open|åbne)$/);
  });

  // Roadmap O2: the Overblik page, a manager's landing tab, from the two registrations and the outbreak seeded above.
  test('overview: the first tab, opened by default, shows the seeded bites, where they are and the open outbreak', async ({ page }) => {
    test.setTimeout(300000);
    const sectionId = await liveLocationId(page, seededPropertyId, 'Sektion 4');
    const overview = waitForApiResponse(page, 'GET tail-bite overview',
      (r) => r.request().method() === 'GET' && new URL(r.url()).pathname.endsWith(`/properties/${seededPropertyId}/overview`),
      SLOW_API_TIMEOUT);
    ignoreUnhandledRejections(overview);
    // The bare tail-bite URL opens the overview, keeping the property.
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite?propertyId=${seededPropertyId}`);
    await expect(page).toHaveURL(new RegExp(`/tail-bite/overview\\?propertyId=${seededPropertyId}$`), { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteTitle')).toContainText(/^\s*(Overview|Overblik)/, { timeout: UI_TIMEOUT });
    const body = await (await overview).json();
    expect(body.success, `GET overview -> ${body.message}`).toBe(true);

    // 2 minor two days ago in Sti 301, 2 minor and 1 severe an hour ago in Sti 302: 5 bitten pigs in Stald A (360 pigs).
    await expect(page.locator('#tailBiteKpi-last7 strong')).toHaveText('5', { timeout: UI_TIMEOUT });
    await expect(page.locator('#tailBiteKpi-last7')).toContainText(/4 (minor|mindre).*1 (severe|alvorlig)/);
    await expect(page.locator('#tailBiteKpi-per100 strong')).toHaveText(/^1[.,]4$/);
    await expect(page.locator('#tailBiteKpi-openOutbreaks strong')).toHaveText('1');
    await expect(page.locator('#tailBiteKpi-followUpsOverdue strong')).toHaveText('0');

    // The pens count for their section: 5 in the period, in the week(s) the two registrations fell in (the server's weeks).
    await expect(page.locator(`#tailBiteHeatTotal-${sectionId}`)).toHaveText('5');
    const weekly: number[] = body.model.heat.find((r: { locationId: number }) => r.locationId === sectionId)?.weekly ?? [];
    expect(weekly.reduce((a, b) => a + b, 0)).toBe(5);
    for (const [index, pigs] of weekly.entries()) {
      if (pigs > 0) {
        await expect(page.locator(`#tailBiteHeat-${sectionId}-${index}`)).toHaveAttribute('title', new RegExp(`Sektion 4.*: ${pigs}$`));
      }
    }

    const outbreak = page.locator(`#tailBiteOverviewOutbreak-${outbreakId}`);
    await expect(outbreak).toContainText('Stald A');
    await expect(outbreak.locator('.badge')).toHaveClass(/badge-error/);
    await expect(outbreak).toHaveAttribute('href', new RegExp(`/tail-bite/outbreaks/${outbreakId}\\?propertyId=${seededPropertyId}$`));
    await expect(page.locator('#tailBiteWeekly-11')).toBeVisible();
    await new TailBitePage(page).screenshot('overview');
  });

  // Roadmap R1: the manager-only Registrations tab. A third registration, imported from the old eForm (count unknown) and in no
  // outbreak, is added here and is the one cancelled, so the outbreak tests below still see their two registrations.
  test('registrations: the tab lists the seeded registrations, filters by location, and cancels one from the list', async ({ page }) => {
    test.setTimeout(300000);
    const tree = await apiGet<{ locations: { id: number; name: string; removed: boolean }[] }>(page, `properties/${seededPropertyId}/tree`);
    const pen303 = int(tree.locations.find((l) => l.name === 'Sti 303' && !l.removed)?.id, 'location Sti 303');
    const workers = await apiGet<{ siteId: number; name: string }[]>(page, `properties/${seededPropertyId}/assignable-workers`);
    const siteId = int(workers.find((w) => w.name === managerName)?.siteId, 'manager site id');
    const base = "@now, @now, 'created', 0, 0, 1";
    const importedId = int(Number((await runMariadbSql(`
      SET @now = UTC_TIMESTAMP(6);
      INSERT INTO TailBiteRegistrations (PropertyId, SiteId, RegisteredAt, ReceivedAt, EffectiveAt, ClientUuid, LegacyCaseId, LegacyRawText, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (${seededPropertyId}, ${siteId}, @now - INTERVAL 3 HOUR, @now - INTERVAL 3 HOUR, @now - INTERVAL 3 HOUR, UUID(), 4711, 'Gammel registrering sti 303', ${base});
      SET @r = LAST_INSERT_ID();
      INSERT INTO TailBiteRegistrationLocations (RegistrationId, PropertyLocationId, MinorCount, SevereCount, CountUnknown, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (@r, ${pen303}, 0, 0, 1, ${base});
      SELECT @r;`, 'seed an imported registration', customerDatabase('eform-backend-configuration-plugin'))).trim()), 'imported id');

    const tailBite = new TailBitePage(page);
    await tailBite.goto('registrations', property.name);
    const row = (id: number) => page.locator(`#tailBiteRegListRow-${id}`);
    const listRows = page.locator('#tailBiteRegListTable tr[id^="tailBiteRegListRow-"]');
    for (const id of [...registrationIds, importedId]) {
      await expect(row(id)).toBeVisible({ timeout: API_TIMEOUT });
    }
    await expect(row(registrationIds[1])).toContainText('Sti 302');
    await expect(row(registrationIds[1])).toContainText(managerName);
    await expect(page.locator(`#tailBiteRegListOutbreak-${registrationIds[1]}-${outbreakId}`)).toBeVisible();
    await expect(page.locator(`#tailBiteRegListImported-${importedId}`)).toBeVisible();
    await expect(row(importedId)).toContainText('Gammel registrering sti 303');
    await tailBite.screenshot('registrations');

    const listCall = /^\/properties\/\d+\/registrations$/;
    await tailBite.expectApi('GET', listCall, () => tailBite.pick('tailBiteRegListLocation', 'Stald A › Sektion 4 › Sti 302'));
    await expect(listRows).toHaveCount(1, { timeout: API_TIMEOUT });
    await expect(row(registrationIds[1])).toBeVisible();

    await tailBite.expectApi('GET', listCall, () => tailBite.pick('tailBiteRegListLocation', 'Stald A › Sektion 4 › Sti 303'));
    await expect(listRows).toHaveCount(1, { timeout: API_TIMEOUT });
    await page.locator(`#tailBiteRegListCancel-${importedId}`).click();
    await tailBite.expectApi('PUT', /^\/registrations\/\d+\/cancel$/, () => tailBite.answerTextDialog('Dobbelt registreret'));
    // Cancelled registrations are hidden until "show cancelled" is on; then it is back, marked.
    await expect(row(importedId)).toHaveCount(0, { timeout: API_TIMEOUT });
    await tailBite.expectApi('GET', listCall, () => page.locator('#tailBiteRegListShowCancelled button').click());
    await expect(page.locator(`#tailBiteRegListCancelled-${importedId}`)).toBeVisible({ timeout: API_TIMEOUT });
    await expect(page.locator(`#tailBiteRegListCancel-${importedId}`)).toHaveCount(0);
  });

  test('outbreak: the registrations behind it, and cancelling one with a reason', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    await tailBite.goto('outbreaks', property.name);
    await page.locator(`#tailBiteOutbreakLink-${outbreakId}`).click();
    await expect(page.locator('#tailBiteOutbreakTitle')).toHaveText('Stald A', { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteRegistrationsTable tr[id^="tailBiteRegRow-"]')).toHaveCount(2);
    await expect(page.locator('#tailBiteOutbreakSummaryLine')).toContainText(/5 (bitten pigs|bidte grise)/);
    await expect(page.locator('#tailBiteRegistrationsTable')).toContainText(managerName);

    await page.locator(`#tailBiteCancelReg-${registrationIds[0]}`).click();
    await tailBite.expectApi('PUT', /^\/registrations\/\d+\/cancel$/, () => tailBite.answerTextDialog('Registreret på forkert sti'));
    await expect(page.locator(`#tailBiteRegCancelled-${registrationIds[0]}`)).toBeVisible({ timeout: API_TIMEOUT });
    // The cancelled registration (2 minor) no longer counts: 3 bitten pigs remain.
    await expect(page.locator('#tailBiteOutbreakSummaryLine')).toContainText(/3 (bitten pigs|bidte grise)/, { timeout: API_TIMEOUT });
  });

  test('outbreak: a photo from the barn shows as a thumbnail and in the gallery, and opens in the viewer', async ({ page }) => {
    test.setTimeout(300000);
    // LocalAdhocPhotoStorage is the store only while S3 is off; with S3 on the bytes would have to go to a bucket.
    const s3 = await runMariadbSql("SELECT Value FROM Settings WHERE Name = 's3Enabled';", 'read the s3Enabled setting',
      customerDatabase('SDK'));
    test.skip(s3.trim().toLowerCase() === 'true', 'The app stores photos in S3 here; the test can only place them in the local store.');
    const uploadedDataId = await storeTestPhoto();
    // On the registration that is still counted; the cancelled one shows no photos.
    const photoUuid = (await runMariadbSql(`
      INSERT INTO TailBiteRegistrationPhotos (PhotoUuid, PropertyId, UploadedBySiteId, RegistrationClientUuid, SdkUploadedDataId, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        SELECT UUID(), PropertyId, SiteId, ClientUuid, ${uploadedDataId}, UTC_TIMESTAMP(6), UTC_TIMESTAMP(6), 'created', 0, 0, 1
        FROM TailBiteRegistrations WHERE Id = ${registrationIds[1]};
      SELECT PhotoUuid FROM TailBiteRegistrationPhotos WHERE Id = LAST_INSERT_ID();`,
    'link the test photo to a registration', customerDatabase('eform-backend-configuration-plugin'))).trim();
    expect(photoUuid).toMatch(/^[0-9a-f-]{36}$/);

    const tailBite = new TailBitePage(page);
    const photoLoaded = waitForApiResponse(page, 'GET tail-bite photo',
      (r) => r.request().method() === 'GET' && new URL(r.url()).pathname.endsWith(`/tail-bite/photos/${photoUuid}`), API_TIMEOUT);
    ignoreUnhandledRejections(photoLoaded);
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/outbreaks/${outbreakId}?propertyId=${seededPropertyId}`);
    expect((await photoLoaded).status()).toBe(200);

    const thumb = page.locator(`#tailBiteRegPhoto-${registrationIds[1]}-0 img`);
    await expect(thumb).toBeVisible({ timeout: API_TIMEOUT });
    // Decoded, not just present: a broken image has no natural width.
    await expect.poll(() => thumb.evaluate((img: HTMLImageElement) => img.naturalWidth), { timeout: UI_TIMEOUT }).toBeGreaterThan(0);
    await expect(page.locator(`#tailBiteRegPhotos-${registrationIds[0]}`)).toHaveCount(0);
    await expect(page.locator(`#tailBiteGalleryPhoto-${photoUuid} img`)).toBeVisible();
    await expect(page.locator(`#tailBiteGalleryPhoto-${photoUuid}`)).toContainText('Sti 302');

    await page.locator(`#tailBiteRegPhoto-${registrationIds[1]}-0`).click();
    await expect(page.locator('#tailBitePhotoViewerImg')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#tailBitePhotoViewerTitle')).toContainText('1');
    await expect(page.locator('#tailBitePhotoViewerCaption')).toContainText('Sti 302');
    await expect(page.locator('#tailBitePhotoViewerCaption')).toContainText(managerName);
    await expect(page.locator('#tailBitePhotoViewerDownload')).toHaveAttribute('download', `halebid-${photoUuid}.png`);
    await tailBite.screenshot('outbreak-photo-viewer');
    await page.locator('#tailBitePhotoViewerClose').click();
    await expect(page.locator('#tailBitePhotoViewerImg')).toHaveCount(0, { timeout: UI_TIMEOUT });
  });

  test('outbreak: the risk assessment needs all six answers and an action for every yes', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    // A link that names another property id is corrected to the outbreak's own property.
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/outbreaks/${outbreakId}?propertyId=${seededPropertyId + 1000}`);
    await expect(page.locator('#tailBiteOutbreakTitle')).toHaveText('Stald A', { timeout: API_TIMEOUT });
    await expect(page).toHaveURL(new RegExp(`/tail-bite/outbreaks/${outbreakId}\\?propertyId=${seededPropertyId}$`));

    // Before the assessment the close button is disabled, and says why.
    await expect(page.locator('#tailBiteCloseBtn')).toBeDisabled();
    await expect(page.locator('#tailBiteCloseReason')).toBeVisible();

    // The answers are a radiogroup: one tab stop (Ja while unanswered), the arrows and Home/End move the answer and the focus.
    const waterYes = page.locator('#tailBiteFactor-0-yes');
    const waterNo = page.locator('#tailBiteFactor-0-no');
    await expect(waterYes).toHaveAttribute('tabindex', '0');
    await expect(waterNo).toHaveAttribute('tabindex', '-1');
    await waterYes.focus();
    await page.keyboard.press('ArrowLeft');
    await expect(waterNo).toBeFocused();
    await expect(waterNo).toHaveAttribute('aria-checked', 'true');
    await expect(waterNo).toHaveAttribute('tabindex', '0');
    await expect(waterYes).toHaveAttribute('tabindex', '-1');
    await page.keyboard.press('Home');
    await expect(waterYes).toBeFocused();
    await expect(waterYes).toHaveAttribute('aria-checked', 'true');
    await page.keyboard.press('End');
    await expect(waterNo).toBeFocused();
    await expect(waterNo).toHaveAttribute('aria-checked', 'true');

    // Feed (factor 1) yes, the other five no.
    await page.locator('#tailBiteFactor-1-yes').click();
    for (const factor of [0, 2, 3, 4, 5]) {
      await page.locator(`#tailBiteFactor-${factor}-no`).click();
    }
    let assessmentSent = false;
    page.on('request', (r) => { if (r.method() === 'PUT' && r.url().includes('/assessment')) assessmentSent = true; });
    await page.locator('#tailBiteSaveAssessmentBtn').click();
    await expect(page.locator('#tailBiteAssessmentError-1')).toBeVisible({ timeout: UI_TIMEOUT });
    expect(assessmentSent).toBe(false);

    await page.locator('#tailBiteNewAction-1-0-description').fill('Kontrollér foderautomaten');
    await tailBite.pick('tailBiteNewAction-1-0-responsible', managerName);
    await page.locator('#tailBiteNewAction-1-0-dateToggle button').click();
    await page.locator('.mat-calendar-body-today').click();
    await tailBite.expectApi('PUT', /^\/outbreaks\/\d+\/assessment$/, () => page.locator('#tailBiteSaveAssessmentBtn').click());
    await expect(page.locator('#tailBiteOutbreakDetailStatus')).toHaveClass(/badge-warning/, { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteCloseBtn')).toBeDisabled();
    await tailBite.screenshot('outbreak-detail');
  });

  test('outbreak: marking the follow-up done allows closing; the closed outbreak leaves the open list', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/outbreaks/${outbreakId}?propertyId=${seededPropertyId}`);
    const actionRow = page.locator('#tailBiteFollowUpsTable tr[id^="tailBiteActionRow-"]');
    await expect(actionRow).toHaveCount(1, { timeout: API_TIMEOUT });

    await tailBite.expectApi('PUT', /^\/actions\/\d+\/done$/, () => actionRow.locator('[id^="tailBiteActionDone-"]').click());
    await expect(actionRow.locator('[id^="tailBiteActionState-"]')).toHaveClass(/badge-success/, { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteCloseBtn')).toBeEnabled();
    const badge = page.locator('#tailBiteTitle #tailBiteOpenOutbreaksBadge');
    await expect(badge).toHaveText('1', { timeout: API_TIMEOUT });
    await page.locator('#tailBiteCloseBtn').click();
    await tailBite.expectApi('PUT', /^\/outbreaks\/\d+\/close$/, () => tailBite.confirm('tailBiteCloseConfirm'));
    await expect(page.locator('#tailBiteOutbreakDetailStatus')).toHaveClass(/badge-success/, { timeout: API_TIMEOUT });
    // The only open outbreak is closed, so the badge goes at once, on the same page, without a navigation.
    await expect(badge).toHaveCount(0, { timeout: API_TIMEOUT });
    // A closed outbreak's assessment is read-only: the Ja|Nej options are disabled.
    await expect(page.locator('#tailBiteFactor-1-yes')).toBeDisabled();
    await expect(page.locator('#tailBiteFactor-1-no')).toBeDisabled();

    await page.locator('#tailBiteBackToOutbreaks').click();
    await expect(page.locator(`#tailBiteOutbreakRow-${outbreakId}`)).toHaveCount(0, { timeout: API_TIMEOUT });
    // ...and stays gone on the list.
    await expect(badge).toHaveCount(0, { timeout: API_TIMEOUT });
    await page.locator('#tailBiteShowClosed button').click();
    await expect(page.locator(`#tailBiteOutbreakStatus-${outbreakId}`)).toHaveClass(/badge-success/, { timeout: API_TIMEOUT });
  });

  // #1517: the compliance report's Rapport lists the period's outbreaks of the properties the caller manages.
  // Roadmap Q2: the Reports page links to it ("Authority report"), opening Rapport for the selected property.
  test('compliance report: the Authority report button opens Rapport for the property, with the outbreak in the Halebid section', async ({ page }) => {
    test.setTimeout(300000);
    // Only the Reports page has the button now; the other pages have none.
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/outbreaks?propertyId=${seededPropertyId}`);
    await expect(page.locator('#tailBiteShowClosed')).toBeVisible({ timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteAuthorityReportBtn')).toHaveCount(0);
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/reports?propertyId=${seededPropertyId}`);
    const button = page.locator('#tailBiteAuthorityReportBtn');
    await expect(button).toBeVisible({ timeout: API_TIMEOUT });
    // The link opens Rapport straight away: the default period ("År til dato") covers today, when the outbreak
    // opened and was closed.
    const section = waitForTailBiteSection(page);
    await button.click();
    await page.waitForURL(/\/compliance-report\?/, { timeout: API_TIMEOUT });
    const url = new URL(page.url());
    expect(url.searchParams.get('mode')).toBe('report');
    expect(url.searchParams.get('propertyId')).toBe(String(seededPropertyId));
    await expectHalebidRapport(page, await section);

    await page.locator(`#complianceTailBiteToggle-${outbreakId}`).click();
    await expect(page.locator(`#complianceTailBiteDetail-${outbreakId}`)).toContainText('Kontrollér foderautomaten', { timeout: UI_TIMEOUT });
    await new TailBitePage(page).screenshot('compliance-report-halebid');
  });

  test('compliance report: a direct link with mode=report and propertyId opens the same state; invalid values are ignored', async ({ page }) => {
    test.setTimeout(300000);
    const section = waitForTailBiteSection(page);
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/compliance-report?mode=report&propertyId=${seededPropertyId}`);
    await expectHalebidRapport(page, await section);

    // Garbage in the query: the page opens as it always has, in Oversigt with all properties.
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/compliance-report?mode=nonsense&propertyId=abc`);
    await page.locator('#complianceFilterProperty').waitFor({ state: 'visible', timeout: SLOW_API_TIMEOUT });
    await expect(page.locator('#complianceMode-overview')).toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceFilterProperty')).toContainText(/All properties|Alle ejendomme/, { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceFilterProperty')).not.toContainText(property.name);
  });

  // Roadmap A1: the Reports tab's "What triggers outbreaks" counts the yes answers of the period's risk assessments.
  test("reports: what triggers outbreaks counts the assessment's yes answers", async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    const factors = waitForApiResponse(page, 'GET tail-bite reports/factors',
      (r) => r.request().method() === 'GET' && new URL(r.url()).pathname.endsWith(`/properties/${seededPropertyId}/reports/factors`),
      SLOW_API_TIMEOUT); // covers the whole goto: area load, property pick and tab click
    ignoreUnhandledRejections(factors);
    await tailBite.goto('reports', property.name);
    const body = await (await factors).json();
    expect(body.success, `GET reports/factors -> ${body.message}`).toBe(true);

    // The seeded outbreak is the property's only one; its assessment answered yes for Feed only (the assessment test).
    await expect(page.locator('#tailBiteReportFactorCount-Feed')).toHaveText('1', { timeout: UI_TIMEOUT });
    for (const factor of ['Water', 'ActivityMaterial', 'Climate', 'Health', 'Management']) {
      await expect(page.locator(`#tailBiteReportFactorCount-${factor}`)).toHaveText('0');
    }
    // Most yes answers first.
    await expect(page.locator('[id^="tailBiteReportFactor-"]').first()).toHaveId('tailBiteReportFactor-Feed');
    await expect(page.locator('#tailBiteReportFactorsAssessed')).toContainText(/1 (of|af) 1/);

    // Another period (the options are 6, 12 and 24 months; picked by position, the labels are translated) asks again.
    await page.locator('#tailBiteReportFactorsMonths').click({ timeout: UI_TIMEOUT });
    const panel = page.locator('.ng-dropdown-panel');
    await panel.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    const longer = await tailBite.expectApi('GET', /^\/properties\/\d+\/reports\/factors$/,
      () => panel.locator('.ng-option').nth(2).click({ timeout: UI_TIMEOUT }));
    expect(new URL(longer.url()).searchParams.get('months')).toBe('24');
    await expect(page.locator('#tailBiteReportFactorCount-Feed')).toHaveText('1', { timeout: UI_TIMEOUT });
    await tailBite.screenshot('reports');
  });

  // Roadmap A2 (owner decision D3): "Which actions work" — days from a registration with an action to the next bite in the pen.
  test('reports: which actions work shows the days to the next bite in the same pen', async ({ page }) => {
    test.setTimeout(300000);
    const actionTypes = await apiGet<{ id: number; name: string }[]>(page, `properties/${seededPropertyId}/action-types`);
    expect(actionTypes.length, 'the default action types').toBeGreaterThan(0);
    const actionType = actionTypes[0];
    const actionTypeId = int(actionType.id, 'action type id');
    // The outbreak seed's second registration (Sti 302, bitten, not cancelled) and one 3 days before it in the same pen, without
    // bites: both carry the action. The earlier one's next bite is 3 days later; the later one is never bitten again.
    const base = "UTC_TIMESTAMP(6), UTC_TIMESTAMP(6), 'created', 0, 0, 1";
    await runMariadbSql(`
      SELECT EffectiveAt - INTERVAL 3 DAY, SiteId INTO @t, @s FROM TailBiteRegistrations WHERE Id = ${registrationIds[1]};
      SELECT PropertyLocationId INTO @pen FROM TailBiteRegistrationLocations WHERE RegistrationId = ${registrationIds[1]} LIMIT 1;
      INSERT INTO TailBiteRegistrations (PropertyId, SiteId, RegisteredAt, ReceivedAt, EffectiveAt, ClientUuid, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (${seededPropertyId}, @s, @t, @t, @t, UUID(), ${base});
      SET @r = LAST_INSERT_ID();
      INSERT INTO TailBiteRegistrationLocations (RegistrationId, PropertyLocationId, MinorCount, SevereCount, CountUnknown, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (@r, @pen, 0, 0, 0, ${base});
      INSERT INTO TailBiteRegistrationActions (RegistrationId, ActionTypeId, CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
        VALUES (@r, ${actionTypeId}, ${base}), (${registrationIds[1]}, ${actionTypeId}, ${base});`,
    'seed a registration with an action 3 days before a bite', customerDatabase('eform-backend-configuration-plugin'));

    const tailBite = new TailBitePage(page);
    const effect = waitForApiResponse(page, 'GET tail-bite reports/action-effect',
      (r) => r.request().method() === 'GET' && new URL(r.url()).pathname.endsWith(`/properties/${seededPropertyId}/reports/action-effect`),
      SLOW_API_TIMEOUT); // covers the whole goto
    ignoreUnhandledRejections(effect);
    await tailBite.goto('reports', property.name);
    const body = await (await effect).json();
    expect(body.success, `GET reports/action-effect -> ${body.message}`).toBe(true);

    await expect(page.locator(`#tailBiteReportAction-${actionTypeId}`)).toContainText(actionType.name, { timeout: UI_TIMEOUT });
    await expect(page.locator(`#tailBiteReportActionUsed-${actionTypeId}`)).toHaveText('2');
    await expect(page.locator(`#tailBiteReportActionMedian-${actionTypeId}`)).toHaveText('3');
    await expect(page.locator(`#tailBiteReportActionNoNewBites-${actionTypeId}`)).toHaveText('1');
    await expect(page.locator('[id^="tailBiteReportAction-"]')).toHaveCount(1);

    // Another period (picked by position, the labels are translated: the first option is 6 months) asks again.
    await page.locator('#tailBiteReportActionsMonths').click({ timeout: UI_TIMEOUT });
    const panel = page.locator('.ng-dropdown-panel');
    await panel.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    const shorter = await tailBite.expectApi('GET', /^\/properties\/\d+\/reports\/action-effect$/,
      () => panel.locator('.ng-option').nth(0).click({ timeout: UI_TIMEOUT }));
    expect(new URL(shorter.url()).searchParams.get('months')).toBe('6');
    await expect(page.locator(`#tailBiteReportActionMedian-${actionTypeId}`)).toHaveText('3', { timeout: UI_TIMEOUT });
    await tailBite.screenshot('reports-actions');
  });

  // Roadmap A3: "Compare properties" lists every property the caller manages over the last N weeks. The registrations test's
  // imported row and the A2 seed's bite-free row add no bites.
  test('reports: compare properties shows the property with its bitten pigs and a missing per-100 figure', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    const compare = waitForApiResponse(page, 'GET tail-bite reports/compare',
      (r) => r.request().method() === 'GET' && new URL(r.url()).pathname.endsWith('/tail-bite/reports/compare'),
      SLOW_API_TIMEOUT); // covers the whole goto
    ignoreUnhandledRejections(compare);
    await tailBite.goto('reports', property.name);
    const response = await compare;
    expect(new URL(response.url()).searchParams.get('weeks')).toBe('12');
    const body = await response.json();
    expect(body.success, `GET reports/compare -> ${body.message}`).toBe(true);

    // The two seeded registrations: the cancelled one (2 minor) is not counted, the other has 2 minor + 1 severe.
    const cell = (column: string) => page.locator(`#tailBiteReportCompare${column}-${seededPropertyId}`);
    await expect(cell('')).toContainText(property.name, { timeout: UI_TIMEOUT });
    await expect(cell('Bitten')).toHaveText('3');
    await expect(cell('Severe')).toHaveText('1');
    // The locations test set the pig count from today, so the earlier weeks have none.
    await expect(cell('Per100')).toHaveText(/Missing pig count|Mangler grisetal/);

    // Another period (4, 12, 26 or 52 weeks; picked by position) asks again.
    await page.locator('#tailBiteReportCompareWeeks').click({ timeout: UI_TIMEOUT });
    const panel = page.locator('.ng-dropdown-panel');
    await panel.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    const shorter = await tailBite.expectApi('GET', /^\/reports\/compare$/,
      () => panel.locator('.ng-option').nth(0).click({ timeout: UI_TIMEOUT }));
    expect(new URL(shorter.url()).searchParams.get('weeks')).toBe('4');
    await expect(cell('Bitten')).toHaveText('3', { timeout: UI_TIMEOUT });
    await tailBite.screenshot('reports-compare');
  });

  // The pages are children of the Halebid menu group (no in-page tabs). za is a fresh install, so the host seeds the group
  // from EformBackendConfigurationPlugin; an existing tenant's old "Tail biting" link is turned into it by PluginMenuSyncService.
  test('menu: the sidebar shows the Halebid group with its seven pages, and each opens its page for the property', async ({ page }) => {
    test.setTimeout(300000);
    const tailBite = new TailBitePage(page);
    const mine = waitForApiResponse(page, 'GET tail-bite my-properties',
      (r) => r.request().method() === 'GET' && new URL(r.url()).pathname.endsWith('/tail-bite/my-properties'), API_TIMEOUT);
    ignoreUnhandledRejections(mine);
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/locations?propertyId=${seededPropertyId}`);
    const body = await (await mine).json();
    expect(body.success, `GET my-properties -> ${body.message}`).toBe(true);
    // The admin login is the property's tail-bite manager (the managers test), so the manager-only pages open for it.
    expect((body.model ?? []).find((p: { propertyId: number }) => p.propertyId === seededPropertyId)?.isManager).toBe(true);
    await expect(page.locator('#tailBiteTitle')).toContainText(/^\s*(Locations and QR|Lokationer og QR)/, { timeout: API_TIMEOUT });
    // No tab bar any more.
    await expect(page.locator('a[id^="tailBiteTab"]')).toHaveCount(0);

    await tailBite.expandMenu();
    const children = tailBite.menuChildren();
    await expect(children).toHaveCount(7);
    for (const [index, tab] of TAIL_BITE_PAGES.entries()) {
      await expect(children.nth(index)).toHaveId(`backend-configuration-pn-tail-bite-${tab}`);
    }
    await tailBite.screenshot('menu');

    // A menu link carries no property: the page keeps the one selected.
    await tailBite.gotoViaMenu('outbreaks');
    await expect(page).toHaveURL(new RegExp(`/tail-bite/outbreaks\\?propertyId=${seededPropertyId}$`), { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteTitle')).toContainText(/^\s*(Outbreaks|Udbrud)/, { timeout: UI_TIMEOUT });
    await expect(page.locator('#tailBiteShowClosed')).toBeVisible({ timeout: API_TIMEOUT });
    await tailBite.gotoViaMenu('reports');
    await expect(page).toHaveURL(new RegExp(`/tail-bite/reports\\?propertyId=${seededPropertyId}$`), { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteAuthorityReportBtn')).toBeVisible({ timeout: API_TIMEOUT });
  });

  // Links sent out before the menu group (bookmarks, mails) name the property in the path: they open the same page.
  test('old links: /tail-bite/<propertyId>/<page> URLs redirect to the page with ?propertyId=', async ({ page }) => {
    test.setTimeout(300000);
    const old = `${BASE_URL}/plugins/backend-configuration-pn/tail-bite/${seededPropertyId}`;
    await page.goto(`${old}/rules`);
    await expect(page).toHaveURL(new RegExp(`/tail-bite/rules\\?propertyId=${seededPropertyId}$`), { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteTitle')).toContainText(/^\s*(Outbreak rules|Udbrudsregler)/, { timeout: UI_TIMEOUT });

    await page.goto(`${old}/outbreaks/${outbreakId}`);
    await expect(page).toHaveURL(new RegExp(`/tail-bite/outbreaks/${outbreakId}\\?propertyId=${seededPropertyId}$`), { timeout: API_TIMEOUT });
    await expect(page.locator('#tailBiteOutbreakTitle')).toHaveText('Stald A', { timeout: API_TIMEOUT });

    await page.goto(old);
    await expect(page).toHaveURL(new RegExp(`/tail-bite/overview\\?propertyId=${seededPropertyId}$`), { timeout: API_TIMEOUT });
  });

  // #1477: switching Halebid off hides the property (its data is kept); switching it on again shows it as it was.
  test('toggle: switched off the property leaves the tail-bite page, switched on it is back with its data', async ({ page }) => {
    test.setTimeout(300000);
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.getRowObjectByName(property.name).setTailBite(false);

    const mine = waitForApiResponse(page, 'GET tail-bite my-properties',
      (r) => r.request().method() === 'GET' && new URL(r.url()).pathname.endsWith('/tail-bite/my-properties'), API_TIMEOUT);
    ignoreUnhandledRejections(mine);
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite`);
    const body = await (await mine).json();
    expect(body.success, `GET my-properties -> ${body.message}`).toBe(true);
    const names: string[] = (body.model ?? []).map((p: { name: string }) => p.name);
    expect(names).not.toContain(property.name);
    if (names.length === 0) {
      await expect(page.locator('#tailBiteNoProperty')).toBeVisible({ timeout: UI_TIMEOUT });
    } else {
      await page.locator('#tailBitePropertySelect').click({ timeout: UI_TIMEOUT });
      const panel = page.locator('.ng-dropdown-panel');
      await panel.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
      await expect(panel.locator('.ng-option').filter({ hasText: new RegExp(`^\\s*${escapeRegExp(property.name)}\\s*$`) }))
        .toHaveCount(0);
      await page.keyboard.press('Escape');
    }
    const tailBite = new TailBitePage(page);
    await tailBite.screenshot('switched-off');

    // A bookmarked outbreak of the switched-off property: the server refuses it, and the page does not show it.
    const refused = await page.request.get(`${API}/outbreaks/${outbreakId}`,
      { headers: { Authorization: `Bearer ${await apiToken(page)}` } });
    const refusedBody = await refused.json();
    expect(refusedBody.success).toBe(false);
    expect(refusedBody.message).toBe('Not found or no access.');
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/outbreaks/${outbreakId}?propertyId=${seededPropertyId}`);
    if (names.length === 0) {
      await expect(page.locator('#tailBiteNoProperty')).toBeVisible({ timeout: UI_TIMEOUT });
    } else {
      await expect(page).not.toHaveURL(new RegExp(`propertyId=${seededPropertyId}$`), { timeout: UI_TIMEOUT });
    }
    await expect(page.locator('#tailBiteOutbreakTitle')).toHaveCount(0);

    await propertiesPage.goToProperties();
    await propertiesPage.getRowObjectByName(property.name).setTailBite(true);
    await tailBite.goto('locations', property.name);
    await expect(tailBite.locationRow(property.name)).toHaveCount(1, { timeout: API_TIMEOUT });
    await expect(tailBite.locationRow('Sti 301')).toHaveCount(1);
    await tailBite.goto('rules', property.name);
    await expect(page.locator('[id^="tailBiteRuleItem-"]')).toHaveCount(2, { timeout: API_TIMEOUT });
  });
});
