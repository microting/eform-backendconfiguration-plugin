# Ejendomme under Compliance (ny): design (phase 7)

Status: decided (25 December, roadmap step N1). Every question for this phase has been answered by René (E1-E8, X1,
X7 and the follow-up rulings). This spec writes those rulings down as a build plan. It does not reopen any of them.
Builds on
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-20-compliance-shared-areas-all-modules-design.md`
("the 6 spec") and
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-21-compliance-area-types-design.md`
("the area types spec"). The designer's divergence list for this phase and phase 8 is
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-divergences-for-niels.md`.
Phase 8 (Medarbejdere) is
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`.

## Hard rule

**No existing tenant may see any change in what they already use.** Everything new sits behind the Compliance (ny)
module (`ComplianceModuleEnabled`) and is admin only:

- API: every new controller has `[Authorize(Roles = EformRole.Admin)]` and `[ServiceFilter(typeof(ComplianceModuleFilter))]`
  and lives under `api/backend-configuration-pn/compliance-module`, like
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/Controllers/AreaTypesController.cs`.
- Angular: new routes sit in
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module/compliance-module.routing.ts`
  behind `AuthGuard`, `IsAdminGuard` and `complianceModuleGuard`; new tabs go into
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module/components/module-tabs/module-tabs.component.ts`.
  No new menu row (E8).
- The old Administration › Ejendomme page, its create, edit and delete dialogs and the old endpoints behave exactly as
  today. The legacy Halebid path ("05. Halebid", `AreaRule.TailBite`) is never touched.
- Base columns added for this phase are nullable and are written only by the new pages.

## Sources

All decisions come from the N1 analysis inputs (kept outside the repo): the Ejendomme analysis, René's answers, the
roadmap with its `resolved` follow-ups, the code review, and the screen and flow diffs. Step ids (R5, N3 …) are the
roadmap ids; answer ids (E1, X7 …) are René's rulings.

## Rulings this phase builds on

| Id | Ruling | What it means here |
|----|--------|--------------------|
| X1 | Finish P6 first. | Phase 7 starts after R15 (6b Kemi), R4 and R14 (6c Adhoc and tanks). The matrix and card get the Adhoc column without rework. |
| E1 | Keep T1: areas keep their own names, type defaults are copied once; add a Betegnelse helper. | No live link from type to area. No "afviger", no "Brug standard", closing a type ends no area, area 1 is never renamed when area 2 is added. |
| E2 | Compliance stays a "Bruges i" tick. | Columns: Compliance (first), Halebid; Adhoc after 6c; eBoard only with EB2. |
| E3 | Close with `ClosedAt`; delete only for mistakes; bulk never closes live controls. | "Afslut", "Afsluttede (n)", "Genåbn"; matrix untick refuses per cell; a cell with 2+ areas asks which one. |
| E4 | New properties get a structured address; Name is prefilled from it and editable; old rows untouched; Ejer stored. | `Street`, `ZipCode`, `City`, `OwnerName` on Property. Ejer is a plain editable field that a CVR lookup may prefill. |
| E5 | Postpone import. | No "Importér ejendomme", no "Kilde" column, no "Ny" tag. `Source` is stored anyway (N2). R8 is parked. |
| E6 | Separate page under Compliance (ny). | New routes; the old page is not touched. |
| E7 | Matrix counts typed top-level areas with a "+n uden type" hint; the draft lives in the browser. | `sessionStorage` draft; apply sends the expected count; the server re-checks. |
| E8 | Stay under Compliance (ny) until the module stops being opt-in. | Module tabs only. |
| X7 (follow-up) | Delete stays on the old page; a deleted property's areas are soft-deleted as today; retry and a start-up sweep are added. | No "Slet ejendom" on the new page. R3b (phase 6d) makes the clean-up retryable. `ClosedAt` is only for areas on live properties. |

## Prerequisites from phase 6 (not part of this spec, listed so the order is clear)

- **R2** (6f): per-kind defaults and colour, the `\s - _ .` name key (only after a collision check), the
  "n navne · Bruges på n ejendomme" line, the bulk module ticks endpoint, and the **Betegnelse helper** on top of
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module/components/locations-tree/area-name-suggestion.ts`.
  N3 reuses the helper.
