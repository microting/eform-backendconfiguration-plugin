# Shared areas in all modules: design (Compliance part 6 of 6)

Date: 2026-12-20
Status: revised after René's answers of 20 December; no open questions; rulings marked *(my call)*

"Today" claims were checked against: this repository on `stable` at `099a30173` (part 3 merged; parts 4 and 5
designed, their tables merged in the base, their plugin code not merged), eform-backendconfiguration-base at
`origin/master` `2ec42c2`, eform-service-backendconfiguration-plugin at `origin/stable`, and the apps
flutter-halebid (`origin/stable`), flutter-chemistry (`origin/main` `232ebc6`) and flutter-adhoc (`origin/main`).
Paths without a repository name are in this repository, under
`eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`. Angular paths start at
`eform-client/src/app/plugins/modules/backend-configuration-pn/`. Base paths start at
`Microting.EformBackendConfigurationBase/Infrastructure/`. Service paths start at
`ServiceBackendConfigurationPlugin/`. "Decided N" refers to the numbered items under "Decided by René".

## Intent

Part 3 gave every property one list of its own areas: stables, rooms and outdoor places such as slurry tanks
(`PropertyLocations`), with a "used in" row per module (`PropertyLocationModules`). Only "Compliance (ny)" uses it
so far. Part 6 makes it the one list for every module that has places:

- **Halebid** (tail biting) and **Kemi** (chemicals) are not deployed at any customer. They are rebuilt directly on
  the shared areas, their own place tables are dropped, and nothing is moved (Decided 5).
- **Adhoc** and **today's slurry-tank tasks** are in production. They join only when a tenant turns on one switch,
  which is off by default (Decided 8). When it is turned on, every existing task keeps working as it was and gains
  a link to a shared area.
- **eBoard** is not built. P6 reserves its slot and its contract (Decided 4).

Why: one stable is one stable. The farm names "Stald 3" once, and the Compliance control, the Halebid count, the
Kemi shelf and the Adhoc task all point at it. Part 4's reports per place and part 5's calendar then line up
across modules.

The principle comes from part 3 (Q3, Decided 1). The part 3 spec reads "Fælles for alle moduler, hvert modul slås
til for sig" (`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-p3/docs/superpowers/specs/2026-12-17-compliance-control-sets-design.md:472-479`)
and chose a new `PropertyLocations` tree so that Halebid could move in at part 6 (same file `:99-104`).

## Goals

1. **p6s1.** "Områder" shows every area with a "Bruges i" list, and the per-tenant setting for the switch exists.
   The setting is read only. It is shown and used from 6c.
2. **p6s2.** Halebid stores its places as shared areas. `TailBiteLocations` is dropped.
3. **p6s3.** With the switch on, each slurry tank's `AreaRule` is linked to an outdoor area, and names are synced
   both ways, including for workers (Decided 11).
4. **p6s4.** With the switch on, Adhoc's area picker offers the shared areas used in Adhoc. Existing tasks keep
   their area.
5. **p6s5.** Kemi's placements point straight at `PropertyLocations`. `ChemicalLocations` is dropped.
6. **eBoard.** `LocationModule.Board` stays reserved, and section 8 states its contract.

## Non-goals

- Building eBoard (Decided 4).
- **The legacy Halebid flow is not touched**: area "05. Halebid", the eForm "05. Halebid og risikovurdering" (SDK
  `OriginalId` 1412) and `AreaRule.TailBite` (`AreaRule.cs:54`), which 39 tenants use
  (`/home/rene/Documents/workspace/microting/halebid_legacy_tenant_activity.md`). No P6 migration, query or screen
  reads or writes them. Only the new `TailBite*` tables change.
- Moving legacy Halebid cases into the new Halebid, or keeping any Halebid or Kemi rows (Decided 5).
- Roles. P6 is admin only (Decided 2), so part 3's "Leder from part 6" is deferred.
- Any change to chemicals-base.

## Anti-goals

- A tenant that never turns the switch on sees a change in Adhoc, the area-rule screens, the tank tasks or their
  emails.
- Turning the switch on rewrites, renumbers or re-deploys a task.
- One module's screen renames, moves, reorders or deletes an area that another module uses.
- A second place tree in any module.

## Constraints

- No existing tenant may see a change in what it already uses. New behaviour sits behind the switch, off by
  default. Admin only.
