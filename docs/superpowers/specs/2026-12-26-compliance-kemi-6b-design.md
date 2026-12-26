# Kemi on the shared areas (6b): design (roadmap step R15)

Date: 2026-12-26
Status: written for René. One question needs his answer before building (Q1 under "Questions for René"). Rulings
marked *(my call)* are mine and count as approved unless he objects.

"Today" claims were checked against this repository on `stable` at `873ce5dbd` (R2, R3 #1667, R3b #1668 and F2 #1666
merged), eform-backendconfiguration-base `origin/master` `e662da2` (N2 and N4, released as 11.0.20),
eform-service-backendconfiguration-plugin `origin/stable` and flutter-chemistry `origin/main` `e505e4a`.

Paths without a repository name are under `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`.
Angular paths start at `eform-client/src/app/plugins/modules/backend-configuration-pn/`. Base paths start at
`Microting.EformBackendConfigurationBase/Infrastructure/`. Service paths start at `ServiceBackendConfigurationPlugin/`.
Integration test paths start at `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test/`.

Earlier specs this builds on:

- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-r15/docs/superpowers/specs/2026-12-20-compliance-shared-areas-all-modules-design.md`
  (the part 6 spec, "the P6 spec" below). Its section 5 and the 6b row of its release table are what R15 builds.
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-r15/docs/superpowers/specs/2026-12-21-compliance-area-types-design.md`
  (areas made by Kemi get no type; "Kemi joins in 6b").
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-r15/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`
  (X1: phase 7 starts after R15, R4 and R14; close is refused on live Kemi placements with `LiveChemicals`).

## Intent

One stable is one stable. Part 6 makes the property's shared areas (`PropertyLocations`) the one list of places
for every module. Halebid moved onto it in 6a. R3 then gave every area reader one query,
`SharedAreaStore.LiveAndOpen(db, propertyId?, module?)`, and added "Afslut" and "Genåbn". R3's PR noted that Kemi has
no `PropertyLocations` reader yet and that the Kemi refusal on close comes when Kemi joins.

R15 makes Kemi's places shared areas. Then:

- a Kemi place ("Kemirum") is an area in "Compliance (ny)" › "Områder", with "Kemi" in its "Bruges i";
- an area that Compliance or Halebid already uses can also hold chemicals;
- "Afslut" and delete of an area are refused while chemicals are still placed there;
- Kemi pickers offer only areas that `LiveAndOpen` returns.

It must not change anything for an existing tenant. The roadmap's own standing rule, and the brief for this step,
say that the existing chemicals code (chemicals-base and the Kemi parts of this plugin) keeps working exactly as
today, and that no existing test is edited. The P6 spec's 6b plan empties the Kemi tables, drops
`ChemicalLocations`, re-keys the placements and the app, and so rewrites the existing Kemi tests (as 6a did for
Halebid). This design gets the same result (Kemi places are shared areas) without any of that. Q1 asks René to
confirm this change to his Decided 5 and 6.

## Goals

1. **Linked places.** A linked Kemi place points at exactly one shared area, and an area has at most one Kemi
   place. That area has a live `Chemicals` module row. One stable can be a Compliance area, a Halebid area and a Kemi
   place at once.
2. **Kemi keeps its ids and its contract.** `ChemicalLocation.Id`, every REST route, every gRPC message and the sync
   cursor stay as they are. The only addition to the contract is one optional proto field (`path`).
3. **The "Områder" rules cover Kemi.** "Afslut", delete and unticking Kemi are refused while a placement is open.
   A rename or move in "Områder" reaches Kemi's lists and the app. "Genåbn" brings the Kemi place back.
4. **Kemi picks through `LiveAndOpen`.** Placement create and move accept a linked place only while its area is in
   `LiveAndOpen(db, LocationModule.Chemicals)`.
5. **Module-off tenants see nothing new.** With `ComplianceModuleEnabled` off, every Kemi request returns the same
   results and writes the same rows as today. The SQL differs only in the one added column. The only new
   statements are one setting read where a write path asks for it.

## Non-goals

- Dropping `ChemicalLocations`, emptying any Kemi table, or re-keying placements. (This is the alternative in Q1.)
- Any change to chemicals-base (the product register, `ChemicalsDbContext`, database `chemical-base-plugin`), to
  `ChemicalRegisterReader`, or to `ChemicalBaseClient`.
- Any change to the old eForm chemical flow or its one-off cleanup
  (`Services/LegacyChemicalCleanupService/LegacyChemicalCleanupService.cs`, marker
  `BackendConfigurationBaseSettings:LegacyChemicalFlowRemoved`).
- Any change to the old Halebid path ("05. Halebid", `AreaRule.TailBite`).
- Adhoc, tank tasks, the 6c shared-areas switch (R4, R14), the Ejendomme matrix and card (phase 7), Medarbejdere
  "Kemi" ticks (R12, phase 8), SOP, logbooks and eBoard.
- Roles. Shared-area writes stay admin only (P6 Decided 2). Kemi's own worker permissions (`ManageLocations` and
  the rest) stay as they are.
- An "un-archive" in Kemi. Kemi has none today. Only "Genåbn" in "Områder" can bring a place back (section 4).
- Kemi as a module column on the "Typer" tab or in an area type's default modules *(my call)*. The M6 screens show
  no Kemi column there. Types stay Compliance and Halebid until 6c.

## Today

### The Kemi place and its readers

| What | Where |
|---|---|
| Entity | `ChemicalLocation` (base `Data/Entities/ChemicalLocation.cs`): `PropertyId` (FK), `Name` (250, required), `Description`, `PhotoFileName` (255), `SortOrder`. Flat. Archived = `WorkflowState` removed. Index (`PropertyId`, `WorkflowState`) (base `Data/BackendConfigurationPnDbContext.cs:436-437`) |
| Pointer | `ChemicalPlacement.LocationId`, a real FK to `ChemicalLocation` (base `ChemicalPlacement.cs`); index (`LocationId`, `RemovedAt`) (`DbContext:439-440`). Stock entries and alert logs hang off placements |
| Writes | `Services/ChemicalInventoryService/ChemicalInventoryService.Locations.cs`: create `:35-57` (name check `EnsureLocationNameFreeAsync` `:192-203`, `ChemicalConflictException`), update `:59-75`, archive `:77-92` (refused with `ChemicalPreconditionException` while a placement is open), reorder `:94-136` (one transaction, the list must name every active location once), photo `:141-158` |
| Pickers | `LoadActiveLocationAsync` (`ChemicalInventoryService.cs:149-152`), used by register (`.Placements.cs:47`) and move (`.Placements.cs:93`) |
| Lists and sync | `.Sync.cs:73` (all properties' locations), `:97` (inventory, full or delta by `UpdatedAt`; archived rows are sent with `Archived = true`), `:107` (placements joined to locations); `MapLocation` (`ChemicalInventoryService.cs:165-168`) |
| Reports | `.Placements.cs:289`, `:442`; `ChemicalReporting/ChemicalDigestPreviewBuilder.cs:83`; `ChemicalReporting/ChemicalHistoryService.cs:133`; `ChemicalReporting/ChemicalInventoryLookup.cs` (used by `ChemicalAuthorityListBuilder.cs:79-82` and `ChemicalExportService.cs:110-158`) |
| Service | `Scheduler/Jobs/ChemicalAlertJob.cs:153` and `Scheduler/Jobs/ChemicalDigestJob.cs:135` join `ChemicalLocations` and use `Name` |
| Permissions | `ChemicalPermissionService.cs`: web admins pass every check; a worker needs a `ChemicalWorkerPermission` flag on a property they are assigned to |
| REST, gRPC | `Controllers/ChemicalsController.cs:139-175` (locations), `Protos/chemicals.proto:61-72` and `ChemicalLocationItem` (`:161-171`), `Services/GrpcServices/ChemicalsGrpcService.cs`, `ChemicalsProtoMapper.cs` |
| Web | `modules/chemicals/components/chemical-locations-page/`, `chemical-location-dialog/` (the Kemi menu group is visible to every plugin user, `EformBackendConfigurationPlugin.cs:2498-2523`) |
| App | flutter-chemistry keys its local store by `location_id` and syncs since a cursor |

### The shared areas after R3

| What | Where |
|---|---|
| Reader | `Services/SharedAreas/SharedAreaStore.cs`: `LiveAndOpen(db, module?)` and `LiveAndOpen(db, propertyId, module?)` (live, not closed, on a live property; with a module, only areas that module uses); `FindSiblingAsync`, `AddModuleAsync`, `SoftDeleteAsync(subtree, module?)`, `SameName` |
| Editor | `Services/SharedAreas/SharedLocationService.cs`: `AvailableModules` (`:49-63`, "Kemi waits for 6b"), `GetTreeAsync`, `CreateAsync`, `UpdateAsync` (rename and move, `:280`), `SetModulesAsync` and `SetModuleOnManyAsync` (`:325`, `:352`), `DeleteAsync` (`:474`), `CloseAsync` (`:531`), `ReopenAsync` (`:595`), `RequireUntickableAsync` (`:667-684`) |
| Guard pattern | `ITailBiteAreaGuard` (`Services/TailBite/TailBiteAreaGuard.cs`): `InUseAsync`, `RequireMovableAsync`, `PrepareDeleteAsync`, plus `RequireNoOpenOutbreakAsync` |
| Errors | `Services/SharedAreas/SharedLocationErrors.cs` (`ModuleInUse`, `HasOpenOutbreak`, `AreaClosed`, `ParentClosed`, `NameTakenByClosed`, …) |
| Enum | `LocationModule.Chemicals = 3` already exists (base `Const`) and is not offered anywhere yet |
| Switch | `Services/ComplianceModule/ComplianceModuleSwitch.cs`: `IsEnabledAsync(db)` reads `BackendConfigurationSettings:ComplianceModuleEnabled` |
| Clean-up | `Services/ComplianceCleanup/ControlCleanupService.cs` (R3b): property delete and the start-up sweep soft-delete a removed property's areas |

### Tests that pin today's Kemi behaviour (none may be edited)

Integration: `ChemicalLocationsTests.cs`, `ChemicalPlacementsTests.cs`, `ChemicalInventorySyncTests.cs`,
`ChemicalHistoryServiceTests.cs`, `ChemicalDigestPreviewBuilderTests.cs`, `ChemicalStockLedgerTests.cs`,
`ChemicalTransactionRetryTests.cs`, `ChemicalsGrpcPermissionTests.cs`, with `ChemicalTestBase.CreateLocationAsync`
(`:141-150`), which inserts a `ChemicalLocation` row directly with no area. Unit:
`BackendConfiguration.Pn.Test/GrpcServices/ChemicalsGrpcServiceMappingTests.cs`,
`ChemicalsProtoContractTests.cs`, `Services/ChemicalAuthorityListTests.cs`, which build `ChemicalLocationModel`
positionally. Playwright: `eform-client/playwright/e2e/plugins/backend-configuration-pn/k/chemicals-locations.spec.ts`,
`h/chemicals-inventory.spec.ts`, `d/chemicals-permissions.spec.ts`, `e/chemicals-settings.spec.ts`. Service:
`ServiceBackendConfigurationPlugin.Integration.Test/Chemicals/Db/ChemicalJobTestBase.cs` and the job tests.

These tests insert and read `ChemicalLocation` rows, and they build the model positionally. That is why the design
keeps the table, the entity and the model's existing parameters.

## Approaches

| Option | What it means | Verdict |
|---|---|---|
| **A. The P6 spec's 6b** (Decided 5, 6) | Empty the Kemi tables, drop `ChemicalLocations`, `ChemicalPlacement.PropertyLocationId`, new `ChemicalPlaceDetails`, re-keyed app with a wiped store, both Kemi jobs changed | Not chosen. It breaks this step's own rules: the Kemi code does not keep working as today, about 15 existing test files must be rewritten, and the app must ship in lockstep. It also deletes rows, so any Kemi data a tenant has entered since 21 December would be lost |
| **B. Link from Kemi's own row** (chosen, subject to Q1) | `ChemicalLocation` becomes Kemi's details row for an area. It gains a nullable, unique `PropertyLocationId`. Placements keep `LocationId`. The area holds the place's name and position in the tree. `ChemicalLocation.Name` is kept as a copy, written with every rename | Chosen. Ids, contract, jobs, existing tests and old app builds all stay. No row is deleted. It is the same idea as 6c's link tables for Adhoc and tanks, but Kemi needs no extra table: `ChemicalLocation` already holds what the P6 spec's `ChemicalPlaceDetails` was going to hold (description, photo, Kemi's own order) |
| C. A link table `ChemicalLocationPlaces` | As B, with the link in a separate table | Not chosen *(my call)*: one more table and join for nothing. `ChemicalLocations` is not a production table, so a nullable column there is fine |

## Design

### 1. Data (base migration, eform-backendconfiguration-base)

Migration `ChemicalLocationArea`. It adds a column and an index and deletes nothing:

- `ChemicalLocations.PropertyLocationId int NULL` and the same column on `ChemicalLocationVersions`.
- A unique index on `ChemicalLocations.PropertyLocationId`, unfiltered. MySQL allows many NULLs. A removed row
  keeps its key, so a caller revives it and does not create a second one (the N4 pattern).
- An FK from `ChemicalLocations.PropertyLocationId` to `PropertyLocations` with restrict (areas are soft-deleted),
  as 6a's Halebid FKs (`DbContext:744-747`).

The scaffold is made with `dotnet ef migrations add` and then reviewed. The datetime → datetime(6) `AlterColumn`
noise on existing tables is removed. The master snapshot is restored and only the new blocks are added. The class
is renamed to `ChemicalLocationArea`. Release: tag `v11.0.21` on the merge commit, then the cascade (service
plugin, host and this plugin bump the base). The SDK, BasePn and chemicals-base are unchanged. The service changes
only its version.

### 2. The rule: what a Kemi place is

- A **Kemi place** is a live `ChemicalLocation`, exactly as today.
- A **linked** place has `PropertyLocationId` set. Its area has a live `Chemicals` module row. While the place is
  live, its area is live and open on the same property (the invariant). The one exception is a deleted property:
  R3b removes its areas and leaves the Kemi rows as today (section 2's table, last row). Nothing can be read there,
  because the property is no longer visible to Kemi.
- An **unlinked** place (`PropertyLocationId` NULL) behaves exactly as today in every read and write. All rows
  before the release are unlinked, every row on a module-off tenant stays unlinked, and so does every row the
  existing tests insert.
- **The switch gates only new links** *(my call)*. Kemi's create links a new place, and the linker (section 5) links
  old ones, only while `ComplianceModuleEnabled` is on. Every other new branch in this design is chosen by the row:
  `PropertyLocationId != null` takes the linked path, whatever the switch says. A module-off tenant has no linked
  rows, so it always takes today's path (section 8). If the module is turned off later, the links stay and the
  linked rules still apply. That keeps the area name and the Kemi row in step, and keeps the "Genåbn" rule below
  sound.

The invariant is kept on the write side, so every Kemi list, sync, report and service job keeps reading
`ChemicalLocations` with today's queries:

| Event on the area (in "Områder") | Kemi row |
|---|---|
| Rename or move | Every Kemi row in the area's subtree is refreshed: `Name` copied from its area, then `Update()`. That bumps `UpdatedAt`, so the delta sync sends the new name or `path` |
| "Afslut" | Refused while a placement is open in the open subtree (`LiveChemicals`). Otherwise every live Kemi row in the subtree is archived (`Delete()`), and its `Chemicals` module row stays. The app retires it as it retires an archived location today |
| "Genåbn" | Every Kemi row of a reopened area whose `Chemicals` row is still live is revived (`WorkflowState` created, `Update()`) |
| Delete | Refused while a placement is open in the subtree (`LiveChemicals`, there is no `closeControls`-style override). Otherwise the Kemi rows are archived, then today's `SoftDeleteAsync` runs |
| Kemi ticked | A Kemi row is created, or the removed one is revived (unique key): `Name` = the area's name, `SortOrder` = last, `Description` empty for a new row and kept for a revived one, photo kept. **Kemi is exempt from "closed upward"** *(my call)*. Kemi is flat. If the P6 rule applied, ticking "Kemirum" under "Stald 1" would silently make "Stald 1" a Kemi place too, and it would show in the Kemi lists and the app. The nesting shows only as a `path`. Halebid keeps the rule, because its tree needs it |
| Kemi unticked | Refused while a placement is open (`ModuleInUse`, as for the other modules). Otherwise the Kemi row is archived and the module row removed |
| Property deleted (R3b) | Kemi rows untouched, as today. The property is no longer visible, so Kemi shows nothing |

A Kemi row is archived only through Kemi's own archive or by one of the area events above. The table tells the two
apart: Kemi's archive also removes the `Chemicals` module row; "Afslut" keeps it. "Genåbn" revives only rows whose
module row is live, so a place that Kemi archived itself never comes back.

### 3. Kemi's own writes (`ChemicalInventoryService.Locations.cs`)

**Which path runs.** An unlinked place takes today's code, unchanged: no new transaction, no lock, today's
property-wide name check. A linked place takes the linked path below, whatever the switch says. A new place is
created on the linked path only while the module is on. Otherwise create is today's code.

**One write for both sides.** On the linked path the Kemi row and the area are written in one transaction, under
Halebid's property lock where Halebid is set up. This is the lock and transaction that "Områder" uses. Today that
logic is the private `SharedLocationService.WriteAsync` (`:844-874`). It moves into a small public helper,
`SharedAreaWriter.RunAsync(propertyId, work)` *(my call; name is mine)*, which both `SharedLocationService` and Kemi
call. Its behaviour, including the 409 "refresh" answer, stays as it is. Kemi's own `InTransactionAsync` is used
today only by reorder, and it stays only there.

- **Create (module on).** Today's name check among Kemi's live places on the property stays first
  (`ChemicalConflictException`). Then, as P6 Decided 10 (same name, same area), look on the same property for a
  top-level sibling with `SharedAreaStore.FindSiblingAsync`:
  - an open area that Kemi does not use yet: add the `Chemicals` row (`AddModuleAsync`) and link to it;
  - a closed area: `ChemicalConflictException` "Navnet bruges af et afsluttet område." (R3's rule: a closed area keeps
    its name);
  - none: create a top-level area of kind `Room` with no type (P6 spec section 2, area-types spec "uden type"), with
    the `Chemicals` row, and link.
  If the area already has a removed Kemi row, that row is revived, so the unique key holds. The command's `Name`,
  `Description` and `SortOrder` overwrite it. Its photo is kept.
- **Update (linked).** The name rule for a linked place is the area's sibling rule: unique among the area's siblings
  under the same parent. Kemi's property-wide check is not used, and no check runs when `Name` is unchanged. Two
  nested places named "Kemirum" under different stables are therefore legal and can still be edited. A rename is
  refused with `ChemicalPreconditionException`, "Området bruges også i <modul>. Omdøb det under Compliance (ny) ›
  Områder.", when another live module also uses the area (P6 Decided 9). Otherwise the area and the Kemi row are
  renamed together. Description, order and photo are Kemi's own fields and can always be changed.
- **Archive (linked).** Today's refusal on open placements runs first and is unchanged. Then the area's `Chemicals`
  row is removed and the Kemi row archived. The area itself is soft-deleted only if it has no other live module row
  and no live area below it. Otherwise it stays for the module or child that keeps it. This is not
  `SoftDeleteAsync(subtree: [area])`, which would ignore the children. On a shared area this is the P6 "untick". For
  the Kemi user the result is today's: the place leaves Kemi.
- **Reorder and photo.** Unchanged. Kemi's order stays in `ChemicalLocation.SortOrder` and never touches
  `PropertyLocation.SortOrder` (the P6 ruling).

### 4. Pickers through `LiveAndOpen`

`LoadActiveLocationAsync` (`ChemicalInventoryService.cs:149`) keeps today's query. When the row it loads is linked,
one more query follows: `SharedAreaStore.LiveAndOpen(dbContext, LocationModule.Chemicals).AnyAsync(a => a.Id ==
row.PropertyLocationId)`. If that is false, the answer is today's "not found or archived". An unlinked row runs no
extra query.

This is a second guard behind the invariant. A place on a closed area, on an area Kemi no longer uses, or on a removed
property is refused even if a write somewhere missed it. The lists (sync, reports, jobs) read `ChemicalLocations` as
today and rely on the invariant. One integration test per event in section 2 checks that the invariant holds.

### 5. The linker (old places on module-on tenants)

`ChemicalAreaLinker.LinkAsync()` *(my call; name is mine)* runs at start-up, after R3b's sweep, and only when the
module is on. For each live, unlinked `ChemicalLocation` on a live property, in `SortOrder` order, it applies
section 3's create rule: link to the open same-named top-level area, or create one. It is idempotent, does one
property per transaction, and logs and skips a property that fails, so the next start-up retries it.

- If a closed area holds the name, the place stays unlinked. It keeps working as today, and the linker logs it.
  Linking never renames anything: "Kemirum" stays "Kemirum".
- Archived Kemi rows are never linked. They are history.
- There is one trigger only. A tenant that turns the module on runs unlinked, which is today's behaviour, until the
  next start-up. New places it creates meanwhile are linked at create. No read endpoint writes.

### 6. "Områder" (`SharedLocationService`) with Kemi

- `AvailableModules` gains an optional last parameter `bool chemicalsOn = false`, so the existing calls and
  `SharedLocationAllowedModulesTests.cs:53` and `:60` compile unchanged. `GetTreeAsync` (`:77`) and the write paths
  pass `ComplianceModuleSwitch.IsEnabledAsync`. That is a different switch from the `SharedAreasSwitch` it reads for
  Adhoc and tanks. Kemi has no per-property set-up (web admins see every property, `ChemicalPermissionService.cs`),
  so Kemi is offered on every property, as Compliance is *(my call)*. The tree's "Bruges i" shows "Kemi". The "Typer"
  tab and type defaults do not offer it (see non-goals).
- A new `IChemicalAreaGuard`, beside `ITailBiteAreaGuard`, with four methods:
  - `InUseAsync(areaIds)`: an open placement on a live Kemi row of the areas;
  - `ArchiveSubtreeAsync(subtree)`: for close and delete;
  - `ReviveAsync(reopened)`: for "Genåbn";
  - `RefreshAsync(subtree)`: for rename and move, and also for tick (create or revive the row).
- **Order of checks, and the race.** `CloseAsync`, `DeleteAsync` and an untick call `InUseAsync` before any control
  is closed (as R3 does for the Halebid outbreak), and again inside the shared write just before archiving. A refusal
  on close or delete is a 409 with the new key `SharedLocationErrors.LiveChemicals = "SharedLocationLiveChemicals"`,
  the name the Ejendomme spec already uses. Proposed text: "Der står stadig kemi i området. Flyt eller fjern
  produkterne i Kemi først." An untick is refused with today's `ModuleInUse`. Kemi's register is not locked, so a
  placement registered in the same instant can still land on a place that has just been closed. That is the same
  race as today's Kemi archive against register *(my call: kept at today's level; the place shows as archived with a
  placement, which can be moved)*.
- Every change runs in the same `SharedAreaWriter.RunAsync` transaction as the area write.

### 7. Contract, web and app

- `ChemicalLocationModel` gains a last, optional parameter `string Path = null`, so every existing positional
  construction compiles unchanged. `MapLocation` is static and has no database access, so the callers that list
  places resolve the paths first. They make one batched query over the linked rows in the list, and skip it when no
  row in the list is linked, so a module-off sync gets no new statement. `Path` is set only for a linked place below
  the top level ("Stald 1 › Kemirum"). Otherwise it is null and the JSON shape is today's *(my call: null, not
  omitted or ""; the REST serializer already writes nulls)*.
- `chemicals.proto` `ChemicalLocationItem` gains `string path = 9;`. It is additive: old app builds ignore it, and
  `""` means "show the name".
- Web, `modules/chemicals/components/chemical-locations-page/`: when `path` is set, the name cell shows the path
  instead of the name; the row is otherwise unchanged. The dialog shows the new refusal texts. The new strings go
  into the i18n files after checking both the `'Key':` and `Key:` forms for existing keys.
- "Områder" tree, `modules/compliance-module/`: "Kemi" in "Bruges i" and the `LiveChemicals` text. SCSS: none
  planned. If any is needed, it goes into `eform-angular-frontend`.
- flutter-chemistry: show `path` when set, and show the two new refusal texts that can reach the app: the shared
  rename ("Området bruges også i …") and the closed name ("Navnet bruges af et afsluttet område."). `LiveChemicals`
  is answered only in "Områder", so the app never sees it. No re-key, no store wipe, no cursor
  reset. Old builds keep working against the new server, and the server needs nothing from the new app. René
  releases the app (Q2).

### 8. Why no existing tenant sees a change

1. **Module off (every production tenant that has not turned "Compliance (ny)" on).** Linking never happens
   (section 2). Every place stays unlinked, and every Kemi method takes today's path. The picker's extra check and
   the path query run only for linked rows, so they never run. Create adds one setting read. The SQL text of the
   `ChemicalLocations` statements changes only by the added column. The baseline tests (below) record today's
   responses and rows and prove them identical. The statement recorder proves that, apart from that column and the
   setting read, the statements are the same.
2. **No rows are deleted or rewritten.** The migration adds a nullable column and an index. Placements, stock
   entries, alert logs, settings and permissions are not touched. Ids do not change, so the app's store and cursor
   stay valid.
3. **The service jobs and reports read the same table and columns.** `Name` stays filled (section 2), so alert and
   digest mails, PDF and Excel exports and history show the same text. The service gets no code change.
4. **Module on, Kemi-only places.** A Kemi user sees the same list, order, names, refusals and sync. The new
   outcomes appear only where a tenant uses "Områder" (a new page): a shared rename refused in Kemi, a path for an
   area ticked in "Områder", and a place leaving Kemi when its area is closed.
5. **Kemi is not used by any customer in production** (René, 21 December, recorded in the area-types spec T2). This
   is a second line of defence, not the argument: points 1 to 4 hold even if a tenant has started using Kemi since.
6. **Untouched:** chemicals-base and the register, the old eForm chemical flow and its cleanup, the old Halebid
   path, Adhoc, tanks and every old page and endpoint.

## Tests

Integration tests use Testcontainers, never localhost:3306. Integration and Playwright run in CI. Playwright
follows the plugin CLAUDE.md fail-fast rules: explicit timeouts, `waitForApiResponse`, no sleeps, no retries. No
existing test is edited. If one turns red, the change is wrong, or the test is reported to René.

### Step 1: golden and baseline tests, written first and merged before any product change

In `ControlSets/` next to `PartSixBaselineRecordingTests.cs`, reusing `StatementRecorder`, `RowDump` and
`SharedAreasTestBase`, recorded on today's code into `TestData/KemiBaseline/*.json`:

- REST and gRPC responses and row dumps for: location create, rename, archive (with and without open placements),
  reorder, photo; placement register, move, remove, note, stock entry; full sync and a delta sync after each write;
  `GetAllPropertiesLocations`; history; digest preview; PDF and Excel export rows.
- The SQL statements of each of the calls above (statement recorder).
- After the change:
  - **Module off:** the responses and row dumps must match exactly. The statements must match once the added
    `PropertyLocationId` column is masked in the statement text (a fixed rule in the comparer), apart from the setting
    read in create.
  - **Module on, top-level Kemi-only places:** responses and Kemi rows must match, apart from the new area and module
    rows created with each place. Statements are not compared here, because linking adds statements by design.
- Service (eform-service-backendconfiguration-plugin, in CI only, because its tests use localhost:3306): a recorded
  alert and digest mail body for a seeded inventory, unchanged after the base bump.

### Steps 2 to 4: new tests

| Level | Count (about) | Proves |
|---|---|---|
| Base | 3 | The migration adds only the column, unique index and FK; existing rows keep NULL; many NULLs are allowed; restrict FK |
| Unit | 4 | `Path` building; the optional model parameter keeps the positional shape; proto field 9 is additive (an old message parses); `AvailableModules` with and without `chemicalsOn` |
| Integration | 24 | Create links to a same-named open area, creates a `Room` area otherwise, is refused on a closed same name, and revives a removed row on re-link; shared rename refused, Kemi-only rename renames both; archive on a shared area unticks and keeps the area, on a Kemi-only area removes it; close and delete refused on an open placement (`LiveChemicals`), before any control is closed; close archives and reopen revives (and does not revive Kemi's own archive); rename and move refresh `UpdatedAt` (delta sync sends it); tick and untick in "Områder" (Kemi exempt from closed upward, `ModuleInUse`); a nested "Kemirum" under two stables can both be edited; archiving a Kemi place keeps an area that has children or another module; `LoadActiveLocationAsync` refuses closed, unticked and removed-property places; the linker is idempotent, skips a closed same name and does nothing with the module off; a linked place keeps the linked rules after the module is turned off; unlinked rows behave as the baseline; the invariant holds after each event in section 2; `SharedAreaWriter` gives Kemi's linked writes Halebid's lock and one transaction; the `SharedLocationService` tests stay green after `WriteAsync` moves |
| Playwright | 5 | In a new spec file, `chemicals-shared-areas.spec.ts`, in a Compliance shard *(shard is my call)*: a Kemi place shows in "Områder" with "Kemi"; a rename in "Områder" shows in the Kemi page; "Afslut" with a placement shows the `LiveChemicals` text; nested path shown; shared rename refused in the Kemi dialog. The four existing Kemi specs run unchanged |
| App (flutter-chemistry) | 3 | `path` shown when set and the name otherwise; an old fixture without field 9 still maps; the shared-rename and closed-name texts |

## Steps

Each step is its own PR with the dual review gate (code reviewer and code simplifier) before each commit, green CI,
and a Copilot check before merging.

1. **R15.1 Baseline** (plugin, `stable`): the golden and baseline tests above, on today's code. No product change.
2. **R15.2 Base release** (eform-backendconfiguration-base, `master`): migration `ChemicalLocationArea` and the
   entity property; tag `v11.0.21`; cascade: service plugin bump (no code), host bump, plugin bump.
3. **R15.3 Plugin server**: `SharedAreaWriter`, `IChemicalAreaGuard` and its calls in `SharedLocationService`, Kemi's link-on-write,
   `LoadActiveLocationAsync` guard, the linker, `Path` and proto field 9, `LiveChemicals`, integration tests. The
   baseline must stay green.
4. **R15.4 Plugin web**: path in the Kemi page, refusal texts, "Kemi" in the "Områder" tree, i18n, Playwright.
   (3 and 4 can be one PR if the diff stays reviewable.)
5. **R15.5 flutter-chemistry**: path and refusal texts with app tests, merged to `main`. René does the store
   release; I report when `main` is ready.

R4 (Adhoc area picking, 6c) follows and reuses the guard pattern from step 3 for Adhoc. R15 does not touch Adhoc,
tanks or the 6c switch.

## Risks

| Risk | Guard |
|---|---|
| A module-off tenant sees a change | Linking only with the module on; linked-only branches; baseline with the module off; statement recorder with the column masked |
| `Name` copy and area name drift apart | One writer per direction, in the same transaction; an invariant test per event; the linker never renames |
| A closed area still offered in Kemi | Archived on close (write side) plus the `LiveAndOpen` guard in the picker (read side) |
| Kemi's own archive and "Genåbn" mixed up | The module row tells them apart; test "reopen does not revive Kemi's own archive" |
| Same-name link joins two places that should differ | P6 Decided 10 as decided; the linker only links top-level, open, same-named areas |
| Register racing "Afslut" | See section 6: same level as today's archive race |
| Base older than the plugin | Cascade order; the plugin bumps only after `v11.0.21` is published |

## Questions for René (they change what is built)

1. **Q1. Keep Kemi's ids and link its places to the shared areas (this design, B), instead of P6 Decided 5 and 6
   (empty the Kemi tables, drop `ChemicalLocations`, re-key placements and the app)?**
   *Recommended: yes, B.* It meets this step's rules (the Kemi code keeps working as today, no existing test is
   edited) and deletes no rows. Old app builds keep working, and the service needs no code change. The cost is a
   name copy kept in step on write. Answering "A" means the P6 spec's 6b: about 15 existing Kemi test files are
   rewritten (as 6a did for Halebid), the app ships in lockstep with a store wipe, and both service jobs change.
2. **Q2. Does flutter-chemistry change in R15?** The roadmap says "with flutter-chemistry in the same release". With
   B the server needs nothing from the app.
   In practice this asks whether `path` (nested places shown as "Stald 1 › Kemirum") ships now. Nesting only comes
   from ticking Kemi in "Områder". Places created in Kemi are always top level.
   *Recommended: yes, a small change (show `path` and the two refusal texts), merged to `main` with R15. You do the
   store release when it suits you; the server does not wait for it. If you say no, `path` is still sent and the
   web shows it, and the app shows the plain name.*

## Rulings (my call)

The switch gates only new links, linked rows follow the linked rules always; `SharedAreaWriter` shared by both
callers; the linker at start-up only; Kemi offered on every property and not on the "Typer" tab; Kemi exempt from
closed upward; the linked name rule is the sibling rule; no "un-archive" in Kemi; the area kind `Room` with no type;
revive on re-link, keeping the photo; `Path` null when not nested; `LiveChemicals` with no override; the
register-versus-"Afslut" race kept at today's level; property delete leaves Kemi rows as today; a nullable column
rather than a link table; error texts; the Playwright shard.
