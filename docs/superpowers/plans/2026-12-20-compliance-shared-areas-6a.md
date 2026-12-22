# Shared areas, release 6a (p6s1 + p6s2) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Halebid (the new `TailBite*` module, deployed at no customer) keeps its places as shared areas (`PropertyLocations`) and its own place table is dropped. "Compliance (ny)" › "Planlægning" › "Områder" shows every area of the property with a "Bruges i" column. The per-tenant setting for the Adhoc/Flydelag switch exists and is read, and is always off. No existing tenant sees a change, and the legacy "05. Halebid" flow is not touched.

**Architecture:** One base migration empties every `TailBite*` table, drops `TailBiteLocations`, points four Halebid tables at `PropertyLocations` with a real FK, and makes `PropertyLocations.QrCode` unique. In the plugin, one static projection `TailBiteAreas.Query` replaces `db.TailBiteLocations` in every Halebid reader. It gives back the same shape, so the readers barely change and `OutbreakEvaluator` does not change: the property's `PropertyRoot` area is the root, and top-level Halebid areas hang under it. Writes go through `SharedAreaStore`, which takes in part 3's module-aware soft delete. Part 3's four existing location routes keep their paths and shapes, but their actions now call a new `SharedLocationService`: it serves the whole tree with "Bruges i", takes the Halebid lock and applies the cross-module rules. Only "set modules" gets a new route. flutter-halebid keeps its wire contract and wipes its local place data on upgrade.