- Migrations only in the base. Production tables get new tables only. Halebid's and Kemi's tables may change
  (Decided 5).
- Release order: SDK → BasePn → bases → frontend and service → plugins. SDK, BasePn and chemicals-base are
  unchanged. The host has no code change, only a version bump.
- Integration tests use Testcontainers, never port 3306.

## Today

### Shared areas (part 3)

| What | Where |
|---|---|
| Area | `PropertyLocation` (`Data/Entities/PropertyLocation.cs:33-53`): `PropertyId` (a loose key), `ParentId` (a self FK), `Kind`, `Name` (250), `SortOrder`, `QrCode` (32, nullable, not unique). Index (`PropertyId`, `ParentId`) (`Data/BackendConfigurationPnDbContext.cs:715-719`) |
| Used in | `PropertyLocationModule` (`PropertyLocationModule.cs:30-35`), unique (`PropertyLocationId`, `Module`) (`DbContext:724`) |
| Enums | `PropertyLocationKind { Stable = 1, Room = 2, Outdoor = 3 }`, `LocationModule { Compliance = 1, TailBite = 2, Chemicals = 3, Board = 4 }` (`Const/ComplianceControlEnums.cs:42-56`) |
| Editor | `ComplianceLocationsController` (`Controllers/ComplianceLocationsController.cs:17-47`) behind `ComplianceModuleFilter`. `ComplianceLocationService` reads only areas with a live Compliance row (`Services/ComplianceLocations/ComplianceLocationService.cs:196-198`), creates an area with its Compliance row (`:300-310`), and soft-deletes module-aware (`:317-346`). "Hent gyllebeholdere" reads the Type2 rule names (`:267-298`) |
| Switch | `ComplianceModuleSwitch` reads `BackendConfigurationSettings:ComplianceModuleEnabled` from `PluginConfigurationValues` (`Services/ComplianceModule/ComplianceModuleSwitch.cs`) |

### Halebid (new, `TailBite*`)

| What | Where |
|---|---|
| Place | `TailBiteLocation` (`TailBiteLocation.cs:29-36`): `PropertyId`, `ParentId`, `Name`, `SortOrder`, `QrCode` (required, unique, `DbContext:530-531`) |
| Root | One per property, holding the default rule; made on enable inside `TailBitePropertyLock` (`Services/TailBite/TailBiteSetupService.cs:105-113`); depth counts from it (`OutbreakEvaluator.cs:109-130`) |
| Pointers | `LocationId` on `TailBiteRegistrationLocation`, `TailBiteOccupancy`, `TailBiteRule`, `TailBiteOutbreak`, with no FK. Rules and occupancy have no `PropertyId` (`PropertyOfLocationAsync`, `PropertyOfRuleAsync`, `TailBiteSetupService.cs:459-468`) |
| Names | Siblings unique, else `TailBiteValidationException` (`:494-501`) |
| Readers | 11 files: `TailBiteSetupService` (tree `:163-171`, create `:187-188`, pen range `:209-210`, move `:239-253`, delete `:266-274`), `TailBiteSnapshotLoader`, `TailBiteRegistrationService`, `TailBiteWebQueryService`, `TailBiteOverviewService`, `TailBiteReportsService.Compare`, `TailBiteRowEvaluation`, `TailBiteOutbreakNotifier`, `TailBiteComplianceReportService`, `ComplianceExportTailBiteBuilder`, `NotificationLogService.Overview` |
| Requests | `CreateLocationRequest(int ParentId, …)`, `CreatePenRangeRequest(int ParentId, …)`, `MoveLocationRequest(int NewParentId)` (`Controllers/TailBiteRunner.cs:74-77`) |
| Web, app | `modules/tail-bite/components/tail-bite-locations-page/`; flutter-halebid `proto/tailbite.proto:15`, `TbLocation` (`:39`), ids parsed by `TailBiteGrpcMapper.Id` (`Services/GrpcServices/TailBiteGrpcMapper.cs:47-50`) |

### Kemi (new, flutter-chemistry)

