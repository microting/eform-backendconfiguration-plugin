# Kemi on the shared areas (6b): design (roadmap step R15)

Date: 2026-12-26 (revised the same day after René's answer on Q1)
Status: approved direction. Q1 is decided: **A, the P6 spec's 6b** (Decided 5 and 6). Rulings marked *(my call)*
count as approved unless René objects.

Before and after views of the app (real screenshots from the golden harness, with "after" from a local prototype):
https://claude.ai/artifact/X9UynESxGouqnsJj1n1Whd

"Today" claims were checked against this repository on `stable` at `873ce5dbd` (R2, R3 #1667, R3b #1668 and F2 #1666
merged), eform-backendconfiguration-base `origin/master` `e662da2` (N2 and N4, released as 11.0.20),
eform-service-backendconfiguration-plugin `origin/stable` and flutter-chemistry `origin/main` `e505e4a`.

Paths without a repository name are under `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`.
Angular paths start at `eform-client/src/app/plugins/modules/backend-configuration-pn/`. Base paths start at
`Microting.EformBackendConfigurationBase/Infrastructure/`. Service paths start at `ServiceBackendConfigurationPlugin/`.
Integration test paths start at `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test/`.

Earlier specs this builds on:

- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-r15/docs/superpowers/specs/2026-12-20-compliance-shared-areas-all-modules-design.md`
  (the part 6 spec, "the P6 spec" below). Its section 1 "6b `SharedAreasKemi`", its section 5 and the 6b row of its
  release table are what R15 builds.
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
- every Kemi list and picker goes through `LiveAndOpen`, so closing an area removes it from Kemi with no Kemi write.

## Why A (the Q1 decision)

The earlier version of this spec chose B (link from Kemi's own row) only because Kemi's code, tests and app had to
stay as they were. René lifted that on 26 December: nobody uses Kemi in production or in testing. Without that
rule, A is the better design. There is one source of truth: no `Name` copy to keep in step, and no write-side
archive, revive and refresh on every area event. A closed area simply drops out of every Kemi list through
`LiveAndOpen`. It is also the same shape as Halebid after 6a, so the two modules read areas in one way.

## Scope of the lifted rule

- **Lifted for Kemi only:** the Kemi server code in this plugin, its tables in the base, the Kemi service jobs,
  the Kemi web pages, flutter-chemistry, and the existing Kemi tests (they are rewritten).
- **Not lifted:** Halebid (new and the legacy "05. Halebid" path, `AreaRule.TailBite`), Compliance controls,
  Adhoc, tank tasks, every other module and every old page and endpoint outside Kemi. Their tests are not edited.
  `SharedLocationService` changes only behind the module switch (section 5).

## Goals

1. **Kemi places are areas.** A Kemi place is a live, open area (`LiveAndOpen(db, LocationModule.Chemicals)`) with
   a live `ChemicalPlaceDetails` row. One stable can be a Compliance area, a Halebid area and a Kemi place at once.
2. **Placements point at the area.** `ChemicalPlacement.PropertyLocationId` replaces `LocationId`.
3. **The "Områder" rules cover Kemi.** "Afslut", delete and unticking Kemi are refused while a placement is open.
   A rename or move in "Områder" reaches Kemi's lists and the app with no Kemi write. "Genåbn" brings the place back.
4. **Kemi's own rules stay what users know.** Kemi's order, description and photo are its own. Kemi creates,
   renames and archives places that only Kemi uses. On a shared area it can only untick ("Fjern fra Kemi").
5. **The contract keeps its shape.** REST routes, gRPC methods and message names stay. The location id that Kemi
   sends is now the area id. `ChemicalLocationItem` gains two additive fields.

## Non-goals

- Any change to chemicals-base (the product register, `ChemicalsDbContext`, database `chemical-base-plugin`), to
  `ChemicalRegisterReader`, or to `ChemicalBaseClient`. Kemi settings, worker permissions and the register copy stay.
- Any change to the old eForm chemical flow or its one-off cleanup
  (`Services/LegacyChemicalCleanupService/LegacyChemicalCleanupService.cs`, marker
  `BackendConfigurationBaseSettings:LegacyChemicalFlowRemoved`).
- Moving Kemi data. Placements, stock entries and alert logs are emptied (Decided 5). Nothing is copied over.
- Adhoc, tank tasks, the 6c shared-areas switch (R4, R14), the Ejendomme matrix and card (phase 7), Medarbejdere
  "Kemi" ticks (R12, phase 8), SOP, logbooks and eBoard.
- Roles. Shared-area writes stay admin only (P6 Decided 2). Kemi's worker permissions (`ManageLocations` and the
  rest) stay as they are.
- An "un-archive" in Kemi (only "Genåbn" in "Områder" brings a place back).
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
| REST, gRPC | `Controllers/ChemicalsController.cs:139-175` (locations), `Protos/chemicals.proto:61-72` and `ChemicalLocationItem` (`:161-171`, fields 1 to 8), `Services/GrpcServices/ChemicalsGrpcService.cs`, `ChemicalsProtoMapper.cs` |
| Web | `modules/chemicals/components/chemical-locations-page/`, `chemical-location-dialog/` (the Kemi menu group is visible to every plugin user, `EformBackendConfigurationPlugin.cs:2498-2523`) |
| App | flutter-chemistry keeps places in its drift table `CachedLocations` (keyed by location id) and syncs since a cursor |

### The shared areas after R3

| What | Where |
|---|---|
| Reader | `Services/SharedAreas/SharedAreaStore.cs`: `LiveAndOpen(db, module?)` and `LiveAndOpen(db, propertyId, module?)` (live, not closed, on a live property; with a module, only areas that module uses); `SubtreeAsync`, `FindSiblingAsync`, `AddModuleAsync` (revives a removed row), `SoftDeleteAsync(subtree, module?)`, `SameName` |
| Editor | `Services/SharedAreas/SharedLocationService.cs`: `AvailableModules` (`:49-63`, "Kemi waits for 6b"), `GetTreeAsync`, `CreateAsync`, `UpdateAsync` (rename and move, `:280`), `SetModulesAsync` and `SetModuleOnManyAsync` (`:325`, `:352`), `DeleteAsync` (`:474`), `CloseAsync` (`:531`), `ReopenAsync` (`:595`), `RequireUntickableAsync` (`:667-684`), private `WriteAsync` (`:844-874`: Halebid's property lock where Halebid is set up, otherwise an execution strategy and a transaction) |
| Guard pattern | `ITailBiteAreaGuard` (`Services/TailBite/TailBiteAreaGuard.cs`): `InUseAsync`, `RequireMovableAsync`, `PrepareDeleteAsync`, plus `RequireNoOpenOutbreakAsync` |
| Errors | `Services/SharedAreas/SharedLocationErrors.cs` (`ModuleInUse`, `HasOpenOutbreak`, `AreaClosed`, `ParentClosed`, `NameTakenByClosed`, …) |
| Enum | `LocationModule.Chemicals = 3` already exists (base `Const`) and is not offered anywhere yet |
| Switch | `Services/ComplianceModule/ComplianceModuleSwitch.cs`: `IsEnabledAsync(db)` reads `BackendConfigurationSettings:ComplianceModuleEnabled` |
| Clean-up | `Services/ComplianceCleanup/ControlCleanupService.cs` (R3b): property delete and the start-up sweep soft-delete a removed property's areas |

## Design

### 1. Data (base migration, eform-backendconfiguration-base)

Migration `SharedAreasKemi`, as the P6 spec's section 1:

- Empty `ChemicalAlertLogs`, `ChemicalStockEntries` and `ChemicalPlacements`, and their version tables.
- Drop `ChemicalLocations` and `ChemicalLocationVersions`. The entities `ChemicalLocation` and
  `ChemicalLocationVersion` are removed from the base.
- On `ChemicalPlacements` and `ChemicalPlacementVersions`, replace `LocationId` with `PropertyLocationId`. FK to
  `PropertyLocations` with restrict (areas are soft-deleted), as 6a's Halebid FKs (`DbContext:744-747`). The index
  becomes (`PropertyLocationId`, `RemovedAt`).
- New `ChemicalPlaceDetails` and `ChemicalPlaceDetailVersions`, on the base's `PnBase` pattern:
  `PropertyLocationId` (FK, restrict), `Description`, `PhotoFileName` (255), `SortOrder`. A unique, unfiltered
  index on `PropertyLocationId`: a removed row keeps its key, so a caller revives it and never creates a second
  one (the N4 pattern).
- Settings, worker permissions, `ChemicalRegisterEntries` (the register copy) and every non-Kemi table are not
  touched.

The scaffold is made with `dotnet ef migrations add` and then reviewed. The datetime → datetime(6) `AlterColumn`
noise on existing tables is removed, and the snapshot gets only the new blocks. Migration tests check that only the
Kemi inventory rows go and that every other table keeps its rows. The base test fixture
(`Microting.EformBackendConfigurationBase.Tests/DbTestFixture.cs:127-128`) lists the dropped tables for every base
test; it gets the new table names instead, and `ChemicalInventoryUTest.cs` and `ChemicalInventoryMigrationUTest.cs`
move to the new entities. This is Kemi-only test code, so editing it is allowed.

Photo files in S3 that belonged to dropped `ChemicalLocations` rows are orphaned. That is accepted, as for Halebid
in 6a.

### 2. What a Kemi place is

- A **Kemi place** is an area in `LiveAndOpen(db, propertyId, LocationModule.Chemicals)` that has a live
  `ChemicalPlaceDetails` row. Its id is the area id. Its name is the area's name.
- Its **path** is the names from the top-level area down, joined with " › " ("Stald 1 › Kemirum"). For a top-level
  area it is the area's name, so every screen shows the path and needs no branch.
- **Also used in** is the list of other live module rows on the area (Compliance, Halebid, …).
- A **shared** place is one with at least one other module. Kemi may not rename or delete it (P6 Decided 9).
- **Kemi is exempt from "closed upward"** *(my call)*. Kemi is flat. If the P6 rule applied, ticking "Kemirum" under
  "Stald 1" would also make "Stald 1" a Kemi place, and it would show in the Kemi lists and the app. The nesting
  shows only as the path. Halebid keeps the rule, because its tree needs it. In code, `Chemicals` is skipped in three
  places in `SharedLocationService`, and every other module keeps today's behaviour there: the parent filter in
  `AllowedModules` (`:69-71`, its public signature kept), the parent copy in `DefaultModules` (`:659-661`), and the
  `ModuleKeptBelow` check in `RequireUntickableAsync` (`:670-674`).
- **Kemi does not depend on the module switch** *(my call)*. Kemi's own pages and the app always use areas, on
  every tenant. "Områder" shows Kemi only while `ComplianceModuleEnabled` is on (section 5). A tenant that turns
  the module on later finds its Kemi places there already, top level, with "Kemi" ticked.

Because every reader goes through `LiveAndOpen`, area events need no Kemi write:

| Event on the area (in "Områder") | Kemi |
|---|---|
| Rename or move | The new name or path shows at the next read. The sync counts the area's `UpdatedAt` (section 4) |
| "Afslut" | Refused while a placement is open on the area or on any open area below it (`LiveChemicals`). Otherwise the place drops out of every Kemi list; the app gets it as archived |
| "Genåbn" | The place is back, with its details, if its `Chemicals` row is still live |
| Delete | Refused while a placement is open in the subtree (`LiveChemicals`, no override). Otherwise the guard's `PrepareDeleteAsync` removes the details rows of the subtree, then today's `SoftDeleteAsync` runs |
| Kemi ticked | The details row is added (`ChemicalPlaces.AddAsync`, below) |
| Kemi unticked | Refused while a placement is open (`ModuleInUse`, as for the other modules). Otherwise the module row and the details row are removed (`ChemicalPlaces.RemoveAsync`) |
| Property deleted (R3b) | The areas go with the property, so the places go too. Placements on it are already unreadable, as today |

**One rule for the details row.** `ChemicalPlaces.AddAsync(areaId)` creates the details row, or revives the
removed one (unique key), with `SortOrder` = last; a revived row keeps its description and photo.
`ChemicalPlaces.RemoveAsync(areaId)` removes it. Every way a `Chemicals` module row is added goes through
`SharedLocationService.AddModulesAsync` (`:799-804`): create, the same-name sibling join, create from type and
`SetModuleOnManyAsync`. That is the one hook for `AddAsync`. The untick branch of `ApplyModulesAsync` (`:457-463`)
is the hook for `RemoveAsync`. Kemi's own create and archive call the same two.

### 3. Kemi's own writes (`ChemicalInventoryService.Locations.cs`)

**One write for both sides.** Every Kemi place write runs in one transaction with the area write, under Halebid's
property lock where Halebid is set up. That is the lock and transaction "Områder" uses. Today it is the private
`SharedLocationService.WriteAsync` (`:844-874`). It moves into a small public helper,
`SharedAreaWriter.RunAsync(propertyId, work)` *(my call; name is mine)*, which `SharedLocationService` and Kemi both
call. Its behaviour, including the 409 "refresh" answer, stays as it is. Kemi's own `InTransactionAsync` stays only
for placement and stock writes.

- **Create.** As P6 Decided 10 (same name, same area), look for a top-level sibling with the name, on the same
  property, with `SharedAreaStore.FindSiblingAsync`:
  - an open area that Kemi already uses: `ChemicalConflictException`, today's "Der findes allerede en lokation med
    det navn.";
  - an open area that Kemi does not use yet: add the `Chemicals` row (`AddModuleAsync`) and the details row;
  - a closed area: `ChemicalConflictException` with "Navnet bruges af et afsluttet område. Det kan genåbnes under
    Compliance (ny) › Områder." (R3's rule: a closed area keeps its name);
  - none: create a top-level area of kind `Room` with no type (P6 spec section 2, area-types spec "uden type"),
    with the `Chemicals` row and the details row.
  The details row comes from `ChemicalPlaces.AddAsync`. Create then sets `Description` and `SortOrder` from the
  command.
- **Update.** Description, order and photo are Kemi's own and can always be changed. A rename uses the area's
  sibling rule (unique among siblings under the same parent), and no check runs when the name is unchanged. So two
  nested "Kemirum" under different stables are legal and can still be edited. On a shared place a rename is refused
  with `ChemicalPreconditionException`: "Området bruges også i <modul>. Omdøb eller slet det under Compliance (ny) ›
  Områder." The app and web lock the name field for a shared place, so users rarely meet the refusal.
- **Archive.** Today's refusal on open placements runs first and is unchanged. Then the `Chemicals` row and the
  details row are removed. The area itself is soft-deleted only if it has no other live module row and no live
  area below it. Otherwise it stays for the module or child that keeps it. This is Kemi's own single-area check:
  `SharedAreaStore.SoftDeleteAsync` would remove the whole subtree and ignore the children. On a shared place this is the P6
  "untick", and the app and web call it "Fjern fra Kemi".
- **Reorder.** Same contract as today (the list must name every active place once). It writes only
  `ChemicalPlaceDetails.SortOrder`, never `PropertyLocation.SortOrder` (P6 ruling).
- **Photo.** On the details row. The photo file name `chemical-location-{id}` now uses the area id.
  `GetLocationPhotoAsync` (`:160-181`) reads archived places today, so that history of removed placements can show
  the photo. It keeps doing that: it reads the details row including removed ones, and takes `PropertyId` for the
  View check from `PropertyLocations` directly.

### 4. Readers

Every Kemi list and picker that today reads `ChemicalLocations` reads the places of section 2 instead:

- **One query helper.** `ChemicalPlaces.Live(db, propertyId?)` *(my call; names are mine)* joins
  `LiveAndOpen(db, propertyId, LocationModule.Chemicals)` with the live details rows and orders by
  `ChemicalPlaceDetails.SortOrder`. `LoadActiveLocationAsync`, the property lists, the sync and the reports use it.
- **Path and "also used in"** are resolved in one batched query per list: the ancestors of the listed areas and the
  live module rows of the listed areas. Nothing is computed per row.
- **Placements are read by their area, not by the place.** Wherever a reader joins placements to their place
  (the sync's placement join, `.Sync.cs:105-110`, history, digest, export), it reads `PropertyLocations` directly
  for `PropertyId` and the name, not through `LiveAndOpen`. So a closed placement (kept 12 months,
  `ClosedPlacementMonths`, `.Sync.cs:38`) on a closed or unticked area still syncs, and an old placement keeps its
  place name in history.
- **History's place events.** `ChemicalHistoryService.cs:145-146` and `:249-285` build `LocationCreated`,
  `LocationRenamed`, `LocationArchived` and `LocationPhotoChanged` from `ChemicalLocationVersions`. They are kept
  *(my call)* and are built from the new tables: created and archived from `ChemicalPlaceDetailVersions` (first
  version, removed), renamed from `PropertyLocationVersions` (a name change while the details row is live), photo
  from `ChemicalPlaceDetailVersions`. The formatter (`ChemicalHistoryDetailsFormatter.cs:55-61`) is unchanged.
- **Sync.** A place counts as changed when its area, its `Chemicals` module row or its details row has a newer
  `UpdatedAt` than the cursor. A place that left Kemi (area closed or deleted, module or details row removed) is
  sent once with `Archived = true`, as an archived location is today. A rename or move of a parent area changes the
  path of every place below it. So a change on an area counts for its whole subtree *(my call)*.
- **Pickers.** Register and move accept only a place from the helper. A closed, unticked or removed place gets
  today's "not found or archived".

### 5. "Områder" (`SharedLocationService`) with Kemi

- `AvailableModules` gains an optional last parameter `bool chemicalsOn = false`, so the existing calls and
  `SharedLocationAllowedModulesTests.cs:53` and `:60` compile unchanged. `GetTreeAsync` (`:77`) and
  `WriteAvailableAsync` (`:757-759`) pass `chemicalsOn: true`. Every controller that reaches `SharedLocationService`
  (`SharedLocationsController`, `SharedLocationClosingController`, `ComplianceLocationsController`,
  `AreaTypesController`) is behind `ComplianceModuleFilter`, so this only happens with the module on. Kemi has no per-property set-up (web admins see every property,
  `ChemicalPermissionService.cs`), so Kemi is offered on every property, as Compliance is *(my call)*. The tree's
  "Bruges i" shows "Kemi". The "Typer" tab and type defaults do not offer it.
- A new `IChemicalAreaGuard`, beside `ITailBiteAreaGuard` and injected the same way, with two methods:
  - `InUseAsync(areaIds)`: an open placement on any of the areas;
  - `PrepareDeleteAsync(subtree)`: remove the details rows, called in `DeleteAsync` (`:517-518`) with the re-read
    subtree, as Halebid's is.
  Tick and untick use the hooks of section 2.
- **Order of checks, and the race.** `CloseAsync`, `DeleteAsync` and an untick call `InUseAsync` before any control
  is closed (as R3 does for the Halebid outbreak), and again inside the shared write. A refusal on close or delete
  is a 409 with the new key `SharedLocationErrors.LiveChemicals = "SharedLocationLiveChemicals"`, the name the
  Ejendomme spec already uses: "Der står stadig kemi i området. Flyt eller fjern produkterne i Kemi først." An
  untick is refused with today's `ModuleInUse`. A placement registered in the same instant as "Afslut" can still
  land on the place. This is the same race as today's archive against register, and it is kept *(my call)*. The
  placement can be moved after "Genåbn".
- With the module off, none of this is reachable. The Halebid and Compliance tests stay unedited and green.

### 6. Contract and web

- `ChemicalLocationModel` keeps its fields. `Id` is the area id and `Name` the area's name. It gains `Path` and
  `AlsoUsedIn` (a list of module keys). `Archived` keeps its meaning (the place left Kemi).
- `chemicals.proto` `ChemicalLocationItem` gains `string path = 9;` and `repeated int32 also_used_in = 10;`
  (`LocationModule` values). Field names, message names and methods stay.
- The sync cursor: `ChemicalSyncToken` (`ChemicalSyncToken.cs:34`) moves from the prefix `"v1:"` to `"v2:"`.
  `Parse` already answers an unknown prefix with a full load, so no client keeps ids that no longer exist.
- Web, `modules/chemicals/components/chemical-locations-page/` and `chemical-location-dialog/`: the path in the
  name cell; "Bruges også i …" on a shared place; the name field locked on a shared place, with the hint; "Fjern fra
  Kemi" in place of "Arkivér" on a shared place; the closed-name refusal. New strings go into the i18n files after
  checking both the `'Key':` and `Key:` forms for existing keys.
- "Områder" tree, `modules/compliance-module/`: "Kemi" in "Bruges i" and the `LiveChemicals` text. SCSS: none
  planned. If any is needed, it goes into `eform-angular-frontend`.

### 7. flutter-chemistry

- `ChemicalLocation` gains `path` and `alsoUsedIn`. The drift table `CachedLocations` gets the same
  columns. The schema version goes up, and the upgrade wipes the local Kemi store and resets the cursor, so the
  first sync is a full load (P6 spec: the app ships with its server release and wipes its local place data).
- Everywhere a place name is shown (location list, home group headers, register and move pickers, "Fra", stock,
  history, remove, consume, receive and adjust sheets, "Hvor vi har det"), the app shows the path.
- The location list and the place page show "Bruges også i <modul>" on a shared place. The place page also shows
  the shared-rename text of section 3 as a note.
- "Ret lokation" locks the name on a shared place, with the hint "Navnet rettes under Compliance (ny) › Områder,
  fordi området også bruges i <modul>." Description can still be changed.
- The place menu says "Fjern fra Kemi" on a shared place and "Arkivér lokation" otherwise.
- "Ny lokation" shows the closed-name refusal. A place whose area is closed disappears from every list and picker.

### 8. Release and why other modules see no change

- **Order.** Base `v11.0.21` drops `ChemicalLocations`. The plugin and the service plugin read it today, so both
  bump the base and ship their Kemi changes in the same release. Cascade: base → service plugin (job changes) and
  this plugin (server and web) → host. flutter-chemistry merges to `main` with it; René does the store release.
- **Service.** `ChemicalAlertJob.cs:153` and `ChemicalDigestJob.cs:135` join `PropertyLocations` (by the placement's
  `PropertyLocationId`) for the name and path, and use Kemi's order from the details row.
- **Untouched:** see "Scope of the lifted rule", and chemicals-base. The `SharedAreaWriter` move is a pure refactor,
  proved by the unedited `SharedLocationService` and Halebid tests. The `Chemicals` exemptions in
  `SharedLocationService` (section 2) leave every other module's path as it is.

## Tests

Integration tests use Testcontainers, never localhost:3306. Integration and Playwright run in CI. Playwright
follows the plugin CLAUDE.md fail-fast rules: explicit timeouts, `waitForApiResponse`, no sleeps, no retries.

**Rewritten (allowed, Kemi only).** The Kemi tests are rewritten to the new model: integration
`ChemicalLocationsTests.cs`, `ChemicalPlacementsTests.cs`, `ChemicalInventorySyncTests.cs`,
`ChemicalHistoryServiceTests.cs`, `ChemicalDigestPreviewBuilderTests.cs`, `ChemicalStockLedgerTests.cs`,
`ChemicalTransactionRetryTests.cs`, `ChemicalsGrpcPermissionTests.cs`; `ChemicalTestBase.CreateLocationAsync`
(`:141-150`) creates an area, its `Chemicals` row and a details row. The sync-token tests move to `"v2:"`. Unit
`BackendConfiguration.Pn.Test/GrpcServices/ChemicalsGrpcServiceMappingTests.cs`, `ChemicalsProtoContractTests.cs`,
`Services/ChemicalAuthorityListTests.cs`. Playwright `k/chemicals-locations.spec.ts`, `h/chemicals-inventory.spec.ts`,
`d/chemicals-permissions.spec.ts`, `e/chemicals-settings.spec.ts`, only where their selectors or data change.
Service `ServiceBackendConfigurationPlugin.Integration.Test/Chemicals/Db/ChemicalJobTestBase.cs` and the job tests
(CI only, because those tests use localhost:3306). Each rewritten test keeps the behaviour it pinned, unless this
spec changes that behaviour.

**Not edited.** Every other test (see Scope), including `SharedLocationAllowedModulesTests.cs`.

**New:**

| Level | Count (about) | Proves |
|---|---|---|
| Base | 4 | The migration empties only the Kemi inventory tables, drops `ChemicalLocations`, re-keys placements, adds `ChemicalPlaceDetails` with its unique index; every other table keeps its rows |
| Unit | 4 | Path building; proto fields 9 and 10 are additive; `AvailableModules` with and without `chemicalsOn`; module keys in `AlsoUsedIn` |
| Integration | 26 | Create links a same-named open area, creates a `Room` area otherwise, is refused on a closed same name and on a Kemi name; revive of a details row keeps the photo; shared rename refused, Kemi-only rename renames the area; two nested "Kemirum" can both be edited; archive on a shared place unticks and keeps the area, on a Kemi-only place removes it, and keeps an area that has children; reorder writes only the details order; close and delete refused on an open placement (`LiveChemicals`) before any control is closed; a closed place leaves every list and picker and comes back on "Genåbn"; tick and untick in "Områder" (Kemi exempt from closed upward, `ModuleInUse`); a parent rename shows in the sync for every place below; a `"v1:"` cursor gets a full load; history keeps the name and photo of a closed place and its four place events; a closed placement on a closed area still syncs; a child of a Kemi area gets no `Chemicals` row by default; delete removes the details rows; `SharedAreaWriter` gives Kemi Halebid's lock and one transaction |
| Playwright | 5 | In a new spec file, `chemicals-shared-areas.spec.ts`, in a Compliance shard *(shard is my call)*: a Kemi place shows in "Områder" with "Kemi"; a rename in "Områder" shows in the Kemi page; "Afslut" with a placement shows the `LiveChemicals` text; nested path shown; shared place has the name locked in the Kemi dialog |
| App (flutter-chemistry) | 6 | Path shown; "Bruges også i" on a shared place; name locked with the hint; "Fjern fra Kemi"; the closed-name text; the schema upgrade wipes the store and resets the cursor. The golden scenes for the changed screens are updated |

## Steps

Each step is its own PR with the dual review gate (code reviewer and code simplifier) before each commit, green CI,
and a Copilot check before merging.

1. **R15.1 Base release** (eform-backendconfiguration-base, `master`): migration `SharedAreasKemi`, entities,
   migration tests, the base test fixture and Kemi base tests; tag `v11.0.21`.
2. **R15.2 Plugin server** (this plugin, `stable`): `SharedAreaWriter`, Kemi's writes and readers on areas,
   `IChemicalAreaGuard` in `SharedLocationService`, proto fields, `LiveChemicals`, the rewritten and new tests.
   Bumps the base to `v11.0.21`.
3. **R15.3 Plugin web**: Kemi page and dialog, "Kemi" in the "Områder" tree, i18n, Playwright. (2 and 3 can be one PR
   if the diff stays reviewable.)
4. **R15.4 Service plugin** (eform-service-backendconfiguration-plugin): base bump and the two job changes, with
   their rewritten tests. Merged with step 2 (section 8).
5. **R15.5 flutter-chemistry**: section 7 with app tests and updated goldens, merged to `main`. René does the store
   release; I report when `main` is ready.

R4 (Adhoc area picking, 6c) follows and reuses the guard pattern for Adhoc. R15 does not touch Adhoc, tanks or the
6c switch.

## Risks

| Risk | Guard |
|---|---|
| A change leaks into Halebid, Compliance or Adhoc | Their tests are not edited; `SharedAreaWriter` is a pure move; Kemi in "Områder" only with the module on |
| Plugin and service out of step with the base | Step 2 and step 4 merge in the same release; the cascade bumps both after `v11.0.21` is published |
| A Kemi archive deletes an area another module or a child needs | The area goes only when no module row and no child remain; test |
| Same-name create joins two places that should differ | P6 Decided 10 as decided; only top-level, open, same-named areas are joined |

## Questions for René

None that block building. The app changes in R15 (section 7); René does the store release.
