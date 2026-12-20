# Compliance status and office registration (part 4, release 4a) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Administrators see, on a new tab "Status", how far each control set has come (done percentage, rounds not done, open follow-ups) from set down to the single round, and can register a round from the office on behalf of a worker, with deviations becoming assigned Adhoc follow-ups. A tenant with the switch off sees nothing new.

**Architecture:** Status reads rounds through today's `BuildCandidateSet` with one new optional `PlanningIds` filter (null = today), through a new internal method on the report service, and groups them with a new pure aggregator; Overview is not called and not changed. "Udfør fra kontoret" builds a `ReplyRequest` on the server and calls today's `BackendConfigurationCompliancesService.Update` unchanged, then writes the registrar to a new `ControlOfficeRegistrations` table and each deviation to a new `ControlRuleHits` row, whose unique key is the only idempotency guard for the follow-up it creates through `CreateFollowUp` with three new optional model fields. Everything new is behind part 2's `ComplianceModuleSwitch` and `ComplianceModuleFilter`.

**Tech Stack:** .NET 11 (net11.0), EF Core on MariaDB (Pomelo), NUnit, NSubstitute, Testcontainers, Angular 21 with Vitest specs run by `ng test` (the spec's "Jest" column), Playwright (CI only).

**Spec:** `docs/superpowers/specs/2026-12-19-compliance-status-reports-design.md` (approved; its "Decided by René" section is binding). This plan covers release 4a only: p4s3 (R1) and p4s4 (R2). Part 3's plan: `docs/superpowers/plans/2026-12-17-compliance-control-sets.md`.

**Correction to the spec's API section (section 9):** `api/backend-configuration-pn/compliance-module/status` already exists: it is the module switch (`Controllers/ComplianceModuleStatusController.cs:18`, GET/PUT, deliberately not behind the filter). The Status tab's API therefore lives under `compliance-module/control-status` (`GET control-status`, `GET control-status/sets/{id}`, `GET control-status/controls/{linkId}/rounds`). `ComplianceModuleStatusController` is not touched. The Angular tab route stays `compliance-module/status`.

## Global Constraints

- The binding rule: no existing tenant may experience any change in what they already use. Every new path reads `BackendConfigurationSettings:ComplianceModuleEnabled` (`ComplianceModuleSwitch.IsEnabledAsync`) first. The old Compliance pages, Overview, Index, EformColumns, the three export modes and the M6 follow-up endpoint give byte-identical output; Overview byte for byte with the switch on too.
- Migrations only in eform-backendconfiguration-base, only `CreateTable`/`CreateIndex`, two of them in this order: `AddControlRuleHits`, `AddControlOfficeRegistrations`. No new column on any existing table (part 2 and 3 tables included). No SDK schema change, no SDK release. Every new table has its `...Versions` table and the `PnBase` columns. New enums live in `Microting.EformBackendConfigurationBase.Infrastructure.Const`, never in `...Data.Entities`. SDK, Adhoc and archive ids are loose keys.
- All projects on .NET 11 (`net11.0`, SDK 11.0.x).
- Existing tests are never edited to make them pass. A recorded test that has to change is a stop: report it. The only sanctioned edits are one "status" entry each in `module-tabs.component.spec.ts` and `compliance-module.routing.spec.ts`: they test this module's own tab and route list (added in part 2, behind the switch), not behaviour existing tenants use.
- Constructor rule: no existing class gets a required new constructor parameter. A new dependency on an existing class is an optional last parameter defaulting to `null`.
- Every new controller is `[Authorize(Roles = EformRole.Admin)]` + `[ServiceFilter(typeof(ComplianceModuleFilter))]` under `api/backend-configuration-pn/compliance-module` (404 while off); `ComplianceModuleControllersTests` enumerates them by reflection and must pass unedited. Angular routes sit under part 2's lazy `compliance-module` route (`AuthGuard`, `IsAdminGuard`, `complianceModuleGuard`). Admin-only, like the rest of the module; no roles (R9 is not built).
- New services follow part 3's convention: an interface plus its class, registered with one `AddTransient` line next to `CompliancePlanningRegistrations.Add(services)` in `PN/EformBackendConfigurationPlugin.cs` (and in the test base). Error keys: one constants class per feature, texts in `PN/Resources/localization.json`.
- English identifiers, Danish UI text. Every new UI string is an i18n key in the plugin's `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts`, `ukUA.ts`. Before adding a key, grep both the `'Key':` and the `Key:` form in every language file; an existing key is reused, never duplicated.
- SCSS lives in eform-angular-frontend. First search its `eform-client/src/scss/` (and the theme files) for a style that fits and reuse it; only when none fits, add the rule to `eform-client/src/scss/components/_workspace-patterns.scss` there, scoped under `body.theme-eform`, and select inputs inside their `.field` wrapper. No per-component `.scss` files in the plugin. Such a rule is its own commit in eform-angular-frontend.
- DB-backed tests run in CI only: the base test project and the plugin's `BackendConfiguration.Pn.Integration.Test` (Testcontainers). Locally: `dotnet build` and the unit project `BackendConfiguration.Pn.Test` only. Verify CI with `gh pr checks` / `gh run view`. Every task's last CI check includes **the baseline run and the guard run, green, with no existing test edited**; the task steps do not repeat this.
- Playwright runs in CI only and follows this repository's `CLAUDE.md`: every wait bounded by `UI_TIMEOUT`/`API_TIMEOUT`/`SLOW_API_TIMEOUT` from `PW/wait-helpers.ts`; every response awaited through `waitForApiResponse(page, description, predicate, timeout)`; no `page.waitForTimeout()`; retries forbidden (`retries: 0`, no `test.retry()`, no soft assertions); locators scoped to their container, no bare `.first()` or `{ force: true }`; `mat-menu` items through `.cdk-overlay-container` (`openRowActionMenu`); `test.setTimeout` sized and commented. Classify a red shard (rule 10) before touching code.
- Stage files by name in a separate call from the commit; never `git add .` or `git commit -a`. Before every commit: code-reviewer and code-simplifier subagents in parallel. Every commit message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- The base NuGet is released before the plugin moves to it (base → plugin; the service plugin is not touched in 4a). A pull request is merged when all relevant checks are green (CLA, FOSSA, Codacy ignored).

## Review Focus

1. A round with its deadline inside the period but done *before* the period starts (a January round done on 30 December): it must count as done in January. The spec widens only the period's end; phase C of `BuildCandidateSet` drops a completed row whose done date lies before `DateFrom`, so the start must be widened too. (Task 3, `Rounds_DoneBeforePeriodStart_DeadlineInPeriod_Included`)
2. The office double-clicks "Registrer" (two POSTs at once): one registration, one follow-up per deviation; the second answers 409 "Runden er allerede udført", never 500. (Task 5, `Register_TwoConcurrent_OneRegistrationOneFollowUp`)
3. A control was closed and made again ("Opret igen", generation 2): its generation 1 rounds still count under the same control row, and Kontrolpunkter counts it once. (Task 2, `Tree_ClosedAndRecreated_RoundsOfBothGenerationsOneControlPoint`)
4. The follow-up's Adhoc create fails after the round is registered: the registration succeeds, the hit is kept with `AdhocTaskId` null, and a repeat POST creates exactly that follow-up and nothing else. (Task 5, `Register_FollowUpFails_RegistrationKept_RepeatFinishesIt`)
5. A number typed with a comma ("2,5") in the office dialog: accepted and stored as the app stores it ("2.5"); "abc" is refused with the field's name. (Task 5, `Validate_NumberWithComma_StoredInvariant`, `Validate_NumberNotParsable_Refused`)

## Paths

- `BASE` = base worktree `eform-backendconfiguration-base-p4` (sibling of this repository), branch `feat/compliance-status` from master `c68d079`, last release 11.0.12; project `Microting.EformBackendConfigurationBase`, tests `Microting.EformBackendConfigurationBase.Tests`. `ENT` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities`, `CONST` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Const`
- Plugin: this repository's worktree `eform-backendconfiguration-plugin-p4`, branch `feat/compliance-status-reports`.
- `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`; `SVC` = `PN/Services`, `CTL` = `PN/Controllers`, `MOD` = `PN/Infrastructure/Models`
- `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`
- `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`, `CM` = `NG/modules/compliance-module`
- `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`
- `HOST` = sibling repository eform-angular-frontend (SCSS only)

Anchors checked against: plugin at `082cd06e7` (stable `099a30173` + the spec), BASE at `c68d079`.

**Integration fixtures.** Every new fixture lives in folder `INT/ControlSets/Status/` in namespace `BackendConfiguration.Pn.Integration.Test.ControlSets` (exactly: part 3's `INT/NewTableGuard.cs` exempts only that namespace, and these fixtures read `ControlTaskLinks`), and derives `ComplianceStatusTestBase` (Task 0).

**The baseline run** (CI): `INT` filter `FullyQualifiedName~StatusBaseline|FullyQualifiedName~ControlSetsBaseline|FullyQualifiedName~ComplianceModuleBaseline|FullyQualifiedName~ComplianceReport|FullyQualifiedName~ComplianceExport|FullyQualifiedName~Adhoc`, plus all of `UNIT`. **The guard run** is the whole of `INT` (both table guards).

## Order and parallel work

| Task | Repo | Depends on | Parallel with |
|---|---|---|---|
| 0 Baseline recordings, part 4 table guard, test base | plugin | — | 1, 2, 4 |
| 1 Base tables, release, bump in plugin | base, then plugin | — | 0, 2, 4 |
| 2 Status aggregator, pure (p4s3) | plugin | — | 0, 1, 4 |
| 3 Round read, status service and `control-status` API (p4s3) | plugin | 0, 1, 2 | 4, 6 |
| 4 Follow-up model: assignee, deadline, creator (p4s4) | plugin | 0 | 1–3 |
| 5 Office registration backend (p4s4) | plugin | 1, 3, 4 | 6 |
| 6 Angular "Status" tab, tree, side panel, Adhoc deep link (p4s3) | plugin (+ HOST SCSS) | contracts of 3 | 4, 5 |
| 7 Angular "Udfør fra kontoret" dialog (p4s4) | plugin (+ HOST SCSS) | contracts of 5, 6 | — |
| 8 Playwright | plugin | 0–7 | — |

Spec steps map so: p4s3 = Tasks 1 (`AddControlRuleHits`), 2, 3, 6; p4s4 = Tasks 1 (`AddControlOfficeRegistrations`), 4, 5, 7. The base is released once with both migrations before Task 3. The spec's baseline items for 4b/4c (gRPC `ListEvents`/`GetEvent`/`GetServerInfo`/`GetAttachment`, deliverer payloads) are recorded in 4b's plan.

---

### Task 0: Baseline recordings, the part 4 table guard and the test base

Recorded before any 4a product code; every later task reproduces them byte for byte with the switch off (and Overview with the switch on).

**Files:**
- Create: `INT/ControlSets/Status/ComplianceStatusTestBase.cs`, `INT/ControlSets/Status/StatusBaselineRecordingTests.cs`, `INT/PartFourTableGuard.cs` (no namespace: an assembly-wide `[SetUpFixture]`), `INT/TestData/StatusBaseline/*`
- Modify: `INT/BackendConfiguration.Pn.Integration.Test.csproj` only if the existing `TestData` glob does not copy `TestData/StatusBaseline/*`

**Interfaces:**
- Consumes: `ComplianceRolloutTestBase` (`SetWithAsync`, `NewRollout`, `CreateRolloutAsync`, `StartRunAsync`, `RunPropertyAsync`, `PlaceAsync`), `ControlSetsTestBase` (`SwitchOnAsync`, `SeedPropertyAsync`, `SeedSiteAsync`, `SeedWorkerTagAsync`), `ControlSetsRecording.AssertAsync`/`AssertTextAsync`, `StableNames`
- Produces:

```csharp
public abstract class ComplianceStatusTestBase : ComplianceRolloutTestBase
{
    protected Task<(int LinkId, int ItemPlanningId, int AreaRulePlanningId)> SeedRunningControlAsync(int propertyId, int templateId, int workerTagId, int? placeId = null); // rollout run + planning Start
    // A Compliance row plus a real SDK case (Status 100 when done, with DoneAt/DoneAtUserModifiable and SiteId) and its PlanningCaseSite,
    // deployed the way FieldFrequencyTestBase.OpenRoundAsync deploys a round.
    protected Task<(int ComplianceId, int CaseId)> SeedRoundAsync(int itemPlanningId, int propertyId, DateTime deadline, bool done = false, DateTime? doneAt = null, int? siteId = null);
}
```

`PartFourTableGuard` is a second guard rather than an edit of `NewTableGuard`, because that file is an existing test. Same mechanism (`DiagnosticListener` on `CommandExecuting`, schema DDL and `__EFMigrationsHistory` exempt, failure in `OneTimeTearDown`), for `ControlRuleHits`, `ControlOfficeRegistrations` and their `...Versions`. Exempt: test classes whose name starts with `ComplianceStatus`, `OfficeRegistration` or `ControlFollowUp`; `StatusBaseline*` classes are never exempt.

- [ ] **Step 1: Write the recordings** (`StatusBaselineRecordingTests`, switch never set): the three properties of `ControlSetsBaselineRecordingTests` (site weekly, team-only monthly, inactive yearly plus a slurry-tank rule), each with three past rounds (on time, late, missed). Into `TestData/StatusBaseline/`:

```csharp
Record_Overview(p1|p2|p3|all)        // this year to date
Record_Index(p1|p2|p3)               // status "all", unpaged
Record_EformColumns(p1|p2|p3)
Record_Export(overview|details|report)   // CSV bytes and the Word writer's document text, as ComplianceExportWriterTests reads it
Record_CreateFollowUp_M6             // AdhocTasks, AdhocTaskPhotos, AdhocTaskEvents rows of one M6 body, StableNames tokens
Overview_SwitchOn_EqualsRecording    // SwitchOnAsync, then the four Overview files match unchanged
```

A test writes its file when missing, otherwise asserts. Run once in CI, take the written files from the run, commit them, run again. Expected: PASS twice.
- [ ] **Step 2: Add `PartFourTableGuard`.** Build. CI: the guard run green; `git diff --stat origin/stable -- eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn` is empty.
- [ ] **Step 3: Commit** `test: record compliance report, export and M6 follow-up output before control status`.

### Task 1: Base tables for rule hits and office registrations, release and bump

**Files:**
- Create in `ENT/`: `ControlRuleHit.cs`, `ControlRuleHitVersion.cs`, `ControlOfficeRegistration.cs`, `ControlOfficeRegistrationVersion.cs`; `CONST/ComplianceStatusEnums.cs`; migrations `AddControlRuleHits`, then `AddControlOfficeRegistrations`
- Modify: `BASE/.../Infrastructure/Data/BackendConfigurationPnDbContext.cs` (`DbSet`s next to `ControlOwnPointForms` at :312, indexes next to the `ControlTaskLink` block at :728-739); then plugin `PN/BackendConfiguration.Pn.csproj:289` (`Microting.EformBackendConfigurationBase` 11.0.12 → the released version)
- Test: `BASE/Microting.EformBackendConfigurationBase.Tests/ControlStatusEntitiesUTest.cs`, `ControlStatusMigrationUTest.cs` (derives `MigrationTestBase`, as `ControlSetsMigrationUTest`)

**Interfaces:**
- Produces (namespace `...Infrastructure.Const` for the enum; entities derive `PnBase`, each `*Version` has the same columns plus `<Entity>Id`):

```csharp
public enum ControlHitSource { App = 1, Office = 2 }
public class ControlRuleHit : PnBase {
    int ControlTaskLinkId; int PropertyId; int ComplianceId; int MicrotingSdkCaseId; int FieldId;
    int FieldRuleId /*0 = office deviation*/; FieldRuleAction Action; ControlHitSource Source; bool EvidenceMissing;
    int? AdhocTaskId; DateTime? RemindOn /*date*/; string Text /*varchar 1000, null*/ }
// unique UX_ControlRuleHits_Case_Field_Rule (MicrotingSdkCaseId, FieldId, FieldRuleId); indexes ControlTaskLinkId, AdhocTaskId
public class ControlOfficeRegistration : PnBase {
    int MicrotingSdkCaseId /*unique UX_ControlOfficeRegistrations_Case*/; int RegisteredByUserId;
    string RegisteredByName /*varchar 250*/; DateTime RegisteredAt; string Note /*varchar 1000, null*/ }
// DbSets: ControlRuleHits, ControlRuleHitVersions, ControlOfficeRegistrations, ControlOfficeRegistrationVersions
```

- [ ] **Step 1: Write the failing tests**

```csharp
// ControlStatusEntitiesUTest
Create_ThenUpdate_CopiesEveryColumnToVersion("ControlRuleHit" | "ControlOfficeRegistration")   // reflection, as ControlSetEntitiesUTest
SecondHitSameCaseFieldRule_IsRefused; SecondRegistrationForCase_IsRefused                     // DbUpdateException
// ControlStatusMigrationUTest
Migrations_AreAdditiveOnly   // in plan order after AddControlOwnPoints; Up has only CreateTable/CreateIndex; existing rows kept;
                             // information_schema of every pre-existing table identical; model has no change missing from the snapshot
```

- [ ] **Step 2: Build** the base solution. Expected: fails on the missing types.
- [ ] **Step 3: Add the enum, entities, context configuration and both migrations.** Anything but `CreateTable`/`CreateIndex` in a generated `Up` means the model touched an existing table: fix the model, not the migration.
- [ ] **Step 4: Push, open the base pull request.** CI (base test project) green. Commit `feat: tables for control rule hits and office registrations`.
- [ ] **Step 5: Release and bump.** Merge when green, release through the normal workflow, confirm the version on nuget.org via the release run's log with `gh`. Bump the plugin, build, run `UNIT`, push; CI green. Commit `chore: use the base with control rule hit and office registration tables`.

### Task 2: The status aggregator (p4s3)

Pure code, no database: groups rounds by property, group, area and control and counts them.

**Files:**
- Create: `SVC/ComplianceStatus/ControlStatusAggregator.cs`; models in `MOD/ComplianceStatus/ControlStatusModels.cs`
- Test: `UNIT/Services/ControlStatusAggregatorTests.cs`

**Interfaces:**
- Consumes: `ControlEffectiveState`, `ControlEffectiveStateReader.Danish` (part 3); `PropertyLocationKind` (base); `ControlRound` (shape below, produced by Task 3)
- Produces:
  - Models: `ControlStatusNumbers` (Done, Due, Percent?, NotDone, OpenFollowUps, ControlPoints); a set row (SetId, Name, IsLocked, PropertyCount, Numbers); a set (row + properties); property (Id, Name, Chr, Numbers, groups); group (FolderId 0 = none, Name, Numbers, whole-property controls, areas); area (PropertyLocationId?, Name, Missing, Numbers, controls); control (LinkId, Name, StateText, Numbers).
  - `ControlRound` record: ComplianceId, PlanningId, PropertyId, MicrotingSdkCaseId, Deadline, Done, DoneDate?, WorkerSiteId?, ComplianceRemoved.
  - `internal static ControlStatusAggregator` with `Count(rounds, today)`, `Tree(StatusInput)`, `Totals(StatusInput)`. `StatusInput` carries the controls (one per current Main link, with the set of every planning id of its key: all generations, Main and OwnPoints), the rounds, open follow-ups by link id, missing areas (property, group, kind), and the names of properties, top-level folders and places, plus today.

Rules the tests pin:
- Due = deadline date before today, or today and done (today's rule, `Aggregate` :1503-1514). Done counts only due rounds; NotDone = due and not done; a late round is done.
- Percent: `Math.Round(done / due * 100, MidpointRounding.AwayFromZero)`, null when due is 0; above a control it comes from summed Done/Due (weighted), never averaged.
- Rounds map to the control whose planning ids hold them, so own points and earlier generations roll in; `ControlPoints` counts current Main links only.
- Group = the template's top-level `ControlFolder`; no folder → "Uden kontrolområde", sorted last. `LocationKey` 0 sits directly under the group. A missing area is a row with `Missing = true`, named "Stald"/"Rum"/"Udendørs", zero numbers, sorted last. `StateText` = `ControlEffectiveStateReader.Danish`.

- [ ] **Step 1: Write the failing tests**

```csharp
Count_DueRule_TodayOpenNotDue_TodayDoneDue_YesterdayOpenNotDone
Count_LateDone_IsDone; Count_NothingDue_PercentNull; Percent_OneOfEight_Is13
Tree_Levels_PropertyGroupAreaControl              // subfolders of "Kontrolplan" roll up to it
Tree_OwnPointsRollIntoMain_CountedOnceAsControlPoint
Tree_ClosedAndRecreated_RoundsOfBothGenerationsOneControlPoint   // Review Focus 3
Tree_MissingArea_And_NoFolder_SortedLast
Totals_AreWeighted_NotAveraged                    // 1/1 + 0/100 -> 1 %
```

- [ ] **Step 2: Run** `dotnet test UNIT --filter "FullyQualifiedName~ControlStatusAggregator"`. Expected: build fails.
- [ ] **Step 3: Implement** as pure static code.
- [ ] **Step 4: Run** the class and all of `UNIT`. Expected: PASS.
- [ ] **Step 5: Commit** `feat: count control rounds per property, group, area and control`.

### Task 3: Round read, the status service and the `control-status` API (p4s3)

**Files:**
- Modify: `SVC/BackendConfigurationComplianceReportService/BackendConfigurationComplianceReportService.cs`: `CandidateFilter` (:2062) gets `PlanningIds`; `BuildCandidateSet` (:410) applies it right after the `PropertyId` filter (:428-431); one new internal method `ReadControlRoundsAsync`. No other line changes.
- Create: `SVC/ComplianceStatus/IComplianceStatusService.cs`, `ComplianceStatusService.cs`, `ComplianceStatusErrors.cs`; `CTL/ComplianceStatusController.cs`; round models in `MOD/ComplianceStatus/`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (one `AddTransient`), `PN/Resources/localization.json`, `INT/ControlSets/Status/ComplianceStatusTestBase.cs` (registration)
- Test: `INT/ControlSets/Status/ComplianceStatusServiceTests.cs`, `INT/ControlSets/Status/StatusBaselineRoutesTests.cs`

**Interfaces:**
- Consumes: `ControlStatusAggregator`, `ControlRound` (Task 2); `ControlEffectiveStateReader.Read` (part 3); `ComplianceFutureTaskGuard.TodayInCopenhagen`; `ComplianceRequestException`; `ComplianceModuleResponses.RunAsync` (as `CompliancePlanningController`)
- Produces:

```csharp
// CandidateFilter: null = today's behaviour (every existing caller leaves it null).
public IReadOnlyCollection<int>? PlanningIds { get; init; }
// On BackendConfigurationComplianceReportService; the status service takes the concrete class from DI.
internal Task<IReadOnlyList<ControlRound>> ReadControlRoundsAsync(IReadOnlyCollection<int> planningIds,
    IReadOnlyCollection<int> propertyIds, DateTime from, DateTime to, DateTime today, CancellationToken ct = default);
```

| Route (under `api/backend-configuration-pn/compliance-module`) | `IComplianceStatusService` method |
|---|---|
| `GET control-status?from&to` | `ListAsync(DateTime from, DateTime to, CancellationToken ct) : OperationDataResult<List<ControlStatusSetRowModel>>` |
| `GET control-status/sets/{id}?from&to` | `GetSetAsync(int setId, DateTime from, DateTime to, CancellationToken ct) : OperationDataResult<ControlStatusSetModel>` |
| `GET control-status/controls/{linkId}/rounds?from&to` | `GetRoundsAsync(int linkId, DateTime from, DateTime to, CancellationToken ct) : OperationDataResult<ControlRoundsModel>` |

`ControlRoundsModel`: link id, control and property name, sub-controls (field id, Danish label), and per round: compliance id, date, due, done, done date, worker initials, registered by office with the registrar's name, deviations (field, text, Adhoc id, open), remind-on (always null in 4a) and `CanRegister`.

Rules the tests pin:
- Period: the client resolves the presets (År til dato, Kalenderår, Valgfri periode) to `from`/`to` dates; the server takes dates only and refuses `from > to` or `from` before 2000-01-01 with 400 "Vælg en gyldig periode". This matches spec section 3: the presets are only UI.
- `ReadControlRoundsAsync`: no planning ids → `[]` and no statement. Otherwise `CatchUpPastOccurrencesAsync(propertyIds)`, then `BuildCandidateSet` with `PlanningIds`, `DateFrom = from.AddDays(-CompletedLogPlacement.DeadlineReachDays)` (Review Focus 1), `DateTo = EndOfDay(max(to, today))` (a late completion, as the spec says), `Status = "all"`, `ComputeDisplayFields = true`, `Today = today`, no projection, no on-demand completions. Keep only rows whose `Candidate.Deadline.Date` is in `[from, to]`. `DoneDate` = `CompletedLogPlacement.DoneDate(DoneAtUserModifiable, DoneAt)`. Rows done by another worker (#1371) and hidden overdue rounds (#1325) are handled exactly as on the Compliance page, because phase C is reused.
- The service reads the switch first. A set's controls: live rollouts of the set → live links, grouped by (`PropertyId`, `ControlTemplateId`, `LocationKey`); the control is the highest-generation Main link; its planning ids are every `ItemPlanningId > 0` of the key. State from `ControlEffectiveStateReader.Read`.
- Open follow-ups, one query: hits with an `AdhocTaskId` whose task is live, not Done or Archived, not `Completed`, not `Archived`; counted now, not per period (ruling), and mapped to the key's current link. M6 follow-ups have no hit and are never counted.
- Missing areas: an `EachStable`/`EachRoom`/`EachOutdoor` set template on a rollout property without a live Compliance place of that kind.
- List: every live set, locked first, then by name; `PropertyCount` = distinct live rollout properties.
- Rounds: newest first; initials = first letter of the first and the last word of the SDK site name, upper case (a private static helper); registrar from `ControlOfficeRegistrations`, deviations from `ControlRuleHits`; `CanRegister` = due, not done, case deployed, Compliance row live, control not Closed or DeletedOutside. The registrar's name appears in no existing endpoint.

- [ ] **Step 1: Write the failing tests**

```csharp
// ComplianceStatusServiceTests (switch on)
Rounds_OnlyOfTheSetsPlannings                              // an ordinary task's rounds on the same property are absent
Rounds_DecemberRoundDoneInJanuary_CountsInDecember
Rounds_DoneBeforePeriodStart_DeadlineInPeriod_Included     // Review Focus 1
Rounds_DoneByAnotherWorker_IsDone; Rounds_HiddenOverdue_Absent
GetSet_CountsPerControl_LateIsDone_OwnPointsRolledIn
GetSet_ClosedAndRecreated_KeepsHistory
GetSet_MissingStableArea_GreyRow
GetSet_OpenFollowUps_OnlyOpenTasksWithHits                 // hit -> open task counts; hit -> Done task not; M6 follow-up not
List_LockedFirst_ThenByName
GetRounds_RegistrarDeviationInitials_AndCanRegister        // one done round "AH", one office-registered round with its deviation's Adhoc id
InvalidPeriod_Answers400
// StatusBaselineRoutesTests (switch off)
EveryNewRoute_Answers404(route)                            // every control-status and office-registration route, parameterised
StatusBaseline_RecordingsStillMatch                         // every Task 0 recording
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement** the filter property, the one `Where`, the round read, the service and the controller.
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the classes, `ComplianceReport*`, `ComplianceDoneDatePlacementTests`, `CompliancePlanningServiceTests`.
- [ ] **Step 5: Commit** `feat: control status per set, property and control, with its rounds`.

### Task 4: Follow-up model: assignee, deadline and creator (p4s4)

**Files:**
- Modify: `MOD/Adhoc/AdhocFollowUpModels.cs:12-24` (three optional properties), `SVC/BackendConfigurationAdhocService/BackendConfigurationAdhocService.FollowUp.cs` (`ValidateFollowUpAsync`, `InsertFollowUpAsync`)
- Test: `INT/ControlSets/Status/ControlFollowUpModelTests.cs`

**Interfaces:**
- Consumes: in-class helpers `AppendAssignmentLogAsync`, `AdhocEvents.AppendAsync`, `QueuePushAsync`, `EffectiveRecipientsAsync`, `AdhocTransitions.ApplyStatus`, the deadline derivation in `BackendConfigurationAdhocService.Deadline.cs:51-90`
- Produces: `AdhocFollowUpCreateModel` gains `int? AssigneeSiteId`, `DateOnly? DeadlineDate`, `string? CreatorName`.

Rules the tests pin:
- All three null: exactly today's rows (Task 0's `Record_CreateFollowUp_M6`).
- `CreatorName` (1..250 after trim) is stamped on the task and its Created event; null keeps "Kontrol i AppM6".
- `DeadlineDate` is written as an ordinary create writes it (legacy `Deadline` derived the same way), so the task is not "Snarest".
- `AssigneeSiteId` not a live `PropertyWorker` of the property → `ArgumentException`, nothing written. Otherwise status New, one `AdhocTaskAssignment` with its log, events Created then Dispatched, and an `Assigned` push to the worker keyed on Dispatched, as `AppendCreatedAsync` does for a web create with recipients (spec: notifies as a normal create).
- A repeat with the same `SourceRef` answers with the first task, whatever the new fields say.

- [ ] **Step 1: Write the failing tests**

```csharp
NewFieldsNull_EqualsM6Recording
WithAssigneeDeadlineAndCreator_StartsNew_Assigned_PushQueued_NotAsap
AssigneeNotOnProperty_Refused_NothingWritten
Replay_SameSourceRefOtherAssignee_ReturnsFirstTask
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the class and every `Adhoc*` integration class.
- [ ] **Step 5: Commit** `feat: optional assignee, deadline and creator on follow-ups`.

### Task 5: "Udfør fra kontoret" backend (p4s4)

**Files:**
- Create: `SVC/ComplianceOfficeRegistration/IComplianceOfficeRegistrationService.cs`, `ComplianceOfficeRegistrationService.cs`, `OfficeAnswerValidator.cs`, `ComplianceOfficeRegistrationErrors.cs`; `CTL/ComplianceOfficeRegistrationController.cs`; models in `MOD/ComplianceOfficeRegistration/`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (one `AddTransient`), `PN/Resources/localization.json`, `INT/ControlSets/Status/ComplianceStatusTestBase.cs`
- Test: `UNIT/Services/OfficeAnswerValidatorTests.cs`, `INT/ControlSets/Status/OfficeRegistrationServiceTests.cs`

**Interfaces:**
- Consumes: `IBackendConfigurationCompliancesService.Update(ReplyRequest, string source)` (unchanged), `ComplianceFutureTaskGuard.ComplianceSource`/`.TodayInCopenhagen`, `LeftOutFields.ReadAsync`, `core.CaseRead(caseId, language)`, `IUserService.UserId`/`.GetCurrentUserFullName()`, `IBackendConfigurationAdhocService.CreateFollowUp` with Task 4's fields, Task 1's entities
- Produces:

| Route | `IComplianceOfficeRegistrationService` method |
|---|---|
| `GET rounds/{complianceId}/office-registration` | `GetAsync(int complianceId, CancellationToken ct) : OperationDataResult<OfficeRegistrationFormModel>` |
| `POST rounds/{complianceId}/office-registration` | `RegisterAsync(int complianceId, OfficeRegistrationModel model, CancellationToken ct) : OperationDataResult<OfficeRegistrationResultModel>` |

Shapes: the form carries the round (property, control, planned date), the default worker and the property's workers, and per field its id, label, description, type, required, `OfficeCanFill`, options (key, text), unit, limits and decimals; plus `AlreadyRegistered`. The posted model carries site id, done date, optional note and per field a value, a deviation flag and its note. The result carries the case id, follow-up task ids, `AlreadyRegistered` and warnings. `OfficeAnswerValidator.Validate(fields, answers, note)` returns error keys and the canonical values: Number invariant ("2,5" → "2.5"), CheckBox "checked"/"unchecked", SingleSelect an option key, MultiSelect keys joined by "|", Date "yyyy-MM-dd".

Rules the tests pin (`RegisterAsync`):
- Refusals, before anything is written: round not found or not a live control's round (`Compliance.PlanningId` = a live link's `ItemPlanningId` on the same property) → 404; already done (Compliance removed or SDK case Status 100) or not deployed (`MicrotingSdkCaseId` 0) → 409 "Runden er allerede udført" / "Runden er ikke sendt ud endnu"; deadline after today → 400 (existing `FutureTaskCannotBeCompleted`); done date after today (Copenhagen) → 400 "Udført dato må ikke ligge i fremtiden"; worker not a live site and `PropertyWorker` on the property → 400 "Medarbejderen arbejder ikke på ejendommen"; validator errors → 400 ("<label>: skal udfyldes", "<label>: skal være et tal", unknown option or field, "Beskriv afvigelsen", note over 1000). Picture fields are never required here and take no value (ruling: a photo is taken in the app).
- A `ControlOfficeRegistrations` row already exists for the case: create the follow-up for each of its hits with `AdhocTaskId` null (Review Focus 4), answer 200 with `AlreadyRegistered`, write nothing else.
- The reply: `ReplyRequest { Id = caseId, ExtraId = complianceId, SiteId, DoneAt = DoneDate.Date as UTC, IsDoneAtEditable = true }` whose `ElementList` mirrors the host's case edit (one `CaseEditRequestField` per data item, `FieldValues[0].FieldId` = the SDK FieldValue's id from `CaseRead`, as `case-edit-element.component.ts:56` sends it; left-out and empty fields not sent), passed to `Update(..., ComplianceFutureTaskGuard.ComplianceSource)`. A failed result → 409 with its message (the second of two concurrent POSTs lands here).
- After `Update` succeeds, in a try/catch that logs to Sentry and never fails the request: the registration row (user id, full name trimmed to 250, now, note); then per deviation a hit (`FieldRuleId = 0`, `Action = CreateFollowUp`, `Source = Office`, note in `Text`) and, only if this insert won the unique key, `CreateFollowUp` with title "<kontrol> – <felt>" (at most 250, the control part shortened), description "<note> · <ejendom>", assignee = the chosen worker, deadline = done date + 7 days, creator "Compliance (ny)", `SourceRef` `ctl:{complianceId}:{fieldId}:{ruleId}` (label and trace only), then `AdhocTaskId` written. A follow-up that fails adds the warning "Opfølgningen kunne ikke oprettes; den oprettes ved næste forsøg". Nothing extra goes into the SDK case.
- `GetAsync`: fields from `CaseRead` in the user's language minus left-out fields; unit, limits and decimals from SDK `Fields` by id (one query); default worker = the site that completed most of this control's done cases (all generations), ties to the lowest id, only if still a worker on the property.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT OfficeAnswerValidatorTests
Validate_RequiredMissing_RefusedWithLabel; Validate_PictureRequired_NotEnforced
Validate_NumberWithComma_StoredInvariant; Validate_NumberNotParsable_Refused     // Review Focus 5
Validate_UnknownOptionKey_Refused; Validate_DeviationWithoutNote_Refused
// INT OfficeRegistrationServiceTests (switch on)
Register_WorkerAndDateOnCase_RegistrarOnlyInNewTable_ExistingIndexShowsWorkerNotRegistrar
Register_Deviation_OneFollowUpAssignedDueIn7Days        // New, assigned to the worker, DeadlineDate = done + 7, creator "Compliance (ny)"
Register_Repeat_MakesNothingNew
Register_FollowUpFails_RegistrationKept_RepeatFinishesIt // Review Focus 4
Register_TwoConcurrent_OneRegistrationOneFollowUp        // Review Focus 2
Register_Refused_NothingWritten(case)                    // one case per refusal class: not a control, already done, future date, worker not on property, validator error
Get_DefaultWorker_MostFrequent_FieldsWithoutLeftOut
```

- [ ] **Step 2: Run `UNIT`; build.** Expected: fails.
- [ ] **Step 3: Implement** the validator, service and controller.
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the classes, `ComplianceCompletion*`, `CompliancePageFutureTaskGuardTests`, `Adhoc*`.
- [ ] **Step 5: Commit** `feat: register a control round from the office on behalf of a worker`.

### Angular notes (Tasks 6 and 7)

The specs run in CI's `test-angular-client` job (`npx ng test --watch=false --include='src/app/plugins/modules/backend-configuration-pn/**/*.spec.ts'` inside the host checkout); push and read that job. Services are `providedIn: 'root'` and use `COMPLIANCE_API_ROOT`; models are camelCase mirrors of the C# ones. SCSS and i18n as in Global Constraints. Commit any HOST SCSS rule separately in eform-angular-frontend: `style: control status bars, chips and the office dialog`.

### Task 6: Angular "Status": tab, set table, tree, side panel and the Adhoc deep link (p4s3)

**Files:**
- Create under `CM/`: `components/status-page/`, `components/status-set-tree/`, `components/status-rounds-panel/` (standalone, each `*.component.ts/html` + `*.spec.ts`), `services/compliance-status.service.ts`, `models/compliance-status.models.ts`
- Modify: `CM/components/module-tabs/module-tabs.component.ts` (`'status'` in `ComplianceModuleTab`, `{tab: 'status', label: 'Compliance module: Status'}` after planning), `CM/compliance-module.routing.ts` (`{path: 'status', component: ComplianceStatusPageComponent}` after planning), the two sanctioned one-entry spec extensions; `NG/modules/adhoc/components/adhoc-container/adhoc-container.component.ts` (on init, a `?task=<id>` query parameter calls the existing `openPanel(id)` once; without it nothing changes); i18n files
- Create: `NG/modules/adhoc/components/adhoc-container/adhoc-container.deep-link.spec.ts`

**Interfaces:**
- Consumes: Task 3's routes and models.
- Produces: `ComplianceStatusService` with `getSets(from, to)`, `getSet(setId, from, to)`, `getRounds(linkId, from, to)`. The page resolves the period presets to dates: År til dato = 1 January this year to today, Kalenderår = 1 January to 31 December of this or last year, Valgfri periode = the chosen Fra and Til. `StatusRoundsPanelComponent` has `@Output() register = new EventEmitter<number>()` (compliance id), used by Task 7. "Åbn i Adhoc" links to `/plugins/backend-configuration-pn/adhoc-tasks?task=<id>`. The tree component colours a row green at 95 % or more, yellow at 85-94 %, red under 85 %, neutral without a percentage, and grey dashed for a missing area.

UI copy (Danish): "Status", "Periode", "År til dato", "Kalenderår {{year}}", "Valgfri periode", "Fra", "Til", "Kontroller", "Ejendomme", "Kontrolpunkter", "Udført", "Udført %", "Ikke udført", "Åbne opf.", "Ingen udførte endnu", "CHR {{chr}}", "Uden kontrolområde", "Findes ikke på ejendommen", "Delkontroller", "Udførelser", "Afvigelse", "Åbn i Adhoc", "påmindelse {{date}}", "reg. af kontoret", "Ingen udførelser i perioden". Layout as the spec's Status sketch, only "Træ pr. ejendom"; the "Ikke udført" chip has the phone icon, a locked set the lock icon.

- [ ] **Step 1: Write the failing tests**

```ts
// status-page
it('lists sets locked first with a lock icon, and shows bar, n/N, %, Ikke udført and Åbne opf.')
it('resolves År til dato, Kalenderår and Valgfri periode to from/to, and does not fetch while Fra is after Til')
// status-set-tree
it('nests property (name · CHR), group, area and control, colours 95/94/85/84 % as green/yellow/yellow/red, and shows a missing area grey dashed and last')
// status-rounds-panel
it('shows each round with date, chip, initials, reg. af kontoret and deviations linking to Adhoc, and emits register only when canRegister')
// adhoc-container.deep-link.spec
it('opens the task panel once for ?task=42 and does nothing without the parameter')
// sanctioned: module-tabs spec expects [..., 'Planlægning', 'Status']; routing spec adds ['status', ComplianceStatusPageComponent]
```

- [ ] **Step 2: Push.** Expected: the new specs FAIL in `test-angular-client`.
- [ ] **Step 3: Implement** with mocked services in the specs.
- [ ] **Step 4: Push.** CI: `test-angular-client` green.
- [ ] **Step 5: Commit** `feat: Status tab with set table, drill-down and rounds panel`.

### Task 7: Angular "Udfør fra kontoret" dialog (p4s4)

**Files:**
- Create under `CM/`: `components/office-registration-dialog/` (standalone + spec), `services/compliance-office-registration.service.ts`, `models/compliance-office-registration.models.ts`
- Modify: `CM/components/status-page/` (opens the dialog on the panel's `register`, reloads set and panel after success), i18n files

**Interfaces:**
- Consumes: Task 5's routes and models; Task 6's `register` output.

UI copy (Danish): "Udfør fra kontoret", "Udført af", "Udført dato", "Note (valgfri)", "Afvigelse", "Beskriv afvigelsen – der oprettes en opfølgning i Adhoc", "Billeder kan kun tages i appen", "Registrer", "Annuller", "Registreres som udført af den valgte medarbejder på den valgte dato. Eksterne rapporter viser kun medarbejderens initialer.", "Runden er allerede registreret". Server messages are shown as they come.

- [ ] **Step 1: Write the failing tests**

```ts
it('shows property, control and planned date, pre-selects the default worker, and refuses a done date after today')
it('renders Number with unit and decimals, selects, CheckBox, Text, Date, and Picture as an app-only note; blocks Registrer while a required field is empty')
it('requires a note when Afvigelse is on, posts once (button disabled in flight), and reports follow-up ids and warnings')
```

- [ ] **Step 2: Push.** Expected: FAIL in `test-angular-client`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Push.** CI green.
- [ ] **Step 5: Commit** `feat: register a round from the office in the Status tab`.

### Task 8: Playwright

**Files:**
- Create: `PW/zn/compliance-status-off.spec.ts`, `PW/zn/compliance-status.spec.ts`, `PW/zn/compliance-status.helpers.ts` (seeding through the API as part 3's helpers do). The `zn` shard exists; no workflow change.

- [ ] **Step 1: Write the specs**

```ts
// compliance-status-off.spec.ts (never sets the switch)
test('no "Status" tab, /compliance-module/status redirects, and the Compliance page shows the numbers read via API before the spec')
// compliance-status.spec.ts (setup: PUT compliance-module/status true; teardown: false)
test('the set table shows Miljøtilsyn first with its lock, and a period change reloads through control-status')
test('drill down to a control, open its rounds panel, and see a done round with initials and a missed one as Ikke udført')
test('register the missed round from the office with one Afvigelse: the chip turns Udført, the panel shows reg. af kontoret and an Adhoc id that opens the task')
```

- [ ] **Step 2: Push and let CI run.** `gh pr checks` / `gh run view`: shard `zn` and every existing shard green. Classify any red shard per `CLAUDE.md` rule 10 first.
- [ ] **Step 3: Report to the maintainer** what was run, with counts against the spec's table for p4s3 + p4s4, and the pull requests (base, plugin, eform-angular-frontend if a style was added).

---

## Gaps found in the spec, ruled here

- `GET compliance-module/status` is taken by the module switch; the API is `control-status` (correction at the top).
- Widening only the period's end loses a round done before the period starts; the round read also widens the start by `CompletedLogPlacement.DeadlineReachDays` and filters by deadline afterwards (Review Focus 1).
- "Current generation" for rounds would drop a recreated control's history; rounds of every generation count, Kontrolpunkter counts the current control (Review Focus 3).
- The period presets are UI only: the client sends `from`/`to`.
- Open follow-ups are counted now, not per period.
- A template without a folder is grouped under "Uden kontrolområde"; a missing area is named by its kind.
- Picture fields cannot be filled from the office and are not required there.
- The office path's "replay" is a repeat POST; it only finishes hits left without a task.
- Adhoc had no deep link by id; a `?task=<id>` parameter that only calls the existing `openPanel` is added.
- The plugin's frontend specs run on Vitest through `ng test`, not Jest; the spec's "Jest" counts mean these.