| What | Where |
|---|---|
| Place | `ChemicalLocation` (`ChemicalLocation.cs:34-51`): `PropertyId`, `Name`, `Description`, `PhotoFileName`, `SortOrder`. Flat |
| Pointer | `ChemicalPlacement.LocationId`, a real FK (`ChemicalPlacement.cs:37-40`); stock entries and alert logs hang off placements |
| Rules | A duplicate name gives `ChemicalConflictException` (`Services/ChemicalInventoryService/ChemicalInventoryService.Locations.cs:192-203`); a flat reorder listing every active location once (`:92-134`, `Protos/chemicals.proto:66-70`); archive refused while open placements exist (`:64-65`); permission `ManageLocations` |
| Readers | `ChemicalInventoryService.Locations.cs:107-111`, `.Placements.cs:289`, `:442`, `.Sync.cs:73`, `:97`, `:107`, `ChemicalInventoryService.cs:149-165`, `ChemicalReporting/ChemicalDigestPreviewBuilder.cs:83`, `ChemicalHistoryService.cs:133`; service `Scheduler/Jobs/ChemicalAlertJob.cs:153`, `ChemicalDigestJob.cs:135` |
| Web, app | `modules/chemicals/components/chemical-locations-page/`, `chemical-location-dialog/`; `chemicals.proto` `int32 location_id`, sync since a cursor (`:300-312`) |

### Adhoc (in production)

| What | Where |
|---|---|
| Area | `AdhocArea` (`AdhocArea.cs:29-37`), flat; `AdhocTaskEntity.AreaId` (`AdhocTaskEntity.cs:48-51`) |
| Rules | List, create (silent skip of duplicates), rename, delete, by anyone with a role on the property (`RequirePropertyRoleAsync`, `Services/BackendConfigurationAdhocService/BackendConfigurationAdhocService.Reference.cs:72-81`, `:212-265`; `RequirePropertyRoleForAreaOrThrowNotFoundAsync`, `:305`) |
| Readers | `.Read.cs:319-321`, `:494-496`, `:540-585`; `.Write.cs:56`, `:140`, `:281`, `:314`, `:394`; `LegacyMigration/AdhocLegacyMigrator.cs:85`, `:327-337` |
| Web, app | `Controllers/AdhocController.cs:265-299`, `modules/adhoc/components/adhoc-area-*-modal/`; `adhoc.proto:33` `ListAreas`, `AreaRef` (`:338`) |

### Tank tasks (in production)

| What | Where |
|---|---|
| Tank | One `AreaRule` per tank in "03. Flydelag" (Type2, `BackendConfigurationSeedAreas.cs:130-145`); name per language in `AreaRuleTranslation`; `Alarm`, `Type` (`AreaRule.cs:48-50`) set on create (`Infrastructure/Helpers/BackendConfigurationAreaRulesServiceHelper.cs:113-123`) |
| Fresh deploy | `CreatePlanningType2` (`Infrastructure/Helpers/BackendConfigurationAreaRulePlanningsServiceHelper.cs:1326-1530`) writes, from the translations: an SDK folder named after the tank (`:1332-1344`); a name tag found or created by the Danish name, shared by same-named tanks (`:1401-1417`); `PlanningNameTranslation` da "<navn>: Flydelag", en "<navn>: Floating layer", de "<navn>: Schwimmende Ebene" (`:1426-1452`); `ReportGroupPlanningTagId` = the name tag (`:1471`); `AreaRulePlanningTag` rows, one for the name tag (`:1519-1525`); then `PairItemWithSiteHelper.Pair` |
| Device | `Pair` (`Infrastructure/PairItemWithSiteHelper.cs:47-405`) retracts each site's open case (`:95-121`), builds the label and push title from the planning name (`:235-250`, `:366-368`), and calls `CaseCreate` (`:375`). It skips a site whose round is done (`:123-148`) and recomputes the dates from `StartDate` (`:150-232`) |
| Rename in the area-rule screen | `PUT area-rules` → `BackendConfigurationAreaRulesService.Update` (`Services/BackendConfigurationAreaRulesService/BackendConfigurationAreaRulesService.cs:446-565`) writes the `AreaRule` row, deletes the SDK entity item if `GroupItemId` is set (`:503-507`), and writes `AreaRuleTranslation` per language (`:511-536`). It writes no folder, planning name or tag, and off → on reuses the folder (`:564-566`). So today a rename never reaches the worker on an existing planning |
| Redeploy today | "Rename the planning, then `Pair`" already runs on a task wizard edit (`Services/BackendConfigurationTaskWizardService/BackendConfigurationTaskWizardService.cs:1150-1196`) and on an area-rule planning update with added sites (`BackendConfigurationAreaRulePlanningsServiceHelper.cs:934-940`) |