- **F1T + F1** (SDK) then **N2** (base release A, one migration): `PropertyLocation.ClosedAt` (datetime, null),
  `PropertyLocation.ClosedByUserId` (int, null), and on `Property`: `Street`, `ZipCode`, `City`, `OwnerName`, `Source`
  (all nullable). N2 also carries the F1 SDK version (Day unit and the empty Team tables) through the pre-approved
  cascade: BasePn, every base, both hosts, then the plugins.
- **R3** (6d): close and reopen on one shared `SharedAreaStore.LiveAndOpen(db, propertyId, module?)` query that also
  requires a live property. Every area reader moves onto it in the same release (Compliance rollout and status,
  Halebid including `TailBiteAreas` mapping `ClosedAt` to Removed for the app, Kemi, Adhoc). Also the type count and
  delete rules for closed areas (EJ-9).
- **R3b** (6d): the property clean-up runs before the irreversible steps (or in `finally`); an idempotent sweep at
  release and plugin start-up runs `PropertyDeletedAsync` for every removed property that still has live rows. The
  sweep soft-deletes areas, as `DeletePlacesAsync` has done since ef8ea77bb (X7).
- **R15, R4, R14**: P6 6b and 6c.

Phase 7 never adds a migration of its own: everything it stores arrives with N2.

## Step N8 (7a): test base for the new pages

**Goal.** A safety net before any new screen ships: prove the module-off tenant and the old pages are unchanged.

**Tests (Playwright, CI).**
- Module off: the Compliance (ny) menu link is absent; direct navigation to `compliance/properties`,
  `compliance/properties/:id` and `compliance/properties/setup` is refused by the guard; the new API answers 404
  (`ComplianceModuleFilter`).
- Module on: the old Administration › Ejendomme list, the create, edit and delete dialogs and their requests look and
  behave as before (screenshot baseline plus a request-shape check on create and update).
- CI screenshots of every new page against the Skallen mockups, uploaded as artifacts so the diffs can be compared
  before merge. Expected differences are the ones in the divergence list.

