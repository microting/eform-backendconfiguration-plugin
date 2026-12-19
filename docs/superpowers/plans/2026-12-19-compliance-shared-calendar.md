# Compliance shared calendar (part 5) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Each property gets one show-only calendar of its controls (date, place, state, no names). Administrators open it on a new tab "Kalender", choose which control sets it shows, and share it through a link that opens without login and stops working the moment it is withdrawn. A tenant with the switch off sees nothing new.

**Architecture:** A new `SharedCalendarReader` calls the unchanged `GetTasksForWeek` once per week of the asked range, keeps only events whose `PlanningId` is a control's, sets each entry's state by its own rule, and copies the allow-listed fields into a new answer type. The calendar model is never serialised. Admin endpoints sit under the module route, admin-only with `ComplianceModuleFilter`. One anonymous controller sits outside that route. It reads the code from a header, applies an in-process brake, looks the code up in the tenant's own database and caches answers for 60 seconds. The Angular public page sits at `/p/kalender` and reads the code from the URL fragment. Two new base tables hold links and chosen sets.

**Tech Stack:** .NET 11 (net11.0), EF Core on MariaDB (Pomelo), NUnit, NSubstitute, Testcontainers, Angular 21 with Vitest specs run by `ng test` (the spec's "Jest" means these), Playwright (CI only).

**Spec:** `docs/superpowers/specs/2026-12-19-compliance-shared-calendar-design.md` (approved; its section "Decided by the maintainer" is binding). Earlier plans: `docs/superpowers/plans/2026-12-17-compliance-control-sets.md` (part 3), and part 4a's `2026-12-19-compliance-status-office.md` on its own branch.

**Routes chosen (checked against every `[Route]`/`[Http*]` template in `PN/Controllers`):** the admin API is `api/backend-configuration-pn/compliance-module/shared-calendars…`. It clashes neither with `compliance-module/status` (`ComplianceModuleStatusController`, the switch) nor with part 4's `compliance-module/control-status`. The public API is `api/backend-configuration-pn/public/shared-calendar`. No `public` segment exists in the plugin today. The Angular tab is `compliance-module/calendar`, and the full-screen view is `compliance-module/calendar/:propertyId`. The public page is `/p/kalender`.

## Global Constraints

- The binding rule: no existing tenant may see any change in what they already use. Every new path reads `BackendConfigurationSettings:ComplianceModuleEnabled` (`ComplianceModuleSwitch.IsEnabledAsync`) first. On the admin side this goes through `ComplianceModuleFilter`. On the public side the same filter answers 404. `GetTasksForWeek` and `ListEvents` output stays byte-identical in both switch states.
- **Every backend task ends the same way.** Run `UNIT` locally and push. In CI, the task's classes, the baseline run and the guard run must be green, with no existing test edited. `git diff --stat origin/stable -- PN/Services/BackendConfigurationCalendarService PN/Services/GrpcServices` must be empty.
- Migrations only in eform-backendconfiguration-base, only `CreateTable`/`CreateIndex`, in this order: `AddSharedCalendarLinks` and then `AddSharedCalendarSets`. No new column on any existing table (parts 2–4 tables included). No SDK change. Every table has its `...Versions` table and the `PnBase` columns. Ids are loose keys.
- All projects on .NET 11 (`net11.0`, SDK 11.0.x).
- Existing tests are never edited. A recorded test that has to change is a stop: report it. **Two existing specs must change, and both need the maintainer's decision before Task 3 commits.** That decision is being asked now; no workaround is planned.
  - `CM/components/module-tabs/module-tabs.component.spec.ts`: the test title at line 29 ("links "Skabeloner", "Program" and "Planlægning" …") changes. So do its asserts at line 31 (the label list gains "Kalender") and line 32 (the active-flag list gains one `false`).
  - `CM/compliance-module.routing.spec.ts`: the child list gains two entries after `planning`, `['calendar', ComplianceSharedCalendarsPageComponent]` and `['calendar/:propertyId', ComplianceSharedCalendarViewerComponent]`.
- Constructor rule: no existing class gets a required new constructor parameter.
- Admin-only configuration. Every new admin controller is `[Authorize(Roles = EformRole.Admin)]` + `[ServiceFilter(typeof(ComplianceModuleFilter))]` under `api/backend-configuration-pn/compliance-module`. `ComplianceModuleControllersTests` must pass unedited, and it forbids an anonymous controller under that route. The one anonymous action lives in `PublicSharedCalendarController` at `api/backend-configuration-pn/public/shared-calendar`, `[AllowAnonymous]` + the same filter.
- The public answer is the allow-list of spec section 4 and nothing else, filled field by field.
- The code never travels in a URL path or query and is never logged (spec section 5).
- English identifiers, Danish UI text. Every UI string is an i18n key in `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts`, `ukUA.ts`, prefixed `Compliance module: ` like the module's other keys. Server error texts are keys in `PN/Resources/localization.json`. Before adding a key, grep both the `'Key':` and the `Key:` form in every language file. An existing key is reused, never duplicated (e.g. `Today` → "I dag").
- **SCSS lives in eform-angular-frontend (HOST).** First search `HOST/eform-client/src/scss/` and reuse what fits: `.tabs`/`.tab`, `.chip`/`.chip-selected`, `.empty-panel`, and a select inside its `.field` wrapper. Only the month and week grid and the six set colours are new. They go into `HOST/eform-client/src/scss/components/_workspace-patterns.scss`, scoped under `body.theme-eform`, on a separate host branch whose pull request to stable is merged before the plugin's Task 3 lands. The plugin gets no `.scss` file. Beyond SCSS, the host changes only through this plugin's `testinginstallpn.sh`/`.py` (the public route at `// INSERT PUBLIC ROUTES HERE`).
- Database tests run in CI only. This covers the base test project and the plugin's `BackendConfiguration.Pn.Integration.Test` (Testcontainers, random port), and they are never run on a dev machine. Locally: `dotnet build` and the unit project `BackendConfiguration.Pn.Test`. Verify CI with `gh pr checks` / `gh run view`.
- Frontend unit tests are Vitest specs run by `ng test`. In CI this is the `test-angular-client` job: `npx ng test --watch=false --include='src/app/plugins/modules/backend-configuration-pn/**/*.spec.ts'` inside the host checkout.
- Playwright runs in CI only and follows this repository's `CLAUDE.md`. Every wait is bounded by `UI_TIMEOUT`/`API_TIMEOUT`/`SLOW_API_TIMEOUT` from `PW/wait-helpers.ts`. Every response is awaited through `waitForApiResponse(page, description, predicate, timeout)`. No `page.waitForTimeout()`. Retries are forbidden (`retries: 0`, no `test.retry()`, no soft assertions). Locators are scoped to their container, with no bare `.first()` or `{ force: true }`. `mat-menu` items go through `.cdk-overlay-container` (`openRowActionMenu`). `test.setTimeout` is sized and commented. Classify a red shard (rule 10) before touching code.
- Stage files by name in a separate call from the commit; never `git add .` or `git commit -a`. Before every commit, run code-reviewer and code-simplifier subagents in parallel. Every commit message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Release order: base 11.0.14, then the plugin bump. A pull request is merged when all relevant checks are green (CLA, FOSSA, Codacy ignored). Only the pilot tenant has the switch on.
- Refer to sibling repositories by name only. This repository is public.

## Review Focus

1. **All public traffic comes through the ingress.** The brake must key on the client found by the trusted `X-Forwarded-For` walk, not on the ingress address. Otherwise ten requests from anyone lock the calendar for everyone. (Task 6, `ClientKey_Cases` rows "behind trusted proxy")
2. **The browse window's edges fall inside a month grid.** The grid of January last year starts on a Monday in December. The grid of the window's last month runs past "today + 12 months". The window is aligned to whole weeks: from the Monday of the week holding 1 January last year to the Sunday of the week holding today + 12 months. (Task 1, `Range_Accepted`/`Range_Rejected` edge rows)
3. **A link with "Slutdato" 31 December still works on 31 December.** `ExpiresAt` is the link's last day: the lookup keeps `ExpiresAt >= today`. An end date before today is refused on create. (Task 5, `CreateLink_ExpiresBeforeToday_400`; Task 6, `Public_OnExpiryDay_Works_DayAfter404`)
4. **A round due today and not yet done is "Kommende", not "Ikke udført".** Only a date before today (UTC date, as `ComputeTaskIsExpired` uses) is `missed`. (Task 1, `Read_State` row `dueTodayNotDone → upcoming`)
5. **One of the six week calls fails** (`GetTasksForWeek` answers `Success = false`). The whole answer fails and nothing is cached. The calendar never shows a silently empty week. (Task 1, `Read_WeekCallFails_Throws`; Task 6, `Public_ReaderFails_500_NotCached`)

## Paths

- `BASE` = sibling repository `eform-backendconfiguration-base`. Make a new worktree on branch `feat/shared-calendar`, cut from origin/master **after** part 4a's 11.0.13 (branch `feat/compliance-status`: `ControlRuleHits`, `ControlOfficeRegistrations`) is merged and released. Project `Microting.EformBackendConfigurationBase`, tests `Microting.EformBackendConfigurationBase.Tests`. `ENT` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities`.
- `HOST` = sibling repository `eform-angular-frontend`. Make a new branch `feat/shared-calendar-styles` from origin/stable (SCSS only).
- Plugin worktree `eform-backendconfiguration-plugin-p5`, branch `feat/compliance-shared-calendar` (from stable `099a30173` + the spec).
- `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`; `SVC` = `PN/Services`, `CTL` = `PN/Controllers`, `MOD` = `PN/Infrastructure/Models`
- `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`
- `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`, `CM` = `NG/modules/compliance-module`, `PUB` = `NG/public/shared-calendar` (like kanban's `kanban-pn/public/`)
- `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`

Anchors checked against: plugin worktree at `8eca8af36`, BASE origin/master `c68d079` (part 3's tables; part 4a not yet released), HOST origin/stable (`public-plugins.routing.ts`, `LoginRateLimit.cs:286-329`, `scss/components/_workspace-patterns.scss`).

**Where the integration fixtures live.** Part 3's `INT/NewTableGuard.cs` exempts a test only when its class's namespace is exactly `BackendConfiguration.Pn.Integration.Test.ControlSets`. The reader reads `ControlTaskLinks`, so every part 5 fixture uses that namespace, in folder `INT/ControlSets/SharedCalendar/`, and derives `SharedCalendarTestBase` (Task 0). `PartFiveTableGuard` (Task 0) exempts the same one namespace. It therefore checks exactly the existing suite, which is spec baseline 2.

**The baseline run** (CI) is `INT` with filter `FullyQualifiedName~PartFiveBaseline|FullyQualifiedName~ControlSetsBaseline|FullyQualifiedName~ComplianceModuleBaseline|FullyQualifiedName~Calendar|FullyQualifiedName~EventsGrpc`, plus all of `UNIT` (local). It includes Task 0's recordings, so every task re-checks them. **The guard run** is the whole of `INT` (every guard).

## Order and parallel work

| Task | Repo | Depends on | Parallel with |
|---|---|---|---|
| 0 Baseline recordings, part 5 table guard, test base | plugin | — | 4 |
| 1 `SharedCalendarReader`, answer type, range rule (p5s1) | plugin | 0 | 4 |
| 2 Admin `shared-calendars` list and calendar API (p5s1) | plugin | 1 | 3, 4 |
| 3 Angular "Kalender" tab, calendar view, viewer + HOST styles (p5s1) | HOST, plugin | contracts of 2 | 4 |
| 4 Base tables, release 11.0.14, plugin bump | base, plugin | part 4a's 11.0.13 released | 0–3 |
| 5 Links: codes, create/withdraw under the property lock (p5s2) | plugin | 2, 4 | 7 |
| 6 Public endpoint: brake, lookup, cache (p5s2) | plugin | 5 | 7 |
| 7 Angular link bar and the public page `/p/kalender` (p5s2) | plugin | contracts of 5, 6; 3 | 8 |
| 8 Chosen sets: API, the one rule, eviction, "Opsæt kalender" (p5s3) | plugin | 4, 6; 3 | — |
| 9 Playwright and the whole check | plugin | 0–8 | — |

Spec steps map so: p5s1 = Tasks 0–3 (no migration; can be merged and shipped alone), p5s2 = Tasks 4 (`AddSharedCalendarLinks`), 5, 6, 7, p5s3 = Tasks 4 (`AddSharedCalendarSets`) and 8. The base is released once with both migrations, before Task 5. That still puts each migration before its plugin step. Tab order is templates, program, planning, calendar, status. Whichever of part 4a's `'status'` entry and this plan's `'calendar'` lands second resolves the merge to that order.

---

### Task 0: Baseline recordings, the part 5 table guard and the test base

These are recorded before any part 5 product code. Every later task reproduces them byte for byte through the baseline run.

**Files:**
- Create: `INT/ControlSets/SharedCalendar/SharedCalendarTestBase.cs`, `INT/ControlSets/SharedCalendar/PartFiveBaselineRecordingTests.cs`, `INT/PartFiveTableGuard.cs` (no namespace: an assembly-wide `[SetUpFixture]`), `INT/TestData/PartFiveBaseline/*.json`
- Modify: `INT/BackendConfiguration.Pn.Integration.Test.csproj` only if the existing `TestData` glob does not copy `TestData/PartFiveBaseline/*`

**Interfaces:**
- Consumes: `ComplianceRolloutTestBase` and `ControlSetsTestBase` seeding helpers, `FieldFrequencyTestBase.WeekAsync`/`ListEventsAsync`/`MoveOneRoundAsync`, `ControlSetsRecording`, `StableNames`, `NewTableGuard.PartThreeNamespace`
- Produces: `SharedCalendarTestBase : ComplianceRolloutTestBase`. It has a fixed `TimeProvider` (`Today`), `SeedRunningControlAsync(propertyId, templateId, workerTagId, placeId?)` (rollout plus planning Start) and `SeedRoundAsync(itemPlanningId, propertyId, deadline, RoundKind Open|Done|Retracted, doneAt?, siteId?)` (a Compliance row plus its SDK case: Status 100, open, or Removed with Status 77).

`PartFiveTableGuard` uses the same mechanism as `NewTableGuard`, which is not edited. It covers `SharedCalendarLinks`, `SharedCalendarSets` and their `...Versions` tables, and exempts only the namespace `BackendConfiguration.Pn.Integration.Test.ControlSets`.

- [ ] **Step 1: Write the recordings** (`PartFiveBaselineRecordingTests`). Seed one property with a running weekly control (`vandsystem`, a place "Stald 2") and a non-control site-assigned weekly task. Give the control rounds that are done on time, done late, missed and moved. Write to `TestData/PartFiveBaseline/`:

```csharp
Record_GetTasksForWeek(off|on)          // six consecutive weeks, LanguageId null
Record_GetTasksForWeek_WithLanguage     // the same weeks, LanguageId = Danish (the reader's call shape)
Record_ListEvents(off|on)
```

Each test writes its file when missing and otherwise asserts. Run once in CI to write the files, take them from the run's artifact, commit, run again. Expected: PASS twice.
- [ ] **Step 2: Add `PartFiveTableGuard`.** Build locally. Expected: build passes. `git diff --stat origin/stable -- PN` is empty. Push; CI as in Global Constraints.
- [ ] **Step 3: Commit** `test: record the week calendar and ListEvents before the shared calendar`.

### Task 1: The calendar reader, the answer type and the range rule (p5s1)

**Files:**
- Create: `SVC/ComplianceSharedCalendar/SharedCalendarReader.cs` (also holds `static class SharedCalendarRange`), `SVC/ComplianceSharedCalendar/SharedCalendarRegistrations.cs`, `MOD/ComplianceSharedCalendar/SharedCalendarModel.cs`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (one `SharedCalendarRegistrations.Add(services);` next to `CompliancePlanningRegistrations.Add` at :329)
- Test: `UNIT/Services/SharedCalendarRangeTests.cs`, `UNIT/Services/SharedCalendarModelSchemaTests.cs`, `INT/ControlSets/SharedCalendar/SharedCalendarReaderTests.cs`

The registrations class follows part 3's pattern (`ComplianceRolloutRegistrations`, `CompliancePlanningRegistrations`, `ComplianceOwnPointsRegistrations`). The plugin and the test fixtures register the same set through it, so it is not a one-use helper.

**Interfaces:**
- Consumes: `IBackendConfigurationCalendarService.GetTasksForWeek` (unchanged), `ControlEffectiveStateReader.Read(ControlState, bool? taskActive, bool taskCreated)`, `IEFormCoreService` (SDK `Cases`), `TimeProvider` (registered at `PN/EformBackendConfigurationPlugin.cs:173`)
- Produces:
  - `SharedCalendarModel`, `SharedCalendarSetModel` and `SharedCalendarEntryModel` are exactly spec section 4's JSON. Dates are `yyyy-MM-dd` strings and `state` is `"done" | "missed" | "upcoming"`.
  - `SharedCalendarRange.Check(string? from, string? to, DateOnly today, out DateOnly from, out DateOnly to) : string?` (null = valid, else a localization key: `SharedCalendarDatesInvalid`, `SharedCalendarRangeNotWeeks`, `SharedCalendarRangeTooLong` or `SharedCalendarRangeOutsideWindow`). It checks spec section 5 step 4, with the week-aligned window of Review Focus 2. The strings must match `^\d{4}-\d{2}-\d{2}$` before `DateOnly.TryParseExact`.
  - `SharedCalendarReader.ReadAsync(int propertyId, DateOnly from, DateOnly to, int languageId, CancellationToken ct) : Task<SharedCalendarModel>` follows spec section 3 and throws `InvalidOperationException` when a week call fails.
  - `SharedCalendarReader.EffectiveSetsAsync(int propertyId, CancellationToken ct) : Task<IReadOnlyList<ControlSet>>` is the one rule of spec section 2. Until Task 8 it always returns the fallback.

What the plan adds to spec section 3:
- Removed links are included, so a left-out control's history stays.
- Week calls use `WeekStart` = Monday and `WeekEnd` = Sunday (as the web month view sends them), all filters empty, and `LanguageId` set.
- The planned-event check is `ControlEffectiveStateReader.Read(link.State, ev.Status, link.AreaRulePlanningId > 0)`.
- Retracted rounds are found by one SDK query over the kept compliance-row events' `SdkCaseId`s.
- `Group` is the top-level `ControlFolder` above the template (walk `ParentId`), or null.
- Set keys are 1..n, with the locked set first and the rest by name. Entries are ordered by `Date`, `Set`, `Group`, `Control`, `Place`.
- A removed or unknown property → `ComplianceRequestException.NotFound("SharedCalendarNotFound")`.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT SharedCalendarRangeTests (today = 2026-12-19)
Range_Accepted("2026-11-30..2027-01-10" six-week grid | one week | "2024-12-30..2025-02-09" first grid of the window | last grid of the window)
Range_Rejected(("2026-13-01", Invalid) | ("2026-1-5", Invalid) | (null, Invalid) | (non-Monday, NotWeeks) | (non-Sunday, NotWeeks)
               | (43 days, TooLong) | (one week before the window, OutsideWindow) | (one week after, OutsideWindow))   // never throws
// UNIT SharedCalendarModelSchemaTests
Answer_PropertyNames_AreTheAllowList     // serialised names equal spec section 4's, exactly
// INT SharedCalendarReaderTests (switch on)
Read_SameDatesAsTheWeekCalendar(weekly | monthly | nthWeekday | movedRound | doneLate | doneByOtherWorker | weekBoundary)
Read_State(retracted → absent (expired in the week calendar) | overdue → missed | dueTodayNotDone → upcoming | done → done on done date with doneOn
           | pausedPlanned → absent | pausedPast → present | closedOlderGeneration → present | nonControlTask → absent)
Read_OwnPoints_OwnEntries
Read_PlaceAndTopLevelGroup
Read_UsesGivenLanguage_NeverReadsTheUser  // substitute IUserService gets no call
Read_WeekCallFails_Throws                 // Review Focus 5
Read_UnknownOrRemovedProperty_404
```

- [ ] **Step 2: Build** the solution. Expected: fails on the missing types.
- [ ] **Step 3: Implement** the models, the reader, the range rule and the registrations (reader scoped).
- [ ] **Step 4: Verify** as in Global Constraints.
- [ ] **Step 5: Commit** `feat: read a property's control calendar from the week calendar, names left out`.

### Task 2: Admin list and calendar API (p5s1)

**Files:**
- Create: `SVC/ComplianceSharedCalendar/SharedCalendarService.cs` (also holds the row DTOs `SharedCalendarRowModel`, `SharedCalendarSetCountModel`, `SharedCalendarLinkModel`), `CTL/ComplianceSharedCalendarController.cs`
- Modify: `SharedCalendarRegistrations.cs`, `PN/Resources/localization.json` (Task 1's keys and `SharedCalendarNotFound`)
- Test: `INT/ControlSets/SharedCalendar/SharedCalendarServiceListTests.cs`, `INT/ControlSets/SharedCalendar/PartFiveBaselineAdminTests.cs`

**Interfaces:**
- Consumes: `SharedCalendarReader`, `SharedCalendarRange` (Task 1); `IUserService.GetCurrentUserLanguage()`; `ComplianceModuleResponses.RunAsync`
- Produces (spec API table):
  - `GET shared-calendars` → `SharedCalendarService.ListAsync(ct) : OperationDataResult<List<SharedCalendarRowModel>>`. A row is `PropertyId, PropertyName, Chr, Sets: [ControlSetId, Name, IsLocked, ControlCount, RunningCount], ShownSetIds, Link: {Code, CreatedAt, ExpiresAt}?`.
  - `GET shared-calendars/{propertyId:int}?from&to` → `GetCalendarAsync(int propertyId, string? from, string? to, ct) : OperationDataResult<SharedCalendarModel>`, in the admin's language. An invalid range is 400 with the range key.

What the plan adds:
- Rows are live properties with at least one live control link, ordered by name. Sets are listed locked first, then by name.
- `RunningCount` counts links whose effective state is `Running`/`RunningOutside`, using the task's `Status` from `AreaRulePlannings`.
- `ShownSetIds` = `EffectiveSetsAsync`. `Link` stays null until Task 5.
- The service is a concrete scoped class with no interface.

- [ ] **Step 1: Write the failing tests**

```csharp
// INT SharedCalendarServiceListTests (switch on)
List_OnlyPropertiesWithControls_LockedSetFirst_CountsRunning
GetCalendar_EqualsReaderInAdminLanguage
GetCalendar_BadRange_400_WithKey
// INT PartFiveBaselineAdminTests (switch off)
EveryAdminRoute_Answers404               // reflection over ComplianceSharedCalendarController; covers Tasks 5 and 8 routes as they land
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement** the service and the controller.
- [ ] **Step 4: Verify** as in Global Constraints (`ComplianceModuleControllersTests` unedited covers the controller).
- [ ] **Step 5: Commit** `feat: list properties with controls and read their shared calendar for admins`.

### Task 3: Angular "Kalender" tab, the calendar view, the viewer and the host styles (p5s1)

**Files:**
- HOST: modify `HOST/eform-client/src/scss/components/_workspace-patterns.scss` (a `body.theme-eform` block for the grid and `.set-color-1`…`.set-color-6`)
- Create: `PUB/shared-calendar.models.ts` (TypeScript mirrors of Tasks 1, 2, 5 and 8, camelCase), `PUB/components/shared-calendar-view/shared-calendar-view.component.{ts,html,spec.ts}`; `CM/components/shared-calendars-page/shared-calendars-page.component.{ts,html,spec.ts}`, `CM/components/shared-calendar-viewer/shared-calendar-viewer.component.{ts,html,spec.ts}`, `CM/services/compliance-shared-calendars.service.ts`
- Modify: `CM/components/module-tabs/module-tabs.component.ts` (`ComplianceModuleTab` gains `'calendar'`, `tabs` gains `{tab: 'calendar', label: 'Compliance module: Calendar'}` after planning), `CM/compliance-module.routing.ts` (`calendar`, `calendar/:propertyId` after `planning`), and the two existing specs named in Global Constraints (only after the maintainer's decision); i18n `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts`, `ukUA.ts`

**Interfaces:**
- Consumes: Task 2's routes.
- Produces: `SharedCalendarViewComponent` (standalone, `app-shared-calendar-view`) with `@Input() calendar: SharedCalendarModel | null`, `@Input() today: Date`, and `@Output() rangeChange: EventEmitter<{from: string; to: string}>`, emitted on init and on every navigation. The month grid (the Monday on or before the 1st, six weeks), the week range and the browse window (the same rule as `SharedCalendarRange`) are private methods of the view. The service methods mirror Task 2's routes, with Tasks 7 and 8 adding to them.

Layout and copy follow spec section 6 (the view) and section 7 (the tab, with its lead text verbatim). Chips filter the entries in the client. "+ n mere" opens that week. Each entry gets the class `set-color-<(key-1) % 6 + 1>`. "Vis kalender" navigates to `calendar/:propertyId`, and the viewer feeds the view from the admin endpoint.

- [ ] **Step 1: Host styles.** On HOST branch `feat/shared-calendar-styles`, search `HOST/eform-client/src/scss/` and reuse what fits. Add only the grid cells (outside-month, today, entry, "+ n mere") and the six set colours to `_workspace-patterns.scss` under `body.theme-eform`. Open the pull request to stable. It must be merged before Step 6 lands.
- [ ] **Step 2: Write the failing tests**

```ts
// shared-calendar-view
it('draws six Monday-to-Sunday weeks from the first Monday on or before the 1st and emits that range')
it('shows "+ 2 mere" on a day with five entries and opens that week on click')
it('disables [<] and [>] at the edges of the browse window')
// shared-calendars-page
it('lists properties with sets and shown sets, Miljøtilsyn first, and "Ingen kører endnu" when nothing runs')
// shared-calendar-viewer
it('loads the range the view asks for through the admin endpoint')
```

- [ ] **Step 3: Push.** Expected: FAIL on the new specs.
- [ ] **Step 4: Implement** against the contracts. The services are mocked in specs.
- [ ] **Step 5: Push.** CI: `test-angular-client` green.
- [ ] **Step 6: Commit** (once the maintainer has decided on the two spec edits and the HOST pull request is merged) `feat: Kalender tab with a show-only month and week view of a property's controls`.

### Task 4: Base tables, release 11.0.14 and the plugin bump

**Files:**
- Create in `ENT/`: `SharedCalendarLink.cs`, `SharedCalendarLinkVersion.cs`, `SharedCalendarSet.cs`, `SharedCalendarSetVersion.cs`; migrations `AddSharedCalendarLinks`, then `AddSharedCalendarSets` (after part 4a's `AddControlOfficeRegistrations`)
- Modify: `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/BackendConfigurationPnDbContext.cs` (four `DbSet`s and the indexes, next to the part 4a block); `PN/BackendConfiguration.Pn.csproj:289` (`Microting.EformBackendConfigurationBase` → 11.0.14)
- Test: `BASE/Microting.EformBackendConfigurationBase.Tests/SharedCalendarEntitiesUTest.cs`, `SharedCalendarMigrationUTest.cs` (derives `MigrationTestBase`)

**Interfaces:**
- Produces the entities of spec section 2. The plan adds these details:
  - `Code` is `varchar(64)` with unique `UX_SharedCalendarLinks_Code`, and `IX_SharedCalendarLinks_PropertyId` indexes the property.
  - `ExpiresAt` is column type `date` and is the link's last working day.
  - The sets table has unique `UX_SharedCalendarSets_Property_Set` (`PropertyId`, `ControlSetId`).

- [ ] **Step 1: Write the failing tests**

```csharp
// SharedCalendarEntitiesUTest
Create_ThenUpdate_CopiesEveryColumnToVersion("SharedCalendarLink" | "SharedCalendarSet")
SecondSetRowSamePropertyAndSet_IsRefused
// SharedCalendarMigrationUTest
Model_HasNoChangesMissingFromTheSnapshot
Migrations_Up_HaveOnlyCreateTableAndCreateIndex("AddSharedCalendarLinks" | "AddSharedCalendarSets")
Migrations_LeaveExistingTablesUnchanged   // information_schema COLUMNS, STATISTICS, KEY_COLUMN_USAGE identical
```

- [ ] **Step 2: Build** `dotnet build Microting.EformBackendConfigurationBase.sln`. Expected: fails.
- [ ] **Step 3: Add the entities, the context configuration and the two migrations.** Anything in `Up` other than `CreateTable`/`CreateIndex` means the model touched an existing table: fix the model, not the migration.
- [ ] **Step 4: Push and open the base pull request.** CI: the base test project green, none edited. Commit `feat: tables for shared calendar links and chosen control sets`.
- [ ] **Step 5: Release 11.0.14 and bump.** Merge when green, release through the base's release workflow, and confirm the version with `gh`. Merge origin/stable into `feat/compliance-shared-calendar` and bump the plugin. The service plugin is not bumped. Verify as in Global Constraints; the tables exist, empty, and nothing reads them. Commit `chore: use the base with shared calendar tables`.

### Task 5: Links: codes, create and withdraw under the property lock (p5s2)

**Files:**
- Modify: `SVC/ComplianceSharedCalendar/SharedCalendarService.cs` (link methods; `ListAsync` fills `Link`; `SharedCalendarLinkCreateModel { ExpiresAt }` in the same file), `CTL/ComplianceSharedCalendarController.cs`, `PN/Resources/localization.json`
- Test: `UNIT/Services/SharedCalendarCodeTests.cs`, `INT/ControlSets/SharedCalendar/SharedCalendarLinkTests.cs`

**Interfaces:**
- Consumes: Task 4's `SharedCalendarLink`; `IUserService.UserId`, `.GetCurrentUserLanguage()`
- Produces:
  - `POST shared-calendars/{propertyId:int}/link` → `CreateLinkAsync(int propertyId, SharedCalendarLinkCreateModel model, ct) : OperationDataResult<SharedCalendarLinkModel>`.
  - `DELETE shared-calendars/{propertyId:int}/link` → `WithdrawLinkAsync(int propertyId, ct) : OperationResult`.
  - Static members `SharedCalendarService.NewCode()` and `IsWellFormedCode(string?)` follow spec section 5 ("Code" and check 3).
  - `FindLiveLinkAsync(string code, DateOnly today, ct) : Task<SharedCalendarLink?>` is spec section 5 step 5, with `ExpiresAt >= today`.

What the plan adds:
- The lock is `db.Database.SqlQuery<int>($"SELECT Id AS Value FROM Properties WHERE Id = {propertyId} FOR UPDATE").ToListAsync(ct)` inside the transaction. It is not composed, so EF does not wrap it.
- Withdraw with no live link is 200 (idempotent).
- `ExpiresAt` before today → 400 `SharedCalendarExpiryInPast`.
- A property that is not live, or has no live control link, → 404.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT SharedCalendarCodeTests
NewCode_Thousand_Are43Chars_MatchPattern_Distinct
IsWellFormed_Rejects("" | null | 42 chars | 44 chars | "+" or "/" or "=" inside | whitespace)
// INT SharedCalendarLinkTests (switch on)
CreateLink_WithdrawsTheLiveOne_StoresCreatorLanguage
CreateLink_TwoParallel_OneLiveRow
CreateLink_ExpiresBeforeToday_400                  // Review Focus 3
WithdrawLink_SetsRevokedAtAndUser_RemovesRow; WithdrawLink_NoLiveLink_200
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Verify** as in Global Constraints.
- [ ] **Step 5: Commit** `feat: create and withdraw a property's shared calendar link`.

### Task 6: The public endpoint: brake, lookup and cache (p5s2)

**Files:**
- Create: `CTL/PublicSharedCalendarController.cs`, `SVC/ComplianceSharedCalendar/SharedCalendarBrake.cs`, `SVC/ComplianceSharedCalendar/SharedCalendarCache.cs`
- Modify: `SharedCalendarRegistrations.cs` (brake and cache as singletons)
- Test: `UNIT/Services/SharedCalendarBrakeTests.cs`, `UNIT/Controllers/AnonymousSurfaceTests.cs`, `INT/ControlSets/SharedCalendar/SharedCalendarPublicTests.cs`, `INT/ControlSets/SharedCalendar/PartFiveBaselinePublicTests.cs`

**Interfaces:**
- Consumes: Task 5's `IsWellFormedCode`/`FindLiveLinkAsync`, Task 1's `SharedCalendarRange.Check`/`ReadAsync`, `IMemoryCache` (registered at `PN/EformBackendConfigurationPlugin.cs:361`), `IConfiguration`, `TimeProvider`
- Produces:
  - `PublicSharedCalendarController.Get([FromHeader(Name = "X-Calendar-Code")] string? code, [FromQuery] string? from, [FromQuery] string? to) : Task<IActionResult>`. The order and status codes follow spec section 5's request checks. It returns 200 with the model and `Content-Language` (`da` for a Danish link, else `en-US`).
  - `SharedCalendarBrake.TryEnter(HttpContext) : bool` and `static ClientKey(IPAddress? peer, string? forwardedFor, IReadOnlyList<IPNetwork> trusted, int forwardLimit) : string`. These follow spec section 5 "Brake": 10 a minute, a cap of 10 000 keys that drops the oldest first, and a null peer keyed as `"-"`.
  - `SharedCalendarCache.GetOrReadAsync(int propertyId, int languageId, DateOnly from, DateOnly to, Func<Task<SharedCalendarModel>> read)` (60 s absolute; a throwing read caches nothing) and `EvictProperty(int propertyId)`.

Why the cache wrapper stays: spec section 5 step 6 evicts per property when the sets are saved (Task 8). That needs one `CancellationTokenSource` per property shared by the public controller, which adds entries with its `CancellationChangeToken`, and the sets save, which cancels it. `IMemoryCache` alone has no per-group eviction. The key is (property, language, range) rather than the code, because control titles depend on the language and a dead code never reaches the cache.

What the plan adds:
- The brake reads `LoginRateLimit:TrustedProxies` and falls back to the host's default list `127.0.0.0/8, ::1/128, 10.0.0.0/8, 172.16.0.0/12, 192.168.0.0/16` when it is empty. It reads `LoginRateLimit:ForwardLimit` (default 1), `Connection.RemoteIpAddress` and `X-Forwarded-For`.
- Every answer carries `Cache-Control: no-store`, and every error has an empty body.
- A reader exception goes to Sentry without the code and answers 500.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT SharedCalendarBrakeTests (fake TimeProvider)
Brake_EleventhInAMinute_Refused_OtherClientAllowed_NextMinuteAllowed
Brake_TableStaysUnderCap
ClientKey_Cases(data rows: no XFF | untrusted peer with XFF ignored | behind trusted proxy keys on the forwarded client (Review Focus 1)
                | spoofed first entry ignored | forwardLimit 2 | unparsable entry stops the walk | IPv6 same /64 share a key)
// UNIT AnonymousSurfaceTests
NewAnonymousActions_AreExactlyPublicSharedCalendarGet   // [AllowAnonymous] actions minus those on stable == { PublicSharedCalendarController.Get }
// INT SharedCalendarPublicTests (switch on, no user, no cookie)
Public_LiveLink_200_AllowListedAnswer_NoStore_ContentLanguage_NoNames   // seeded distinctive worker, team and completer names absent
Public_DeadLink_404_IdenticalToNeverCreated(withdrawn | withdrawnWithin60sOfCachedAnswer | expired | propertyDeleted)   // status, body and headers
Public_OnExpiryDay_Works_DayAfter404                    // Review Focus 3
Public_MalformedCode_404_NoDatabaseQuery
Public_CodeInQueryOrPath_NotRead
Public_BadDates_400_NoParseException
Public_SecondRequestWithin60s_ServedFromCache
Public_ReaderFails_500_NotCached                        // Review Focus 5
Public_LogsAndSentryHoldNoCode                          // RecordingLogger and a Sentry test transport over link create, withdraw, lookup and the public 200, 404 and 500
Public_Brake_ElevenRequests_429
// INT PartFiveBaselinePublicTests (switch off)
Public_SwitchOff_404_EvenWithALiveCode; Public_SwitchOffThenOn_LiveLinkWorksAgain
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement** the brake, the cache and the controller.
- [ ] **Step 4: Verify** as in Global Constraints (`ComplianceModuleControllersTests` unedited).
- [ ] **Step 5: Commit** `feat: open a shared calendar without login through a withdrawable code`.

### Task 7: Angular link bar and the public page `/p/kalender` (p5s2)

**Files:**
- Create: `PUB/shared-calendar-public.module.ts` (`SharedCalendarPublicModule`, the route `''` → the page, provides the service), `PUB/shared-calendar-public.service.ts` (+ spec), `PUB/components/shared-calendar-public-page/shared-calendar-public-page.component.{ts,html,spec.ts}`
- Modify: `CM/components/shared-calendar-viewer/` (the link bar), `CM/services/compliance-shared-calendars.service.ts` (`createLink`, `withdrawLink`), `testinginstallpn.sh`, `testinginstallpn.py`, i18n files as Task 3

**Interfaces:**
- Consumes: Tasks 5 and 6 routes; `SharedCalendarViewComponent` (Task 3); `translates` from `NG/i18n/translates.ts`
- Produces: `SharedCalendarPublicService.get(code, from, to) : Observable<{calendar: SharedCalendarModel; language: 'da' | 'en-US'} | {status: number}>`. It uses an `HttpClient` built on `HttpBackend` (spec section 6) and never throws.

The install scripts insert `{ path: 'kalender', loadChildren: () => import('./modules/backend-configuration-pn/public/shared-calendar/shared-calendar-public.module').then(m => m.SharedCalendarPublicModule) }` at `// INSERT PUBLIC ROUTES HERE` in `src/app/plugins/public-plugins.routing.ts`. The `.sh` uses kanban's five-line `perl` form and the `.py` a matching `replacements` block.

What the plan adds to spec sections 6 and 7 (copy and layout from there):
- The code is read once from `location.hash`. Without a well-formed code, the page shows the not-working text and sends no request.
- The page registers `translates['da']` and `translates['en-US']` itself, because `/p` renders in the host's `SimpleLayoutComponent`, not the plugin layout. It starts in `da` and switches to the first answer's `language`.
- A 404 at any time, even after a good load, replaces the calendar with the not-working text.
- The link URL is `${location.origin}/p/kalender#${code}`. "Kopiér link" uses `navigator.clipboard.writeText`.

- [ ] **Step 1: Write the failing tests**

```ts
// shared-calendar-public.service.spec.ts
it('sends through HttpBackend with the code only in X-Calendar-Code and from/to as the only query parameters')
it('returns the status on 404, 429 and 500 without throwing')
// shared-calendar-public-page
it('reads the code from the fragment and shows the calendar in the language of the answer')
it('shows "Linket virker ikke" without a request when the fragment is missing or malformed')
it('replaces a loaded calendar with "Linket virker ikke" on a 404 after navigation')
it('shows "For mange forsøg. Prøv igen om lidt." on a 429')
it('adds the robots and referrer meta tags and removes them on destroy')
// shared-calendar-viewer (link bar)
it('shares with an optional Slutdato, shows the URL with the code after #, copies, renews and stops after the confirm text')
```

- [ ] **Step 2: Push.** Expected: FAIL on the new specs.
- [ ] **Step 3: Implement**, including both install scripts.
- [ ] **Step 4: Push.** CI: `test-angular-client` green. The Playwright jobs build the host with the inserted route.
- [ ] **Step 5: Commit** `feat: share a property's calendar through a link that opens without login`.

### Task 8: Chosen sets: the API, the one rule, cache eviction and "Opsæt kalender" (p5s3)

**Files:**
- Modify: `SVC/ComplianceSharedCalendar/SharedCalendarReader.cs` (`EffectiveSetsAsync` reads `SharedCalendarSets`), `SVC/ComplianceSharedCalendar/SharedCalendarService.cs` (`SaveSetsAsync`; `SharedCalendarSetsModel { ControlSetIds }` in the same file), `CTL/ComplianceSharedCalendarController.cs`, `PN/Resources/localization.json`
- Create: `CM/components/shared-calendar-sets-panel/shared-calendar-sets-panel.component.{ts,html,spec.ts}`
- Modify: `CM/components/shared-calendars-page/` (opens the panel inline under the row), `CM/services/compliance-shared-calendars.service.ts` (`saveSets`), i18n files as Task 3
- Test: `INT/ControlSets/SharedCalendar/SharedCalendarSetsTests.cs`, the panel spec

**Interfaces:**
- Consumes: Task 4's `SharedCalendarSet`; `SharedCalendarCache.EvictProperty` (Task 6); the row's `Sets` and `ShownSetIds` (Task 2)
- Produces: `PUT shared-calendars/{propertyId:int}/sets` → `SaveSetsAsync(int propertyId, SharedCalendarSetsModel model, ct) : OperationDataResult<List<int>>` (the effective set ids after saving). The panel is `@Input() row: SharedCalendarRowModel; @Output() saved: EventEmitter<number[]>`.

What the plan adds to spec sections 2 and 7:
- Each id must be a live set with a live control link on the property, else 400 `SharedCalendarSetNotOnProperty`. Duplicates are ignored.
- The save runs under Task 5's property lock. It keeps rows still chosen, `Delete`s the others, and revives a removed row for a set chosen again (`WorkflowState = Created`, `Update`). It never inserts a second row for a pair, because the unique index would refuse it. An empty list removes every row (= all sets).
- After the commit it calls `EvictProperty`.
- "Gem" is disabled while nothing is checked.

- [ ] **Step 1: Write the failing tests**

```csharp
// INT SharedCalendarSetsTests (switch on)
NoRows_AllSetsShown
SavedChoice_LimitsEntries_AndEvictsTheCache
ChosenSetDeleted_DropsOut_NoneLeft_AllSetsShown
SaveSets_ChooseRemoveChooseAgain_RevivesRow_NoUniqueError
SaveSets_SetWithoutControlOnProperty_400
```
```ts
// shared-calendar-sets-panel
it('prechecks the shown sets, disables Gem with none checked, saves and says "Kalenderen for Ejendom A viser nu: Miljøtilsyn."')
```

- [ ] **Step 2: Build and push.** Expected: build fails, then the new spec fails.
- [ ] **Step 3: Implement** the backend, then the panel.
- [ ] **Step 4: Verify** as in Global Constraints, plus `test-angular-client` green.
- [ ] **Step 5: Commit** `feat: choose which control sets a property's shared calendar shows`.

### Task 9: Playwright and the whole check

**Files:**
- Create: `PW/zn/compliance-shared-calendar-off.spec.ts`, `PW/zn/compliance-shared-calendar.spec.ts`, `PW/zn/compliance-shared-calendar.helpers.ts` (seeds a running control through the API, reusing `compliance-control-sets.helpers.ts`). The `zn` shard exists, so there is no workflow change.

- [ ] **Step 1: Write the specs.** They follow the Playwright rules in Global Constraints. The anonymous checks run in a fresh `browser.newContext()` with no storage state.

```ts
// compliance-shared-calendar-off.spec.ts (never sets the switch)
test('no "Kalender" tab, /compliance-module/calendar redirects, and /p/kalender#<43 valid characters> shows "Linket virker ikke"')
// compliance-shared-calendar.spec.ts (setup: PUT status true as the first user; teardown: PUT false)
test('the tab lists the property with Miljøtilsyn, and "Vis kalender" shows the control on its deadline')
test('"Del med link" shows a URL with the code after #; no request URL of the session contains the code')
test('an anonymous context opens the link and sees the control and its state')
test('"Stop link": the anonymous page shows "Linket virker ikke" on its next navigation')
test('"Opsæt kalender" limits the calendar to the checked set and says so')
test('a non-admin cannot reach /compliance-module/calendar; the URL redirects')
```

- [ ] **Step 2: Push and let CI run.** Verify with `gh run view` / `gh pr checks`: shard `zn` and every existing shard green.
- [ ] **Step 3: Whole check in CI:** base tests, `UNIT`, `INT` (every guard) and `test-angular-client`. Compare the number of existing tests with `stable`: none removed, and none edited beyond the two specs the maintainer decided on.
- [ ] **Step 4: Report to the maintainer** what was run, with counts per step, and the pull requests (HOST styles, base, plugin).

---

## Self-review notes

- **Spec coverage.** Goal 1 (p5s1) → Tasks 1, 2, 3. Goal 2 (p5s2) → 4, 5, 6, 7. Goal 3 (p5s3) → 4, 8. Section 1 → Tasks 2, 3, 6. Section 2 → 4, 5, 8. Section 3 → 1. Section 4 → 1 (schema test). Section 5 → 5, 6. Section 6 → 3, 7. Section 7 → 3, 7, 8. "It has failed if" maps so: switch-off tenant → Tasks 0, 2, 6, 9 and the baseline run; names → 6 (`…_NoNames`); withdrawn link → 6; dates differ → 1; guessable code → 5; code in a log → 6, 9. Test section: baseline 1 → Task 0; baseline 2 → `PartFiveTableGuard`; baseline 3 → Tasks 2, 6, 9; baseline 4 → Task 6 `AnonymousSurfaceTests`.
- **Rulings on points the spec leaves open or that the code forces:**
  - The API routes are named at the top, checked against every existing template.
  - **Gap: the answer has no language.** The 200 answer carries `Content-Language`, so the allow-listed body stays exactly section 4's. Before the first answer, and on 404/429, the page speaks Danish.
  - **Gap: "`ExpiresAt` … after today" against a chosen "Slutdato".** `ExpiresAt` is the link's last day (`>= today`).
  - **Gap: the browse window's edges cut month grids.** The window is aligned to whole weeks.
  - **Gap: unique (`PropertyId`, `ControlSetId`) with soft delete.** A save revives and removes rows rather than inserting duplicates.
  - **Gap: the reader needs the SDK case to tell a retracted round from a missed one.** That takes one SDK query. `GetTasksForWeek` is not changed.
  - **Gap: the host's captured original connection is private to the host.** The brake reads `RemoteIpAddress` and `X-Forwarded-For` as they reach the plugin. Only Development differs.
  - Set eviction is per pod. Another pod may serve the old choice for up to 60 seconds, which lies within the spec's 60-second cache ruling.
  - **Existing spec edits:** the tab spec's title and two asserts change, and the routing spec gains two entries. Both wait for the maintainer's decision before Task 3 commits.
  - The month grid and set colours go into the host's `_workspace-patterns.scss` through a separate host pull request merged before Task 3 lands. The plugin has no `.scss`.
  - `SharedCalendarRegistrations` follows part 3's per-area registrations classes, which the plugin and the fixtures share. `SharedCalendarCache` stays because per-property eviction needs a token shared by two callers. The services are concrete classes, and the code helpers are static members of `SharedCalendarService`. The row, link-create and sets DTOs live in the service file.
  - The spec's "Jest" means the plugin's Vitest specs run by `ng test`.