### eBoard

Not built. The only trace is `LocationModule.Board = 4`. The calendar's `CalendarBoard` is unrelated.

## Approaches

- **Halebid and Kemi:** point straight at `PropertyLocations`; no move (Decided 5, 6).
- **Adhoc and tanks:** a link table per module, because repointing or adding columns would change production rows,
  and a link keeps every id and makes the switch lossless.
- **Halebid's root** *(my call)*: a real area of kind `PropertyRoot` beside the tree.

  | Option | Verdict |
  |---|---|
  | Virtual id 0 | Fails: rules and occupancy have no `PropertyId`, and the new FKs cannot point at 0 |
  | The root as the parent of the shared tree | Fails: no Halebid stable could be shared with another module |
  | A real area beside the tree | Chosen: it works, at the cost of re-parenting top-level areas in Halebid's snapshot |
- **Kemi's order** *(my call)*: Kemi's own flat order in its detail table, because the shared order is per parent,
  and a Kemi reorder must not reorder areas other modules use (Decided 9).

## Design

### 1. Data (base migrations, eform-backendconfiguration-base)

**Enums** (no DDL): `LocationModule` gains `Adhoc = 5` and `TankTasks = 6`, and `Board = 4` stays reserved.
`PropertyLocationKind` gains `PropertyRoot = 4`.

**6a `SharedAreasHalebid`** (deletes rows)

- Empty every `TailBite*` table and its version table. Halebid is then "not set up" on every property. Photo
  objects in S3 are orphaned, which is accepted.
- Drop `TailBiteLocations` and `TailBiteLocationVersions`.
- On `TailBiteRegistrationLocations`, `TailBiteOccupancies`, `TailBiteRules` and `TailBiteOutbreaks` (and their
  versions), replace `LocationId` with `PropertyLocationId`, an FK to `PropertyLocations` (restrict).
- A unique index on `PropertyLocations.QrCode` *(my call)*. Part 3 never writes it, and MySQL allows many NULLs.

**6b `SharedAreasKemi`** (deletes rows)

- Empty `ChemicalAlertLogs`, `ChemicalStockEntries` and `ChemicalPlacements` (and their versions). Settings,
  permissions and the register copy stay.
- Drop `ChemicalLocations` and its versions. On `ChemicalPlacements`, replace `LocationId` with
  `PropertyLocationId` (FK, restrict), and keep the index with `RemovedAt`.
- New `ChemicalPlaceDetails`: `PropertyLocationId` (unique, FK), `Description`, `PhotoFileName` (255), `SortOrder`.

**6c `SharedAreasAdhocAndTanks`** (adds tables only)

- `AdhocAreaPlaces`: `AdhocAreaId` (unique, FK), `PropertyLocationId` (unique, FK).
- `AreaRulePlaces`: `AreaRuleId` (unique, FK), `PropertyLocationId` (unique, FK).
- `SharedAreaSwitchRuns`: `StartedAt`, `FinishedAt`, `StartedByUserId`, `Linked`, `Created`, `Failed`, `ErrorText`.

Every new table has a version table. The code no longer has `TailBiteLocation` or `ChemicalLocation`.

### 2. Rules for shared areas

- **Used in.** A live `PropertyLocationModule` row means "this module shows this area and may point at it".
- **Closed upward** *(my call)*. A module row on an area implies the same row on every ancestor. Removing it is
  refused while a descendant keeps it.
- **A module's own screen** (Halebid's locations page, Kemi's page and app, Adhoc's area dialogs) has full power
  over areas only it uses. On an area another module also uses, it can only untick it. Rename, move and delete of
  a shared area happen in "Compliance (ny)" › "Områder", by an admin (Decided 9). Proposed screen text: "Området
  bruges også i <modul>. Omdøb eller slet det under Compliance (ny) › Områder." *My call:* without "Compliance
  (ny)", a shared area can then only be unticked. This can only happen between Halebid and Kemi, because Adhoc and
  tanks share nothing without the switch.
- **Unticking is refused while the module still points at the area:** Compliance — live control links (part 3's
  close path); Halebid — a live rule, open outbreak, occupancy or registration; Kemi — an open placement; Adhoc — a
  live or archived task on the twin; tanks — a live linked rule.
