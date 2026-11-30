# E2E compliance history under skipCloudDeploy — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Run the whole Playwright suite with `skipCloudDeploy=true` (PR 1). Then add a
shared fixture that creates real past compliance history through the UI, plus four
scenario specs: #1531, overdue rows, percentage and band, done-late (PR 2).

**Architecture:** CI sets the SDK setting before the app container restarts. The
fixture builds a property, a worker, an eForm with no mandatory fields, and a weekly
calendar task. It switches the task to that eForm ("Skift eForm") and moves it back
in time ("Skift startdato"). Production code (`EnsureComplianceForOccurrenceAsync`)
then writes the overdue rows. Completion goes through the Detaljer complete dialog.

**Tech Stack:** Playwright (TypeScript), GitHub Actions, MariaDB in Docker.

**Spec:** `docs/superpowers/specs/2026-11-30-e2e-backdated-series-compliance-design.md`

## Global Constraints

- Every rule in the repo's `CLAUDE.md` "Playwright tests fail fast" section applies:
  - every wait has an explicit timeout (`UI_TIMEOUT` / `API_TIMEOUT` /
    `SLOW_API_TIMEOUT` from `wait-helpers.ts`);
  - responses are awaited with `waitForApiResponse`;
  - no `waitForTimeout`, no retries, no `force: true`, no bare `.first()`;
  - `test.setTimeout` states its budget with a reason.
- Tests run in CI only. Locally: none. Verification is `gh pr checks`.
- No SQL writes to `Compliances` / `Cases`. Dates move only through "Skift startdato".
- Parked spec rule (owner): a bug in this plugin is fixed in the PR. A bug whose fix
  lives in another repo gets `test.fixme` + a new issue link + a comment, and is
  listed in the PR body. A test bug is fixed, never parked.
- Fictional data only in specs, issues and PRs. No tenant numbers or names.
- Branch off `stable`, stage files by name, dual review gate before every commit,
  watch CI to a verdict, consider the Copilot review.

## Review Focus

1. **An occurrence dated today is not overdue** (#1374). Overdue assertions filter
   `taskDate < todayCopenhagen`; Task 4 CH01 asserts today's occurrence (if any) is
   not counted.
2. **The Copenhagen date, not the runner's UTC date.** The fixture exposes
   `todayCopenhagen()`. Every date assertion uses it.
3. **The number of occurrences depends on the run date.** No spec hard-codes a count.
   Expected numbers come from the `compliance-report/index` and `/overview` responses
   and are compared to the UI. Task 4 CH02 asserts percentage and band against the
   response's own `dueTotal` / done counts.
4. **A failure mid-file leaves the fixture behind.** `afterAll` cleans up the
   property, the worker and the eForm, bounded at 60s, as in
   `i/task-list-eform-change-overdue-compliance.spec.ts`.
5. **The setting is read once at app start.** PR 1 sets it before the existing
   container restart in both CI branches. Task 1 asserts it from the response, so a
   missing restart fails loudly.

---

## PR 1 — suite runs with skipCloudDeploy=true

Branch: `test/<issue#>-ci-skip-cloud-deploy`. Open an issue first with a generic
description of the change.

### Task 1: Switch the setting in CI and flip the spec that pins the old value

**Files:**
- Modify: `.github/workflows/dotnet-core-pr.yml`, in the step "Change rabbitmq
  hostname" (≈ line 243) and inside "Load DB dump" (after its final
  `rabbitMqHost` update, ≈ line 264)
- Modify: `.github/workflows/dotnet-core-master.yml`, at the same two places
  (≈ lines 240 and 260)
- Modify: `eform-client/playwright/e2e/plugins/backend-configuration-pn/r/property-workers-customer-otp-column.spec.ts`

**Interfaces:**
- Produces: every shard starts with `420_SDK.Settings.skipCloudDeploy = 'true'`.

- [ ] **Step 1: Flip the spec.**
  - Rename the test to `'is hidden when cloud deploy is skipped (the CI default)'`.
  - Keep its read of the setting response, now asserting it is `"true"`, with the
    message `'CI must run with skipCloudDeploy=true (dotnet-core-pr.yml)'`.
  - Assert that the "Customer no & OTP" column header is absent from the
    Medarbejdere table: `toHaveCount(0)` on the same locator the test used for
    "visible".
  - Rewrite the file's comment block to match.

- [ ] **Step 2: Add the update to all four places.** Use the line format the
  workflow already uses:

```
docker exec -i mariadbtest mariadb -u root --password=secretpassword -e 'update 420_SDK.Settings set Value = "true" where Name = "skipCloudDeploy"'
```

  - Non-`a` shards: put it in "Change rabbitmq hostname" as a second line; the step
    becomes `run: |`. "Enable plugins" restarts the container afterwards.
  - Shard `a`: put it at the end of "Load DB dump", after the dump has replaced
    `420_SDK`. "Restart the Docker container" follows.

