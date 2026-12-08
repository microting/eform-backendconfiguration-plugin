import { test, expect, Page } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import * as path from 'path';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage } from '../BackendConfigurationAdhoc.page';
import { customerDatabase, runMariadbSql } from '../db-helpers';

/**
 * Adhoc overblik — NON-ADMIN access under enforcement (Adhoc M6, decision D-3,
 * spec §7.4 / §6.3, WS-F #1572).
 *
 * With `BackendConfigurationSettings:AdhocAccessEnforced = true` a web user
 * reaches Adhoc only with a role: tenant admin, the `adhoc_enable` claim
 * ("Web Adhoc user", every property), a Leder site, or a property of their
 * own site. Two plain `user`-role accounts in two security groups prove both
 * halves:
 *
 *   1. GRANTED - the group's plugin claims include `adhoc_enable`: the user
 *      sees the admin-seeded task on a property they are not assigned to,
 *      opens its photo, and stays signed in.
 *   2. REFUSED - the same claims without `adhoc_enable`, no site, no
 *      property: `AdhocAccessFilter` answers 403 on every Adhoc route; after
 *      the global HttpErrorInterceptor's token refresh + retry, the genuine
 *      403 reaches the page, which shows "Ingen adgang til Adhoc"
 *      (`#adhoc-no-access`) instead of the table - and the session survives.
 *
 * The switch is flipped by SQL (`seed:`) and set back in `afterAll`, because
 * shard `z` shares one database across its specs. It is read per request
 * (`AdhocSettings.IsAccessEnforcedAsync`), so no restart is needed.
 *
 * `loginViaApi`/`loginAs`/`setupNonAdminUser` derive from
 * `r/property-workers-nonadmin-no-logout.spec.ts`; `setupNonAdminUser` takes
 * the extra plugin claims, so the two accounts differ in `adhoc_enable` only.
 * Neither account is a device user, so neither has an SDK site or a
 * `PropertyWorkers` row.
 *
 * Shard `z` does NOT load the shard-a DB dump, so this file is
 * `describe.serial` with `seed:` tests first, like every other `z` spec.
 */
const BASE_URL = 'http://localhost:4200';
const USER_PASSWORD = 'Secret_password_2026!';
// Every sidebar wait/click in `goToAdhocAsNonAdmin` is bounded by this.
// `playwright.config.ts` declares no `actionTimeout`, so an unbounded click
// would inherit `test.setTimeout(300000)` and hang the shard for 15 minutes.
const SIDEBAR_TIMEOUT = 30000;
const rand = generateRandmString(8).toLowerCase();

// Re-uses the existing image fixture (the drawer's file input is
// `accept="image/*"`); there is no adhoc-specific fixture tree, and
// `p/calendar-copy.spec.ts` / `w/calendar-attachments*.spec.ts` already
// resolve this same directory from other shards.
const PHOTO_FIXTURE = path.resolve(__dirname, '../fixtures/calendar-attachments/sample.png');