- **Same name, same area** (Decided 10). Sibling names are unique, case-insensitively, across modules (`PropertyRoot`
  rows excepted). A create whose name a sibling has, where the module does not use that sibling yet, adds the
  module's row to that sibling. A name the module already uses gets today's answer: Halebid's
  `TailBiteValidationException`, Kemi's `ChemicalConflictException`, Adhoc's silent skip.
- **Kind** for areas created outside "Områder" *(my call)*: Halebid's top level `Stable`, deeper `Room`; Kemi and
  Adhoc `Room`; a tank `Outdoor`.

### 3. The areas editor and the switch (p6s1, the switch live in 6c)

Part 3's dialog (`modules/compliance-module/components/locations-dialog/`) under "Planlægning" › "Områder" grows,
behind `ComplianceModuleFilter`, `[Authorize(Roles = EformRole.Admin)]` and the existing guards:

```
Områder · Stensgård                                    [+ Nyt område]
Område               Type       Bruges i
▾ Stald 1            Stald      Compliance · Halebid · Kemi
    Sektion A        Rum        Halebid
    Kemirum          Rum        Kemi · Adhoc
  Værksted           Rum        Adhoc
  Gyllebeholder 2    Udendørs   Compliance · Flydelag
```

- It shows every live area apart from `PropertyRoot`, with a "Bruges i" multi-select. It hides Halebid without a
  `TailBiteProperties` row, Adhoc and Flydelag while the switch is off, and eBoard. Rename, move and delete apply to
  every module. A tank area asks first (section 6).
- `GetComplianceLocationsAsync` (`:187`) stays as it is. The whole-tree read is a new method.

**The switch** *(name and copy are my call)*. 6a ships only the setting and its read (always off, no screen). 6c
adds the screen, the preview, the run and the hooks.

- Setting: `BackendConfigurationSettings:SharedAreasAdhocAndTanksEnabled`, read like `ComplianceModuleSwitch`
  (missing means off). Effective only while `ComplianceModuleEnabled` is on. Flipped only by an admin, under
  "Compliance (ny)" › "Indstillinger" › "Fælles områder".
- Copy: toggle "Brug fælles områder i Adhoc og flydelag"; help "Adhoc-områder og gyllebeholdere bliver til
  ejendommens fælles områder. Eksisterende opgaver beholder deres område og navn."; on "Slå fælles områder til?"
  with a preview per property ("3 områder knyttes til eksisterende, 2 oprettes"), "Annullér" / "Slå til"; off
  "Slå fælles områder fra? Områder og opgaver bliver, som de er.", "Annullér" / "Slå fra". After a run, the
  setting shows "Senest slået til <dato>: <n> knyttet, <m> oprettet".
- **Off is lossless.** Off stops the picker, the hooks and the name sync. Links and areas stay, and Adhoc and tanks
  keep their own rows as the truth. Turning it on again links only what is still unlinked.

### 4. Halebid (p6s2)

- **Root** *(my call)*. Enable (`TailBiteSetupService.cs:105-113`, inside `TailBitePropertyLock` as today) creates a
  `PropertyLocation` of kind `PropertyRoot`, with `ParentId` NULL, the property's name, a QR code and only a
  `TailBite` row, plus the default rule. The root is found by its kind, and the lock prevents a second one. It
  cannot be moved or deleted. Other modules never see it.
- **Tree.** The tree is the root plus the live areas with a `TailBite` row. The snapshot loader and the tree read
  give every top-level Halebid area the root as its parent, so `OutbreakEvaluator` is unchanged. A `ParentId` or
  `NewParentId` equal to the root is stored as NULL, so request shapes (`TailBiteRunner.cs:74-77`) stay.
- **Pointers.** The four tables use `PropertyLocationId` with an FK. `PropertyOfLocationAsync` and
  `PropertyOfRuleAsync` read `PropertyLocations`.
- **Writes** follow section 2. Create and pen range add the `TailBite` row and a QR code. A same-name link gets a QR
  code if it has none. Delete removes the `TailBite` row, then runs part 3's module-aware soft delete
  (`ComplianceLocationService.cs:317-346`, moved into a shared helper). The depth checks (`:239-253`) and the name
  rule (`:494-501`) stay.
