import { Locator, Page, expect, test } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import {
  ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, call, callOk, createUserInNewGroup, loginAs,
} from '../archive-api-helpers';
import { BackendConfigurationPropertiesPage, PropertyCreateUpdate } from '../BackendConfigurationProperties.page';
import { BackendConfigurationPropertyWorkersPage, PropertyWorker } from '../BackendConfigurationPropertyWorkers.page';
import { customerDatabase, runMariadbSql } from '../db-helpers';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from '../wait-helpers';
import { TailBitePage } from '../za/tail-bite.page';
import { MODULE_API, isApi, okBody, setComplianceModule, waitForSidebar } from './compliance-module.helpers';
import { openPlanning, propertyIdByName, propertyLocationsApi } from './compliance-control-sets.helpers';

/**
 * Shared areas ("Områder" with "Bruges i") of part 6a, switched ON (shard zn): a Halebid stable made on the Halebid
 * page shows in "Områder" beside a Compliance area, ticking Compliance on it makes the Halebid page say so, unticking
 * Halebid on a pen with a registration is refused with the server's text, and a non-admin cannot reach the route.
 *
 * Setup turns the switch on as the first user, seeds a property with a worker, points the admin login's SDK worker
 * address at that worker (Halebid writes need the caller to be a worker on the property; the admin cannot be given one
 * through the UI, so one UPDATE does it as in za/tail-bite-web-admin.spec.ts), switches Halebid on for the property and
 * makes the worker a manager. Teardown restores the worker's address and turns the switch off with a fresh token, so
 * the specs after this one in the shard (compliance-status-off, compliance-status) see what they saw before. The
 * tests build on each other (the second ticks what the third needs), so they run serially. Every name carries a random
 * suffix: the shard shares one database.
 *
 * compliance-shared-areas-off.spec.ts sorts just before this file and never sets the switch.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute; API_TIMEOUT 30 s;
// SLOW_API_TIMEOUT 60 s for SDK-backed calls), so a hang is named by its own wait long before the budget ends.
const BUDGET = {
  // Sign-in 1 min; a property (one dialog and its list refresh) and a worker (SDK-backed, SLOW_API_TIMEOUT) through
  // the pages 2 min; the switch (SLOW_API_TIMEOUT) and its read-back, three SQL statements, Halebid switched on in the
  // property dialog, the manager toggle and four reads (API_TIMEOUT each): 5 min.
  SETUP: 480000,
  // The switch off (SLOW_API_TIMEOUT) and its read-back, a token and one SQL statement: 3 min.
  TEARDOWN: 180000,
  // Sign-in 1 min, Halebid page calls (property pick, create x2, tree reads), the planning page and the "Områder"
  // page: 6 min.
  UI_TEST: 360000,
  // Token and a security group with its user (about ten API calls) and one refused call: 6 min.
  NON_ADMIN: 360000,
} as const;

const rand = generateRandmString(6);
const property: PropertyCreateUpdate = {
  name: `KS Områder ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
};
const worker: PropertyWorker = {
  name: `KSo${rand}`, surname: 'Leder', language: 'Dansk', properties: [property.name],
  workerEmail: `ks-o-${rand.toLowerCase()}@example.com`,
};
const workerName = `${worker.name} ${worker.surname}`;
const STABLE = `KS Halebid-stald ${rand}`;
const PEN = `KS Halebid-sti ${rand}`;
const COMPLIANCE_AREA = `KS Compliance-rum ${rand}`;

// A non-administrator in a group of its own, with access to the plugin (as compliance-module-templates.spec.ts).
const plainUser = {
  groupName: `zn-so-${rand.toLowerCase()}`,
  email: `zn-so-${rand.toLowerCase()}@example.com`,
  // Generated at run time: secret scanners flag a committed password-shaped literal. "Aa1" meets the password policy.
  password: `Aa1${generateRandmString(12)}`,
  firstName: 'Jane',
  lastName: `Doe ${rand}`,
  coreClaims: ['eforms_read', 'cases_read', 'case_read'],
  pluginClaims: { 'eform-backend-configuration-plugin': ['backend_configuration_plugin_access', 'properties_get'] },
  redirectLink: '/plugins/backend-configuration-pn/files',
};

/** LocationModule (Microting.EformBackendConfigurationBase) and PropertyLocationKind.Stable. */
const MODULE_COMPLIANCE = 1;
const MODULE_TAIL_BITE = 2;
const KIND_STABLE = 1;