const property = {
  name: `adhoc-na-${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '4444444',
};
const taskTitle = `Adhoc-NonAdmin-Task-${rand}`;
const ENFORCED_SETTING = 'BackendConfigurationSettings:AdhocAccessEnforced';
const BC_DB = customerDatabase('eform-backend-configuration-plugin');

/** Sets AdhocAccessEnforced: one row, replaced (a duplicate Name would break the host's settings load). */
async function setAccessEnforced(on: boolean): Promise<void> {
  await runMariadbSql(
    `DELETE FROM PluginConfigurationValues WHERE Name='${ENFORCED_SETTING}';
     INSERT INTO PluginConfigurationValues (Name, Value, CreatedAt, UpdatedAt, Version, WorkflowState, CreatedByUserId, UpdatedByUserId)
     VALUES ('${ENFORCED_SETTING}', '${on ? 'true' : 'false'}', UTC_TIMESTAMP(), UTC_TIMESTAMP(), 1, 'created', 1, 1);`,
    `set ${ENFORCED_SETTING} to ${on}`,
    BC_DB,
  );
}

async function loginViaApi(page: Page, email: string, password: string): Promise<string> {
  const res = await page.request.post(`${BASE_URL}/api/auth/token`, {
    form: { username: email, password: password, grant_type: 'password' },
  });
  const json = await res.json();
  return json?.model?.accessToken || '';
}

async function loginAs(page: Page, email: string, password: string): Promise<void> {
  const loginBtn = page.locator('#loginBtn');
  await loginBtn.waitFor({ state: 'visible', timeout: 60000 });
  await page.locator('#username').fill(email);
  await page.locator('#password').fill(password);
  const loginResponsePromise = page.waitForResponse(
    (r) => r.url().includes('/api/auth/token'),
    { timeout: 30000 },
  ).catch(() => null);
  await loginBtn.click();
  await loginResponsePromise;
  // Wait for the post-login redirect to leave /auth (group redirectLink).
  await page.waitForURL((url) => !url.pathname.startsWith('/auth'), { timeout: 20000 })
    .catch(() => console.log(`loginAs ${email}: still on ${page.url()}`));
  await page.waitForTimeout(1000);
}

/**
 * Creates a security group with core device-users + tags permissions and
 * plugin access to backend-configuration + time-planning, plus
 * `extraBackendClaims`, then a non-admin web user in that group. All via
 * admin API calls. Returns the created user's email. The two accounts of this
 * suite differ only in `extraBackendClaims` (`adhoc_enable` or nothing).
 */
async function setupNonAdminUser(page: Page, rand: string, label: string, extraBackendClaims: string[]): Promise<string> {
  const token = await loginViaApi(page, 'admin@admin.com', 'secretpassword');
  const headers = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
  const groupName = `adhoc-${label}-${rand}`;
  const userEmail = `adhoc${label}-${rand}@test.com`;

  // 1. Security group
  await page.request.post(`${BASE_URL}/api/security/groups`, {
    headers, data: { userIds: [], name: groupName },
  });
  const indexRes = await page.request.post(`${BASE_URL}/api/security/groups/index`, {
    headers,
    data: { sort: 'Id', nameFilter: groupName, pageIndex: 0, pageSize: 100, isSortDsc: false, offset: 0 },
  });
  const groups = (await indexRes.json())?.model?.entities || [];
  const groupId = groups.find((g: any) => g.groupName === groupName)?.id || 0;
  expect(groupId).toBeGreaterThan(0);

  // 2. Core permissions: device users (page access + create/edit) and eForm
  //    tags (create/edit/assign tags) — the affected customer group's set.
  const coreClaims = [
    'device_users_read', 'device_users_create', 'device_users_update',
    'eforms_read_tags', 'eforms_update_tags',
    'eforms_read', 'cases_read', 'case_read',
  ];
  const permsRes = await page.request.get(`${BASE_URL}/api/security/permissions/${groupId}`, { headers });
  const permTypes = (await permsRes.json())?.model?.permissionTypes || [];
  const permissions: any[] = [];
  for (const pt of permTypes) {
    for (const p of pt.permissions || []) {
      permissions.push({ ...p, isEnabled: p.isEnabled || coreClaims.includes(p.claimName) });
    }
  }
  await page.request.put(`${BASE_URL}/api/security/permissions`, {
    headers, data: { groupId, permissions },
  });

  // Land non-admin logins directly on the property-workers page. Ad-hoc is
  // reached from there via the sidebar (see the suite header) — this
  // redirect is deliberately NOT pointed at adhoc-tasks, so the sidebar
  // navigation, not the landing page, is what proves the route is open.
  await page.request.put(`${BASE_URL}/api/security/groups/settings`, {
    headers,
    data: { id: groupId, redirectLink: '/plugins/backend-configuration-pn/property-workers' },
  });

  // 3. Plugin permissions: backend-configuration + time-planning access, plus
  //    the suite's extra backend claims (`adhoc_enable` for the granted user).
  const pluginsRes = await page.request.get(
    `${BASE_URL}/api/plugins-management/installed?sort=id&isSortDsc=true&pageSize=1000&pageIndex=0&offset=0`,
    { headers },
  );
  const plugins = (await pluginsRes.json())?.model?.pluginsList || [];
  const wantedPluginClaims: Record<string, string[]> = {
    'eform-backend-configuration-plugin': [
      'backend_configuration_plugin_access', 'properties_get',
      'time_registration_enable', 'task_management_enable', 'document_management_enable',
      ...extraBackendClaims,
    ],
    'eform-angular-time-planning-plugin': [
      'time_planning_plugin_access', 'time_planning_flex_get', 'time_planning_working_hours_get',
    ],
  };
  for (const plugin of plugins) {
    const wanted = wantedPluginClaims[plugin.pluginId];
    if (!wanted) continue;
    const permUrl = `${BASE_URL}/api/plugins-permissions/group-permissions/${plugin.id}`;
    const currentPerms = (await (await page.request.get(permUrl, { headers })).json())?.model || [];
    const permIdMap: Record<string, number> = {};
    for (const gp of currentPerms) {
      for (const perm of gp.permissions || []) {
        permIdMap[perm.claimName] = perm.permissionId;
      }
    }
    const pluginPerms = wanted.map((claimName, i) => ({
      isEnabled: true,
      claimName,
      permissionId: permIdMap[claimName] || i + 1,
      permissionName: claimName,
    }));
    await page.request.put(permUrl, { headers, data: [{ permissions: pluginPerms, groupId }] });
  }

  // 4. Non-admin user in that group.
  const createUserRes = await page.request.post(`${BASE_URL}/api/admin/create-user`, {
    headers,
    data: {
      id: 0,
      firstName: `Adhoc${label}${rand}`,
      lastName: 'NonAdmin',
      userName: userEmail,
      email: userEmail,
      password: USER_PASSWORD,
      passwordConfimation: USER_PASSWORD,
      role: 'user',
      groupId,
      isDeviceUser: false,
    },
  });
  const createUserJson = await createUserRes.json().catch(() => null);
  console.log(`create-user ${userEmail}: status=${createUserRes.status()} success=${createUserJson?.success}`);
  expect(createUserJson?.success).toBe(true);

  return userEmail;
}

/**
 * Navigates an ALREADY-LOGGED-IN non-admin session to "Adhoc overblik".
 *
 * Preferred path is the SIDEBAR (spec 4.2): an in-app navigation, so the SPA
 * never re-bootstraps with the ad-hoc URL as its INITIAL navigation. But
 * whether the plugin sidebar renders for THIS claims set is not settled:
 * every backend-configuration menu item is seeded with `Permissions = []`
 * (`EformBackendConfigurationPlugin.cs` `GetNavigationMenu`) and the
 * front-end only hides a leaf whose guard list is non-empty
 * (`navigation.component.html` `checkGuards`), yet `MenuService`
 * `GetCurrentUserMenu` ALSO filters server-side for non-admins
 * (`FilterMenuForUser`), where a plugin item survives only when it has no
 * `MenuItemSecurityGroups` rows or one of them is this user's group - a DB
 * state this spec does not control. `r/property-workers-nonadmin-no-logout.
 * spec.ts:233-235` records the sidebar as ABSENT for exactly this fixture.
 *
 * `playwright.config.ts` sets no `actionTimeout`, so an unbounded `.click()`
 * on an entry that never appears would burn the whole
 * `test.setTimeout(300000)` - 15 minutes of shard-`z` hang per test. Hence:
 * bounded waits, then a direct `page.goto` fallback. The fallback is safe
 * because `adhoc-tasks` is `canActivate: [AuthGuard]` now - the same reason
 * `q/calendar-admin-gating.spec.ts` navigates its non-admin to `/calendar`
 * with a plain `page.goto`.
 *
 * Either way the load-bearing proof is unchanged: the ROUTE must ACTIVATE.
 * If `PermissionGuard` + `adhoc_enable` came back, the cancelled navigation
 * would leave a blank shell and the `#main-list-view` wait below would fail.
 *
 * CALLERS MUST have taken their positive app-shell assertion
 * (`#sign-out-dropdown`) BEFORE calling this - see the suite header.
 */
async function goToAdhocAsNonAdmin(
  page: Page,
  adhocPage: BackendConfigurationAdhocPage,
): Promise<void> {
  const pluginEntry = adhocPage.backendConfigurationPnButton();
  const adhocEntry = adhocPage.backendConfigurationPnAdhocButton();
  try {
    if (!(await adhocEntry.isVisible())) {
      await pluginEntry.waitFor({ state: 'visible', timeout: SIDEBAR_TIMEOUT });
      await pluginEntry.click({ timeout: SIDEBAR_TIMEOUT });
    }
    await adhocEntry.waitFor({ state: 'visible', timeout: SIDEBAR_TIMEOUT });
    await adhocEntry.click({ timeout: SIDEBAR_TIMEOUT });
  } catch (error) {
    // Sidebar unusable for this claims set - say so loudly, then take the
    // URL. This must NOT swallow a guard regression: the wait below is what
    // proves the route opened.
    console.log(
      `sidebar ad-hoc entry not usable for this non-admin (${(error as Error).message.split('\n')[0]}) - falling back to direct URL`,
    );
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/adhoc-tasks`);
  }
  await adhocPage.mainListView().waitFor({ state: 'visible', timeout: 30000 });
}

test.describe.serial('Adhoc overblik — non-admin access under enforcement', () => {
  let grantedEmail = '';
  let refusedEmail = '';

  // Shard `z` shares the database: whatever happens above, leave the switch off.
  test.afterAll(async () => {
    await setAccessEnforced(false);
  });

  // =======================================================================
  // Seed 1 (ADMIN) — property + one ad-hoc task on it + one photo.
  // =======================================================================
  test('seed: property, one ad-hoc task and a photo on it (as admin)', async ({ page }) => {
    test.setTimeout(300000);
    await page.goto(BASE_URL);
    await loginAs(page, 'admin@admin.com', 'secretpassword');
    await page.locator('#newEFormBtn').waitFor({ state: 'visible', timeout: 120000 });

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);

    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.goToAdhoc();

    await adhocPage.openNewTask();
    await adhocPage.selectDrawerProperty(property.name);
    await fillInDialog(page, adhocPage.drawerTitleInput(), taskTitle);
    await adhocPage.saveDrawer(true);
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });

    // The photo is attached in EDIT mode rather than queued during create:
    // edit-mode selection uploads immediately
    // (`adhoc-task-drawer.component.ts` `onFilesSelected`), so the POST can
    // be awaited and asserted here instead of racing the post-create
    // queued-upload chain.
    await adhocPage.openRowMenu(taskTitle);
    await adhocPage.editMenuItem().click();
    await adhocPage.drawerRoot().waitFor({ state: 'visible', timeout: 15000 });

    const uploadResponsePromise = page.waitForResponse(
      (r) => /\/api\/backend-configuration-pn\/adhoc\/\d+\/photos$/.test(r.url())
        && r.request().method() === 'POST',
      { timeout: 60000 },
    );
    await adhocPage.photoUploadInput().setInputFiles(PHOTO_FIXTURE);
    const uploadResponse = await uploadResponsePromise;
    expect(uploadResponse.status()).toBe(200);
    // The API reports failures as HTTP 200 with success: false; without this a
    // failed upload only surfaced later as a missing thumbnail.
    expect((await uploadResponse.json()).success).toBe(true);

    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: 20000 });
    await adhocPage.saveDrawer();
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 15000 });
  });

  // =======================================================================
  // Seed 2 (ADMIN) — two `user`-role accounts that differ only in
  // `adhoc_enable`; then enforcement on.
  // =======================================================================
  test('seed: granted and refused users, enforcement on (as admin)', async ({ page }) => {
    test.setTimeout(300000);
    await page.goto(BASE_URL);
    await loginAs(page, 'admin@admin.com', 'secretpassword');
    await page.locator('#newEFormBtn').waitFor({ state: 'visible', timeout: 120000 });

    grantedEmail = await setupNonAdminUser(page, rand, 'granted', ['adhoc_enable']);
    refusedEmail = await setupNonAdminUser(page, rand, 'refused', []);
    expect(grantedEmail).not.toBe('');
    expect(refusedEmail).not.toBe('');

    await setAccessEnforced(true);
    const value = await runMariadbSql(
      `SELECT Value FROM PluginConfigurationValues WHERE Name='${ENFORCED_SETTING}';`,
      `read ${ENFORCED_SETTING}`,
      BC_DB,
    );
    expect(value.trim()).toBe('true');
  });

  test('granted user (adhoc_enable) sees the task and its photo, no logout', async ({ page }) => {
    test.setTimeout(300000);
    expect(grantedEmail).not.toBe('');

    // Collect EVERY photo-endpoint response for the whole test: the
    // thumbnail's `authImage` pipe fetches the same guarded URL when the
    // drawer opens, before the click below, so a 403 there would end the
    // session before the explicit open ever happened.
    const photoStatuses: number[] = [];
    page.on('response', (r) => {
      if (r.url().includes('/api/backend-configuration-pn/adhoc/photos/')) {
        photoStatuses.push(r.status());
      }
    });

    await page.goto(BASE_URL);
    await loginAs(page, grantedEmail, USER_PASSWORD);
    expect(page.url()).not.toContain('/auth');
    await expect(page.locator('#sign-out-dropdown')).toBeVisible();

    const adhocPage = new BackendConfigurationAdhocPage(page);
    await goToAdhocAsNonAdmin(page, adhocPage);
    await adhocPage.search(taskTitle);
    // The admin-seeded task on a property this user is not assigned to: the
    // claim gives the Web Adhoc role on every property (§6.2).
    await expect(adhocPage.row(taskTitle)).toBeVisible({ timeout: 20000 });
    await expect(adhocPage.columnCell(taskTitle, 'propertyName')).toContainText(property.name);
    await expect(page.locator('#adhoc-no-access')).toHaveCount(0);

    // Open the task read-only (row menu → "Vis"), then click the thumbnail,
    // which fetches every photo blob through `GET .../adhoc/photos/{id}`.
    await adhocPage.openRowMenu(taskTitle);
    await adhocPage.viewMenuItem().click();
    await adhocPage.drawerRoot().waitFor({ state: 'visible', timeout: 20000 });
    await expect(adhocPage.photoThumbs()).toHaveCount(1, { timeout: 20000 });

    const photoResponsePromise = page.waitForResponse(
      (r) => r.url().includes('/api/backend-configuration-pn/adhoc/photos/')
        && r.request().method() === 'GET',
      { timeout: 60000 },
    );
    await adhocPage.photoThumbs().first().click();
    const photoResponse = await photoResponsePromise;

    // What this test exists to prove (spec §4.2 step 5) is that opening a photo
    // does not end the session: `GET .../adhoc/photos/{id}` is the plugin's only
    // `Forbid()`, and the global HttpErrorInterceptor escalates any 401/403 into
    // `logout()`. The read must also succeed: with S3 off, as in CI, photos are
    // stored locally (`LocalAdhocPhotoStorage`), so the blob comes back.
    expect(photoResponse.status()).toBe(200);

    // Give the interceptor's 403 path (refresh token → retry → logout →
    // router.navigate(['/auth'])) more than enough time to fire if the
    // endpoint had forbidden the read.
    await page.waitForTimeout(5000);

    // Every photo fetch, the thumbnail's own included, answered without error.
    expect(photoStatuses.filter((s) => s >= 400)).toEqual([]);
    expect(page.url()).not.toContain('/auth');
    await expect(page.locator('#sign-out-dropdown')).toBeVisible();

    // Hard proof the session survived rather than merely the URL: `logout()`
    // resets the auth store to `authInitialState` (accessToken ''), and
    // `AuthSyncStorageService` mirrors that state into localStorage['auth'].
    const accessTokenAfter = await page.evaluate(() => {
      try {
        return JSON.parse(localStorage.getItem('auth') ?? '{}')?.token?.accessToken ?? '';
      } catch {
        return '';
      }
    });
    expect(accessTokenAfter).not.toBe('');
  });

  // =======================================================================
  // The refused user: no claim, no site, no property → 403 → empty state.
  // =======================================================================
  test('refused user (no claim, no site) sees "Ingen adgang til Adhoc" and stays signed in', async ({ page }) => {
    test.setTimeout(300000);
    expect(refusedEmail).not.toBe('');

    const indexStatuses: number[] = [];
    page.on('response', (r) => {
      if (r.url().endsWith('/api/backend-configuration-pn/adhoc/index')) {
        indexStatuses.push(r.status());
      }
    });

    await page.goto(BASE_URL);
    await loginAs(page, refusedEmail, USER_PASSWORD);
    expect(page.url()).not.toContain('/auth');
    // Positive app-shell assertion before navigating (see the suite header).
    await expect(page.locator('#sign-out-dropdown')).toBeVisible();

    // The route itself is AuthGuard-only, so a direct URL is fine; the
    // refusal comes from the API.
    await page.goto(`${BASE_URL}/plugins/backend-configuration-pn/adhoc-tasks`);
    await expect(page.locator('#adhoc-no-access')).toBeVisible({ timeout: 30000 });
    // Danish for a da user, English otherwise: the key is 'No access to Adhoc' (i18n/da.ts, enUS.ts).
    await expect(page.locator('#adhoc-no-access')).toContainText(/Ingen adgang til Adhoc|No access to Adhoc/);
    await expect(page.locator('#main-list-view')).toHaveCount(0);
    expect(indexStatuses).toContain(403);

    // The session survived the 403 (the interceptor refreshes, retries and
    // then hands the genuine 403 to the page instead of signing out).
    expect(page.url()).not.toContain('/auth');
    await expect(page.locator('#sign-out-dropdown')).toBeVisible();
    const accessTokenAfter = await page.evaluate(() => {
      try {
        return JSON.parse(localStorage.getItem('auth') ?? '{}')?.token?.accessToken ?? '';
      } catch {
        return '';
      }
    });
    expect(accessTokenAfter).not.toBe('');
  });
});