**Tech Stack:** .NET 11 (net11.0), EF Core on MariaDB (Pomelo), NUnit, NSubstitute, Testcontainers, Angular 21 with Vitest specs run by `ng test` (the spec's "Jest" means these), Playwright (CI only), Flutter/Drift (flutter-halebid).

**Spec:** `docs/superpowers/specs/2026-12-20-compliance-shared-areas-all-modules-design.md` at `4f37ec2a0`. Its section "Decided by René" is binding. This plan covers its release row **6a** only: p6s1 and p6s2. 6b (Kemi) and 6c (the switch screen, Adhoc and tanks) get their own plans.

**Routes** (coordinator's ruling C1; checked against every `[Route]`/`[Http*]` template in `PN/Controllers`):
- These stay on part 3's paths in `ComplianceLocationsController` and are extended in place:
  - `GET compliance-module/properties/{propertyId:int}/locations`
  - `POST compliance-module/properties/{propertyId:int}/locations`
  - `PUT compliance-module/locations/{id:int}`
  - `DELETE compliance-module/locations/{id:int}?closeControls=<bool>` (`closeControls` is a query parameter, as today)
- New, in a new `SharedLocationsController`: `PUT compliance-module/shared-locations/{id:int}/modules` with the body `{"modules": [1, 2]}` (`SharedLocationModulesModel`).
- The spec's API table names `…/shared-locations` for the tree, rename and move. That is a **deviation** for René (see "Needs René"). `ControlSetsBaselineLocationsTests.EveryLocationRoute_Answers404` pins the route set of `ComplianceLocationsController` (`:59`). That is why "set modules" lives in a separate controller.
- `ComplianceLocationService` (the `IComplianceLocationService` service) is not changed in behaviour, and `ComplianceLocationServiceTests` stays green unedited. The four controller actions take `[FromServices] SharedLocationService shared` as a parameter, so the controller's constructor does not change. The route baseline test only builds the controller and never binds an action.

## Global Constraints

- The binding rule: no existing tenant may see any change in what it already uses. Every changed or new admin path sits behind `ComplianceModuleFilter` (`BackendConfigurationSettings:ComplianceModuleEnabled`) and `[Authorize(Roles = EformRole.Admin)]`. Adhoc, the area-rule screens, tank tasks and their emails are not touched in 6a, and their Task 0 recordings stay byte-identical. They do so with the module off, and also with the shared-areas setting on while the module is off.
- **The legacy Halebid flow is untouchable:** area "05. Halebid", eForm "05. Halebid og risikovurdering" (SDK `OriginalId` 1412) and `AreaRule.TailBite` (`ENT/AreaRule.cs:54`). No migration, query or screen of this plan reads or writes them. `git diff origin/stable -- PN/Infrastructure/Helpers PN/Services/BackendConfigurationAreaRulePlanningsService PN/Services/BackendConfigurationAreaRulesService` must be empty.
- Migrations live only in eform-backendconfiguration-base (master). There is one migration, `SharedAreasHalebid`. It may delete rows and change tables only for `TailBite*` (Decided 5). On `PropertyLocations` it only adds the unique `QrCode` index. Any other table it touches is a stop.
- All projects stay on .NET 11 (`net11.0`, SDK 11.0.x).
- **Existing tests.** Halebid's own tests (new code, not in production) may change, and each one is named in Task 1, 2 or 3. René approved three non-Halebid edits: the Halebid exemption and its pin tests in `NewTableGuard`, `ControlSetsBaselineLocationsTests:79-110`, and the delete at `NotificationLogOverviewTests:71`. Anything beyond those three is listed under "Needs René", and its task does not commit before he answers. Any other existing test that turns red is a stop: report it.
- These pass **unedited**: part 3's `locations-dialog.component.spec.ts`, `planning-page.component.spec.ts`, `ComplianceLocationServiceTests`, `ControlSetsBaselineLocationsTests.EveryLocationRoute_Answers404`, `ComplianceModuleControllersTests`, and `zn/compliance-sets.spec.ts`. The latter waits on the exact pathname `properties/{id}/locations` at `:666`, `:677` and `:679`, and posts `{parentId, kind, name}` at `:227`.
- Constructor rule: no existing class gets a required new constructor parameter.
- English identifiers, Danish UI text. Every UI string is an i18n key in `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts` and `ukUA.ts`. Server error texts are keys in `PN/Resources/localization.json`, each carrying all 26 language codes of its neighbour `ComplianceLocationNameTaken` (`:13209`): Danish in `da`, the English text in every other code, as that neighbour does. Before adding a key, grep both the `'Key':` and the `Key:` form in every language file, and never add a duplicate.
- SCSS lives only in eform-angular-frontend. Reuse `.chip`/`.chip-selected` and the dialog's existing table styles. 6a adds no SCSS. If a task finds it needs some, that is a stop.
- Integration tests use Testcontainers (`INT/TestBaseSetup.cs:52`, one container per fixture class, random port), and never port 3306. The base test project hard-codes `localhost:3306`, so it runs **in CI only**. Locally run `dotnet build` and `UNIT` only, and check CI with `gh pr checks` / `gh run view`.
- Frontend unit tests are Vitest specs run by `ng test`: in CI the `test-angular-client` job; locally a scratch host copy as in the binding constraints file.
- Playwright runs in CI only and follows this repository's `CLAUDE.md`. Every wait uses `UI_TIMEOUT`/`API_TIMEOUT`/`SLOW_API_TIMEOUT`, and every response goes through `waitForApiResponse`. No `page.waitForTimeout()`, no retries, no soft asserts, no bare `.first()` or `{ force: true }`, and menus go through `openRowActionMenu`. Classify a red shard (rule 10) before you touch code.
- Flutter: `flutter analyze` and `flutter test` locally and in CI. The Linux-desktop smoke against a local server is a controller step (Task 7). Workers never touch the :5000/:5001 backend.
- **Release (pre-approved cascade):**
  1. Base 11.0.15. Bumping from 11.0.12 also ships 11.0.13's and 11.0.14's migrations (parts 4a and 5, new tables only) to every tenant.
  2. The plugin, which migrates at start-up.
  3. The service bump, with the plugin or after it. Never before it: the service also runs `Database.Migrate()` at start-up (SVCREPO `ServiceBackendConfigurationPlugin/Core.cs:218`), and a migrated schema would break an old plugin. The old service is compatible with the new schema, so the service may lag.
  4. flutter-halebid.

  The host has no change. A pull request is merged when all relevant checks are green (CLA, FOSSA and Codacy are ignored).
- Stage files by name in a separate call from the commit; never `git add .` or `-a`. Before every commit, run code-reviewer and code-simplifier subagents in parallel. Every commit message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Refer to sibling repositories by name only. This repository is public.

## Review Focus

1. **Ticking a module again, or Halebid re-creating a name it deleted.** The unique (`PropertyLocationId`, `Module`) index (`CTX:724`) refuses a second row, so the removed row must be revived (`WorkflowState = Created`, `Update`), never inserted again. (Task 3 `AddModule_AfterRemove_RevivesTheRow`, Task 4 `Create_SameNameAsDeletedHalebidArea_RevivesRow`, Task 5 `SetModules_UntickThenTick_OneRow`)
2. **An area whose parent is not a live Halebid area.** Old data, or a parent unticked before closed-upward existed, must not crash `OutbreakEvaluator` with a `KeyNotFoundException` (`snapshot.Locations[c]`, `OutbreakEvaluator.cs:118`). `TailBiteAreas` hangs such an area under the root. (Task 3 `Snapshot_AreaUnderNonHalebidParent_HangsUnderRoot`)
3. **Halebid switched off and on again, or switched on for the first time after the migration emptied `TailBiteProperties`.** There is exactly one root, found by kind, and the default rule is on it. (Task 3 `Enable_Twice_OneRoot`, `Enable_OffOn_SameRoot`)
4. **"stald 1 " against "Stald 1", on create, rename and move.** A create links to the same area and never makes a duplicate. A rename or move onto a taken name is refused, and Halebid's own duplicate still answers `TailBiteValidationException`. (Task 4 `Create_SameName_Cases`, `Move_IntoParentWithComplianceSiblingOfSameName_Refused`; Task 5 `Update_MoveOntoTakenName_Refused`)
5. **A tick in "Områder" while a Halebid manager creates the same name.** The result is one area and one row. Every `SharedLocationService` write on a property with a `TailBiteProperties` row runs inside the same `ITailBitePropertyLock`, and `closeLinks` runs before it, outside it. (Task 5 `SetModules_ParallelWithTailBiteCreate_OneAreaOneRow`, `Delete_ClosesLinksOutsideTheLock`)

## Paths

- `BASE` = sibling repository eform-backendconfiguration-base. New worktree, branch `feat/shared-areas-halebid`, from origin/master `2ec42c2` (11.0.14). `ENT` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities`, `CTX` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/BackendConfigurationPnDbContext.cs`, `ENUMS` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Const/ComplianceControlEnums.cs`, `BT` = `BASE/Microting.EformBackendConfigurationBase.Tests`.
- `SVCREPO` = sibling repository eform-service-backendconfiguration-plugin. New worktree, branch `chore/base-11.0.15`, from origin/stable.
- `APP` = flutter-halebid (under `/home/rene/AndroidStudio`). New worktree, branch `feat/shared-areas`, from origin/stable `4f7f29f`. The local checkout is 28 commits behind, so never work in it.
- Plugin worktree `eform-backendconfiguration-plugin-p6-design`, branch `feat/compliance-shared-areas`, from stable `099a30173` plus the spec.
- `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`; `SVC` = `PN/Services`, `CTL` = `PN/Controllers`, `MOD` = `PN/Infrastructure/Models`, `TB` = `SVC/TailBite`, `SA` = `SVC/SharedAreas` (new)
- `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`
- `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`, `CM` = `NG/modules/compliance-module`, `TBW` = `NG/modules/tail-bite`
- `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`

Anchors were checked against this worktree at `4f37ec2a0`, BASE origin/master `2ec42c2`, SVCREPO origin/stable and APP origin/stable `4f7f29f`.

**The table guard.** `INT/NewTableGuard.cs` reports every statement on `PropertyLocations*` from a test whose namespace is not exactly `BackendConfiguration.Pn.Integration.Test.ControlSets` (`IsOffence`, `:98-107`). Halebid now reads and writes those tables without the Compliance switch (Decided 5). The approved Halebid exemption covers three cases:
- tests in namespace `BackendConfiguration.Pn.Integration.Test.TailBite`;
- commands carrying the tag `TailBiteAreas.Tag` (`"tailbite-areas"`), checked like `CleanupProbeTag`;
- the one class `BackendConfiguration.Pn.Integration.Test.NotificationLogOverviewTests`, by full name. It seeds Halebid areas with plain inserts, which cannot carry a tag. This third case is in "Needs René", because it goes beyond the namespace and tag he approved.

Every existing rule stays. The pins are new tests in `INT/ControlSets/NewTableGuardTests.cs`. New part 6 fixtures use namespace `BackendConfiguration.Pn.Integration.Test.ControlSets`.

**Recordings** use `ControlSetsRecording.AssertAsync`/`AssertTextAsync` (`INT/ControlSets/ControlSetsRecording.cs:194-229`). They resolve `TestData/<folder>/<name>.json` from the *caller's* source path, so the calling test file must sit directly in `INT/ControlSets/`, not in a subfolder. A missing file fails. Only a run with `FIELD_FREQUENCY_REWRITE_RECORDINGS=1` writes the files, and that run passes: review the diff, stage the files, and run again without it. The files are read from the source tree, so no csproj glob is needed. The only `TestData` glob in the csproj (`:40`) is for `AdhocContract`, and it is not touched.

**The baseline run** (CI) is `INT` with filter `FullyQualifiedName~PartSixBaseline|FullyQualifiedName~ControlSetsBaseline|FullyQualifiedName~ComplianceModuleBaseline|FullyQualifiedName~TailBites|FullyQualifiedName~Adhoc|FullyQualifiedName~SlurryTanks`, plus all of `UNIT` locally. **The guard run** is the whole of `INT`.

## Order and parallel work

| Task | Repo | Depends on | Parallel with |
|---|---|---|---|
| 0 Baseline recordings | plugin | — | 1 |
| 1 Base: enums, `SharedAreasHalebid`, release 11.0.15 | base | — | 0 |
| 2 Service bump (released with or after the plugin) | service | 1 | 3–7 |
| 3 Plugin bump; Halebid on shared areas with today's behaviour (p6s2) | plugin | 0, 1; "Needs René" N1 | 7 |
| 4 Halebid's rules for shared areas, web notice (p6s2) | plugin | 3 | 7 |
| 5 Part 3's routes on the whole tree, "Bruges i", setting read (p6s1) | plugin | 3 | 7 |
| 6 Angular "Områder" with "Bruges i" (p6s1) | plugin | contracts of 5 | 7 |
| 7 flutter-halebid: wipe on upgrade (p6s2 app) | app | wire unchanged | 3–6 |
| 8 Playwright, whole check, release | all | 0–7 | — |

---

### Task 0: Baseline recordings

These are recorded before any part 6 product code. Every later task reproduces them byte for byte through the baseline run.

**Files:**
- Create: `INT/ControlSets/SharedAreasTestBase.cs`, `INT/ControlSets/PartSixBaselineRecordingTests.cs` (no database reset), `INT/ControlSets/PartSixBaselineLegacyRecordingTests.cs` (fresh database per test), all directly in `ControlSets/` (see "Recordings"), with `LegacyHalebidSeed.cs`, `StatementRecorder.cs` and `RowDump.cs` beside them; `INT/TestData/PartSixBaseline/*.json`

**Interfaces:**
- Consumes: `ControlSetsTestBase` (its property and area seeding), `ControlSetsRecording.AssertAsync(JsonNode?, folder, name)`, `AdhocTestKit`, and the legacy seeding of `BackendConfigurationAreaRulePlanningsServiceHelperTestTailBites` and `…TestSlurryTanks`. That seeding is copied into the base class, not referenced, and those classes are not edited.
- Produces `SharedAreasTestBase : ControlSetsTestBase` with:
  - `SeedLegacyHalebidAsync() : Task<LegacyHalebidSeed>`: a property with area 5, an `AreaRule` with `TailBite = true`, its planning, its sites, and an SDK case of the eForm with `OriginalId` 1412.
  - `DumpLegacyHalebidAsync(LegacyHalebidSeed) : Task<JsonNode>`: that property's rows of `AreaRules`, `AreaRuleTranslations`, `AreaRulePlannings`, `PlanningSites`, `Compliances` and `AreaProperties`, plus the SDK `Cases` of that check list. All are ordered by id, with timestamps left out.
  - `SeedHalebidPropertyAsync(propertyId)`: enables the new Halebid through `TailBiteSetupService`.
  - `SetSettingAsync(string name, string? value)`.
  - `StatementRecorder`: a `DbCommandInterceptor` that keeps every command's text and its parameters (`name=value`).

- [ ] **Step 1: Write the recordings** (`PartSixBaselineRecordingTests`), all through `ControlSetsRecording.AssertAsync(…, "PartSixBaseline", <name>)`. Switch states: `off` = no setting rows; `sharedOnModuleOff` = `SharedAreasAdhocAndTanksEnabled` is `true` while `ComplianceModuleEnabled` is off; `sharedOnModuleOn` = both on. All states of a scenario share one recording file, which is the proof that the setting alone changes nothing.

```csharp
// PartSixBaselineLegacyRecordingTests (fresh database per test)
Record_LegacyHalebid_Rows
Record_LegacyHalebid_WithNewHalebidOnSameProperty   // after SeedHalebidPropertyAsync + a stable, a pen and one registration; asserts against the file of Record_LegacyHalebid_Rows
Record_PropertiesList_TailBiteEnabled
// PartSixBaselineRecordingTests (shared database, a property per test, switches off at SetUp)
Record_ComplianceTree(off | sharedOnModuleOff | sharedOnModuleOn)   // IComplianceLocationService.GetTreeAsync + GetComplianceLocationsAsync(each kind); this service stays unchanged
Record_AdhocAreas_RestAndGrpc(off | sharedOnModuleOff)        // ListAreas, create (incl. duplicate skip), rename, delete; AdhocAreas rows
Record_SlurryTank_CreateRenameDelete(off | sharedOnModuleOff) // area 3 rule rows, translations, planning, tags after each step
// The last two also assert, over the StatementRecorder of their own path (text and parameters): no shared-area table,
// no SharedAreasAdhocAndTanksEnabled, no PluginConfigurationValues read filtered on BackendConfigurationSettings:SharedAreas….
// (This replaces the separate Baseline_AdhocAndTankPaths_NameNoSharedAreaTable_NorTheNewSetting test, so each flow runs once per state.)
```

- [ ] **Step 2: Record.** Push one CI run with `FIELD_FREQUENCY_REWRITE_RECORDINGS=1` set for the integration job. Take the files from the run's artifact, review them, stage them by name, and push again without the variable. Expected: PASS.
- [ ] **Step 3: Verify.** `dotnet build` passes. `git diff --stat origin/stable -- eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn` is empty.
- [ ] **Step 4: Commit** `test: record legacy Halebid, Adhoc, tank and Compliance-area behaviour before shared areas`.

### Task 1: Base: enums, `SharedAreasHalebid`, release 11.0.15

**Files:**
- Modify:
  - `ENUMS`: `PropertyLocationKind.PropertyRoot = 4`; `LocationModule.Adhoc = 5` and `TankTasks = 6`; `Board = 4` keeps its comment "reserved".
  - `ENT/TailBiteOccupancy.cs`, `TailBiteOccupancyVersion.cs`, `TailBiteOutbreak.cs`, `TailBiteOutbreakVersion.cs`, `TailBiteRegistrationLocation.cs`, `TailBiteRegistrationLocationVersion.cs`, `TailBiteRule.cs`, `TailBiteRuleVersion.cs`: `LocationId` → `PropertyLocationId`.
  - `CTX`:
    - 234–235: drop the two `DbSet`s.
    - 530–531: drop the `TailBiteLocation` indexes.
    - 532, 536–537 and 542: the indexes are now on `PropertyLocationId`.
    - 543–548: `OpenKey` is computed from `PropertyLocationId`.
    - After 724: four `HasOne<PropertyLocation>().WithMany().HasForeignKey(e => e.PropertyLocationId).OnDelete(DeleteBehavior.Restrict)`, and `HasIndex(e => e.QrCode).IsUnique()` on `PropertyLocation`.
- Delete: `ENT/TailBiteLocation.cs`, `ENT/TailBiteLocationVersion.cs`
- Create: migration `SharedAreasHalebid` (after `AddSharedCalendarSets`), `BT/SharedAreasEnumsUTest.cs`, `BT/SharedAreasHalebidMigrationUTest.cs` (derives `MigrationTestBase`)
- Halebid's own base tests that change:
  - `BT/TailBiteLocationUTest.cs` is deleted. Its QR uniqueness case moves to the migration test.
  - `BT/TailBiteOccupancyUTest.cs`, `BT/TailBiteOutbreakUTest.cs` and `BT/TailBiteRegistrationUTest.cs` seed a `PropertyLocation` and use the renamed property.
  - `BT/DbTestFixture.cs:143-144` is **not** edited: its truncate loop logs a missing table and carries on (`:200-215`).

**Interfaces:**
- Produces: the enum values above and the entities with `int PropertyLocationId`. The `OpenKey` SQL is `CASE WHEN ClosedAt IS NULL AND COALESCE(WorkflowState,'') <> 'removed' THEN PropertyLocationId ELSE NULL END`, stored, unique.

The migration's `Up`, in this order:
1. Drop the `OpenKey` unique index and column.
2. `DELETE FROM` every `TailBite*` table and its `…Versions` table, children first: OutbreakLinks, AssessmentActions, RiskAssessments, Outbreaks, Rules, RegistrationActions, RegistrationPhotos, RegistrationLocations, Registrations, ActionTypes, Occupancies, Locations, Properties.
3. Drop `TailBiteLocations` and `TailBiteLocationVersions`.
4. `RenameColumn` `LocationId` → `PropertyLocationId` on the eight tables.
5. Re-create the indexes and `OpenKey`, add the four FKs, and add a unique index on `PropertyLocations.QrCode`.

`Down` restores the schema but not the rows.

- [ ] **Step 1: Write the failing tests**

```csharp
// BT/SharedAreasEnumsUTest.cs (new)
Enums_Values   // PropertyRoot == 4, Adhoc == 5, TankTasks == 6, Board == 4, Compliance == 1, TailBite == 2, Chemicals == 3
// BT/SharedAreasHalebidMigrationUTest (seeded at AddSharedCalendarSets, then migrated)
Migration_EmptiesEveryTailBiteTable_AndItsVersions
Migration_DropsTailBiteLocations
Migration_PropertyLocationId_HasRestrictFk(TailBiteRegistrationLocations | TailBiteOccupancies | TailBiteRules | TailBiteOutbreaks)   // information_schema REFERENTIAL_CONSTRAINTS DELETE_RULE = RESTRICT
Migration_QrCode_UniqueAllowsManyNulls_RefusesDuplicate
Migration_OpenKey_StillOneOpenOutbreakPerArea
Migration_LegacyHalebidRows_Unchanged     // seeded area 5, AreaRules (TailBite = 1), AreaRulePlannings, PlanningSites, Compliances: row fingerprint before == after
Migration_OtherTables_SchemaUnchanged     // SchemaFingerprint() minus TailBite* and the new PropertyLocations index is identical
Model_HasNoChangesMissingFromTheSnapshot
```

- [ ] **Step 2: Build** `dotnet build Microting.EformBackendConfigurationBase.sln`. Expected: the tests fail to compile.
- [ ] **Step 3: Implement** the entities, the context and the migration. If `Up` touches any table other than `TailBite*` and the one `PropertyLocations` index, fix the model, not the migration.
- [ ] **Step 4: Push and open the base pull request.** CI: the base tests are green, and no test outside the four Halebid files is edited. Commit `feat!: Halebid points at shared areas; TailBiteLocations dropped and Halebid rows emptied`.
- [ ] **Step 5: Release 11.0.15.** Merge when green, release through the base's release workflow, and confirm the package version with `gh`.

### Task 2: Service bump

**Files (SVCREPO):**
- Modify: `ServiceBackendConfigurationPlugin/ServiceBackendConfigurationPlugin.csproj:29` (base → 11.0.15), and Halebid's own `ServiceBackendConfigurationPlugin.Integration.Test/TailBiteReminderSelectorTests.cs`, lines 73, 83, 84, 118, 134, 150 and 167 (`LocationId =` → `PropertyLocationId =`)

- [ ] **Step 1: Bump and build.** Expected: only the test file above fails to compile, and the service code needs no change (`git grep -n LocationId -- ServiceBackendConfigurationPlugin` finds no Halebid hit).
- [ ] **Step 2: Fix the seven lines.** Push. CI green. Commit `chore: use the base where Halebid points at shared areas`.
- [ ] **Step 3: Merge to stable, then stable to master** (cascade memory). Release it in the plugin's rollout or after it, never before it (Global Constraints, "Release").

### Task 3: Plugin bump; Halebid on shared areas with today's behaviour (p6s2)

When this task is done, every Halebid screen, RPC and report behaves as before, but on shared areas. The new rules come in Task 4.

**Files:**
- Modify: `PN/BackendConfiguration.Pn.csproj:289` (base → 11.0.15)
- Create: `SA/SharedAreaStore.cs`, `TB/TailBiteAreas.cs`, `TB/TailBiteMoveRules.cs`, `TB/TailBiteOpenOutbreaks.cs`
- Modify (`db.TailBiteLocations` → `TailBiteAreas.Query(db)`, entity `LocationId` → `PropertyLocationId`; the build names any line this list misses):
  - `TB/TailBiteSetupService.cs`:
    - `OpenOutbreakRef` (:87) moves to `TailBiteOpenOutbreaks`;
    - enable 105–113, tree 163–171, create 182–191, pen range 194–219, rename 221–231;
    - move 233–257 (the checks move into `TailBiteMoveRules`), delete 259–279;
    - occupancy 283–300, incl. :289;
    - `OpenContextAsync` 445–453 (the join at :450 goes through `TailBiteOpenOutbreaks.LoadAsync`);
    - helpers 458–510.
  - `TB/TailBiteSnapshotLoader.cs:73-86`
  - `TB/TailBiteRegistrationService.cs:114, 149, 174, 189-190, 207, 407`
  - `TB/TailBiteWebQueryService.cs:111, 115, 123, 132, 141, 150, 153, 155, 169, 198, 220, 231`
  - `TB/TailBiteOverviewService.cs:68, 71, 111`
  - `TB/TailBiteReportsService.Compare.cs:77-84`, `TB/TailBiteReportsService.cs:104, 119, 121`
  - `TB/TailBiteRowEvaluation.cs:79`, `TB/TailBiteOutbreakNotifier.cs:53`, `TB/TailBiteComplianceReportService.cs:142`
  - `TB/TailBiteDecisionWriter.cs:56, 70, 73`, `TB/TailBiteOutbreakService.cs:137, 160, 345, 355-365, 399, 414`
  - `TB/TailBiteOutbreakPhotoService.cs:66`, `TB/RulePreviewSimulator.cs:92-93`
  - `SVC/GrpcServices/TailBiteGrpcService.cs:94`, `SVC/NotificationLog/NotificationLogService.Overview.cs:331`
  - `SVC/ComplianceLocations/ComplianceLocationService.cs`: `SubtreeAsync` (:245-258) and `SoftDeleteAsync` (:317-346) move into `SharedAreaStore` and are called from here, unchanged in behaviour. `RequireFreeNameAsync` (:360-371) skips `PropertyRoot`. Nothing else changes.
  - `SVC/BackendConfigurationComplianceExportService/ComplianceExportTailBiteBuilder.cs` is expected to need no change (line 176 is a column key). If it does need one, that is a stop.
- Halebid's own tests that change. Only their seeding changes, which now goes through `PropertyLocations` and the `TailBite` row, plus asserts that name `TailBiteLocations`, `RootId` as a stored parent, or entity `LocationId`. No assert on behaviour is weakened.
  - In `INT/TailBite/`:
    - `TailBiteTestBase.cs`: the table list at :35-40, and `SeedTreeAsync` at :88-104, where the root is a `PropertyRoot` area and `Stald A`/`Stald B` are stored with `ParentId` null.
    - `PropertiesServiceTailBiteToggleTests.cs`, `TailBiteActionEffectReportTests.cs`, `TailBiteCancelReleaseTests.cs`, `TailBiteCompareReportTests.cs`, `TailBiteComplianceReportServiceTests.cs`, `TailBiteOutbreakNotifierTests.cs`, `TailBiteOutbreakPhotoServiceTests.cs`, `TailBiteOutbreakServiceTests.cs`, `TailBiteOverviewServiceTests.cs`, `TailBitePropertyLockTests.cs`, `TailBiteRegistrationListTests.cs`, `TailBiteRegistrationServiceTests.cs`, `TailBiteReportsServiceTests.cs`, `TailBiteSetupServiceTests.cs`, `TailBiteSnapshotLoaderTests.cs`, `TailBiteWebQueryServiceTests.cs`.
  - `PW/za/tail-bite-web-admin.spec.ts`: the SQL column `LocationId` → `PropertyLocationId` at 395, 401, 404, 478, 735 and 739.
  - `UNIT` needs no change, because the proto and the `Eval*` types keep `LocationId`.
- The approved non-Halebid edits:
  - `INT/NewTableGuard.cs`: the exemption ("The table guard"), with `IsOffence` gaining the namespace and tag checks; every existing rule stays.
  - `INT/ControlSets/NewTableGuardTests.cs`: new pin tests only.
  - `INT/ControlSets/ControlSetsBaselineLocationsTests.cs:79-110`: seed Halebid's stable and pen through `TailBiteSetupService.CreateLocationAsync`, and keep both asserts. Halebid's tree is unchanged by every location route with the module off, and by part 3's `CreateAsync`, which now answers `NameTaken` for "Stald 1" because it is the same sibling.
  - `INT/NotificationLogOverviewTests.cs:71`: the delete.
- Beyond those, `INT/NotificationLogOverviewTests.cs` needs the edits in "Needs René" N1. Task 3 does not commit before René answers.
- Test: `INT/ControlSets/SharedAreaStoreTests.cs`, `INT/TailBite/TailBiteSharedAreasTests.cs` (new), `UNIT/TailBite/TailBiteMoveRulesTests.cs`

**Interfaces:**
- Consumes: Task 1's entities and enums; Task 0's recordings
- Produces:
  - `static class SharedAreaStore` (namespace `BackendConfiguration.Pn.Services.SharedAreas`):
    - `IQueryable<PropertyLocation> LiveIn(BackendConfigurationPnDbContext db, int propertyId, LocationModule module)`
    - `Task<List<int>> SubtreeAsync(BackendConfigurationPnDbContext db, int propertyId, int areaId, CancellationToken ct)`: parents before children, live areas of any module.
    - `Task<PropertyLocation?> FindSiblingAsync(BackendConfigurationPnDbContext db, int propertyId, int? parentId, string name, int? exceptId, CancellationToken ct)`: live, not `PropertyRoot`, compared with `SameName`. Every create, rename and move of every writer calls it with the parent the area will have.
    - `Task AddModuleAsync(BackendConfigurationPnDbContext db, int areaId, LocationModule module, CancellationToken ct)`: revives a removed row; a live row is a no-op.
    - `Task SoftDeleteAsync(BackendConfigurationPnDbContext db, IReadOnlyList<int> subtree, LocationModule? module, CancellationToken ct)`: null removes every module's rows; otherwise it is part 3's algorithm, unchanged.
    - `bool SameName(string? a, string? b)`: trimmed, `OrdinalIgnoreCase`.
  - `static class TailBiteAreas`:
    - `const string Tag = "tailbite-areas"`
    - `IQueryable<TailBiteArea> Query(BackendConfigurationPnDbContext db)` (tagged)
    - `Task<PropertyLocation?> RootAsync(BackendConfigurationPnDbContext db, int propertyId)`: the live `PropertyRoot` area.
    - `int? StoredParent(int parentId, int rootId)`: the root → null.
    - `PropertyLocationKind KindFor(int? storedParentId)`: null → `Stable`, else `Room`.
  - `sealed class TailBiteArea { int Id; int PropertyId; int? ParentId; string Name; int SortOrder; string? QrCode; string? WorkflowState; DateTime? UpdatedAt; bool IsRoot }`: init-only properties, so EF can compose `Where` on it.
  - `internal sealed record OpenOutbreakRef(int Node, int RuleId, int RuleLocationId)` and `static class TailBiteOpenOutbreaks { Task<List<OpenOutbreakRef>> LoadAsync(BackendConfigurationPnDbContext db, int propertyId, CancellationToken ct = default); bool AtOrUnder(EvaluationSnapshot snap, IEnumerable<OpenOutbreakRef> open, int locationId) }`. These are today's query (`TailBiteSetupService.cs:447-452`) and `HasOpenOutbreakAtOrUnder` (`:456`), moved here.
  - `static class TailBiteMoveRules { void Check(EvaluationSnapshot snap, IReadOnlyCollection<OpenOutbreakRef> open, int locationId, int newParentId) }`. It throws today's three exceptions from `TailBiteSetupService.cs:241-252`, with the same messages.

`TailBiteAreas.Query` is what the readers rely on:
- **Rows:** the property's `PropertyRoot` area, plus every area that has a `TailBite` module row in any state.
- **`WorkflowState`:** `Removed` when the area or its `TailBite` row is removed.
- **`ParentId`:** null for the root. Otherwise it depends on the area's own state:
  - A live area keeps its stored parent only when that parent is live and its `TailBite` row is live.
  - A removed area keeps its stored parent when that parent has a `TailBite` row in any state. History keeps its path: a deleted pen's outbreak still reads "Stald A › Sektion 4 › Sti 309", which today's tests assert.
  - Anything else hangs under the root id.

  These are correlated subqueries, so EF translates them.
- **`UpdatedAt`:** the later of the area's and the `TailBite` row's.

The writes:
- **Enable**, inside the lock: when `RootAsync` finds none, create the root. It has `ParentId` null, the property's name, a QR code and only a `TailBite` row. The default rule goes on it.
- **Create and pen range:** a `PropertyLocation` with `KindFor`, the `TailBite` row and a QR code. A `ParentId` equal to the root is stored as null. `FindSiblingAsync` replaces `RequireFreeLocationNamesAsync` (:494-501), with today's exception for a taken name; Task 4 adds the same-name link.
- **Rename and move:** `FindSiblingAsync` at the area's current or new parent, with the same exception.
- **Delete** of an area only Halebid uses: today's delete. That means the open-outbreak refusal, then the rules in the subtree go, then `SoftDeleteAsync(subtree, TailBite)`. The root is refused as today.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT TailBiteMoveRulesTests — the three refusals and their messages are exactly today's (copy the strings from TailBiteSetupService.cs:241-252)
Check_MoveUnderItself_Refused; Check_OpenOutbreakInvolved_Refused; Check_RuleWouldSumAboveItself_Refused; Check_LegalMove_Passes
// INT SharedAreaStoreTests (ControlSets namespace)
AddModule_AfterRemove_RevivesTheRow            // Review Focus 1
SoftDelete_ModuleNull_RemovesAllRowsAndAreas; SoftDelete_OneModule_KeepsAreasOtherModulesUse
FindSibling_IgnoresPropertyRoot_AndCase
// INT TailBiteSharedAreasTests
Enable_CreatesPropertyRootWithOnlyTailBiteRow_AndDefaultRuleOnIt
Enable_Twice_OneRoot; Enable_OffOn_SameRoot      // Review Focus 3
Tree_RootThenTopLevelAreasUnderIt_ComplianceOnlyAreasAbsent
Create_UnderRoot_StoresNullParent_KindStable; Create_Deeper_KindRoom; PenRange_EveryPenHasQrAndTailBiteRow
Move_ToRoot_StoresNullParent
Delete_HalebidOnlyArea_AsToday_ComplianceAreaInSubtreeStays
Snapshot_AreaUnderNonHalebidParent_HangsUnderRoot   // Review Focus 2
Snapshot_RemovedPenUnderRemovedSection_KeepsItsPath
PropertyOfLocation_And_OfRule_ReadPropertyLocations
ComplianceTree_IgnoresRootAndHalebidAreas          // part 3 read with the new enum values present
Readers_NotificationOverviewAndComplianceReport_PathsWithoutRoot
// INT ControlSets/NewTableGuardTests (new tests only)
Guard_TailBiteNamespace_NotReported; Guard_TailBiteAreasTag_NotReported; Guard_NotificationLogOverviewClass_NotReported; Guard_OtherNamespaceUntagged_StillReported
```

- [ ] **Step 2: Bump and build.** Expected: compile errors in exactly the files listed above, plus the new tests.
- [ ] **Step 3: Implement** the store, `TailBiteAreas`, `TailBiteOpenOutbreaks`, `TailBiteMoveRules` and the switched readers and writes. Adapt the listed tests mechanically.
- [ ] **Step 4: Verify.**
  - `UNIT` passes locally.
  - In CI: the guard run, the baseline run (Task 0's recordings, including `Record_LegacyHalebid_WithNewHalebidOnSameProperty`) and every Halebid test are green.
  - No test outside the lists above is edited.
  - `git grep -n "TailBiteLocation" -- PN` is empty.
- [ ] **Step 5: Commit** (after René has answered N1) `feat: Halebid keeps its places as shared areas`.

### Task 4: Halebid's rules for shared areas, and the web notice (p6s2)

**Files:**
- Modify: `TB/TailBiteSetupService.cs` (create, pen range, rename, move, delete), `TB/TailBiteModels.cs` (`LocationNode` gains a trailing `IReadOnlyList<LocationModule>? AlsoUsedIn = null`), `TB/TailBiteExceptions.cs` (`TailBiteSharedAreaException : TailBiteConflictException`), `TBW/components/tail-bite-locations-page/tail-bite-locations-page.component.{ts,html}`, `TBW/shared/tail-bite-tree.ts` (`isShared(node)`, `sharedModuleNames(node, translate)`), `NG/models/tail-bite/tail-bite.models.ts` (`alsoUsedIn?: number[]`), i18n files
- Test: `INT/TailBite/TailBiteSharedAreaRulesTests.cs`, `UNIT/TailBite/TailBiteSharedAreaMessageTests.cs`, and new `it`s in Halebid's own `tail-bite-locations-page.component.spec.ts`, `tail-bite-tree.spec.ts` and `tail-bite-qr-pdf.spec.ts` (the existing `it`s stay unedited)

**Interfaces:**
- Consumes: Task 3's `SharedAreaStore`, `TailBiteAreas`, `TailBiteOpenOutbreaks`
- Produces:
  - `TailBiteSharedAreaException(IReadOnlyList<LocationModule> modules)`, with the message `"The area is also used in {modules}. Rename or delete it under Compliance (ny) › Områder."` (HTTP 409, like its base).
  - `GetTreeAsync` fills `AlsoUsedIn` with the area's other live module rows, ordered by enum value. The gRPC `TbLocation` is unchanged.
  - `ITailBiteAreaGuard.InUseAsync`, shared with Task 5: `TB/TailBiteAreaGuard.cs` is created here.

The rules (spec section 2, for Halebid):
- **Same name.** Before create or pen range, look at the sibling with `FindSiblingAsync`:
  - If Halebid uses it already, answer today's `TailBiteValidationException("Already exists here: …")`.
  - If Halebid does not use it, call `AddModuleAsync(TailBite)`, give it a QR code if it has none, and return its id.
  - Otherwise create the area.
- **Rename and move.** On an area with another live module row, both throw `TailBiteSharedAreaException`. Otherwise the new name must be free among all live non-root siblings at the current or new parent, or `TailBiteValidationException`.
- **Delete**, which follows spec §2 (review I2):
  - An area whose Halebid subtree has no other live module row keeps today's delete (Task 3).
  - An area where any area in that subtree has another live module row is **unticked**. It is refused with `TailBiteConflictException("This area is still in use in Halebid: a rule, an open outbreak, a pig count or a registration. It can only be removed from Halebid when nothing points at it.")` while `ITailBiteAreaGuard.InUseAsync(subtree)` is true. Otherwise it is `SoftDeleteAsync(subtree, TailBite)`, and the other modules' areas stay.

Web page copy:
- The notice is verbatim from spec section 2: key `'Tail biting: The area is also used in {{modules}}. Rename or delete it under Compliance (ny) › Områder.'` → `'Området bruges også i {{modules}}. Omdøb eller slet det under Compliance (ny) › Områder.'`
- On a shared node, rename and move are disabled and show that text.
- Delete asks `'Fjern området fra Halebid? Det bliver i {{modules}}.'` *(my call)*.
- Module names: Compliance "Compliance", TailBite "Halebid", Chemicals "Kemi", Adhoc "Adhoc", TankTasks "Flydelag", joined with ", ".

- [ ] **Step 1: Write the failing tests**

```csharp
// INT TailBiteSharedAreaRulesTests
Create_SameName_Cases(("Stald 1", "Stald 1") | ("stald 1 ", "Stald 1") | ("STALD 1", "Stald 1"))   // Compliance-only sibling → same id, TailBite row added, QR assigned; Review Focus 4
Create_SameNameHalebidAlreadyUses_TailBiteValidationException
Create_SameNameAsDeletedHalebidArea_RevivesRow   // Review Focus 1
PenRange_MixOfLinkedAndNew_OneRowEach
Link_KeepsExistingQrCode
Rename_ToComplianceSiblingName_Refused
Move_IntoParentWithComplianceSiblingOfSameName_Refused   // review I5
Rename_SharedArea_TailBiteSharedAreaException; Move_SharedArea_TailBiteSharedAreaException
Delete_SharedArea_Unticks_AreaAndComplianceRowStay
Delete_SharedArea_Refused(live rule | open outbreak | occupancy | registration)   // spec §2 strict refusals
Delete_HalebidOnlyAreaWithRegistrations_AsToday
Tree_AlsoUsedIn_ListsOtherModules
// UNIT TailBiteSharedAreaMessageTests
Message_NamesModulesInEnumOrder
```

The `ts` specs below are 15 new `it`s, the spec's p6s2 count.

```ts
// tail-bite-locations-page (new its)
it('disables rename on a shared area and shows "Området bruges også i Compliance. Omdøb eller slet det under Compliance (ny) › Områder."')
it('disables move on a shared area with the same text')
it('asks "Fjern området fra Halebid? Det bliver i Compliance." before deleting a shared area')
it('sends the same delete request after that confirm')
it('shows the server text and reloads the tree when unticking is refused (409)')
it('keeps rename, move and delete as today on an area only Halebid uses')
it('adds a child under a shared area')
it('creates a pen range under a shared area')
it('never marks the root as shared')
it('selects the linked area the server returns when a create links a same-named area')
// tail-bite-tree (new its)
it('is not shared without alsoUsedIn'); it('is not shared with an empty alsoUsedIn')
it('names the modules in enum order, joined with ", "')
// tail-bite-qr-pdf (new it)
it('prints a linked Compliance area with its own QR code and no root in its title')
// i18n
it('has the shared-area notice in da, enUS, deDE and ukUA with the {{modules}} placeholder')
```

- [ ] **Step 2: Build and push.** Expected: the build fails, then the new specs fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Verify** as in Task 3, plus `test-angular-client` green.
- [ ] **Step 5: Commit** `feat: Halebid links same-named areas and only unticks areas other modules use`.

### Task 5: Part 3's routes on the whole tree, "Bruges i" and the setting read (p6s1)

**Files:**
- Create: `SA/SharedAreasSwitch.cs`, `SA/SharedLocationService.cs`, `SA/SharedLocationErrors.cs`, `MOD/ComplianceLocations/SharedLocationModels.cs`, `CTL/SharedLocationsController.cs`
- Modify:
  - `CTL/ComplianceLocationsController.cs`: the actions `GetTree`, `Create`, `Update` and `Delete` (:21-36) get a parameter `[FromServices] SharedLocationService shared` and call it. Their attributes, paths, query and body names stay. The constructor stays, and the tank import actions stay on `IComplianceLocationService`.
  - `TB/TailBiteAreaGuard.cs`: from Task 4, adds `RequireMovableAsync` and `PrepareDeleteAsync`.
  - `PN/EformBackendConfigurationPlugin.cs`: next to :316, register `ITailBiteAreaGuard` and `SharedLocationService`, both transient.
  - `PN/Resources/localization.json`.
- Test: `UNIT/Services/SharedLocationAllowedModulesTests.cs`, `INT/ControlSets/SharedAreasSwitchTests.cs`, `INT/ControlSets/SharedLocationServiceTests.cs`, `INT/ControlSets/PartSixBaselineAdminTests.cs`

**Interfaces:**
- Consumes: Task 3's `SharedAreaStore`, `TailBiteAreas`, `TailBiteMoveRules`, `TailBiteOpenOutbreaks`; `ITailBitePropertyLock`; part 3's `CloseLinksAtLocation`, `ComplianceLocationErrors` (`NameTaken`, `NameInvalid`, `ParentInvalid`, `KindInvalid`, `LocationNotFound`, `PropertyNotFound`, `HasLiveControls`)
- Produces:
  - `static class SharedAreasSwitch { const string SettingName = "BackendConfigurationSettings:SharedAreasAdhocAndTanksEnabled"; Task<bool> IsEnabledAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default) }`.
    - It is true only when `ComplianceModuleSwitch.IsEnabledAsync` is true **and** its own live row parses as `true`.
    - It is read like `ComplianceModuleSwitch`: missing, removed or unparsable means off.
    - In 6a nothing writes it, and only `SharedLocationService.GetTreeAsync` reads it.
  - `interface ITailBiteAreaGuard`:
    - `Task<bool> InUseAsync(IReadOnlyCollection<int> areaIds, CancellationToken ct)`: true for a live rule, an open outbreak, an occupancy or a registration row.
    - `Task RequireMovableAsync(int propertyId, int areaId, int? newStoredParentId, CancellationToken ct)`: runs `TailBiteMoveRules.Check` on the snapshot; null stands for the root.
    - `Task PrepareDeleteAsync(int propertyId, IReadOnlyList<int> subtree, CancellationToken ct)`: refuses when `TailBiteOpenOutbreaks.AtOrUnder` holds, and deletes the live rules in the subtree.
  - Models:
    - `SharedLocationModel { int Id; int? ParentId; PropertyLocationKind Kind; string Name; int SortOrder; List<LocationModule> Modules; List<LocationModule> AllowedModules; int LiveControlCount; List<SharedLocationModel> Children }`: a superset of the JSON of part 3's `PropertyLocationModel`.
    - `SharedLocationCreateModel { int? ParentId; PropertyLocationKind Kind; string Name; List<LocationModule>? Modules }`: a superset of `PropertyLocationCreateModel`.
    - `SharedLocationModulesModel { List<LocationModule> Modules }`.
    - Updates reuse part 3's `PropertyLocationUpdateModel`.
  - `SharedLocationService` (concrete; constructor `(BackendConfigurationPnDbContext db, ITailBiteAreaGuard tailBite, ITailBitePropertyLock tailBiteLock, CloseLinksAtLocation? closeLinks = null)`):
    - `GetTreeAsync(int propertyId, CancellationToken ct) : Task<OperationDataResult<List<SharedLocationModel>>>`
    - `CreateAsync(int propertyId, SharedLocationCreateModel model, CancellationToken ct) : Task<OperationDataResult<int>>`
    - `UpdateAsync(int id, PropertyLocationUpdateModel model, CancellationToken ct) : Task<OperationResult>`
    - `SetModulesAsync(int id, SharedLocationModulesModel model, CancellationToken ct) : Task<OperationResult>`
    - `DeleteAsync(int id, bool closeControls, CancellationToken ct) : Task<OperationResult>`
    - `static IReadOnlyList<LocationModule> AllowedModules(IReadOnlyCollection<LocationModule> available, IReadOnlyCollection<LocationModule>? parentModules, IReadOnlyCollection<LocationModule> own)`: at the top level `available`, otherwise `available ∩ parentModules`; then ∪ `own`, in enum order.
  - `SharedLocationsController`: `[Authorize(Roles = EformRole.Admin)]`, `[ServiceFilter(typeof(ComplianceModuleFilter))]`, route `api/backend-configuration-pn/compliance-module`, action `[HttpPut("shared-locations/{id:int}/modules")] SetModules(int id, [FromBody] SharedLocationModulesModel? model)`. It runs through `ComplianceModuleResponses.RunAsync`, as `ComplianceLocationsController` does.

What the plan settles (each is *my call* unless the spec says otherwise):
- **Available modules on a property:**
  - Compliance always.
  - `TailBite` when the property has a `TailBiteProperties` row.
  - `Adhoc` and `TankTasks` only while `SharedAreasSwitch` is on, which in 6a is never.
  - `Chemicals` not until 6b (a deviation; "Needs René" N3). `Board` never.

  The tree shows every live area except `PropertyRoot`. A row the property does not offer is shown, but it is not in `AllowedModules`.
- **The root is invisible to this service:**
  - A `ParentId` that is a `PropertyRoot` answers `ParentInvalid` on create and update.
  - Update, set modules and delete on a root id answer `LocationNotFound`.
- **Closed upward** comes from `AllowedModules`, so ticking goes top-down. Unticking is refused with `SharedLocationModuleKeptBelow` (400) while a live descendant keeps the row.
- **Untick refusals:**
  - `SharedLocationModuleInUse` (409) for Compliance while there are live links that are not closed (part 3's `LiveLinks`), and for TailBite while `InUseAsync` is true.
  - An empty list answers `SharedLocationNeedsModule` (400): delete the area instead.
  - A module that is not allowed answers `SharedLocationModuleNotAllowed` (400).
  - Ticking `TailBite` gives the area a QR code if it has none.
- **Create:**
  - `Modules` null means the parent's live modules ∩ available; at the top it means `[Compliance]`. That keeps `{parentId, kind, name}` working as before.
  - Every requested module must be allowed under the parent.
  - A sibling with the same name gets the missing rows and its id comes back (Decided 10). If it already has them all, the answer is `NameTaken`.
- **Update:**
  - `FindSiblingAsync` at the new parent must find nothing, or `NameTaken`.
  - The new parent may not be the area itself or below it (`ParentInvalid`).
  - The new parent must carry every module the moved subtree uses (`SharedLocationParentLacksModule`, 400).
  - An area with a `TailBite` row also goes through `RequireMovableAsync` (`SharedLocationMoveBreaksTailBiteRule`, 409).
- **Delete:**
  - Live controls in the subtree give part 3's 409 `HasLiveControls`.
  - With `closeControls`, `closeLinks` runs first, place by place in tree order, **outside** the Halebid lock and outside the transaction, as part 3 does (`ComplianceLocationService.cs:119-143`).
  - Then, locked, `PrepareDeleteAsync` (`SharedLocationHasOpenOutbreak`, 409) and `SoftDeleteAsync(subtree, module: null)` run.
- **Locking:** on a property with a `TailBiteProperties` row, every write's database part runs inside `tailBiteLock.RunLockedAsync(propertyId, …)`; on any other property it runs in one transaction (Review Focus 5).
- **Server texts** (`localization.json`, 26 codes each, English outside `da`):

  | Key | da | en-US |
  |---|---|---|
  | `SharedLocationModuleNotAllowed` | "Modulet kan ikke vælges for dette område." | "This module cannot be chosen for this area." |
  | `SharedLocationModuleKeptBelow` | "Et område under dette bruger stadig modulet. Fjern det der først." | "An area below this one still uses the module. Remove it there first." |
  | `SharedLocationModuleInUse` | "Modulet bruger stadig området, så det kan ikke fjernes." | "The module still uses the area, so it cannot be removed." |
  | `SharedLocationNeedsModule` | "Et område skal bruges i mindst ét modul. Slet det i stedet." | "An area must be used in at least one module. Delete it instead." |
  | `SharedLocationParentLacksModule` | "Det nye overområde bruges ikke i alle områdets moduler." | "The new parent area is not used in all of this area's modules." |
  | `SharedLocationHasOpenOutbreak` | "Området har et åbent halebidsudbrud. Luk udbruddet først." | "The area has an open tail-biting outbreak. Close the outbreak first." |
  | `SharedLocationMoveBreaksTailBiteRule` | "Flytningen passer ikke med en halebidsregel under området." | "The move does not fit a tail-biting rule below this area." |

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT SharedLocationAllowedModulesTests
AllowedModules_Cases(top level → available | child → available ∩ parent | own row not available still listed)
AllowedModules_NeverOffersBoardChemicalsAdhocOrTankTasks_In6a
// INT SharedAreasSwitchTests
Switch_Cases(missing → off | "true" with module off → off | "true" with module on → on | "TRUE" → on | removed row → off | "yes" → off)
// INT SharedLocationServiceTests (module on)
Tree_EveryLiveAreaButRoot_WithModulesAndAllowed; Tree_HidesHalebidWithoutTailBiteProperty
Create_DefaultModules_FromParent_TopIsCompliance; Create_SameNameSibling_AddsRows_ReturnsItsId
Root_AsParent_ParentInvalid(create | update)                       // review I3
Root_ById_LocationNotFound(update | setModules | delete)           // review I3
SetModules_UntickThenTick_OneRow                  // Review Focus 1
SetModules_UntickRefused(compliance live link | tailbite rule | open outbreak | occupancy | registration | kept below | empty list)
SetModules_TickTailBite_AssignsQr
SetModules_ParallelWithTailBiteCreate_OneAreaOneRow   // Review Focus 5
Update_RenameAndMove_EveryModule; Update_MoveOntoTakenName_Refused; Update_MoveBreaksTailBiteRule_409; Update_ParentLacksModule_400
Delete_LiveControls_409ThenClose; Delete_ClosesLinksOutsideTheLock; Delete_OpenOutbreak_409; Delete_RemovesEveryRowAndArea_RulesGone
Routes_PartThreeShapes_StillAccepted   // POST {parentId, kind, name} and DELETE ?closeControls through the controller actions
// INT PartSixBaselineAdminTests (module off, and shared-areas setting on with module off)
EveryChangedOrNewRoute_Answers404(off | sharedOnModuleOff)   // reflection over SharedLocationsController and the four extended actions
NonAdmin_Forbidden
```

- [ ] **Step 2: Build.** Expected: it fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Verify** as in Task 3. `ComplianceLocationServiceTests`, `ControlSetsBaselineLocationsTests.EveryLocationRoute_Answers404` and `ComplianceModuleControllersTests` stay green and unedited.
- [ ] **Step 5: Commit** `feat: Områder's routes serve every shared area with "Bruges i", and the shared-areas setting`.

### Task 6: Angular "Områder" with "Bruges i" (p6s1)

**Files:**
- Modify:
  - `CM/services/compliance-locations.service.ts`: `getTree`, `create`, `update`, `delete` and the tank calls are unchanged (same URLs, same arguments). It gains `setModules(id: number, modules: LocationModule[]): Observable<OperationResult>`, a `PUT ${COMPLIANCE_API_ROOT}/shared-locations/${id}/modules` with `{modules}`.
  - `CM/models/compliance-locations.models.ts`: `LocationModule` gains `Adhoc = 5` and `TankTasks = 6`, and `PropertyLocationModel` gains `allowedModules?: LocationModule[]`. The TS `PropertyLocationKind` gets no `PropertyRoot`, because the server never sends it.
  - `CM/components/locations-dialog/locations-dialog.component.{ts,html}`, and the i18n files.
- Create: `CM/services/compliance-locations.service.spec.ts`, `CM/components/locations-dialog/locations-dialog.used-in.spec.ts`
- Not edited: `locations-dialog.component.spec.ts`, `planning-page.component.spec.ts`

**Interfaces:**
- Consumes: Task 5's tree, routes and models.
- Produces, in each row:
  - a cell `.location-modules` with one checkbox `#complianceLocationModule-<id>-<module>` per module in `allowedModules ∪ modules`. A box is disabled when its module is not in `allowedModules`.
  - A change calls `setModules` with the new list and then `reload()`, and one request runs at a time.
  - A refusal shows the server's message in the dialog's existing error line.
  - Without `allowedModules` (the existing spec's data), the cell shows the module names as text only.

Copy *(my call)*: the column header key `'Compliance module: Used in'` → "Bruges i", and the module names as in Task 4 under keys `'Compliance module: Module …'`. The title "Områder" and "+ Nyt sted" stay as they are, because the existing spec asserts them. The spec's mock-up text "Områder · Stensgård" and "+ Nyt område" is listed as a deviation (N4).

- [ ] **Step 1: Write the failing tests.** These are 16 new `it`s, the spec's p6s1 count.

```ts
// compliance-locations.service.spec.ts (new)
it('getTree GETs compliance-module/properties/11/locations')
it('create POSTs the given body to compliance-module/properties/11/locations')
it('update PUTs compliance-module/locations/5')
it('delete DELETEs compliance-module/locations/5 with closeControls as a query parameter')
it('setModules PUTs {modules: [1, 2]} to compliance-module/shared-locations/5/modules')
// locations-dialog.used-in.spec.ts (new)
it('shows a "Bruges i" column header')
it('shows a Halebid-only area beside the Compliance areas, with "Halebid" ticked')
it('ticks Halebid on a stable and calls setModules(1, [Compliance, TailBite]), then reloads')
it('unticks Compliance and calls setModules(1, [TailBite])')
it('disables a module the area may not take (its parent lacks it)')
it('shows the modules as text only when the tree has no allowedModules')
it('shows "Modulet bruger stadig området, så det kan ikke fjernes." on a 409')
it('shows "Et område under dette bruger stadig modulet. Fjern det der først." on a 400')
it('lists no Adhoc or Flydelag box while the server does not allow them')
it('names the modules in enum order: Compliance, Halebid')
it('sends one setModules request when a box is clicked twice while busy')
```

- [ ] **Step 2: Push.** Expected: the new specs fail, and the existing dialog and planning-page specs pass.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Push.** CI: `test-angular-client` green, and the `zn` shard's "Områder" step green and unedited.
- [ ] **Step 5: Commit** `feat: Områder shows every area of the property with "Bruges i"`.

### Task 7: flutter-halebid: wipe on upgrade (p6s2 app)

The wire contract does not change, and both `tailbite.proto` copies stay identical (`diff` is empty today). The ids the app holds become area ids, so its cached data from before is wrong, and it is wiped once.

**Files (APP):**
- Modify:
  - `lib/core/db/app_database.dart`: `schemaVersion` 2, and a `MigrationStrategy` whose `onUpgrade` with `from < 2` deletes `outbox`, `localRegistrations` and `cachedTrees`.
  - `lib/features/locations/data/recent_locations_store.dart`: `Future<void> clearAll()` removes every `recent.locations.*` key.
  - `lib/main.dart`: runs the one-shot below before the outbox drainer starts.
  - `android/version/version.properties`, `ios/version/version.properties`: a version bump, as the "Android release" commits do.
- Create:
  - `lib/core/install/shared_areas_upgrade.dart`
  - the Drift schema dumps `drift_schemas/drift_schema_v1.json` (dumped from origin/stable before the change: `dart run drift_dev schema dump lib/core/db/app_database.dart drift_schemas/`) and `drift_schemas/drift_schema_v2.json`
  - the generated `test/generated_migrations/` (`dart run drift_dev schema generate drift_schemas/ test/generated_migrations/`)
  - `test/core/db/app_database_upgrade_test.dart`, `test/core/install/shared_areas_upgrade_test.dart`, `test/features/locations/shared_area_tree_test.dart`

**Interfaces:**
- Produces: `class SharedAreasUpgrade { static const marker = 'upgrade.sharedAreas.v1'; Future<void> runOnce(SharedPreferences prefs, RecentLocationsStore recent, PhotoStore photos) }`.
  - It clears the recent places, and the photos of unsent registrations through the photo store's existing wipe (the one `LocalDataCleaner` uses), then sets the marker.
  - A fresh install sets the marker and wipes nothing.

- [ ] **Step 1: Write the failing tests**

```dart
test('upgrading the database from 1 to 2 empties outbox, local registrations and cached trees')   // SchemaVerifier over drift_schema_v1 → v2
test('runOnce clears recent places and unsent photos once; a second run does nothing')
test('the root arrives with an empty parent_id and top-level areas hang under it')                // TbLocationTree with area ids → LocationTree.root, children
test('scanning a shared area\'s 22-character code finds that area')                               // parseQrPayload + tree lookup
```

- [ ] **Step 2: Run** `flutter test`. Expected: the four tests fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Verify** with `flutter analyze` and `flutter test` locally, then CI green.
- [ ] **Step 5: Commit** `feat: wipe local places once for shared areas`.
- [ ] **Step 6 (controller, after Task 3 is in a local host):** smoke-test as the Linux desktop app against the local backend.
  - The repository has no `linux/` folder, so in a scratch copy run `flutter create --platforms=linux .`, which is not committed.
  - Log in, pick the property, scan a printed shared-area label and register one bite.
  - Expected: the pen shows on the web overview.

### Task 8: Playwright, the whole check and the release

**Files:**
- Create: `PW/zn/compliance-shared-areas.spec.ts`, `PW/zn/compliance-shared-areas-off.spec.ts`. They reuse `compliance-control-sets.helpers.ts` (`propertyLocationsApi`, `isApi`). The `zn` shard exists, so there is no workflow change.

- [ ] **Step 1: Write the specs** (rules as in Global Constraints). These are five tests, the spec's p6s1 Playwright count.

```ts
// compliance-shared-areas-off.spec.ts (never sets the module switch)
test('with the module off, PUT shared-locations/<id>/modules answers 404 and the property page offers no "Områder"')
// compliance-shared-areas.spec.ts (setup: PUT status true as the first user; teardown: PUT false)
test('"Områder" lists a Halebid stable made on the Halebid page beside the Compliance areas, with Halebid ticked')
test('ticking Compliance on the Halebid stable makes the Halebid page say "Området bruges også i Compliance…"')
test('unticking Halebid on a pen with a registration shows "Modulet bruger stadig området, så det kan ikke fjernes."')
test('a non-admin cannot reach the modules route')
```

- [ ] **Step 2: Push and let CI run.** Shard `zn`, shard `za` (Halebid, its SQL adapted in Task 3) and every other shard are green.
- [ ] **Step 3: Whole check in CI:** base tests, `UNIT`, `INT` (every guard plus the baseline run), `test-angular-client`, the service CI and the APP CI. Compare the test counts with `stable`: nothing is removed, and nothing is edited beyond the files named in Tasks 1–3 and in "Needs René".
- [ ] **Step 4: Release.** Release the plugin, then the Task 2 service in the same rollout or later, never earlier. Release the APP last. Report the pull requests and the counts per step to the maintainer.

---

## Needs René

Each item waits for René's answer before the task named in it commits.

**N1 — `INT/NotificationLogOverviewTests.cs`, beyond the approved line-71 delete (Task 3).** These are the smallest edits that keep every behavioural assert of `Index_DescribesAnOutbreakAlert_FromItsOutbreak_AndFallsBackWhenItIsGone` (:245-293). No assert is weakened or dropped.

1. **Line 71**, `await db.TailBiteLocations.ExecuteDeleteAsync();`, is deleted (approved). Nothing replaces it. The container is per fixture class, and only this one test seeds areas, so the areas left behind change no count.
2. **Two using aliases are added** after line 33. The full `Const` namespace is not imported, to avoid clashes with `Infrastructure.Enum`:
   - `using LocationModule = Microting.EformBackendConfigurationBase.Infrastructure.Const.LocationModule;`
   - `using PropertyLocationKind = Microting.EformBackendConfigurationBase.Infrastructure.Const.PropertyLocationKind;`
3. **`AddLocation`, lines 517–520**, the body only. The signature stays. It becomes `var location = new PropertyLocation { PropertyId = propertyId, ParentId = parentId, Name = name, QrCode = TailBiteDefaults.NewQrCode(), Kind = parentId == null ? PropertyLocationKind.PropertyRoot : PropertyLocationKind.Room };`. One added line after `await location.Create(db);`: `await new PropertyLocationModule { PropertyLocationId = location.Id, Module = LocationModule.TailBite }.Create(db);`. The removed-area path (`location.Delete`) is unchanged.
4. **`AddOutbreak`, line 549**: `LocationId = locationId` → `PropertyLocationId = locationId`.
5. **Line 256**: the new FK refuses the outbreak on pen `999_999`. It becomes `var unknownPen = await AddOutbreak(_propertyX, await AddLocation(_propertyY, null, "Lindegården"), registration);`. The outbreak points at a real area of the other property. The overview loads only the areas of the outbreaks' own properties (`NotificationLogService.Overview.cs:330-333`), so the pen has no path. The assert "an unknown pen gives no path" (:287) and the registrar assert (:288) hold unchanged.
6. **Line 258** (`registrationId` 999_999) and **line 262** (dispatch subject 999_999) are unchanged. Neither has an FK.
7. **The guard:** this class seeds `PropertyLocations` with plain inserts from namespace `BackendConfiguration.Pn.Integration.Test`, which a tag cannot cover. The plan exempts this one class by its full name in `NewTableGuard`. The alternative would be one more edit here: line 35's namespace → `…Integration.Test.TailBite`. Which do you want?

**N2 — Deviation from the spec's API table (coordinator's ruling C1).** The tree, create, rename/move and delete stay on part 3's `properties/{id}/locations` and `locations/{id}`, extended in place. Only `PUT shared-locations/{id}/modules` is new. The spec names `GET properties/{id}/shared-locations` and `PUT shared-locations/{id}`.

**N3 — Deviation: Kemi is not offered in "Bruges i" until 6b.** Kemi still uses `ChemicalLocations` in 6a, so a Kemi tick would mean nothing. The spec's mock-up shows Kemi.

**N4 — Deviation: the dialog keeps "Områder" and "+ Nyt sted".** The spec's mock-up shows "Områder · Stensgård" and "+ Nyt område", and the existing dialog spec asserts the current copy.

## Questions

1. N1 item 7: in `NewTableGuard`, exempt `NotificationLogOverviewTests` by class name, or move that class to the `…TailBite` namespace?
2. Is any of N2–N4 not acceptable?

## Self-review notes

- **Spec coverage:**

  | Spec part | Tasks |
  |---|---|
  | Goal 1 (p6s1) | 5, 6 |
  | Goal 2 (p6s2) | 1, 3, 4, 7 |
  | §1, "Enums" and 6a's `SharedAreasHalebid` | 1 |
  | §2, rules for Halebid | 3 (sibling names), 4 (same-name link, untick with the strict refusals) |
  | §2, rules for "Områder" | 5 |
  | §3, the editor | 5, 6 |
  | §3, the setting and its read | 5 (`SharedAreasSwitch`) |
  | §4 | 3, 4 |
  | API table, 6a rows | 5 (deviation N2) |
  | "Apps", flutter-halebid | 7 |
  | "Order and release", row 6a | 1, 2, 8 (plugin first, service with it or later) |
  | Tests: the baseline | 0 (off, and setting on with the module off), 3 (legacy re-check), 8 |
  | Tests: p6s1 and p6s2 rows | 1, 3–8 |
  | Risks: legacy Halebid | `Migration_LegacyHalebidRows_Unchanged`, `Record_LegacyHalebid_WithNewHalebidOnSameProperty` |
  | Risks: "part 3 code meets the new enum values" | `ComplianceTree_IgnoresRootAndHalebidAreas` |
  | Risks: unique `QrCode` | `Migration_QrCode_UniqueAllowsManyNulls_RefusesDuplicate` |

- **Test counts against the spec's table:**
  - p6s1: base 1, unit 2, integration ≥ 9, Vitest 16, Playwright 5.
  - p6s2: base 5 (8 named), unit 5, integration ≥ 18, Vitest 15, app 4.
  - The integration counts exceed the spec's figures because the refusal rows are data rows.
- **Type and name consistency:** `OpenOutbreakRef` is defined in Task 3 and used by `TailBiteMoveRules`, `TailBiteAreaGuard` and `TailBiteSetupService`. `SharedLocationModulesModel` is the body of the one new route and of `SetModulesAsync`. `ITailBiteAreaGuard` is created in Task 4 (`InUseAsync`) and extended in Task 5. `FindSiblingAsync` is the one sibling-name rule for every writer.
- **Rulings** (my call): beyond the spec:
  - The entity property is renamed to `PropertyLocationId` along with the column.
  - A reader projection keeps `OutbreakEvaluator` and the reader diffs small. Re-parenting uses only a live parent with a live `TailBite` row, while removed history keeps its path.
  - `AllowedModules` encodes closed-upward.
  - Create defaults to the parent's modules.
  - Writes on a Halebid property take the Halebid lock, with `closeLinks` outside it.
  - The delete-confirm text on the Halebid page is mine.
  - The proto is unchanged.
  - The app wipes through a Drift upgrade plus a one-shot marker.
  - The Linux-desktop smoke is a controller step in a scratch copy.