const TAIL_BITE_API = '/api/backend-configuration-pn/tail-bite';
const MODULES_REFUSED = 'Modulet bruger stadig området, så det kan ikke fjernes.';
const SHARED_NOTICE = 'Området bruges også i Compliance. Omdøb eller slet det under Ejendomme › Områder.';

const BC_DB = customerDatabase('eform-backend-configuration-plugin');
const SDK_DB = customerDatabase('SDK');

let propertyId = 0;
let managerSiteId = 0;
/** The seeded worker's SDK Id: the teardown restores that row only, never every row with the admin's address. */
let workerId = 0;
/** Set by the tests in order: the Halebid stable and its pen, and the Compliance area made through the API. */
let stableId = 0;
let penId = 0;
let complianceAreaId = 0;

function modulesApi(id: number): string {
  return `${MODULE_API}/shared-locations/${id}/modules`;
}

/** The live Halebid area `name` of the property, as the Halebid page's own tree lists it. */
async function halebidAreaId(page: Page, name: string): Promise<number> {
  const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
  const tree = await callOk(page.request, 'GET', `${TAIL_BITE_API}/properties/${propertyId}/tree`, token,
    `reading the Halebid tree of ${property.name}`);
  const area = (tree.model?.locations ?? []).find((l: any) => l.name === name && !l.removed);
  expect(area?.id, `the Halebid tree lists ${name}`).toBeGreaterThan(0);
  return area.id;
}

/** Adds a child below the selected Halebid area through the Halebid page and returns its id. */
async function addHalebidArea(page: Page, tailBite: TailBitePage, parent: string,
  name: string): Promise<number> {
  await tailBite.selectLocation(parent);
  await page.locator('#tailBiteAddChildBtn').click({ timeout: UI_TIMEOUT });
  await tailBite.expectApi('POST', /^\/locations$/, () => tailBite.answerTextDialog(name));
  await expect(tailBite.locationRow(name), `${name} is listed on the Halebid page`).toHaveCount(1, { timeout: API_TIMEOUT });
  return halebidAreaId(page, name);
}

/**
 * Opens "Planlægning" on the property and clicks "Områder", which opens the property card on "Stalde og områder" (P3);
 * returns its table (EM-4) once the areas are read.
 */
