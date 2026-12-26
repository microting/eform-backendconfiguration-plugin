# Area types (Compliance part 6, between 6a and 6b) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a customer-wide list of area types (Stald, Rum, Udendørs), each with a name, default modules for new areas, an eBoard colour, a property count and "Afslut". Every shared area (`PropertyLocations`) can carry one optional type, and it keeps its own name. Both lists are managed on one "Områder" page under "Compliance (ny)", on two tabs: "Typer" and "Steder på ejendommen". No existing tenant sees a change.

**Architecture:** One additive base migration, `AreaTypes`. It adds two new tables, each with a version table, plus a nullable `PropertyLocations.AreaTypeId` (also on its version table). In the plugin:
- A new `AreaTypeService` and `AreaTypesController` own the type list.
- 6a's `SharedLocationService` gains two things: creating an area from a type (the type's kind, its filtered defaults and the same-name rule), and `SetTypeAsync`.
- The tree carries `areaTypeId`.
- In Angular, the body of 6a's "Områder" dialog becomes a `ComplianceLocationsTreeComponent`. In Task 5 the dialog keeps hosting it, so its two specs stay green unedited; in Task 6 they move to the tree component, the dialog is deleted and the page is the only path. A new page `compliance-module/areas` hosts the tree with types on and a new "Typer" panel.

**Tech Stack:** .NET 11 (net11.0), EF Core on MariaDB (Pomelo), NUnit, NSubstitute, Testcontainers, Angular 21 with Vitest specs run by `ng test`, Playwright (CI only).

**Spec:** `docs/superpowers/specs/2026-12-21-compliance-area-types-design.md` ("the spec"). It builds on `docs/superpowers/specs/2026-12-20-compliance-shared-areas-all-modules-design.md` ("the 6 spec") and on the 6a plan, `docs/superpowers/plans/2026-12-20-compliance-shared-areas-6a.md`. Its "Decided by René" (T1, T2) is binding.

**Routes** (checked against every `[Route]`/`[Http*]` template in `CTL` and against the 6a pins):
- New, in a new `AreaTypesController` (prefix `api/backend-configuration-pn/compliance-module`):
  - `GET area-types`, `POST area-types`, `PUT area-types/{id:int}`
  - `PUT area-types/{id:int}/close`, `PUT area-types/{id:int}/reopen`, `DELETE area-types/{id:int}`
  - `PUT shared-locations/{id:int}/type` with the body `{"areaTypeId": 7}` or `{"areaTypeId": null}`.