- [ ] **Step 3: Commit** the three files.
  Message: `ci: run the Playwright suite with skipCloudDeploy=true (#<issue>)`.

### Task 2: Get PR 1 green

- [ ] **Step 1:** Dual review gate, push, `gh pr create --base stable`.
- [ ] **Step 2:** `gh pr checks <n>` until every check has finished.
- [ ] **Step 3: Classify each red shard** (CLAUDE.md rule 10).
  - Infrastructure: re-run the full workflow, not a single job; see the
    plugin-ci-image-reuse note.
  - A failing spec:
    - read its trace and decide whether it is a test bug, a plugin bug, or a bug
      in another repo;
    - compare against the latest `stable` run;
    - apply the parked-spec rule from Global Constraints.
  - Each fix goes through the dual review gate before its commit.
- [ ] **Step 4:** Put a "Parked specs" section in the PR body, one line per
  `test.fixme` with its issue, or "none". Consider the Copilot review. Merge when
  green (standing rule).

---

## PR 2 — compliance history fixture and scenarios

Branch: `test/1531-compliance-history-e2e`, off `stable` after PR 1 is merged.

### Task 3: Shared fixture `compliance-history-fixture.ts`

**Files:**
- Create: `eform-client/playwright/e2e/plugins/backend-configuration-pn/compliance-history-fixture.ts`
- Modify: `eform-client/playwright/e2e/plugins/backend-configuration-pn/task-list.page.ts`
  - in `pickPastStartDate`, replace the `waitForTimeout(250)` after each
    `.mat-calendar-previous-button` click;
  - assert instead that the period label (`.mat-calendar-period-button`) has changed
    from its previous text, with `UI_TIMEOUT`.
- Modify: `eform-client/playwright/e2e/plugins/backend-configuration-pn/i/task-list-eform-change-overdue-compliance.spec.ts`
  - import `loadDetailsRows`, `pickFilterOption` and `expectApiSuccess` from the new
    fixture instead of defining them locally. Behaviour stays the same.

**Interfaces:**
- Consumes:
  - `BackendConfigurationPropertiesPage`, `BackendConfigurationPropertyWorkersPage`,
    `CalendarUiEnhancementsPage` (`selectRepeatPreset('weeklyOne')`,
    `fillAndSaveEvent`) and `TaskListPage` (`pickBatchAction`, `pickPastStartDate`,
    `waitForStartDatePreviewResolved`, `submitModal`, `waitForModalClosed`), all used
    exactly as in OEC01 and the seed test in the OEC spec;
  - core's `MyEformsPage.createNewEform(label)` from `'../../../Page objects/MyEforms.page'`.
    It uses `XMLForEform` by default, which has no mandatory fields;
  - the "Skift eForm" batch action, as in
    `i/task-list-eform-change-overdue-compliance.spec.ts`.
- Produces:
  - `interface HistoryFixture { propertyName: string; taskTitle: string; eformLabel: string; workerName: string; backdatedTo: string /* dd-MM-yyyy */ }`
  - `newHistoryFixture(rand: string): HistoryFixture`: names only, with
    `backdatedTo` empty.
  - `seedHistory(page: Page, fx: HistoryFixture, monthsBack: number): Promise<void>`.
    It does, in order:
    1. create the eForm;
    2. create the property and the worker;
    3. create the weekly calendar task;
    4. task list: "Skift eForm" to `fx.eformLabel`;
    5. task list: "Skift startdato" `monthsBack` months back.

    It asserts `change-start-date` succeeded and sets `fx.backdatedTo`.
  - `cleanupHistory(browser: Browser, fx: HistoryFixture): Promise<void>`: deletes
    the property, the worker and the eForm. It is bounded at 60s, and its failures
    are logged and never thrown.
  - `todayCopenhagen(): string`: `yyyy-MM-dd` in `Europe/Copenhagen`.
  - `loadDetailsRows(page: Page, propertyName: string, status: 'all' | 'not-done' | 'done'): Promise<DetailsRow[]>`.
    This is the OEC helper extended with a status argument. It returns the
    `compliance-report/index` entities: `{ complianceId, title, taskDate, completed, doneAt, propertyId, propertyName }`.
  - `loadOverview(page: Page): Promise<OverviewRow[]>`: opens Oversigt and returns
    the `compliance-report/overview` rows `{ propertyId, propertyName, total, dueTotal, done, overdue, compliancePct }`.
    Read the real field names from `ComplianceReportOverviewRowModel.cs`.
  - `completeDetailsRow(page: Page, fx: HistoryFixture, taskDate: string, doneToday: boolean): Promise<void>`
    1. in Detaljer, click the not-completed row whose task date is `taskDate`;
    2. the complete dialog opens with the single assignee preselected;
    3. if `doneToday`, open `#completeDoneAt`'s picker and click
       `.mat-calendar-body-today`;
    4. click `#completeSaveBtn` and await the save response's success;
    5. assert the dialog is hidden.
  - `pickFilterOption(page, selectId, label)` and `expectApiSuccess(response, what)`,
    moved from the OEC spec.