async function openAreasPage(page: Page) {
  await openPlanning(page, propertyId, property.name);
  const tree = waitForApiResponse(page, `GET the places of ${property.name}`,
    r => isApi(r, 'GET', propertyLocationsApi(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(tree);
  await page.locator('#compliancePlanningLocationsBtn').click({ timeout: UI_TIMEOUT });
  await expect(page.locator('#compliancePropertyCardName')).toHaveText(property.name, { timeout: UI_TIMEOUT });
  // P3: "Områder" opens the property card on "Stalde og områder" (Skallen's table since EM-4).
  await okBody(await tree, 'the places');
  const areas = page.locator('app-compliance-property-areas-tab');
  await expect(areas.locator('#compliancePropertyCardAreasTable')).toBeVisible({ timeout: UI_TIMEOUT });
  return areas;
}

/** Clicks a "Bruges i" box, waits for the page's reread of the tree after it, and returns the modules route's answer. */
async function clickModuleBox(page: Page, areas: Locator, areaId: number, module: number) {
  const put = waitForApiResponse(page, `PUT shared-locations/${areaId}/modules`,
    r => isApi(r, 'PUT', modulesApi(areaId)), API_TIMEOUT);
  const reread = waitForApiResponse(page, 'GET the places after the "Bruges i" change',
    r => isApi(r, 'GET', propertyLocationsApi(propertyId)), API_TIMEOUT);
  ignoreUnhandledRejections(put, reread);
  // click, not check/uncheck: a refused change puts the box back, which check() would report as its own failure.
  await areas.locator(`#compliancePropertyAreasModule-${areaId}-${module}`).click({ timeout: UI_TIMEOUT });
  const response = await put;
  await reread;
  return response;
}

test.describe('Shared areas, switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);

      const properties = new BackendConfigurationPropertiesPage(page);
      await properties.goToProperties();
      await properties.createProperty(property);
      const workers = new BackendConfigurationPropertyWorkersPage(page);
      await workers.goToPropertyWorkers();
      await workers.create(worker);
      await expect(workers.workerRow(workerName)).toHaveCount(1, { timeout: API_TIMEOUT });

      // Both addresses are generated from hex and hyphens (the admin's is the CI login), so they are safe inside SQL.
      expect(worker.workerEmail).toMatch(/^[a-z0-9.@-]+$/);
      expect(ADMIN_EMAIL).toMatch(/^[A-Za-z0-9.@_-]+$/);
      // The id is read before the address changes, so the teardown can always put the worker's own address back.
      const id = await runMariadbSql(
        `SELECT Id FROM Workers WHERE Email = '${worker.workerEmail}' AND WorkflowState <> 'removed'`,
        'read the seeded worker id', SDK_DB);
      workerId = Number(id.trim());
      expect(Number.isInteger(workerId) && workerId > 0, `the seeded worker's id (${id.trim()})`).toBe(true);
      await runMariadbSql(`UPDATE Workers SET Email = '${ADMIN_EMAIL}' WHERE Id = ${workerId}`,
        'map the admin login to the seeded worker', SDK_DB);
      const mapped = await runMariadbSql(
        `SELECT COUNT(*) FROM Workers WHERE Email = '${ADMIN_EMAIL}' AND WorkflowState <> 'removed'`,
        'count workers with the admin email', SDK_DB);
      // More than one would make every Halebid call refuse the caller as ambiguous.
      expect(mapped.trim()).toBe('1');

      await properties.goToProperties();
      await properties.getRowObjectByName(property.name).setTailBite(true);

      // The worker becomes a Halebid manager of the property: the writes below need one.
      const tailBite = new TailBitePage(page);
      await workers.goToPropertyWorkers();
      await page.locator('#tailBiteManagersBtn').click({ timeout: UI_TIMEOUT });
      await tailBite.pick('tailBiteManagersProperty', property.name);
      const row = page.locator('[id^="tailBiteManagerRow-"]').filter({ hasText: workerName });
      await expect(row).toHaveCount(1, { timeout: API_TIMEOUT });
      await tailBite.expectApi('PUT', /^\/property-workers\/\d+\/manager$/,
        () => row.locator('mat-slide-toggle button').click({ timeout: UI_TIMEOUT }));
      await expect(row.locator('mat-slide-toggle button[role="switch"]'))
        .toHaveAttribute('aria-checked', 'true', { timeout: UI_TIMEOUT });
      await page.locator('#tailBiteManagersCloseBtn').click({ timeout: UI_TIMEOUT });

      propertyId = await propertyIdByName(page.request, token, property.name);
      const assignable = await callOk(page.request, 'GET', `${TAIL_BITE_API}/properties/${propertyId}/assignable-workers`,
        token, `reading the Halebid workers of ${property.name}`);
      managerSiteId = (assignable.model ?? []).find((w: any) => w.name === workerName)?.siteId ?? 0;
      expect(managerSiteId, 'the manager has an SDK site').toBeGreaterThan(0);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    try {
      // The worker keeps its own address again: the admin login must not stay a worker for the specs that follow.
      if (workerId > 0) {
        await runMariadbSql(`UPDATE Workers SET Email = '${worker.workerEmail}' WHERE Id = ${workerId}`,
          'give the seeded worker its address back', SDK_DB);
      }
    } finally {
      // A fresh token: the setup's has long expired. Asserted, not logged: a tenant that cannot turn the module off
      // is a defect.
      const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(request, token, false);
      // The user and group are only test data: logged, never thrown. The property, worker and areas stay: no later
      // spec of the shard reads them, and the module is off for those that follow.
      try {
        const users = await callOk(request, 'POST', '/api/admin/get-users', token, 'listing users', {
          data: { sort: 'Id', isSortDsc: true, pageIndex: 0, pageSize: 10000, offset: 0 },
        });
        const user = (users.model?.entities ?? []).find((u: any) => u.email === plainUser.email);
        if (user) {
          await callOk(request, 'GET', `/api/admin/delete-user/${user.id}`, token, `deleting ${plainUser.email}`);
        }
        const groups = await callOk(request, 'POST', '/api/security/groups/index', token, 'listing security groups', {
          data: { sort: 'Id', nameFilter: plainUser.groupName, pageIndex: 0, pageSize: 100, isSortDsc: false, offset: 0 },
        });
        const group = (groups.model?.entities ?? []).find((g: any) => g.groupName === plainUser.groupName);
        if (group) {
          await callOk(request, 'DELETE', `/api/security/groups/${group.id}`, token, `deleting ${plainUser.groupName}`);
        }
      } catch (err: any) {
        console.log(`zn shared areas cleanup of ${plainUser.email} (non-fatal): ${err?.message ?? err}`);
      }
    }
  });

  test.describe('as the admin', () => {
    test.beforeEach(async ({ page }) => {
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
    });

    test('"Områder" lists a Halebid stable made on the Halebid page beside the Compliance areas, with Halebid ticked',
      async ({ page }) => {
        test.setTimeout(BUDGET.UI_TEST);
        const tailBite = new TailBitePage(page);
        await tailBite.goto('locations', property.name);
        // Switching Halebid on made the root, named after the property.
        await expect(tailBite.locationRow(property.name)).toHaveCount(1, { timeout: API_TIMEOUT });
        stableId = await addHalebidArea(page, tailBite, property.name, STABLE);
        penId = await addHalebidArea(page, tailBite, STABLE, PEN);

        // A Compliance area, made through part 3's route (the one "+ Nyt sted" calls).
        const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
        const created = await callOk(page.request, 'POST', propertyLocationsApi(propertyId), token,
          `adding the Compliance area ${COMPLIANCE_AREA}`,
          { data: { parentId: null, kind: KIND_STABLE, name: COMPLIANCE_AREA } });
        complianceAreaId = created.model;
        expect(complianceAreaId, 'the Compliance area has an id').toBeGreaterThan(0);

        const areas = await openAreasPage(page);
        const table = areas.locator('#compliancePropertyCardAreasTable');
        const rowOf = (id: number) => table.locator(`tbody tr[data-location-id="${id}"]`);
        await expect(rowOf(complianceAreaId).locator('.location-name')).toHaveValue(COMPLIANCE_AREA, { timeout: UI_TIMEOUT });
        await expect(rowOf(stableId).locator('.location-name'), 'the Halebid stable is listed').toHaveValue(STABLE,
          { timeout: UI_TIMEOUT });
        await expect(rowOf(penId).locator('.location-name'), 'its pen is listed below it').toHaveValue(PEN,
          { timeout: UI_TIMEOUT });

        // "Bruges i": Halebid ticked on the stable, Compliance ticked on the Compliance area.
        await expect(areas.locator(`#compliancePropertyAreasModule-${stableId}-${MODULE_TAIL_BITE}`),
          'Halebid is ticked on the Halebid stable').toBeChecked({ timeout: UI_TIMEOUT });
        await expect(areas.locator(`#compliancePropertyAreasModule-${stableId}-${MODULE_COMPLIANCE}`),
          'Compliance is offered, not ticked, on the Halebid stable').not.toBeChecked({ timeout: UI_TIMEOUT });
        await expect(areas.locator(`#compliancePropertyAreasModule-${complianceAreaId}-${MODULE_COMPLIANCE}`),
          'Compliance is ticked on the Compliance area').toBeChecked({ timeout: UI_TIMEOUT });
        await expect(areas.locator(`#compliancePropertyAreasModule-${complianceAreaId}-${MODULE_TAIL_BITE}`),
          'Halebid is offered, not ticked, on the Compliance area').not.toBeChecked({ timeout: UI_TIMEOUT });
      });

    test('ticking Compliance on the Halebid stable makes the Halebid page say "Området bruges også i Compliance…"',
      async ({ page }) => {
        expect(stableId, 'the first test made the Halebid stable').toBeGreaterThan(0);
        test.setTimeout(BUDGET.UI_TEST);
        const areas = await openAreasPage(page);
        const response = await clickModuleBox(page, areas, stableId, MODULE_COMPLIANCE);
        await okBody(response, `ticking Compliance on ${STABLE}`);
        await expect(areas.locator(`#compliancePropertyAreasModule-${stableId}-${MODULE_COMPLIANCE}`))
          .toBeChecked({ timeout: UI_TIMEOUT });

        const tailBite = new TailBitePage(page);
        await tailBite.goto('locations', property.name);
        await tailBite.selectLocation(STABLE);
        await expect(page.locator('#tailBiteSharedNotice'), 'the Halebid page names the other module')
          .toHaveText(SHARED_NOTICE, { timeout: UI_TIMEOUT });
        await expect(page.locator('#tailBiteRenameBtn'), 'a shared area is renamed under "Områder" only')
          .toBeDisabled({ timeout: UI_TIMEOUT });
      });

    test('unticking Halebid on a pen with a registration shows "Modulet bruger stadig området, så det kan ikke fjernes."',
      async ({ page }) => {
        expect(penId, 'the first test made the pen').toBeGreaterThan(0);
        test.setTimeout(BUDGET.UI_TEST);
        // One registration on the pen, inserted as za/tail-bite-web-admin.spec.ts does: registrations only come from
        // the app over gRPC, which this shard has no client for. The ids are integers read from the API above.
        expect(Number.isInteger(propertyId), 'the property id is an integer').toBe(true);
        expect(Number.isInteger(managerSiteId), 'the manager site id is an integer').toBe(true);
        expect(Number.isInteger(penId), 'the pen id is an integer').toBe(true);
        const base = "@now, @now, 'created', 0, 0, 1";
        await runMariadbSql(`
          SET @now = UTC_TIMESTAMP(6);
          INSERT INTO TailBiteRegistrations (PropertyId, SiteId, RegisteredAt, ReceivedAt, EffectiveAt, ClientUuid,
              CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
            VALUES (${propertyId}, ${managerSiteId}, @now - INTERVAL 1 HOUR, @now - INTERVAL 1 HOUR, @now - INTERVAL 1 HOUR, UUID(), ${base});
          SET @r = LAST_INSERT_ID();
          INSERT INTO TailBiteRegistrationLocations (RegistrationId, PropertyLocationId, MinorCount, SevereCount, CountUnknown,
              CreatedAt, UpdatedAt, WorkflowState, CreatedByUserId, UpdatedByUserId, Version)
            VALUES (@r, ${penId}, 1, 0, 0, ${base});`, 'seed a registration on the pen', BC_DB);

        const areas = await openAreasPage(page);
        // A pen must keep one module, so Compliance is ticked first (its parent has it since the test before).
        const ticked = await clickModuleBox(page, areas, penId, MODULE_COMPLIANCE);
        await okBody(ticked, `ticking Compliance on ${PEN}`);
        await expect(areas.locator(`#compliancePropertyAreasModule-${penId}-${MODULE_COMPLIANCE}`))
          .toBeChecked({ timeout: UI_TIMEOUT });

        const refused = await clickModuleBox(page, areas, penId, MODULE_TAIL_BITE);
        // A refusal is HTTP 200 with success false, so the host keeps the message.
        expect(refused.status(), 'a refused change answers HTTP 200').toBe(200);
        const body = await refused.json();
        expect(body.success, 'the untick is refused').toBe(false);
        expect(body.message).toBe(MODULES_REFUSED);
        await expect(areas.locator('#compliancePropertyCardAreasError'), 'the page shows the server\'s text')
          .toHaveText(MODULES_REFUSED, { timeout: UI_TIMEOUT });
        await expect(areas.locator(`#compliancePropertyAreasModule-${penId}-${MODULE_TAIL_BITE}`),
          'Halebid stays ticked on the pen').toBeChecked({ timeout: UI_TIMEOUT });
      });
  });

  test('a non-admin cannot reach the modules route', async ({ request }) => {
    test.setTimeout(BUDGET.NON_ADMIN);
    expect(stableId, 'the first test made the Halebid stable').toBeGreaterThan(0);
    const adminToken = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await createUserInNewGroup(request, adminToken, plainUser);
    const userToken = await apiToken(request, plainUser.email, plainUser.password);
    // The route is admin only: a real area and a body that would change it (drop Compliance) if an admin sent it, so only the role refuses it.
    await call(request, 'PUT', modulesApi(stableId), userToken,
      `PUT shared-locations/${stableId}/modules as a non-admin`,
      { data: { modules: [MODULE_TAIL_BITE] }, status: 403 });
    // Nothing changed: the admin still reads the stable with both modules.
    const tree = await callOk(request, 'GET', propertyLocationsApi(propertyId), adminToken, 'reading the places');
    const stable = (tree.model ?? []).find((a: any) => a.id === stableId);
    expect(stable?.modules, 'the stable keeps both modules').toEqual([MODULE_COMPLIANCE, MODULE_TAIL_BITE]);
  });
});