Integration tests that need a database run in CI (local runs would hit the developer's database on port 3306).
Playwright specs follow the fail-fast rules in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/CLAUDE.md` (explicit timeouts,
`waitForApiResponse`, no sleeps, no retries); this holds for every Playwright test in this spec and in phase 8.

## Step R5 (7a): Ejendomme › Opsætning matrix, read-only

**Deps.** R1, R3, R14.

**Screen.** Sub-view "Opsætning" of the new Ejendomme tab (route `properties/setup`). Rows: live properties. Columns:
open, live area types grouped Stalde / Rum / Udendørs, in type sort order. A cell is a number (0 shows empty).
Each row ends with "+n uden type" when the property has open areas without a type or nested below a typed area, so
nothing looks lost. Header text: "Navnene kommer fra Compliance (ny) › Områder." No eBoard column (EB2). No edit
controls in R5.

**What a cell counts (E7).** Open, live `PropertyLocation` rows with `AreaTypeId = type` whose parent is null, the
Halebid `PropertyRoot`, or not live, on live properties, read through `LiveAndOpen`. Nested areas (sections, pens)
and untyped areas (made by Halebid or Kemi) are not columns; they are the "+n uden type".

**API.**
- `GET compliance-module/area-matrix` →
  `{ types: [{ id, name, kind, colour, sortOrder }], rows: [{ propertyId, name, address, cells: { [typeId]: count }, untypedCount }] }`.
  Paged by property when the tenant has more than 200 properties (`page`, `pageSize`, `search`).

**Data.** None new.

**Tests.** Integration: counting rules (top level, PropertyRoot parent, removed parent, closed area excluded,
deleted property excluded, untyped counted in `untypedCount`). Playwright: grouping, empty cells, "+n uden type",
module-off 404.

## Step N3 (7b): matrix bulk apply with a browser draft and a shared "Godkend og overfør"

**Deps.** R5, R3, R2.

**Screen.**
- Cells become editable: tick or number. Column header sets every shown row; "Kopiér række" copies one row to all
  shown rows.
- The draft lives in `sessionStorage`, keyed by user and tenant (E7). The toolbar shows "+n · −m i kladden" and
  "Fortryd ændringer". Text: "Ændringerne er en kladde, indtil du trykker Godkend og overfør."
- A cell with count 2 or more is not cleared with one click (E3). It opens a small list of that type's areas on the
  property ("Slagtesvin", "Slagtesvin 2") with "Afslut" per area.
- Adding to a cell with count n makes "<type> n+1" through the Betegnelse helper. The first area is never renamed to
  "… 1" (E1).
- **Shared component** `ComplianceApproveTransferDialogComponent` ("Godkend og overfør"): lists the diff, then the
  result per cell. Phase 8 (R12) reuses it for Funktioner.

**API.**
- `PUT compliance-module/area-matrix` with
  `{ changes: [{ propertyId, typeId, targetCount, expectedCount, closeLocationIds?: [int] }] }` →
  `{ added, closed, refused: [{ propertyId, typeId, reason, detail }] }`.
- Server rules: one transaction per property, under the same property lock that single area writes take. For each
  cell, re-read the count; if it differs from `expectedCount`, refuse with `CountChanged`. Adds go through
  `CreateFromTypeAsync` (type defaults copied once, name from the Betegnelse helper). Closes go through R3's close
  and **never** pass `closeControls`: a cell whose area has live controls, an open Halebid outbreak or live Kemi
  placements is refused with `HasLiveControls`, `OpenOutbreak` or `LiveChemicals`, and named in the result. When
  `targetCount` is below the count and the count is 2 or more, `closeLocationIds` must name which areas to close,
  else `ChooseArea`.
- New-Halebid areas are touched only through the Halebid lock, as single writes do today.

**Data.** None new.

**Flow ("Godkend og overfør").** Edit cells → draft in the browser → a cell with 2+ asks which area → Godkend og
overfør → server re-checks each cell → create from type / close via R3 → result per cell ("Overført: 2 tilføjet,
0 afsluttet. Afvist: Vaskehal på … har 2 aktive kontroller").

**Tests.** Unit: draft reducer (column set, row copy, undo). Integration: add names "<type> 2" and never renames
area 1; untick with live controls refused; untick with an open outbreak refused; `CountChanged`; `ChooseArea`; one
property failing does not roll back another. Playwright: draft survives reload in the same tab, is gone in a new
session, result dialog names refused cells.

## Step R6 (7c): property card under Compliance (ny)

**Deps.** R3, R14.

**Screen.** Route `properties/:id`. Breadcrumb "Compliance (ny) › Ejendomme › ‹navn›", "Redigér stamdata" (opens
R7's dialog), the CHR / CVR / Ejer line. Tabs:

1. **Stalde og områder.** The property's open areas as a tree (nested areas indented under their stable). Each row:
   the area's own name, the type as a small label with its colour, the kind, and the "Bruges i" ticks Compliance,
   Halebid (Adhoc after 6c). Bulk select with "+ / − ‹modul›" through the per-row rules (R2's bulk ticks endpoint).
   "Afslut" per row: asks to close live controls first ("Farestald har 3 aktive kontroller. Afslut dem først?"),
   refuses an open outbreak or live Kemi; closing a parent closes its subtree. "Afsluttede (n)" lists closed areas with
   "Afsluttet ‹dato›" and "Genåbn" (refused while the type is closed). Areas are not added here; the empty state says
   "Ingen områder endnu. Sæt dem op i Compliance (ny) › Ejendomme › Opsætning."
2. **Medarbejdere.** Read-only list from `PropertyWorkers` (name, phone, groups). Initialer and Rolle columns appear
   after N4 / R9. Text links to Compliance (ny) › Medarbejdere.
3. **Kontroller.** A summary of the property's Compliance (ny) Program rollouts ("Kontrolplan: 6 · Miljøteknologi: …")
   with "Åbn Program" and "Åbn Status".
4. **Stamdata.** Read-only: address (structured if set, else the free `Address`), CHR, CVR, Ejer. No "Kilde" (E5).

Not built: eBoard tab (EB5), Udstyr tab (no such module in this plugin), "afviger" / "Brug standard" (E1), "Kopiér
områder fra en anden ejendom". The "Klar til drift: n af 6" checklist comes with N5 (phase 8).

**API.**
- `GET compliance-module/properties/{id}/card` → header, stamdata and tab counts.
- `GET compliance-module/properties/{id}/card/areas?closed=false|true` → tree rows with type, colour, kind, modules,
  `closedAt`, `canReopen`. Reads `LiveAndOpen` (or the closed set).
- `GET compliance-module/properties/{id}/card/workers` → read-only list.
- `GET compliance-module/properties/{id}/card/controls` → rollout summary.
- Close and reopen use R3's endpoints (`PUT compliance-module/shared-locations/{id}/close` with `{ closeControls }`,
  `PUT compliance-module/shared-locations/{id}/reopen`); module ticks use R2's bulk endpoint.

**Data.** None new (ClosedAt from N2).

**Flow ("Afslut og genåbn område").** Afslut → open controls? → ask to close them first (or cancel) → open outbreak or
Kemi? → refused → `ClosedAt` set → hidden in every picker → shown under "Afsluttede (n)" with "Genåbn".

**Tests.** Unit: tree builder with a PropertyRoot and a removed parent. Integration: close with and without
`closeControls`, outbreak and Kemi refusals, subtree close, reopen refused while the type is closed, a closed area
disappears from the Compliance rollout, Halebid, Kemi and Adhoc pickers. Playwright: tabs, "Afsluttede (n)",
module-off 404.

## Step R7 (7d): property overview, structured address and Ejer in a new dialog

**Deps.** N2, R14.

**Screen ("Ejendomme › Oversigt").** New module tab "Ejendomme" (route `properties`). Search "Søg adresse, CHR eller
CVR" (also matches Navn and Ejer), "Alle postnumre (n)" filter from the distinct ZipCodes, "Viser x af y". Columns:
Ejendom (Name; the free Address under it when it differs, so an old farm name can stand above its address),
Postnr. og by (structured, else "–"), Områder (up to five type colour dots and the count of open typed areas, or
"+ Tilføj områder" linking to Opsætning), CHR-nr., CVR-nr., Ejer (organisation), edit icon. Empty state: "Der er ingen
ejendomme endnu. Brug Ny ejendom." Not built: "Importér ejendomme", "Kilde", the "Ny" tag (E5); the "n af 6" / "Klar"
tag comes with N5.

**Dialog ("Ny ejendom" / "Redigér ejendom").** Vej og nr.*, Postnr.* (By filled from a static Danish postcode table),
By*, CVR-nr. (valgfrit), CHR-nr. (valgfrit), Ejer (organisation), Navn (prefilled with "‹vej og nr.›, ‹postnr.› ‹by›",
editable). When a CVR is typed and Ejer is empty, the dialog asks the CVR lookup and prefills Ejer ("Henter ejer fra
CVR … (gem virker også uden)"). In Redigér, Navn follows the address only while it still equals the old address
line. No "Slet ejendom" (X7) and no "Fra M6-CRM".

**API.**
- `GET compliance-module/properties?search=&zip=&page=&pageSize=` →
  `{ total, zipCodes: [{ zip, city, count }], items: [{ id, name, address, street, zipCode, city, chr, cvr, ownerName, openTypedAreaCount, typeColours: [≤5] }] }`.
- `POST compliance-module/properties` and `PUT compliance-module/properties/{id}`: write Street, ZipCode, City,
  OwnerName, stamp `Source` on create, mirror the address into the legacy `Address` string ("Vej og nr., Postnr.
  By") so every old reader (search, CHR reports, PlanningTag) keeps working, and call the same create helper as the
  old page (folders, entity groups, PlanningTag). When Name equals Address the PlanningTag is "0. ‹Name›", not the
  doubled "0. Name - Address" (EJ-4).
- `GET compliance-module/cvr-lookup/{cvr}` → `{ ownerName | null }`. Hardened lookup: https, about 3 s timeout,
  non-2xx or a parse error means no prefill. It never blocks save and never overwrites a typed value.

**Fixes from the code review that land here, before the new dialog calls create.**
1. `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/Controllers/PropertiesController.cs`
   Create has only `[Authorize]`; it gets the Admin role like Update and Delete. The new page uses its own controller.
2. Create is not atomic
   (`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/Infrastructure/Helpers/BackendConfigurationPropertiesServiceHelper.cs`):
   a failed SDK folder step leaves a live property with `FolderId` null that can neither be re-created nor edited.
   Create the SDK parts first or remove the row on failure, and let Update create a missing `FolderId`.
3. One validator for Create and Update: duplicate = same CHR+CVR on another live property; licence limits count
   distinct non-empty numbers and are checked on Update when a number changes; Name is required. On the new path an
   empty CHR or CVR is stored as null and left out of the duplicate check and the licence counts (EJ-3). The old
   dialog keeps CVR required in its form.
4. Old Update: when Address changes on a row that has structured fields, the structured fields are nulled, so the
   two never disagree.

**Data.** Uses N2's columns. Existing rows keep null structured fields; the new pages show the free Address.

**Flow ("Opret ejendom").** Ny ejendom → address → Navn prefilled → (CVR typed: lookup suggests Ejer) → one shared
validator (field errors shown) → Property with address → SDK folders and lists → SDK step failed? → remove the half
property → on the list.

**Tests.** Unit: address mirroring, name prefill rule, PlanningTag name. Integration: validator (duplicate, licence
on distinct numbers, null CHR/CVR, Name required, Update checks), atomic create with a forced SDK failure, Update
creates a missing FolderId, CVR lookup timeout and non-2xx give no prefill, `PropertiesController` Create refuses a
non-admin. Playwright: list, search on Ejer, postcode filter, "Viser x af y", dialog prefill, old dialog unchanged
(N8). Check that reports grouping by CVR tolerate null before merge.

## Step R8 (7e): import properties (parked)

Parked until a working register source exists (E5). Brings "Importér ejendomme", the "Kilde" column and the "Ny"
tag. N2 already stores `Source`, so no back-fill is needed when it lands. Nothing is built in phase 7.

## Cross-phase items

- **N5 "Klar til drift"** sits on this card and as a tag in the overview, but needs groups (R11). It is specified in
  the phase 8 spec. Its eBoard item stays hidden.
- **EB2** adds the eBoard column on the card, the matrix and Områder behind its own switch, plus Board in the untick,
  kind-lock and delete guards. Nothing eBoard-related is built before EB0 (X6).

## Release

Plugin-only releases (no base migration in phase 7; N2 precedes it). Suggested order: N8, R5, R6, R7, N3. Each can
ship on its own; R7's code-review fixes ship before or with the new dialog.

## Source notes (contradictions between the inputs, not resolved here)

- X7: René's saved answer and the code review's fix say a deleted property's areas are *closed* (`ClosedAt`); the
  later follow-up ruling and the roadmap say they are *soft-deleted as today*. This spec follows the follow-up.
- E4: René's saved text says Ejer is "stored at create/import from the CVR lookup"; the analysis and the roadmap read
  it as a plain editable field with a best-effort prefill and no import (E5). This spec follows the roadmap.
- The Ejendomme analysis puts the clean-up sweep inside R3; the roadmap splits it into R3b. This spec follows the
  roadmap.

## Open risks

- A closed area showing in a picker if any reader misses `LiveAndOpen` (owned by R3; R6 and N3 add tests on top).
- `DeletePlacesAsync` removes areas without Halebid's `PrepareDeleteAsync`, so TailBite outbreaks, occupancies and
  rules on a deleted property stay live rows. The Halebid web reads filter by live property; a background job or the
  flutter-halebid sync that reads `TailBiteRules` without that filter has not been checked.
- Reports or exports that group by CVR have not been checked for null values (R7).
- The Danish postcode table is a static asset and needs an owner for the rare updates.
- The browser draft is per tab and per browser: two admins are not merged; apply refuses changed cells instead.