- [ ] **Step 1:** Write the fixture against these signatures. Each function carries a
  one-line doc comment saying what production path it drives.
- [ ] **Step 2:** Make the `pickPastStartDate` and OEC import edits.
- [ ] **Step 3:** If `node_modules` is present, run
  `cd eform-client && npx tsc --noEmit -p playwright/tsconfig.json`. Expected: no
  errors. Otherwise state that it was not compiled locally.
- [ ] **Step 4: Commit** the three files.
  Message: `test(e2e): compliance history fixture via change-start-date (#1531)`.

### Task 4: Scenario spec in a new shard `zd`

**Files:**
- Create: `eform-client/playwright/e2e/plugins/backend-configuration-pn/zd/compliance-history.spec.ts`
- Modify: `.github/workflows/dotnet-core-pr.yml` and `.github/workflows/dotnet-core-master.yml`
  - append `zd` to `matrix.test` (`[a,…,zc]` → `[a,…,zc,zd]`).

**Interfaces:**
- Consumes: everything Task 3 produces.

One `test.describe.serial` with `monthsBack = 2`, so every run has at least 8 past
weekly occurrences. A file-level `rand` names the fixture. `afterAll` calls
`cleanupHistory`. Each test begins with an `expect(<previous flag>).toBe(true)`
guard, as the OEC spec does.

- [ ] **Step 1: `seed`.** `test.setTimeout(480000)`: login, an eForm create, a
  property, a worker with SDK provisioning, a calendar event, two batch actions and a
  synchronous backfill. Call `seedHistory(page, fx, 2)`.

- [ ] **Step 2: `CH01: backdated weekly task lists its missed occurrences as overdue`.**
  Let `rows = loadDetailsRows(page, fx.propertyName, 'not-done')` and
  `overdue = rows.filter(r => r.title === fx.taskTitle && r.taskDate < todayCopenhagen())`.
  - `expect(overdue.length).toBeGreaterThanOrEqual(8)`.
  - The Oversigt row for `fx.propertyName` has `overdue === overdue.length`.
    This also pins that an occurrence dated today is not counted as overdue (#1374).
  - Its UI overdue cell shows that number.

- [ ] **Step 3: `CH02: completing on time gives a percentage and the matching band`.**
  1. Call `completeDetailsRow(…, doneToday=false)` on the 3 oldest overdue rows.
  2. Reload the overview row. Expected:
     - `row.compliancePct !== null`;
     - `row.compliancePct === Math.round(row.done / row.dueTotal * 100)`. Use the
       service's rounding if it differs; read `Aggregate`'s percentage line in
       `BackendConfigurationComplianceReportService.cs` and copy its midpoint rule.
  3. The UI pill text equals `formatCompliancePercent(pct)`.
  4. The pill's level class matches the band:
     - `low` when < 50, `mid` when < 80, otherwise `high`
       (`COMPLIANCE_MID_MIN = 50`, `COMPLIANCE_HIGH_MIN = 80`);
     - read the class binding at `compliance-overview-view.component.html:118`.

- [ ] **Step 4: `CH03: an occurrence completed today is placed by its done date`.**
  1. Call `completeDetailsRow(…, doneToday=true)` on the oldest remaining overdue row
     (task date T).
  2. `loadDetailsRows(…, 'done')` contains that occurrence with `completed === true`
     and `doneAt` on `todayCopenhagen()`.
  3. The occurrence is no longer among the `'not-done'` rows for date T.

- [ ] **Step 5: `CH04: a deleted property is gone from every tab (#1531)`.**
  1. Delete the property through `BackendConfigurationPropertiesPage`, with its
     delete dialog.
  2. Then assert:
     - the `/overview` rows have no `propertyName === fx.propertyName`, and the
       Oversigt table has no row with that text;
     - `/index` with status `all` and no property filter has no entity with that
       property id, and Detaljer has no row with the name;
     - Rapport (`#complianceMode-report`) has no text matching `fx.propertyName`;
     - `#complianceFilterProperty`'s options do not include it.
  3. This test runs last; `afterAll` tolerates the already-deleted property.

- [ ] **Step 6:** Dual review gate.
- [ ] **Step 7: Commit** the spec and both workflows.
  Message: `test(e2e): compliance history scenarios - overdue, band, done-late, deleted property (#1531)`.
- [ ] **Step 8:** Push and open the PR to `stable`. Watch `gh pr checks` to a verdict,
  classifying shard `zd` first. Consider the Copilot review. Merge when green.