- `PUT shared-locations/{id:int}/type` is **not** on `SharedLocationsController`. `PartSixBaselineAdminTests.SharedLocationsController_HasOnlySetModules` pins that controller to the one action `SetModules`, and that test may not be edited.
- The spec's "6a's `GET properties/{id}/shared-locations`" and "6a's create route" are, in the code, part 3's `GET` and `POST compliance-module/properties/{propertyId:int}/locations` (the 6a plan's N2). Both are extended in place: the node gains `areaTypeId`, and the create body gains an optional `areaTypeId`. Their attributes, paths and actions do not change.

## Global Constraints

- No existing tenant sees any change in Adhoc, the area-rule screens, tank tasks, the legacy "05. Halebid" flow or any menu outside "Compliance (ny)". A change to a type renames, moves, re-ticks or re-deploys no existing area or task.
- Everything new is behind `ComplianceModuleFilter` plus `[Authorize(Roles = EformRole.Admin)]`, and stays invisible with the module off.
- Migrations live only in eform-backendconfiguration-base. There is one migration, `AreaTypes`. It is additive: four new tables (`AreaTypes`, `AreaTypeVersions`, `AreaTypeModules`, `AreaTypeModuleVersions`) and the nullable column `AreaTypeId` on `PropertyLocations` and `PropertyLocationVersions`, with its index and FK. It deletes nothing and renames nothing. Any other operation is a stop.
- New constructor dependencies are optional last parameters (`= null`). No existing class gets a required new parameter.
- **Existing tests and recordings are never edited.** That covers every file under `INT/TestData/`, plus `backend-configuration-pn.routing.spec.ts`, `PartSixBaselineAdminTests`, `SharedLocationServiceTests`, `SharedLocationRegistrationTests`, `ComplianceModuleControllersTests`, `NewTableGuard.cs` and every other Playwright spec. The only exceptions are René's N1/N3 edits (21 December: "fix them all and make it right, so it does not contradict each other"): in Task 6 `planning-page.component.spec.ts`, `compliance-module.routing.spec.ts`, `module-tabs.component.spec.ts`, and `locations-dialog.component.spec.ts` / `locations-dialog.used-in.spec.ts` (moved to the tree component, below), `zn/compliance-sets.spec.ts` and `zn/compliance-shared-areas.spec.ts` (so the push that changes the button is green); in Task 1 the `NewPlace` helper of the base `SharedAreasHalebidMigrationUTest`. Any other existing test that turns red is a stop: report it.
- Integration tests use Testcontainers (`INT/TestBaseSetup.cs`, one container per fixture class, random port), and never port 3306. The base test project hard-codes `localhost:3306`, so it runs **in CI only**. Locally run `dotnet build` and `UNIT` only, and check CI with `gh pr checks` / `gh run view`.
- Angular specs run locally with `npx ng test --watch=false --include=<glob>` in the scratch host (as in the binding constraints file), and in CI in the `test-angular-client` job.
- Playwright runs in CI only and follows this repository's `CLAUDE.md`:
  - Every wait uses `UI_TIMEOUT`/`API_TIMEOUT`/`SLOW_API_TIMEOUT`, and every response goes through `waitForApiResponse`.
  - No `page.waitForTimeout()`, no retries, no soft asserts, no bare `.first()` and no `{ force: true }`.
- All projects stay on .NET 11 (`net11.0`, SDK 11.0.x).
- English identifiers, Danish UI text. Every UI string is an i18n key in `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts` and `ukUA.ts`.
- Server texts are keys in `PN/Resources/localization.json`. Each carries all 26 language codes of its neighbour `ComplianceLocationNameTaken` (`:13209`): Danish in `da`, the English text in every other code.
- Before adding any key, grep both the `'Key':` and the `Key:` form in every language file, and never add a duplicate. Reuse `Add` ("Tilføj"), `Type`, `Delete`, `Name`, `Property`, `'Compliance module: Properties'` ("Ejendomme") and `LOCATION_MODULE_NAME_KEYS` (`TBW/shared/tail-bite-tree.ts:180`).
- SCSS lives only in eform-angular-frontend. Reuse `.chip`/`.chip-selected`, `.table`, `.alert` and the module's existing classes. This release adds no SCSS. Colour swatches use an inline `[style.background]`. If a task needs SCSS, that is a stop.
- **Release (pre-approved cascade):**
  1. Base 11.0.18, which carries only `AreaTypes` on top of 11.0.17.
  2. The service bump, with no code change.
  3. The plugin.

  The service may go before the plugin: the service runs `Database.Migrate()` at start-up (SVCREPO `ServiceBackendConfigurationPlugin/Core.cs:218`), and this migration is additive, so an old plugin reads and writes the new schema unchanged. No app and no host change. A pull request is merged when all relevant checks are green; CLA, FOSSA and Codacy are ignored.
- The plugin pull request opens only after 6a (#1643) is merged to stable, because this release extends 6a's tree and routes.
- Stage files by name, in a separate call from the commit. Never use `git add .` or `-a`. Before every commit, run code-reviewer and code-simplifier subagents in parallel. Every commit message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- Refer to sibling repositories by name only. This repository is public.

## Review Focus

1. **Name-key variants and races.** "Fare-stald ", "FARESTALD" and "Fare stald" against a live or closed "Farestald" are refused as the same type, and renaming a type to its own variant is allowed. Two parallel creates of the same key leave one row and answer `AreaTypeNameTaken`, never a 500. The unique `LiveNameKey` index turns a `DbUpdateException` into that refusal. (Task 3: `Create_NameKeyCollides_Cases`, `Rename_ToOwnKeyVariant_Allowed`, `Create_Parallel_SameKey_OneRowOneRefusal`)
2. **Every default filtered away.** Take a type whose only default is Halebid, used on a property without Halebid, or under a parent that only uses Compliance. The area still gets 6a's default modules (the parent's, or Compliance at the top), and the answer names Halebid. It never answers `SharedLocationNeedsModule`. (Task 4: `CreateFromType_AllDefaultsSkipped_FallsBackAndNamesThem`)
3. **Unticking and re-ticking a type's default.** The unique (`AreaTypeId`, `Module`) index refuses a second row, so the removed row is revived. Existing areas' `PropertyLocationModules` do not change. (Task 3: `Update_UntickThenTickDefault_OneRow_AreasUntouched`)
4. **A type on a Halebid area, and on the property root.** Setting a type on an area Halebid uses changes neither Halebid's tree, its QR codes nor its rules. The root answers `LocationNotFound`. (Task 4: `SetType_OnHalebidArea_TailBiteTreeAndQrUnchanged`, `SetType_Root_LocationNotFound`)
5. **A closed type still on an area.** The tree keeps the area's `areaTypeId`. The row shows "Farestald (afsluttet)", and its own select still shows it as its current value. Neither the add form nor any other row offers it. Reopening offers it again. (Task 5: `it('shows a closed type as "Farestald (afsluttet)" on its area and offers it nowhere else')`; Task 4: `SetType_ClosedType_Refused_SameClosedTypeAgain_NoOp`)

## Paths

- `BASE` = sibling repository eform-backendconfiguration-base. New worktree, branch `feat/area-types`, from origin/master `be25c40` (v11.0.17).
  - `ENT` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities`
  - `CTX` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/BackendConfigurationPnDbContext.cs`
  - `BT` = `BASE/Microting.EformBackendConfigurationBase.Tests`
- `SVCREPO` = sibling repository eform-service-backendconfiguration-plugin. New worktree, branch `chore/base-11.0.18`, from origin/stable.
- The plugin: a new worktree, branch `feat/compliance-area-types`, from `feat/compliance-shared-areas` at `bfbfaad9d`. Rebase it onto stable once #1643 is merged.
  - `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`
  - `SVC` = `PN/Services`, `SA` = `SVC/SharedAreas`, `CTL` = `PN/Controllers`, `MOD` = `PN/Infrastructure/Models/ComplianceLocations`
  - `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`
  - `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`, `CM` = `NG/modules/compliance-module`, `TBW` = `NG/modules/tail-bite`
  - `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`

Anchors were checked against this worktree at `bfbfaad9d`, BASE origin/master `be25c40` and SVCREPO origin/stable.

**The table guard.** `INT/NewTableGuard.cs` is not edited, so it does not know the four new tables. The proof that no tenant path touches them is `AreaTypesBaselineStatementTests` in Task 3. It uses the regex `(?<![A-Za-z0-9_])(AreaTypes|AreaTypeVersions|AreaTypeModules|AreaTypeModuleVersions)(?![A-Za-z0-9_])`. That matches table names only, never the column `AreaTypeId`, which every `PropertyLocations` insert now names. New fixtures use namespace `BackendConfiguration.Pn.Integration.Test.ControlSets` and sit directly in `INT/ControlSets/`, so recordings resolve (6a plan, "Recordings").

**Cleaning between tests.** `ControlSetsTestBase` does not know the new tables. The new fixtures derive from `AreaTypesTestBase : SharedAreasTestBase` (Task 3). Its `[SetUp]` runs `UPDATE PropertyLocations SET AreaTypeId = NULL`, then `DELETE FROM` `AreaTypeModuleVersions`, `AreaTypeModules`, `AreaTypeVersions` and `AreaTypes`, in that order. It uses `DELETE`, not `TRUNCATE`, because of the FKs.

**The baseline run** (CI) is the 6a filter plus `|FullyQualifiedName~AreaTypesBaseline|FullyQualifiedName~PartSixAreaTypesAdmin`, and all of `UNIT` locally. **The guard run** is the whole of `INT`.

## Order and parallel work

| Task | Repo | Depends on | Parallel with |
|---|---|---|---|
| 0 Baseline recordings | plugin | — | 1 |
| 1 Base: entities, `AreaTypes` migration, release 11.0.18 | base | — | 0 |
| 2 Service bump to 11.0.18 (no code) | service | 1 | 3–6 |
| 3 Plugin bump; the type list (`AreaTypeService`, controller) | plugin | 0, 1 | — |
| 4 Areas with a type (`SharedLocationService`) | plugin | 3 | 5 (contracts of 3, 4) |
| 5 Angular: the tree component, the type column and picker, the suggestion | plugin | contracts of 4 | 6 |
| 6 Angular: the "Områder" page, the "Typer" panel, the route and the entry; deletes the dialog (N1, N3) | plugin | 5 | — |
| 7 Playwright, the whole check, release | all | 0–6 | — |

---

### Task 0: Baseline recordings

These are recorded before any product code, against 6a's branch. Every later task reproduces them byte for byte.

**Files:**
- Create:
  - `INT/ControlSets/AreaTypesBaselineRecordingTests.cs` (derives `SharedAreasTestBase`, a property per test)
  - `INT/TestData/AreaTypesBaseline/HalebidAreaWrites.json`
  - `INT/TestData/AreaTypesBaseline/AreasEditorWithoutTypes.json`

**Interfaces:**
- Consumes: `SharedAreasTestBase` (`SetSwitchStateAsync`, `SeedHalebidPropertyAsync`, `NewRecorder`, `AssertRecordingAsync`), `TailBiteSetupService` and `SharedLocationService`, built as `SharedLocationServiceTests.Service` does (`:46-48`; copy it, do not reference it), and `RowDump`.
- Produces: three private records in the test file, so the dumps never show a column added later: `AreaRow(int Id, int PropertyId, int? ParentId, PropertyLocationKind Kind, string Name, int SortOrder, bool HasQr, string WorkflowState)`, `ModuleRow(int PropertyLocationId, LocationModule Module, string WorkflowState)` and `AreaVersionRow(int PropertyLocationId, int? ParentId, PropertyLocationKind Kind, string Name, int Version)`.

- [ ] **Step 1: Write the recordings**, each through `AssertRecordingAsync(…, "AreaTypesBaseline", <name>)` with `NewRecorder()`. Both states of a scenario share one file.

```csharp
Record_HalebidAreaWrites(off | sharedOnModuleOff)
// SeedHalebidPropertyAsync; then through TailBiteSetupService: create "Stald A" at the root, a pen range of 3 under it,
// rename a pen, move a pen to the root, delete a pen. After each step, the property's AreaRow, ModuleRow and
// AreaVersionRow lists, ordered by id.
Record_AreasEditorWithoutTypes   // module on
// Through SharedLocationService: create "Stald 1" (top), "Rum A" under it, the same-name link ("stald 1 " with
// [Compliance, TailBite] on a Halebid property), rename, setModules, delete. After each step, the result as JSON
// (Success, Message, Model) and the rows as above.
```

- [ ] **Step 2: Record.** Push one CI run with `FIELD_FREQUENCY_REWRITE_RECORDINGS=1` set for the integration job. Take the two files from the run's artifact, review them, stage them by name, and push again without the variable. Expected: PASS.
- [ ] **Step 3: Verify.** `dotnet build` passes. `git diff --stat feat/compliance-shared-areas -- eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn` is empty.
- [ ] **Step 4: Commit** `test: record Halebid's and Områder's area writes before area types`.

### Task 1: Base: entities, the `AreaTypes` migration, release 11.0.18

**Files:**
- Create:
  - `ENT/AreaType.cs`, `ENT/AreaTypeVersion.cs`, `ENT/AreaTypeModule.cs`, `ENT/AreaTypeModuleVersion.cs`
  - the migration `AreaTypes`, after `20261220164314_SharedAreasHalebid`
  - `BT/AreaTypeEntitiesUTest.cs` (derives `DbTestFixture`; empties its four tables plus `PropertyLocations.AreaTypeId` in `DoSetup`, as `ControlReportEntitiesUTest` does, but with `DELETE`)
  - `BT/AreaTypesMigrationUTest.cs` (derives `MigrationTestBase`, modelled on `ControlReportsMigrationUTest`)
- Modify:
  - `ENT/PropertyLocation.cs` and `ENT/PropertyLocationVersion.cs`: `public int? AreaTypeId { get; set; }`, with no navigation property.
  - `BT/SharedAreasHalebidMigrationUTest.cs`: only the private `NewPlace` helper, which inserts with raw SQL at the 6a schema (N3); a duplicate key is rethrown as `DbUpdateException`, any other error is not.
  - `CTX`: four `DbSet`s after `ControlReportFileVersions` (`:333`), under the comment `// Area types (AreaTypes): the customer's types of areas and their default modules.` Then the model block after the `ControlReport` block (`:817-824`).

**Interfaces:**
- Produces:
  - `AreaType : PnBase` with these properties, and `ICollection<AreaTypeModule> Modules`:
    - `[Required, StringLength(250)] string Name`
    - `[Required, StringLength(250)] string NameKey`
    - `PropertyLocationKind Kind`
    - `[StringLength(7)] string Color`
    - `int SortOrder`
    - `DateTime? ClosedAt`
    - `int? ClosedByUserId`
  - `AreaTypeVersion : PnBase`: the same scalars plus `int AreaTypeId`.
  - `AreaTypeModule : PnBase { int AreaTypeId; LocationModule Module }`, and `AreaTypeModuleVersion : PnBase { int AreaTypeModuleId; int AreaTypeId; LocationModule Module }`.
  - `PnBase.MapVersion` copies `AreaTypeId` into `PropertyLocationVersion` by name, so no code is needed for that.
  - The model:
    - `AreaType` has a stored shadow column `LiveNameKey`, computed as ``CASE WHEN COALESCE(`WorkflowState`, '') <> 'removed' THEN `NameKey` ELSE NULL END``, with a unique index. The pattern is `TailBiteOutbreak.OpenKey` (`CTX:545-550`).
    - `AreaType.HasMany(x => x.Modules).WithOne().HasForeignKey(x => x.AreaTypeId).OnDelete(Restrict)`.
    - `AreaTypeModule` has a unique index on (`AreaTypeId`, `Module`).
    - `PropertyLocation.HasOne<AreaType>().WithMany().HasForeignKey(x => x.AreaTypeId).OnDelete(Restrict)`, plus `HasIndex(x => x.AreaTypeId)`.
  - No enum changes: `Kind` reuses `PropertyLocationKind`, and `SharedAreasEnumsUTest` stays as it is.

- [ ] **Step 1: Write the failing tests**

```csharp
// BT/AreaTypeEntitiesUTest
AreaType_CreateUpdateDelete_WritesVersions          // Version 1, 2, 3 rows with Name, NameKey, Kind, Color, ClosedAt, ClosedByUserId
AreaTypeModule_UniquePair_RefusesSecondRow           // DbUpdateException on a second (AreaTypeId, Module)
PropertyLocation_AreaTypeId_WrittenToItsVersion      // set AreaTypeId, Update → PropertyLocationVersions.AreaTypeId == it
LiveNameKey_ClosedKeepsTheKey_RemovedFreesIt         // closed duplicate → DbUpdateException; after Delete() a new row with the key saves
// BT/AreaTypesMigrationUTest
Model_HasNoChangesMissingFromTheSnapshot
Migration_IsRightAfterSharedAreasHalebid
Migration_OnDatabaseWithExistingRows_KeepsThem       // seeded PropertyLocations + versions: same rows, AreaTypeId NULL
Migrations_Up_HaveOnlyCreateTableCreateIndexAddColumnAddForeignKey   // AddColumn only "AreaTypeId", nullable int, on the two tables
Migration_LeavesExistingTablesUnchanged              // SchemaFingerprint() minus the four new tables and the two AreaTypeId columns, their index and FK
NewTables_HaveTheKeysAndColumnTypesOfTheSpec         // Name varchar(250) NOT NULL, NameKey varchar(250) NOT NULL, Color varchar(7) NULL, ClosedAt NULL
PropertyLocation_AreaTypeId_HasRestrictFk            // information_schema REFERENTIAL_CONSTRAINTS DELETE_RULE = RESTRICT
Down_RemovesTheNewTablesAndColumns_AndNothingElse
```

- [ ] **Step 2: Build** `dotnet build Microting.EformBackendConfigurationBase.sln`. Expected: the tests fail to compile.
- [ ] **Step 3: Implement** the entities and the context. Then run `dotnet ef migrations add AreaTypes`. If `Up` holds any operation other than the ones the test allows, fix the model, not the migration.
- [ ] **Step 4: Push and open the base pull request.** CI must be green, and no existing base test is edited except that `NewPlace` helper. Commit `feat: area types, their default modules and an optional type on each shared area`.
- [ ] **Step 5: Release 11.0.18.** Merge when green, release through the base's release workflow, and confirm the package version with `gh`.

### Task 2: Service bump

**Files (SVCREPO):**
- Modify: `ServiceBackendConfigurationPlugin/ServiceBackendConfigurationPlugin.csproj:29`, `11.0.17` → `11.0.18`.

- [ ] **Step 1: Bump and build.** Expected: it builds with no code change. `git diff --stat` shows the csproj only.
- [ ] **Step 2: Push.** CI green. Commit `chore: use base 11.0.18 (area types)`.
- [ ] **Step 3: Merge to stable, then stable to master** (cascade memory). It may be released before the plugin (Global Constraints, "Release").

### Task 3: Plugin bump; the type list

**Files:**
- Modify:
  - `PN/BackendConfiguration.Pn.csproj:289`: `11.0.17` → `11.0.18`.
  - `PN/EformBackendConfigurationPlugin.cs`: call `Services.SharedAreas.AreaTypesRegistrations.Add(services)` after `:318`.
  - `PN/Resources/localization.json`.
- Create:
  - `SA/AreaTypeRules.cs`, `SA/AreaTypeErrors.cs`, `SA/AreaTypeService.cs`
  - `SA/AreaTypesRegistrations.cs`. This is **not** inside `SharedAreasRegistrations.Add`: `SharedLocationRegistrationTests` validates that collection on build without `IUserService` or localization.
  - `MOD/AreaTypeModels.cs`, `CTL/AreaTypesController.cs`
- Test:
  - `UNIT/Services/AreaTypeRulesTests.cs`, `UNIT/Services/AreaTypesRegistrationTests.cs`
  - `INT/ControlSets/AreaTypesTestBase.cs`, `INT/ControlSets/AreaTypeServiceTests.cs`, `INT/ControlSets/PartSixAreaTypesAdminTests.cs`, `INT/ControlSets/AreaTypesBaselineStatementTests.cs`

**Interfaces:**
- Consumes: Task 1's entities; 6a's `ComplianceRequestException`, `ComplianceModuleResponses.RunAsync`/`RunRefusalsAsResultAsync`/`Required`, `ComplianceLocationErrors.KindInvalid`, `TailBiteSharedAreaException.ModuleName`, and `IUserService.UserId` (BasePn).
- Produces:
  - `static class AreaTypeRules` (namespace `BackendConfiguration.Pn.Services.SharedAreas`):
    - `string NameKey(string name)`: lowercase (`ToLowerInvariant`), with every `char.IsWhiteSpace` and every `-` removed.
    - `IReadOnlyList<string> Palette` = `#d04d4d`, `#5ba8ff`, `#fd9b6b`, `#9588fd`, `#fff286`, `#e6cfff`, `#ff88cf`, `#bfd8ff`.
    - `string? NormaliseColor(string? color)`: null or empty → null; a palette colour in any case → its lowercase form; anything else throws `BadRequest(AreaTypeErrors.ColorInvalid)`.
    - `IReadOnlyList<LocationModule> OfferedDefaults` = `[Compliance, TailBite]`: the modules some property can offer in this release.
    - `IReadOnlyList<LocationModule> AllowedDefaults(PropertyLocationKind kind)`: `OfferedDefaults`, without `TailBite` and `Board` unless `kind == Stable`, in enum order.
    - `bool IsTypeKind(PropertyLocationKind kind)`: `Stable`, `Room` or `Outdoor`.
    - `enum DefaultSkip { NotOnProperty, NotOnParent }` and `readonly record struct SkippedDefault(LocationModule Module, DefaultSkip Reason)`.
  - `static class AreaTypeErrors` with these keys:

    | Constant | Key | da | en-US |
    |---|---|---|---|
    | `NameInvalid` | `AreaTypeNameInvalid` | "Navnet skal udfyldes og må højst være 250 tegn." | "The name is required and may be at most 250 characters." |
    | `NameTaken` | `AreaTypeNameTaken` | "Der findes allerede en type med det navn." | "A type with that name already exists." |
    | `ColorInvalid` | `AreaTypeColorInvalid` | "Farven skal være en af eBoard-farverne, og kun en staldtype kan have en farve." | "The colour must be one of the eBoard colours, and only a stable type can have one." |
    | `ModuleNotAllowed` | `AreaTypeModuleNotAllowed` | "Modulet kan ikke være standard for denne slags type." | "The module cannot be a default for this kind of type." |
    | `NotFound` | `AreaTypeNotFound` | "Typen findes ikke." | "The type does not exist." |
    | `Closed` | `AreaTypeClosed` | "Typen er afsluttet og kan ikke vælges." | "The type is closed and cannot be chosen." |
    | `InUse` | `AreaTypeInUse` | "Typen bruges af et sted og kan ikke slettes. Afslut den i stedet." | "The type is used by an area and cannot be deleted. Close it instead." |
    | `KindLockedByCompliance` | `AreaTypeKindLockedByCompliance` | "Typen kan ikke ændres, fordi området bruges i Compliance og har en anden slags. Fjern det fra Compliance først." (spec §2, verbatim) | "The type cannot be changed, because the area is used in Compliance and has another kind. Remove it from Compliance first." |
    | `DefaultNotOnProperty` | `AreaTypeDefaultNotOnProperty` | "{0} er ikke slået til på ejendommen og blev ikke valgt" (spec §2) | "{0} is not set up on the property and was not chosen" |
    | `DefaultNotOnParent` | `AreaTypeDefaultNotOnParent` | "{0} bruges ikke i overområdet og blev ikke valgt" | "{0} is not used in the parent area and was not chosen" |

  - Models (`MOD/AreaTypeModels.cs`):
    - `AreaTypeModel { int Id; string Name; PropertyLocationKind Kind; string? Color; int SortOrder; List<LocationModule> Modules; DateTime? ClosedAt; int PropertyCount }`
    - `AreaTypeCreateModel { string Name; PropertyLocationKind Kind; string? Color; List<LocationModule>? Modules }`: null modules mean none.
    - `AreaTypeUpdateModel { string Name; string? Color; List<LocationModule>? Modules; int SortOrder }`: null modules mean unchanged.
    - `SharedLocationTypeModel { int? AreaTypeId }`: used by Task 4.
  - `AreaTypeService` (concrete; constructor `(BackendConfigurationPnDbContext db, IUserService userService, IBackendConfigurationLocalizationService localization)`):
    - `IndexAsync(CancellationToken ct = default) : Task<OperationDataResult<List<AreaTypeModel>>>`: every type that is not removed, live and closed, ordered by `Kind`, `SortOrder`, `Name`, `Id`. `Modules` are the live rows, in enum order. `PropertyCount` is the number of distinct `PropertyId`s among live, non-root `PropertyLocations` with this `AreaTypeId` on a live property.
    - `CreateAsync(AreaTypeCreateModel model, CancellationToken ct = default) : Task<OperationDataResult<int>>`
    - `UpdateAsync(int id, AreaTypeUpdateModel model, CancellationToken ct = default) : Task<OperationResult>`
    - `CloseAsync(int id, CancellationToken ct = default)` and `ReopenAsync(int id, CancellationToken ct = default) : Task<OperationResult>`
    - `DeleteAsync(int id, CancellationToken ct = default) : Task<OperationResult>`
    - `internal Task<AreaType> RequireChoosableAsync(int id, CancellationToken ct)`: a type that is not removed (else `NotFound(AreaTypeErrors.NotFound)`) and not closed (else `BadRequest(AreaTypeErrors.Closed)`). Task 4 uses it.
    - `internal Task<List<LocationModule>> DefaultsAsync(int id, CancellationToken ct)`: the type's live default rows, in enum order.
    - `internal string DescribeSkipped(IReadOnlyList<SkippedDefault> skipped)`: each skip is formatted with `localization.GetString(key, TailBiteSharedAreaException.ModuleName(m))`, in enum order, joined with ". ". With no skips it returns `""`.
  - `AreaTypesController`:
    - Attributes: `[Authorize(Roles = EformRole.Admin)]`, `[ServiceFilter(typeof(ComplianceModuleFilter))]`, `[Route("api/backend-configuration-pn/compliance-module")]`.
    - Constructor: `(AreaTypeService areaTypes, IBackendConfigurationLocalizationService localization)`.
    - Actions: `Index`, `Create`, `Update`, `Close`, `Reopen` and `Delete` on the routes listed under "Routes". `Index` runs through `RunAsync`; every write runs through `RunRefusalsAsResultAsync`, so a refusal answers HTTP 200 with the message (spec §4).
    - `SetLocationType` is added in Task 4.
  - `static class AreaTypesRegistrations { internal static void Add(IServiceCollection services) }`: registers `AreaTypeService` as transient.
  - `AreaTypesTestBase : SharedAreasTestBase`: the clean-up described under "Cleaning between tests", plus `AreaTypeService NewAreaTypeService(BackendConfigurationPnDbContext db, int userId = 42)`. The `IUserService` is an NSubstitute stub, and the localization is a stub that returns the key, with any `{0}` replaced by the argument.

The rules (spec §1, §2), each settled here *(my call)* where the spec leaves it open:
- **Create:**
  - The name is trimmed, 1–250 characters, with a non-empty `NameKey`. Otherwise it answers `NameInvalid`.
  - The kind must pass `IsTypeKind`, or it answers `ComplianceLocationErrors.KindInvalid`.
  - A `NameKey` held by any type that is not removed answers `NameTaken`. The unique index's `DbUpdateException` maps to the same refusal.
  - The colour goes through `NormaliseColor`. A colour on a kind other than `Stable` answers `ColorInvalid`.
  - Modules must be a subset of `AllowedDefaults(kind)`, or it answers `ModuleNotAllowed`. An empty list is valid.
  - `SortOrder` is the last of the kind plus 1024. Everything runs in one transaction under the execution strategy.
- **Update:** the same checks, with its own id excluded from `NameTaken`. The kind never changes. Removed default rows are revived (`WorkflowState = Created`, `Update`), and unticked ones are soft-deleted. A closed type may be edited. No `PropertyLocations` or `PropertyLocationModules` row is written (spec Non-goals; Decided T1).
- **Close:** sets `ClosedAt = DateTime.UtcNow` and `ClosedByUserId = userService.UserId`. Closing a closed type is a success that changes nothing. **Reopen** clears both.
- **Delete:** a live non-root area with this `AreaTypeId` answers `InUse`. Otherwise the type and its default rows are soft-deleted, and `LiveNameKey` frees the name. Removed areas that point at the type do not block the delete.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT AreaTypeRulesTests
NameKey_Cases(("Fare stald","farestald") | ("Farestald","farestald") | (" Fare-Stald ","farestald") | ("FARE\tSTALD","farestald"))
AllowedDefaults_Cases(Stable → [Compliance, TailBite] | Room → [Compliance] | Outdoor → [Compliance])
NormaliseColor_Cases("#D04D4D" → "#d04d4d" | "" → null | null → null) ; NormaliseColor_NotInPalette_ColorInvalid("#000000" | "red")
Palette_IsTheEightEBoardColours
// UNIT AreaTypesRegistrationTests
Registrations_ResolveAreaTypeService      // with IUserService and localization substitutes registered, ValidateOnBuild
// INT AreaTypeServiceTests (module on)
Create_Stable_WithColourAndDefaults_ReturnsId_AndIndexListsIt
Create_NameKeyCollides_Cases("Fare stald" | "FARESTALD" | "Fare-stald ") ; Create_ClosedTypeKeepsItsName ; Create_AfterDelete_NameFree   // Review Focus 1
Create_Parallel_SameKey_OneRowOneRefusal                                                                                                 // Review Focus 1
Rename_ToOwnKeyVariant_Allowed ; Rename_ChangesNoAreaName
Create_TailBiteDefaultOnRoom_ModuleNotAllowed ; Create_ChemicalsDefault_ModuleNotAllowed ; Create_ColourOnRoom_ColorInvalid ; Create_PropertyRootKind_KindInvalid
Update_UntickThenTickDefault_OneRow_AreasUntouched                                                                                       // Review Focus 3
Close_SetsClosedAtAndUser_TypeStaysOnItsAreas ; Close_Twice_NoChange ; Reopen_ClearsBoth
Delete_UsedByLiveArea_InUse ; Delete_OnlyRemovedAreasPointAtIt_Deletes
Index_PropertyCount_DistinctLivePropertiesLiveAreas   // two areas on property A, one on B, one removed on C, one on a removed property D → 2
// INT PartSixAreaTypesAdminTests (namespace ControlSets; module off, and shared-areas setting on with module off)
AreaTypesController_Routes_AdminAndFilter            // reflection: the six actions, their methods and templates, the attributes
EveryNewRoute_Answers404(off | sharedOnModuleOff)    // through ComplianceModuleFilter as PartSixBaselineAdminTests.RequestThroughFilterAsync does (copied); no AreaTypes row written
NonAdmin_Forbidden
// INT AreaTypesBaselineStatementTests (StatementRecorder, regex under "The table guard")
NoTenantPath_NamesAreaTypeTables(off | sharedOnModuleOff)   // the Task 0 Halebid flow, Adhoc ListAreas/create/rename/delete, the tank create/rename/delete, the legacy Halebid seed
```

- [ ] **Step 2: Bump and build.** Expected: the build fails on the new tests only.
- [ ] **Step 3: Implement** the rules, the service, the controller, the registrations and the localization keys.
- [ ] **Step 4: Verify.**
  - `UNIT` passes locally.
  - In CI: the guard run and the baseline run are green, including Task 0's recordings with the new base.
  - No existing test is edited (`git diff --stat feat/compliance-shared-areas -- '*Test*'` lists only new files).
- [ ] **Step 5: Commit** `feat: the customer's area types with default modules, colour and Afslut`.

### Task 4: Areas with a type

**Files:**
- Modify:
  - `SA/SharedLocationService.cs`: a new optional last constructor parameter, `AreaTypeService? areaTypes = null`, after `closeLinks`.
    - Tree `:78-83`: `AreaTypeId = x.AreaTypeId`.
    - Create `:104-157`: a typed branch.
    - A new `SetTypeAsync`.
  - `MOD/SharedLocationModels.cs`: `SharedLocationModel.AreaTypeId` and `SharedLocationCreateModel.AreaTypeId` (both `int?`).
  - `CTL/AreaTypesController.cs`: the action `[HttpPut("shared-locations/{id:int}/type")] SetLocationType(int id, [FromBody] SharedLocationTypeModel? model, [FromServices] SharedLocationService shared)` through `RunRefusalsAsResultAsync`.
- Test: `INT/ControlSets/SharedLocationTypeTests.cs` (derives `AreaTypesTestBase`); the `PartSixAreaTypesAdminTests` route list gains this action (it is a new file of this release).

**Interfaces:**
- Consumes: Task 3's `AreaTypeService.RequireChoosableAsync`, `DefaultsAsync` and `DescribeSkipped`, `SkippedDefault`, `SharedLocationTypeModel` and `AreaTypeErrors`; 6a's `AvailableModules`, `AllowedModules`, `WriteAsync`, `LiveModulesAsync`, `SharedAreaStore.FindSiblingAsync` and `AddModulesAsync`.
- Produces:
  - `SharedLocationService.SetTypeAsync(int id, SharedLocationTypeModel model, CancellationToken ct = default) : Task<OperationResult>`
  - A typed `CreateAsync` answers `OperationDataResult<int>(true, DescribeSkipped(skipped), id)`, so `Message` is `""` when nothing was skipped. An untyped create answers exactly as in 6a.
  - The JSON node gains `areaTypeId`. The create body gains the optional `areaTypeId`.

The rules (spec §2):
- **Without `areaTypeId`, nothing changes.** `SharedLocationServiceTests` and Task 0's `AreasEditorWithoutTypes` recording stay green unedited.
- **`areaTypeId` set but `areaTypes` null** (not registered): it answers `NotFound(AreaTypeErrors.NotFound)`.
- **Create from a type** happens inside 6a's `WriteAsync`:
  1. The type comes from `RequireChoosableAsync`. The area's kind is the type's kind, and the request's `kind` is ignored *(my call)*.
  2. The requested modules are `model.Modules ?? DefaultsAsync(type)`. The kept modules are those in `AllowedModules(available, parentModules, [])`. Each one left out becomes a `SkippedDefault`: `NotOnProperty` when it is not in `available`, else `NotOnParent`. This applies to an explicit list too: with a type, a module that is not allowed is skipped and named, not refused *(my call)*.
  3. When nothing is kept, the modules are 6a's default: the parent's live modules ∩ available, or `[Compliance]` at the top. Every skip is still named (Review Focus 2).
  4. **Same name** (`FindSiblingAsync`, 6 spec Decided 10):
     - A sibling with no type and the same kind gets the type and the missing rows, and its id comes back.
     - A sibling with the same type gets the missing rows. If nothing changed, it answers `NameTaken`.
     - A sibling with another type, or of another kind, answers `ComplianceLocationErrors.NameTaken` ("Der findes allerede et sted med det navn her").
  5. Otherwise a new area is made, with `Kind = type.Kind` and `AreaTypeId = type.Id`.
- **`SetTypeAsync`** happens inside `WriteAsync`. The area comes from `LiveAreaAsync`, so the root and unknown ids answer `LocationNotFound`.
  - `null` clears `AreaTypeId` and keeps the kind.
  - The same type as now is a success that changes nothing, even when that type is closed.
  - Otherwise it uses `RequireChoosableAsync`. When `type.Kind != area.Kind` and the area has a live `Compliance` row, it answers `BadRequest(AreaTypeErrors.KindLockedByCompliance)`. Otherwise `AreaTypeId` and `Kind` are set and saved with `area.Update(db)`, which writes the version row.
  - Module rows, name, parent and QR code are never touched (spec Non-goals).
  - *(My call, settling spec §2:* its first bullet says "a type of another kind is refused" and its third says "setting a type can change the kind … refused while the area is used in Compliance". This plan follows the third, which is the builder-check ruling. So a type of another kind is refused exactly while Compliance uses the area.*)*

- [ ] **Step 1: Write the failing tests**

```csharp
// INT SharedLocationTypeTests (module on)
Tree_CarriesAreaTypeId_NullForUntyped
CreateFromType_TakesKindAndDefaults_MessageEmpty            // Room request + Stable type "Farestald" [Compliance, TailBite] on a Halebid property → Stable, both rows, QR assigned, Message ""
CreateFromType_HalebidNotOnProperty_NamedInAnswer           // Message == "AreaTypeDefaultNotOnProperty(Halebid)" via the stub; rows [Compliance]
CreateFromType_ParentLacksTailBite_NamedNotOnParent
CreateFromType_AllDefaultsSkipped_FallsBackAndNamesThem     // Review Focus 2
CreateFromType_ExplicitModules_FilteredAndNamed
CreateFromType_SameName_Cases(untyped same kind → linked, gets type | same type missing row → linked | same type nothing new → NameTaken | other type → NameTaken | other kind → NameTaken)
CreateFromType_ClosedType_AreaTypeClosed ; CreateFromType_DeletedType_AreaTypeNotFound
Create_WithoutType_AsIn6a                                    // same rows and result as SharedLocationServiceTests.Create_DefaultModules_FromParent_TopIsCompliance
SetType_SameKind_SetsTypeAndVersionRow ; SetType_Null_ClearsKeepsKind
SetType_OtherKind_NotInCompliance_ChangesKind                // a Halebid-only stable takes a Rum type
SetType_OtherKind_UsedInCompliance_KindLockedByCompliance    // and nothing is written
SetType_ClosedType_Refused_SameClosedTypeAgain_NoOp          // Review Focus 5
SetType_OnHalebidArea_TailBiteTreeAndQrUnchanged             // TailBiteSetupService tree JSON and QrCode before == after; Review Focus 4
SetType_Root_LocationNotFound                                // Review Focus 4
SetType_ModulesNameParentUntouched
TypeRenameOrDefaultsChange_LeavesAreasUntouched              // spec anti-goal: rows of PropertyLocations/Modules before == after an UpdateAsync of the type
Routes_ThroughControllers                                    // POST locations with {parentId, kind, name, areaTypeId}; PUT shared-locations/{id}/type
```

- [ ] **Step 2: Build.** Expected: it fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Verify** as in Task 3. `SharedLocationServiceTests`, `PartSixBaselineAdminTests`, `SharedLocationRegistrationTests` and Task 0's recordings stay green and unedited.
- [ ] **Step 5: Commit** `feat: an area can have a type, and Områder creates areas from a type`.

### Task 5: Angular: the tree component, the type column and picker, the suggestion

**Files:**
- Create:
  - `CM/models/compliance-area-types.models.ts`
  - `CM/services/compliance-area-types.service.ts` and its spec
  - `CM/components/locations-tree/locations-tree.component.{ts,html}`
  - `CM/components/locations-tree/area-name-suggestion.ts` and `area-name-suggestion.spec.ts`
  - `CM/components/locations-tree/locations-tree.types.spec.ts`
- Modify:
  - `CM/models/compliance-locations.models.ts`: `PropertyLocationModel.areaTypeId?: number | null`, and `PropertyLocationCreateModel` gains optional `areaTypeId?: number` and `modules?: LocationModule[]`.
  - `CM/components/locations-dialog/locations-dialog.component.{ts,html}`: everything inside `mat-dialog-content` moves into the tree component.
  - The i18n files.
- Not edited in this task: `locations-dialog.component.spec.ts`, `locations-dialog.used-in.spec.ts` and `planning-page.component.spec.ts` (Task 6 moves the two dialog specs and edits the planning-page spec).

**Interfaces:**
- Consumes: Task 3's and Task 4's routes and JSON.
- Produces:
  - Models:
    - `AreaTypeModel {id: number; name: string; kind: PropertyLocationKind; color: string | null; sortOrder: number; modules: LocationModule[]; closedAt: string | null; propertyCount: number}`
    - `AreaTypeCreateModel {name; kind; color: string | null; modules: LocationModule[]}` and `AreaTypeUpdateModel {name; color: string | null; modules: LocationModule[]; sortOrder: number}`
    - `AREA_TYPE_PALETTE: readonly string[]`, the eight colours of Task 3.
    - `AREA_TYPE_DEFAULT_MODULES: Readonly<Record<PropertyLocationKind, LocationModule[]>>` = Stable `[Compliance, TailBite]`, Room and Outdoor `[Compliance]`.
  - `@Injectable() ComplianceAreaTypesService`. It is deliberately not `providedIn: 'root'`; the page provides it (Task 6). Its methods:
    - `list(): Observable<OperationDataResult<AreaTypeModel[]>>`
    - `create(model): Observable<OperationDataResult<number>>`
    - `update(id, model)`, `close(id)`, `reopen(id)` and `delete(id): Observable<OperationResult>`
    - `setLocationType(locationId: number, areaTypeId: number | null): Observable<OperationResult>`: `PUT ${COMPLIANCE_API_ROOT}/shared-locations/${locationId}/type` with `{areaTypeId}`.
  - `suggestAreaName(type: {id: number; name: string}, tree: PropertyLocationModel[], parentId: number | null): string`. It returns `type.name` when no area in the tree has `areaTypeId === type.id` and no sibling under `parentId` has the same name. Otherwise it returns `` `${type.name} ${n}` `` with the lowest n ≥ 2 that is free among those siblings. A sibling named exactly `type.name` counts as number 1. Names are compared trimmed and case-insensitively, as `SharedAreaStore.SameName` does. *(Spec §2, with the "name itself taken by an untyped sibling" case settled as numbering, my call.)*
  - `ComplianceLocationsTreeComponent` (selector `app-compliance-locations-tree`):
    - Inputs and outputs: `@Input({required: true}) propertyId: number`, which reloads on change, and `@Output() changed = new EventEmitter<void>()`, emitted where the dialog set `changed = true`.
    - It holds every field and method the dialog had (rows, "Bruges i", add, rename, delete, tanks, errors).
    - `flattenLocations`, `moduleBoxes`, `LOCATION_KIND_LABELS`, `LocationRow` and `ModuleBox` move into it, and the dialog file re-exports them until Task 6 deletes the dialog; Task 6 points every importer at the tree file.
    - **Types are on** exactly when `inject(ComplianceAreaTypesService, {optional: true})` is not null. Then it loads `list()` with the tree.
  - The dialog keeps `LocationsDialogData`, its title `#complianceLocationsTitle`, `#complianceLocationsCloseBtn` and `close()` → `dialogRef.close(this.changed)`. Its content is `<app-compliance-locations-tree [propertyId]="data.propertyId" (changed)="changed = true">`. The inner `div.d-flex.flex-column` stays inside `mat-dialog-content`, and `flex-column` stays off it (the dialog spec checks this at `:158`).
  - With types on, the tree component shows:
    - **A Type column** after the name, `th#complianceLocationTypeHeader` ("Type"). Each row holds `select#complianceLocationType-<id>` with "Uden type" (value `null`), then every live type of the customer grouped by category (`optgroup` labels from `LOCATION_KIND_LABELS`). The area's own closed type is listed too, as "<navn> (afsluttet)", and is selected.
      - When the area has `Compliance` in its modules, types of another kind are `disabled`.
      - A change calls `setLocationType`, then reloads; one request runs at a time. A refusal shows the server's message in `#complianceLocationsError` and puts the old value back.
    - **In the add form**, before the kind select: `select#complianceLocationNewType`, offering "Uden type" plus the live open types.
      - Choosing a type sets `newKind` to its kind and disables `#complianceLocationKind`. It sets `newName` to `suggestAreaName(...)`, but only when the name is empty or still equals the previous suggestion.
      - It shows `input#complianceLocationNewModule-<module>` boxes for the type's defaults, pre-ticked.
      - Submit sends `{parentId, kind, name, areaTypeId}`. It adds `modules` only when the boxes differ from the defaults.
      - A non-empty `message` in a successful typed answer shows in `div.alert#complianceLocationsNote`.
    - With types off (as hosted by the dialog in Task 5, and by the moved parity specs after Task 6), the create body is exactly `{parentId, kind, name}`, with no `areaTypeId` or `modules` keys, and no type column or select is rendered.
- Copy *(my call)*:

  | Key | da |
  |---|---|
  | `'Compliance module: No type'` | "Uden type" |
  | `'Compliance module: {{name}} (closed)'` | "{{name}} (afsluttet)" |
  | `'Compliance module: Default modules'` | "Standard for nye" |

  Reuse `Type`. Use the same keys in enUS ("No type", "{{name}} (closed)", "Default for new"), deDE and ukUA.

- [ ] **Step 1: Write the failing tests**

```ts
// compliance-area-types.service.spec.ts
it('list GETs compliance-module/area-types')
it('create POSTs the body to compliance-module/area-types')
it('update PUTs compliance-module/area-types/7')
it('close and reopen PUT compliance-module/area-types/7/close and /reopen')
it('delete DELETEs compliance-module/area-types/7')
it('setLocationType PUTs {areaTypeId: 7} and {areaTypeId: null} to compliance-module/shared-locations/5/type')
// area-name-suggestion.spec.ts
it('suggests "Farestald" when the property has no area of the type')
it('suggests "Farestald 2" with "Farestald" and "Farestald 3" among the siblings')          // spec Tests
it('suggests "Farestald 2" when an area of the type exists elsewhere on the property')
it('counts "farestald 2 " as taken')
it('numbers when an untyped sibling already holds the bare name')
// locations-tree.types.spec.ts (TestBed provides ComplianceAreaTypesService as a mock)
it('shows a Type column with the type name and "Uden type"')
it('setting a type calls setLocationType(1, 7) and reloads')
it('disables types of another kind on an area used in Compliance')
it('shows "Typen kan ikke ændres, fordi området bruges i Compliance …" and restores the select on a refusal')
it('shows a closed type as "Farestald (afsluttet)" on its area and offers it nowhere else')   // Review Focus 5
it('choosing a type in the add form sets the kind, disables the kind select and suggests the name')
it('keeps a name the admin typed when a type is chosen')
it('pre-ticks the type\'s default modules and sends no modules when they are unchanged')
it('sends the changed modules when a default is unticked')
it('posts {parentId, kind, name, areaTypeId} and shows the answer\'s note "Halebid er ikke slået til på ejendommen og blev ikke valgt"')
it('renders no type column or type select without the types service')
```

- [ ] **Step 2: Run** `npx ng test --watch=false --include='**/compliance-module/**/*.spec.ts'` in the scratch host. Expected: the new specs fail. The dialog, used-in and planning-page specs pass.
- [ ] **Step 3: Implement.** Move the dialog's body into the tree component first, and run the dialog's two specs unedited before adding types.
- [ ] **Step 4: Run** the same command. Expected: every spec passes. Then push; CI `test-angular-client` is green.
- [ ] **Step 5: Commit** `feat: the Områder tree shows and sets area types, and suggests names from a type`.

### Task 6: Angular: the "Områder" page, the "Typer" panel, the route and the entry

**Files:**
- Create:
  - `CM/components/areas-page/areas-page.component.{ts,html}` and `areas-page.component.spec.ts`
  - `CM/components/area-types-panel/area-types-panel.component.{ts,html}` and `area-types-panel.component.spec.ts`
- Modify:
  - `CM/compliance-module.routing.ts`: a child `{path: 'areas', component: ComplianceAreasPageComponent}` after `planning`.
  - `CM/components/module-tabs/module-tabs.component.ts`: a sixth tab `{tab: 'areas', label: 'Compliance module: Areas'}` between Planlægning and Kalender; `ComplianceModuleTab` gains `'areas'`.
  - `CM/components/planning-page/planning-page.component.{ts,html}`: inject `Router`; the existing "Områder" button `#compliancePlanningLocationsBtn` navigates to the page instead of opening the dialog.
  - `CM/components/planning-page/planning-page.component.ts` drops `MatDialog` and the dialog import.
  - `PW/zn/compliance-sets.spec.ts` (`:668-687`) and `PW/zn/compliance-shared-areas.spec.ts` (`openLocationsDialog`, ~`:116-122`): rewritten as in N3, in the same commit as the button change.
- Delete: `CM/components/locations-dialog/locations-dialog.component.{ts,html}`, `locations-dialog.component.spec.ts` and `locations-dialog.used-in.spec.ts`.
- Create (moved from the dialog specs, N3): `CM/components/locations-tree/locations-tree.dialog-parity.spec.ts` and `locations-tree.used-in.spec.ts`.
  - René approved (21 December, N1) editing these three existing Angular spec files to match: `compliance-module.routing.spec.ts` (the new child), `module-tabs.component.spec.ts` (six tabs), and in `planning-page.component.spec.ts` the "Områder" test at `:329-349` (it navigates; the dialog-close reload assertions at `:345-349` go) and the module-tabs test at `:358-364` (six tabs).
  - The i18n files.

**Interfaces:**
- Consumes: Task 5's service, models and tree component; `BackendConfigurationPnPropertiesService` (as the planning page uses it); `ComplianceModuleTabsComponent`; `COMPLIANCE_MODULE_URL`.
- Produces:
  - The route `compliance-module/areas`, a child of the module's routes, so it inherits AuthGuard, IsAdminGuard and complianceModuleGuard.
  - `ComplianceAreasPageComponent`:
    - It reads the query parameters `propertyId` and `tab` (`'types' | 'places'`, default `'types'`), and writes them back with `router.navigate([], {queryParams, replaceUrl: true})`.
    - It renders:
      - `<app-compliance-module-tabs active="areas">`; the component sets `providers: [ComplianceAreaTypesService]`, so types are on only on this page
      - the title `#complianceAreasTitle` ("Områder")
      - `select#complianceAreasProperty`, which defaults to the first property when none is given
      - the tabs `#complianceAreasTabTypes` ("Typer (hele kunden)") and `#complianceAreasTabPlaces` ("Steder på ejendommen")
      - and, under `@if`, either `<app-compliance-area-types-panel>` or `<app-compliance-locations-tree [propertyId]>`. Switching tabs re-creates the tab, so the tree reads the types again.
  - `ComplianceAreaTypesPanelComponent`:
    - One section `#complianceAreaTypes-<kind>` per category (Stald, Rum, Udendørs), each with the header "Standard for nye" over its module columns. The columns are `AREA_TYPE_DEFAULT_MODULES[kind]`, named through `LOCATION_MODULE_NAME_KEYS`.
    - Each live type is a row `[data-area-type-id]` holding:
      - an inline name `input#complianceAreaTypeName-<id>`, saved on Enter or blur when changed
      - boxes `#complianceAreaTypeModule-<id>-<module>`
      - for Stald only, colour chips `#complianceAreaTypeColor-<id>-<0..7>` plus `#complianceAreaTypeColor-<id>-none`. They use `.chip`/`.chip-selected` and an inline background.
      - the count `.area-type-count`
      - `#complianceAreaTypeClose-<id>` ("Afslut")
      - `#complianceAreaTypeDelete-<id>` ("Slet"), only when `propertyCount === 0`
    - Each section has an add row: `input#complianceAreaTypeNewName-<kind>` with the placeholder "Nyt navn, fx Kalvehytte", and `#complianceAreaTypeAdd-<kind>` ("Tilføj"). A new type gets `modules: [Compliance]` and no colour *(my call)*.
    - `#complianceAreaTypesClosedToggle` ("Afsluttede (n)") opens the closed types, each with `#complianceAreaTypeReopen-<id>` ("Genåbn") and, when unused, "Slet".
    - Every change calls the service and then `list()`; one request runs at a time. A refusal shows in `div.alert#complianceAreaTypesError`.
    - Sorting is by `sortOrder`, then name. There is no reordering UI in this release; the API keeps `sortOrder` *(my call)*.
  - The planning page: the "Områder" button `#compliancePlanningLocationsBtn`, disabled without a property as today, calls `router.navigate([`${COMPLIANCE_MODULE_URL}/areas`], {queryParams: {propertyId, tab: 'places'}})`. `ComplianceLocationsDialogComponent` is deleted (N3): there is one path to the tree. Its two specs become `locations-tree.dialog-parity.spec.ts` and `locations-tree.used-in.spec.ts` against `ComplianceLocationsTreeComponent` with types off: every assertion about the rows, "Bruges i", add, rename, delete, tanks and errors is kept as it was; only the dialog-shell assertions (title, close button, `dialogRef.close`, the `mat-dialog-content` layout at `:158`) go, because the shell no longer exists.
- Copy *(my call)*:

  | Key | da | en |
  |---|---|---|
  | `'Compliance module: Types (whole customer)'` | "Typer (hele kunden)" | "Types (whole customer)" |
  | `'Compliance module: Places on the property'` | "Steder på ejendommen" | "Places on the property" |
  | `'Compliance module: Colour'` | "Farve" | "Colour" |
  | `'Compliance module: Close type'` | "Afslut" | "Close" |
  | `'Compliance module: Reopen'` | "Genåbn" | "Reopen" |
  | `'Compliance module: Closed types ({{count}})'` | "Afsluttede ({{count}})" | "Closed ({{count}})" |
  | `'Compliance module: New name, e.g. Kalvehytte'` | "Nyt navn, fx Kalvehytte" | "New name, e.g. Kalvehytte" |

  Reuse `Add`, `Delete`, `Property`, `'Compliance module: Areas'` and `'Compliance module: Properties'`.

- [ ] **Step 1: Write the failing tests**

```ts
// compliance-module.routing.spec.ts (edited, N1): the children now include 'areas' after 'planning'
// module-tabs.component.spec.ts (edited, N1): six tabs, "Områder" between "Planlægning" and "Kalender"
// planning-page.component.spec.ts (edited, N1): ':329-349' and ':358-364'
// locations-tree.dialog-parity.spec.ts and locations-tree.used-in.spec.ts (moved, N3): the dialog specs' tree assertions, unchanged, against ComplianceLocationsTreeComponent
it('"Områder" opens compliance-module/areas for the chosen property on the Steder tab')
it('renders the module tabs with Planlægning active (six tabs)')
// areas-page.component.spec.ts
it('shows "Typer (hele kunden)" and "Steder på ejendommen", with Typer first and active by default')
it('opens the tab and property from the query parameters and writes a change back')
it('shows the tree for the chosen property with the Type column on the Steder tab')
it('marks Områder active in the module tabs')
// area-types-panel.component.spec.ts
it('lists the types in sections Stald, Rum and Udendørs, with "Standard for nye" over Compliance and Halebid for Stald, Compliance only for the others')
it('shows the colour chips only for Stald and saves a chip as {color: "#d04d4d"}')
it('adds "Kalvehytte" under Stald as {name, kind: Stable, color: null, modules: [Compliance]}')
it('ticks Halebid as a default and sends the whole module list')
it('renames on Enter and does not send an unchanged name')
it('shows the property count, and "Slet" only when it is 0')
it('closes with "Afslut", and lists the type under "Afsluttede (1)" with "Genåbn"')
it('shows the server\'s refusal "Der findes allerede en type med det navn."')
it('sends one request while busy')
```

- [ ] **Step 2: Run** `npx ng test --watch=false --include='**/backend-configuration-pn/**/*.spec.ts'` in the scratch host. Expected: the new specs and the three edited N1 specs fail; the moved specs pass already (the tree exists since Task 5); every other existing spec passes.
- [ ] **Step 3: Implement**, then delete the dialog and its two specs.
- [ ] **Step 3b: Rewrite the two Playwright specs** (N3): click `#compliancePlanningLocationsBtn`, wait for `#complianceAreasTitle` and the Steder tab, and drive the same tree there; every tree assertion stays, the dialog-close reload wait goes.
- [ ] **Step 4: Run** the same command and push. Expected: all specs pass, and `test-angular-client` is green.
- [ ] **Step 5: Commit** `feat: the Områder page with the customer's area types and the property's places`.

### Task 7: Playwright, the whole check and the release

**Files:**
- Create:
  - `PW/zn/compliance-area-types.spec.ts` and `PW/zn/compliance-area-types-off.spec.ts`. They reuse `compliance-control-sets.helpers.ts` (`propertyLocationsApi`, `isApi`) and the setup and teardown of `compliance-shared-areas.spec.ts`. The `zn` shard exists, so there is no workflow change.

- [ ] **Step 1: Write the specs** (rules as in Global Constraints):

```ts
// compliance-area-types-off.spec.ts (never sets the module switch)
test('with the module off, GET area-types and PUT shared-locations/<id>/type answer 404 and Planlægning is not reachable')
// compliance-area-types.spec.ts (setup: PUT status true as the first user; teardown: PUT false)
test('"Typer": adding "Farestald" under Stald with Halebid ticked lists it with 0 Ejendomme')
test('"Steder": choosing Farestald suggests "Farestald", then "Farestald 2", and the rows show the type')
test('closing Farestald shows "Farestald (afsluttet)" on its areas and removes it from the add form')
test('a non-admin cannot reach the area-types route')
```

- [ ] **Step 2: Push and let CI run.** Shard `zn` and every other shard must be green.
- [ ] **Step 3: Whole check in CI:** the base tests, `UNIT`, `INT` (the guard run plus the baseline run), `test-angular-client` and the service CI. Compare the test counts with stable: nothing is removed except the dialog-shell assertions, and no other existing test or recording is edited (`git diff --stat origin/stable -- '*spec.ts' '*Tests.cs' 'eFormAPI/**/TestData/**'` lists new files; the three N1 spec files; the two dialog specs as deleted; the two moved tree specs; `zn/compliance-sets.spec.ts` and `zn/compliance-shared-areas.spec.ts`; in the base, only the `NewPlace` helper).
- [ ] **Step 4: Release.** Release base 11.0.18 (Task 1), then the Task 2 service, then the plugin. Report the pull requests and the counts per step to the maintainer.

---

## Needs René

**N1 — decided by René on 21 December: the "Områder" page replaces the dialog.** The three existing specs that pinned the dialog, the module's routes and the five tabs (`planning-page.component.spec.ts:342`, `compliance-module.routing.spec.ts`, `module-tabs.component.spec.ts`) are edited to match; N3 adds the moved dialog specs and the two Playwright specs. The page is a child route `compliance-module/areas` with its own "Områder" tab, and the Planlægning "Områder" button opens it on "Steder på ejendommen".

**N2 — Deviation: `PUT shared-locations/{id}/type` lives in `AreaTypesController`** (see "Routes").

**N3 — decided by René on 21 December ("fix them all and make it right, so it does not contradict each other/follow different paths").** The dialog is deleted in Task 6 and the page is the only way to the tree. Task 6 (in the same commit as the button change) rewrites `zn/compliance-sets.spec.ts:668-687` and `zn/compliance-shared-areas.spec.ts` (`openLocationsDialog`, ~116-122) to click `#compliancePlanningLocationsBtn`, wait for `#complianceAreasTitle` and the Steder tab, and drive the same tree there; the dialog-close reload wait goes, and every assertion on the tree stays. Task 1 changes only the `NewPlace` helper of the base `SharedAreasHalebidMigrationUTest` to insert with raw SQL at the 6a schema, because saving through the current model fails once `AreaTypeId` exists.

## Self-review notes

- **Spec coverage:**

  | Spec part | Tasks |
  |---|---|
  | Goal 1, §1 `AreaTypes`/`AreaTypeModules` | 1, 3 |
  | Goal 2, §1 `PropertyLocations.AreaTypeId` | 1, 4 |
  | Goal 3, §3 the page with two tabs | 6 |
  | Goal 4, the suggestion and pre-ticked defaults | 5 (suggestion, add form), 4 (server defaults) |
  | §2 kind follows the type, the Compliance lock | 4 |
  | §2 allowed modules per kind (types only; areas keep 6a's rules) | 3 (`AllowedDefaults`), 4 (`AllowedModules` unchanged) |
  | §2 defaults filtered on create and named | 4 |
  | §2 same name on create | 4 |
  | §2 fixed kind, close/reopen/delete, rename changes no area, count, colour | 3, 6 |
  | §2 areas created elsewhere get no type | 0 (recordings), 3 (`NoTenantPath_NamesAreaTypeTables`) |
  | §4 API table | 3, 4 (paths per "Routes") |
  | §5 / Release: no app or service code; base → service → plugin | 1, 2, 7 |
  | Tests: the baseline | 0, 3 (`PartSixAreaTypesAdminTests`, statements), 7 |
  | Tests: the name keys, the kind change, the named defaults, the suggestion, the kind rules, create from a type, closing, the counts | 3, 4, 5 |

- **Type consistency:**
  - `AreaTypeService.RequireChoosableAsync`, `DefaultsAsync` and `DescribeSkipped` are defined in Task 3 and used in Task 4.
  - `SharedLocationTypeModel` is defined in Task 3 and used by Task 4's action and by `setLocationType` in Task 5.
  - `AREA_TYPE_DEFAULT_MODULES` mirrors `AreaTypeRules.AllowedDefaults`.
  - `ComplianceAreaTypesService` is provided only by `ComplianceAreasPageComponent`, and that is what turns types on in the tree.
- **Rulings** (my call, beyond the spec):
  - The type's kind reuses `PropertyLocationKind`.
  - Name uniqueness uses a computed `LiveNameKey`, so a deleted type frees its name.
  - With a type, every module left out is skipped and named, never refused, and an empty result falls back to 6a's default.
  - With a type, the request's kind is ignored.
  - §2's two kind bullets are read as "refused only while Compliance uses the area".
  - A new type starts with `[Compliance]`. There is no reordering UI.
  - The type select in the row saves on change.
  - "Uden type" is shown for every untyped row (the mock-up's "—" is not used).
  - `AreaTypeService` is registered outside `SharedAreasRegistrations`.
  - The service may be released before the plugin, because the migration is additive.
