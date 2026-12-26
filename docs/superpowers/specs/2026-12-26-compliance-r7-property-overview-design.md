# Ejendomme › Oversigt, Ny/Redigér ejendom and the property create fixes (R7, phase 7d): design

Status: design for roadmap step R7, "Property overview: columns, postcode filter, structured address and Ejer in a new
dialog; fix property create and validation". Deps: N2 (merged; base 11.0.21 has `Street`, `ZipCode`, `City`,
`OwnerName`, `Source`) and R3 (`SharedAreaStore.LiveAndOpen`). Read this with:

- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`,
  section "Step R7 (7d)". This spec builds that section and does not reopen it.
- The Skallen screen `adm/ejendomme.html` in René's copy "Skallen for M6 (kopi)": the list, the toolbar and the
  "Ny ejendom" / "Redigér ejendom" dialog.

The roadmap note (decided): no Kilde column and no import button (E5). Ejer is editable, with a best-effort https CVR
prefill. Empty CVR/CHR rules (EJ-3) and the PlanningTag name (EJ-4) apply. The old Update nulls stale structured
fields. The bug fixes on the old create path (below) land before the new dialog calls create.

## Hard rule

- **New screens and endpoints only.** Everything below that is new sits under `api/backend-configuration-pn/compliance-module`
  with `[Authorize(Roles = EformRole.Admin)]` and `ComplianceModuleFilter`. The Angular page sits behind `AuthGuard`,
  `IsAdminGuard` and `complianceModuleGuard`. With the module off, a tenant sees nothing new.
- **The old Ejendomme page and its dialogs are not touched.** The changes to the old create and update path are
  limited to pure bug fixes (below), plus three changes that wait for René (Q-R7a, Q-R7b, Q-R7c). Those three ship
  in their own PR, which is merged only after René answers.

## Screen: Ejendomme › Oversigt

A new module tab "Ejendomme", the last tab after "Medarbejdere". Route `compliance-module/properties`, a sibling route in
`backend-configuration-pn.routing.ts` declared before `compliance-module`, as `compliance-module/workers` is. The
children list of `compliance-module.routing.ts` is pinned by its spec, so the overview does not add a child there.
The sibling has no children, so `properties/:id` (R6, the card) and `properties/setup` (R5, the matrix) do not
match it and fall through to their own routes.

- Header "Ejendomme", buttons "Opsætning" (to `properties/setup`, R5) and "Ny ejendom".
- Toolbar: search "Søg adresse, CHR eller CVR" (it also matches Navn and Ejer), the "Alle postnumre (n)" select
  ("‹postnr.› ‹by› (n)" per distinct `ZipCode`), and "Viser x af y ejendomme".
- Columns: **Ejendom** (Name, a link to the card `properties/:id`; the free `Address` under it when it differs from
  Name), **Postnr. og by** (`ZipCode City`, else "–"), **Områder** (one colour dot per area for up to five areas, then
  "n områder"; with none, "+ Tilføj områder" linking to `properties/setup`), **CHR-nr.**, **CVR-nr.**,
  **Ejer (organisation)** ("–" when empty), edit icon (opens "Redigér ejendom").
- Sorted by Name (da collation, A–Z). Empty state: "Der er ingen ejendomme endnu. Brug Ny ejendom." No match:
  "Ingen ejendomme matcher."

**Områder count.** These are the areas the matrix (E7) counts: `SharedAreaStore.LiveAndOpen` on the property, with an
`AreaTypeId`, not the property root, and top level (no parent, the property root as parent, or a parent that is not
live and open, i.e. not in `LiveAndOpen`). Closing a parent closes its subtree (R3), so a child of a closed parent
is closed itself and never counts. The parent spec said "open typed areas". The top-level narrowing is deliberate, so
the overview and Opsætning (R5) show the same number. The dots use the type's `Color`, ordered by the type's
`SortOrder`, then the area's `SortOrder`.

## Dialog: Ny ejendom / Redigér ejendom

Fields: **Vej og nr.\*** ("Skriv vej og nr."), **Postnr.\*** (four digits, "Fire cifre."), **By\*** ("Skriv byen.";
filled from the postcode table when Postnr. is typed and By is empty or still holds the previous suggestion),
**CVR-nr. (valgfrit)**, **CHR-nr. (valgfrit)**, **Ejer (organisation)**, **Navn\***. Navn starts as
"‹vej og nr.›, ‹postnr.› ‹by›" and follows the address while it still equals the previous address line. Once the user
edits it, it stays as typed. In Redigér, Navn follows only while it equals the address line computed from the opened values; for an old row
(only Vej og nr. filled from `Address`) it never follows.

- **Ejer prefill.** When CVR has 8 digits and Ejer is empty, the dialog calls the CVR lookup and fills Ejer with the
  company name if Ejer is still empty when the answer arrives. While it waits: "Henter ejer fra CVR … (gem virker også
  uden)". A failed lookup shows nothing and never blocks Gem.
- **Redigér of an old row.** The structured fields are empty, so the dialog opens with Vej og nr. = the free
  `Address`, and Postnr./By empty. Saving writes the structured fields.
- Notes under the fields: create, "Ejendommen får adressen som navn. Kontrolplan, Miljøteknologi og Gyllebeholdere
  opsættes under Compliance › Opsætning."; edit, "Medarbejdere med adgang til ejendommen beholder adgangen."
- Buttons "Annullér" and "Opret ejendom" / "Gem". No "Slet ejendom", no "Fra M6-CRM".
- **Postcode table.** A static TypeScript map of the 1,159 Danish postcodes to their town names, loaded lazily by the
  dialog. Source: the GeoNames postal code dump for DK (CC BY 4.0), with attribution in the file header. It is only a
  suggestion, and By stays editable.

## API

- `GET compliance-module/properties?search=&zip=` →
  `{ total, zipCodes: [{ zip, city, count }], items: [{ id, name, address, street, zipCode, city, chr, cvr,
  ownerName, openTypedAreaCount, typeColours: [≤5] }] }`. `total` counts every live property. `zipCodes` comes from
  every live property, not only the filtered ones, so the select keeps its options; a zip code's `city` is the most
  common City among its properties. The search is case-insensitive on Name, Address, CHR, CVR and OwnerName. No paging
  (the parent spec had `page`/`pageSize`): a tenant has tens to a few hundred properties, and the Medarbejdere list
  (R9) also answers in one call.
- `POST compliance-module/properties` `{ street, zipCode, city, name, chr, cvr, ownerName, languageIds }` → `{ id }`.
  `languageIds` are chosen as the old dialog chooses them: the app's translated languages, mapped by code to this
  install's SDK ids (#8141).
- `PUT compliance-module/properties/{id}` with the same body except `languageIds`. Languages, Halebid, work orders and
  the main mail address stay as they are.
- `GET compliance-module/cvr-lookup/{cvr}` → `{ ownerName: string | null }` (null on any failure).

**Writes.**
- Trim every field. An empty CHR, CVR or Ejer is stored as null.
- `Address` = "‹vej og nr.›, ‹postnr.› ‹by›" (the legacy mirror, so search, CHR reports and the PlanningTag keep
  working). `Source` = `"manual"` on create (E5: stored now, shown when import lands).
- Create and Update go through the same helpers as the old page (`BackendConfigurationPropertiesServiceHelper.Create`
  / `Update`: folders, entity groups, PlanningTag, eForm names). The new path passes an optional `PropertySaveOptions`
  argument (the old callers pass none and behave as today). It carries the PlanningTag name, a `Configure(Property)`
  step that writes the new columns on the row **before** it is first saved (so they are inside the atomic create),
  and a flag that switches the helper's inline duplicate and licence checks off. The new service has already run
  `PropertyValidator` by then.
- **PlanningTag name (EJ-4).** When Name equals Address the tag is "0. ‹Name›". Otherwise it is "0. ‹Name› - ‹Address›",
  as today. This applies on the new create and the new update only. The old path's names are unchanged.
- **CVR lookup.** A new `CvrLookup` (the old `CvrHelper` and its anonymous endpoint are not touched): `https://cvrapi.dk/api?vat=…&country=dk`,
  a 3 s timeout, non-2xx, a timeout, an `error` field or a parse failure all answer null. Only 8-digit numbers are
  sent. It is admin-only and module-gated like the other new endpoints.