- **Readers.** The 11 files read "areas with a live `TailBite` row".

### 5. Kemi (p6s5)

- **Places.** Kemi's places are the live areas with a `Chemicals` row and a live `ChemicalPlaceDetails` row. Create
  adds the area (top level, `Room`), the module row and the details row in one transaction, or links a same-named
  sibling. Rename and archive apply to areas only Kemi uses. Archive keeps today's open-placement refusal, then
  removes the module and details rows, and the area goes only if no module keeps it. On a shared area, Kemi can
  only untick, under the same refusal.
- **Placements** point at `PropertyLocationId`. A move keeps its rule (same property, a live Kemi place).
- **Order** *(my call)*. Kemi's list is ordered by `ChemicalPlaceDetails.SortOrder`. `ReorderLocationsAsync`
  (`:92-134`) keeps its contract and writes only that column, never `PropertyLocation.SortOrder`. Nesting shows
  only as a path ("Stald 1 › Kemirum"). An area that gets the Kemi row in "Områder" is placed last.
- **Sync.** A change on the area, its `Chemicals` row or its details row counts as a location change.
- **Service.** `ChemicalAlertJob.cs:153` and `ChemicalDigestJob.cs:135` join `PropertyLocations` and use Kemi's
  order.

### 6. Tank tasks (p6s3)

**Switch-on, per property.** For each live Type2 `AreaRule` without a link, take its first non-empty translation
(as `OfferedTankNamesAsync`, `:267-298`). Find a live top-level outdoor area of that name, or create one, then add
the `TankTasks` row and link. Nothing on the rule, its planning, tags, folder or cases is written. When two rules
on a property share a name, the second area is named "<navn> (2)".

**While on.** A tank made in today's screen gets its area and link right after create
(`BackendConfigurationAreaRulesServiceHelper.cs:113-123`). A deleted tank loses its link, and the area stays if
another module uses it. Ticking "Flydelag" on an outdoor area in "Områder" creates the tank through today's create
path, which needs area 3 on the property. While the switch is off, each hook is one setting read and nothing else.

**Names both ways, reaching workers at once** (Decided 11). This is a deliberate exception to "workers see no
change". It happens only on a switched-on tenant that renames a tank. With the switch off, both screens write
exactly what they write today.

- **"Områder" → task.** Renaming a tank area first asks: "Opgaven '<navn>' omdøbes også for medarbejderne",
  "Annullér" / "Omdøb". Only tank areas ask. On "Omdøb", one request does three things. It renames the area. It
  runs today's `Update` (`:446-565`) as for a name-only edit (current `TypeSpecificFields`, no `EformName`, every
  live translation set to the new name), so the rule rows match a rename in the old screen. Then it runs "rename
  for workers".
- **Task → "Områder".** After `Update` saves, a hook renames the linked area to the first non-empty translation
  (a collision gives "<navn> (2)") and runs "rename for workers". The old screen shows no warning. A marker stops
  the two directions from calling each other in a loop.

**Rename for workers** *(details are my call)* writes what a fresh deploy would, on the existing planning:

1. **Folder.** `core.FolderUpdate(arp.FolderId, <translations>, <parent>)`, the call already used in
   `BackendConfigurationPropertiesServiceHelper.cs:296`, `:613`.
2. **Planning names.** The da, en and de `PlanningNameTranslation` rows are updated or created with the suffixes
   from `:1426-1452`.
3. **Name tag.** A tag is found or created by the new Danish name (`:1401-1417`), and
   `ReportGroupPlanningTagId` and the rule planning's `AreaRulePlanningTag` are pointed at it. The old tag is never
   renamed, because a same-named tank on another property may use it.
4. **Device.** For an active tank, `PairItemWithSiteHelper.Pair` runs on the planning's live sites, the call the
   wizard edit already makes. Each open case is retracted and redeployed with the new label and push title. A site
   whose round is done gets the new name with its next round. An inactive tank gets steps 1 to 3 only.

**Cost.** Each site takes 4 SDK calls: a case lookup and a `ReadeForm`, which are local reads, plus `CaseDelete` and
`CaseCreate`, which go to Microting's API. The folder update adds 1 call, which also goes to Microting's API. For 2 to
10 workers that is **9 to 41 calls**, 5 to 21 of them to Microting's API, run in the request as a wizard edit does.
Side effects, the same as a wizard edit today:

- a worker's unsent answers on the open round are lost;
- a push is sent if `PushMessageOnDeployment` is set;
- `Pair` rewrites the dates to their first-deploy values.

Done cases and existing Compliance rows keep their name, and reports group the tank under the new tag.

### 7. Adhoc (p6s4)

**Switch-on, per property.** For each live `AdhocArea` without a link, find or create a top-level area of that name
(`Room`), add the `Adhoc` row, and link. `AdhocTaskEntity.AreaId` is not touched.

**While on.** `ListAreas` (`.Reference.cs:72-81`) returns the twins of areas used in Adhoc, in tree order, with the
same shape and ids. An area that gets the Adhoc row in "Områder" gets its twin at once. Create, rename and delete
keep their permission (anyone with a role on the property, `RequirePropertyRoleAsync`) and follow section 2. On a
shared area, rename is refused and delete means untick. The web picker shows nesting as a path.

**While off.** Nothing above runs. Twins made while it was on are ordinary `AdhocArea` rows.

### 8. eBoard (prepared only)

`Board = 4` stays reserved and hidden. Contract for the later phase: eBoard reads areas through the shared "areas
used in module M" query, owns no place table, points at `PropertyLocation.Id` with an FK, and follows section 2.

## API

| Endpoint (admin, `ComplianceModuleFilter`) | Purpose |
|---|---|
| `GET properties/{id}/shared-locations` | Whole tree with "Bruges i" and the allowed modules |
| `PUT shared-locations/{id}/modules` | Set an area's modules |
| `PUT shared-locations/{id}` | Rename or move; a tank area needs `confirmTaskRename` |
| `GET/PUT shared-areas/switch`, `GET shared-areas/switch/preview`, `GET shared-areas/switch-runs` | The switch (6c) |

Halebid's and Kemi's routes and RPCs keep their names. `ChemicalLocationItem` gains `path` and `parent_id`. The
Adhoc and area-rule routes are unchanged.

## Apps and background service

- **flutter-halebid and flutter-chemistry.** Ids are area ids, with no compatibility layer for old builds. Each
  app ships with its server release (6a, 6b) and wipes its local place data on upgrade: Halebid drops its tree,
  recent places and outbox, and Kemi drops its inventory and resets its sync cursor. Both offer only "untick" on
  shared areas. Kemi also shows `path`. Halebid sends the root with an empty `parent_id`.
- **flutter-adhoc.** No change. A contract test runs the current mapper against twin-backed `ListAreas`.
- **Service.** Only the two Kemi jobs change. There is no new job.

## Order and release

| Release | Base | Service | Plugin | Apps |
|---|---|---|---|---|
| **6a** p6s1 + p6s2 | enum values + `SharedAreasHalebid` (deletes Halebid rows) | bump | Halebid on shared areas; "Områder" tree; setting read | flutter-halebid |
| **6b** p6s5 | `SharedAreasKemi` (deletes Kemi rows) | Kemi jobs | Kemi on shared areas | flutter-chemistry |
| **6c** p6s3 + p6s4 | `SharedAreasAdhocAndTanks` (adds tables only) | bump | switch screen, links, hooks, name sync | — |

Each release runs the cascade (base NuGet → service and host bump → plugin → app) and ships its plugin, base and
app together, with the production modules last.

## Tests

### Baseline: switched-off tenants see no change

- Recorded output, before and after, with the switch off (and with it on but `ComplianceModuleEnabled` off): Adhoc
  `ListAreas`, create, rename, delete, list and filters (REST and gRPC); the area-rule screens for area 3; tank
  create, rename and delete, with their rows and no SDK call beyond today's.
- An interceptor proves the only new query is the setting read.
- Legacy Halebid: a seeded area 5 rule with `AreaRule.TailBite`, its planning and an eForm 1412 case are unchanged
  by both migrations and by the new Halebid code.

### Per step