## Deviations from the parent spec

- **Old Create's authorisation** (parent fix 1, "Admin role") is now question Q-R7a. The coordinator ruled that a change
  to what an existing tenant can do waits for René. Checked fact: the host gives admins every plugin claim
  (`ClaimsService.GetAllPluginClaims`) and registers every plugin claim as a policy
  (`AuthServiceCollectionExtensions`, the plugin-permissions loop). The old "Ny ejendom" button shows on
  `checkClaim('properties_create')`.
- The overview has no paging, and the Områder count is top level only (both described above).

## Old page and null numbers

A property made on the new page may have no CHR or CVR. On the old Ejendomme page its CHR/CVR cells are empty. The old
edit dialog keeps CVR required, so saving such a row there asks for a CVR. That is the old dialog's rule, unchanged.
Readers checked for null: the Word export (`WordService` uses `IsNullOrEmpty`), the compliance reports
(`ControlReportReader`, `ControlReportService`, `SavedControlReportService`, `SharedCalendarService`,
`ComplianceStatusService`, which read CHR only and tolerate null), and the "CVR - CHR - Name" dictionaries (string
interpolation, null prints empty). None group by CVR. Until Q-R7c lands, the old Create's licence count includes these
rows, exactly as it counts every row today.

## Validation: one validator

`PropertyValidator` (Infrastructure/Helpers) is the single rule set. The new endpoints and the old helpers call it:

1. **Name required** (trimmed). Both old dialogs already require it, so the server check is a backstop.
2. **Duplicate.** Refused when another live property has the same CHR and the same CVR.
   - New path: only when both numbers are present, and on the new Update only when this save changes CHR or CVR. Two address-only properties, or two sites under one CVR without
     a CHR, are allowed (EJ-3).
   - Old Create: as today (empty values compare equal).
   - Old Update: see Q-R7b.
3. **Licence limits** (`MaxChrNumbers`, `MaxCvrNumbers`). A number is refused when it is not yet used by another live
   property and the distinct non-empty numbers in use already reach the limit. On the new path, an empty number
   never counts and is never refused. The new Update checks only a number that changes. For the old path, see Q-R7c.

New refusal key: `PropertyNameRequired`. The existing `PropertyAlreadyExists`, `MaxChrNumbersReached` and
`MaxCvrNumbersReached` are reused.

## Fixes on the old create and update path

**Pure bug fixes (no question needed; they only stop broken states):**
- **Atomic create.** Today a failure in the SDK steps (folder, task folders, entity groups, the "00. Overskredne opgaver"
  folder) leaves a live property with `FolderId` null. A retry then answers "PropertyAlreadyExists" and every edit
  throws. Now such a failure removes what this call made: the property row, its languages and its PlanningTag
  (soft delete), plus best-effort removal of the SDK folder and entity groups it created. Then it answers
  "ErrorWhileCreatingProperties" as today. The later "00. Logbøger" area step stays outside: the property is
  complete by then, so its behaviour is unchanged.
- **Update creates a missing `FolderId`**, with its "00. Overskredne opgaver" child, as Update already does for the two
  entity groups, so an old half-created property can be edited again.
- **Name required:** validator rule 1 also runs on old Create and Update.
- **Old Update nulls stale structured fields.** When the old dialog changes `Address` on a row that has `Street`,
  `ZipCode` or `City`, those three are nulled, so the two never disagree. Nothing on the old page shows them.

**Waiting for René (own PR, merged only after the answer). Recommended picks shown:**
- **Q-R7a, who may call old `POST properties`.** Recommended B: `[Authorize(Policy = properties_create)]`. Admins hold
  every plugin claim. A non-admin passes only with the "Create property" permission, which is exactly who sees the
  old "Ny ejendom" button today. A: Admin role only (a non-admin with the permission would lose create). C: as today
  (any signed-in user).
- **Q-R7b, the duplicate rule on old Update.** Recommended B: refuse only when this save changes CHR or CVR into a pair
  another live property already holds, so rows that already share a pair keep saving. A: always refuse a shared pair.
  C: keep today's four-field rule.
- **Q-R7c, licence limits on the old path.** Recommended A: distinct numbers on Create, and on Update only a number
  that changes is checked. B: distinct on Create only. C: as today.

## Tests

- **Unit** (vitest): the address line and Navn-follow rule, postcode suggestion, the page (columns, "Viser x af y",
  zip select, search debounce, empty states, row link to the card, edit opens the dialog), the dialog (required
  fields, Ejer prefill only when empty, lookup failure does not block), the tabs list: the 3 existing tab-list specs
  gain "Ejendomme" after "Medarbejdere" (the only edit to existing tests).
- **Unit** (C#): `PropertyValidator` rules, the address mirror and the PlanningTag name, `CvrLookup` on a stub handler
  (timeout, 500, error body, success).
- **Integration** (Testcontainers locally, CI as the gate): new create writes the structured fields, Source and the
  "0. ‹Name›" tag; empty CHR/CVR stored as null and two address-only properties allowed; duplicate and licence
  refusals; the overview counts and colours (closed, nested, untyped and root areas left out); atomic create with a
  forced SDK failure (no live row left, a retry succeeds); Update creates a missing FolderId; old Update nulls the
  structured fields; the module-off 404 and the admin-only attributes.
- **Playwright** (CI, own shard data: unique street names and CHR/CVR): list, search on Ejer, postcode filter,
  "Viser x af y", create through the dialog with the By suggestion, edit, and screenshots for the before/after page.

## Not in R7

- Import (R8), Kilde, the "Ny" tag (E5); "n af 6" / "Klar til drift" (N5); delete on the new page (X7).
- The card (R6) and the matrix (R5) are built in parallel. R7 only links to them.