| Step | Base | Unit | Integration | Jest | Playwright | Service | App | Proves |
|---|---|---|---|---|---|---|---|---|
| p6s1 | 1 | 2 | 9 | 16 | 5 | – | – | Enum values; whole tree without the root; "Bruges i" closed upward; untick refusals per module; setting read (missing means off, needs the module); admin and 404 gating |
| p6s2 | 5 | 5 | 18 | 15 | – | – | 4 | Migration empties and drops, new FKs, unique QR; root on enable under the lock; property lookups via the root; root as parent in requests; snapshot re-parenting (unit); same-name link gets a QR; shared areas only untick. App: wipe on upgrade, root parent, QR scan |
| p6s3 | 5 | 20 | 32 | 13 | 4 | – | – | Switch preview, run, rerun, off lossless; switch-on writes nothing on the rule (row hash incl. tags, folders, cases); "Områder" rule rows equal `PUT area-rules`; another property's same-named tag untouched; redeployed label equals a fresh deploy's; done round not redeployed; inactive tank gets names only; no loop; the warning only on tank areas |
| p6s4 | 4 | 2 | 17 | 13 | 3 | – | 2 | Switch run and off lossless for Adhoc; every `AreaId` kept; `ListAreas` shape and ids; rename refused and delete as untick on shared areas; twins kept after off; app mapper contract |
| p6s5 | 5 | 1 | 14 | 13 | – | 6 | 4 | Migration repoints placements; details table; same-name link versus the conflict among Kemi's own places; reorder writes only Kemi's order; archive refusal from both screens; sync sees changes made in "Områder"; job names and order (service). App: re-keyed store, cursor reset, `path` |
| **Total** | **20** | **30** | **90** | **70** | **12** | **6** | **10** | **238** |

## Risks to existing tenants

| Risk | Guard (test) |
|---|---|
| Legacy Halebid touched | Legacy-flow test over both migrations |
| Halebid or Kemi rows deleted | Accepted (Decided 5); migration tests check only `TailBite*` and Kemi inventory rows go |
| A plugin older than its base | One release per base; cascade order |
| Hooks fire with the switch off | Interceptor test |
| "Områder" rename writes other rule rows | Diff test against `PUT area-rules` |
| A tank rename loses unsent answers or sends a push | As a wizard edit; only after "Omdøb" or an old-screen rename with the switch on; redeploy test |
| Another property's same-named tank relabelled | Tag never renamed; same-name tag test |
| SDK calls in the request | 9 to 41 per rename (2 to 10 workers); redeploy test counts the calls |
| Twin names drift | One writer per direction; a test per write path |
| Part 3 code meets the new enum values | Test that the Compliance tree ignores them |
| The unique `QrCode` index fails | Migration test with NULLs |

## Gaps, rulings and open questions

### Gaps found in today's code

1. A rename in the area-rule screen never reaches the worker on an existing planning (see "Today", tank tasks). P6
   changes this only on switched-on tenants (Decided 11).
2. `PropertyLocations.QrCode` was not unique in part 3.

### Rulings

Each ruling is marked *(my call)* where it is made.

### Open questions

None.

## Decided by René

1. Q3: one shared list of areas per property, "Fælles for alle moduler, hvert modul slås til for sig" (part 3 spec
   `:472-479`).
2. Roles deferred: admin only (19 December).
3. A design with no open questions after the builder check counts as approved (19 December).
4. eBoard: prepare only; it is designed and built in its own later phase (20 December) → section 8.
5. Halebid and Kemi are not deployed at any customer: no move, rebuilt on the shared areas, old tables and columns
   dropped, test rows lost. The legacy "05. Halebid" flow stays untouched (20 December) → sections 1, 4.
6. Kemi is fully replaced: placements point at `PropertyLocations`, and description and photo go into a new table
   (20 December) → section 5. Kemi's order was left to Claude, and is a ruling (section 5).
7. Apps change freely and ship with their server release, with no compatibility layer (20 December) → "Apps".
8. One switch for Adhoc and tank tasks, admin only, in "Compliance (ny)", only with the module on, and off lossless
   (20 December) → section 3.
9. A module's own screen keeps full power over areas only it uses. A shared area is only unticked there, and is
   renamed or deleted in "Områder" by an admin (20 December) → section 2.
10. The same name links to the same area (20 December) → section 2.
11. Tank names are synced both ways, and a rename reaches workers at once (planning name, name tag, device as on a
    fresh deploy), only with the switch on. "Områder" warns "Opgaven '<navn>' omdøbes også for medarbejderne",
    "Annullér" / "Omdøb". This is a deliberate exception to "workers see no change" (20 December) → section 6.
