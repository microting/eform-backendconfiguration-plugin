# Compliance (ny): the property card (R6, phase 7c)

Parent spec: `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`
(section "Step R6"). This file records how R6 is built on the code as it stands after R3 (close/reopen), R3b and
R13. It decides nothing new. It follows E6 (a separate page under Compliance (ny)), E8 (no menu row: the page is
reached from the module), E1 (an area shows its own name, the type is a label), E2 (Compliance stays a "Bruges i"
module) and E3 (close with `ClosedAt`, never close live controls silently).

## Goal

One page per property that shows what already exists: its open areas, its workers, its Compliance (ny) controls
and its stamdata. The only writes are the ones R2 and R3 already offer: "+ / − ‹modul›" on several areas, "Afslut"
and "Genåbn". Areas are not added here.

## Route

`/plugins/backend-configuration-pn/compliance-module/properties/:id`, declared as a sibling `loadComponent` route in
`backend-configuration-pn.routing.ts`, before `compliance-module`, the way R9 (`compliance-module/workers`) and R11
(`compliance-module/worker-groups`) are: `compliance-module.routing.spec.ts` pins the module's child routes, and an
existing test is not edited. It is behind AuthGuard, IsAdminGuard and `complianceModuleGuard` like every page of the
module. `?tab=areas|workers|controls|master-data` opens a tab (default `areas`); the tab is written back to the URL so a reload keeps it.

R7 (in parallel) owns `properties` (the overview) and the "Ejendomme" module tab, and links a row to this route.
The card marks "Ejendomme" active and its breadcrumb links to `properties`. Whichever of R6 and R7 merges second
rebases (both touch `backend-configuration-pn.routing.ts` and the tab type) and adds "Redigér stamdata" (R7's
dialog) to the card's header.

## Screen

Header: breadcrumb "Compliance (ny) › Ejendomme › ‹navn›", then the line "CHR ‹chr› · CVR ‹cvr› · ‹ejer›" (missing
parts are left out). Below the header an empty slot, `#compliancePropertyCardReadiness`, is reserved for N5
("Klar til drift: n af 6"); R6 renders nothing in it.

Tabs, in this order: "Stalde og områder", "Medarbejdere", "Kontroller", "Stamdata". No eBoard tab (EB5) and no
Udstyr tab (no such module in this plugin).

1. **Stalde og områder.** The open areas as a tree, nested areas indented under their parent. Each row: a checkbox,
   the area's own name, the type as a small label with its colour (none for an untyped area), the kind, and the
   "Bruges i" modules as the tree returns them (read-only marks, in enum order: Compliance, Halebid, ...). The card
   adds no Adhoc behaviour: Adhoc shows only where it is stored, and is offered only where the tree's
   `allowedModules` already offers it (the old shared-areas switch, off for every tenant). With rows ticked, a bar offers "+ ‹modul›" and
   "− ‹modul›" for each module that any ticked row may use; it calls R2's bulk endpoint and shows the refused
   areas with their reasons. "Afslut" per row calls R3's close; a 409 for live controls asks "‹navn› har n aktive
   kontroller. Afslut dem først?" and resends with `closeControls`; an open outbreak or live Kemi placements show
   the server's refusal. Closing a parent closes its open subtree (R3).
   "Afsluttede (n)" switches the list to the closed areas: name, type, "Afsluttet ‹dato›" and "Genåbn". "Genåbn" is
   offered only where R3 would allow it: the direct parent is not closed, and no area that would be reopened with it
   (the area and the areas below it closed at the same `ClosedAt`) has a closed type. Otherwise the row says why.
   Types come from `GET area-types`, which lists closed types too, so a closed area keeps its type label. Empty state: "Ingen områder endnu. Sæt dem op i Compliance (ny) › Ejendomme › Opsætning."
2. **Medarbejdere.** Read-only: the active workers with access to the property (name, initials, role, phone,
   groups), from R9's list with `propertyId`. Initialer and Rolle are blank where R9 has none. A link opens Compliance (ny) › Medarbejdere.
3. **Kontroller.** One row per Program rollout that covers the property: the rollout name, its control set and the
   number of live controls it holds on the property, then the total. Links "Åbn Program" and "Åbn Status".
4. **Stamdata.** Read-only: Navn, Adresse (the structured "Vej og nr., Postnr. By" when set, else the free
   `Address`), CHR-nr., CVR-nr., Ejer (organisation). No "Kilde" (E5).

## API

New controller `CompliancePropertyCardController` (Admin, `ComplianceModuleFilter`, so 404 while the module is off),
route prefix `api/backend-configuration-pn/compliance-module`:

- `GET properties/{id}/card` → `{ id, name, address, street, zipCode, city, chr, cvr, ownerName }`. 404 for a
  missing or removed property. (The old `GET properties` has no structured address or owner and is not behind the
  module switch.) Tab counts come from the tab reads below.
- `GET properties/{id}/card/closed-areas` → the property's live, closed areas (the property root aside), parents
  before children: `{ id, parentId, name, kind, areaTypeId, closedAt, reopenBlockedBy }` where `reopenBlockedBy` is
  `null` (Genåbn offered), `"parent"` or `"type"`, computed exactly as `SharedLocationService.ReopenAsync` refuses
  (`ParentClosed`; `AreaTypeErrors.Closed` over the co-closed set).
- `GET properties/{id}/card/controls` → `{ rollouts: [{ rolloutId, name, controlSetName, liveControlCount }],
  liveControlCount }`. A live control is a `ControlTaskLink` on the property that is not removed and not closed
  (the same test as R3's live links).

Reused as they are, no change:

- Open areas: `GET properties/{id}/locations` (the "Områder" tree, which already reads `LiveAndOpen`, leaves out the
  property root and lifts an area below a removed parent to the top). The parent spec's
  `card/areas?closed=false` is this endpoint.
- Types (name, colour): `GET area-types`.
- Workers: `GET workers?tab=active&propertyId=`.
- Writes: `PUT properties/{propertyId}/shared-locations/modules` (bulk), `PUT shared-locations/{id}/close`,
  `PUT shared-locations/{id}/reopen`.

## Data

None new. `ClosedAt`, `Street`, `ZipCode`, `City` and `OwnerName` came with N2. No migration.

## No change for existing tenants

Only new routes behind the module's guards and filter; no existing page, endpoint, model or test changes.

## Tests

- Unit (Angular): the card page reads `?tab=`, the closed-areas list's reopen rules, the bulk bar's module set,
  the "Afslut" 409 → confirm → resend flow, the stamdata address line.
- Integration (C#, Testcontainers in CI): the header (structured and free address) and a removed property (404);
  closed areas with `reopenBlockedBy` for a parent-closed child, a closed own type and a closed type on a co-closed
  child, and removed areas left out; the controls summary per
  rollout leaves out closed and removed links and other properties; module off answers 404.
- Playwright (CI): open the card from a direct URL, the four tabs, "Afslut" moves an area to "Afsluttede (1)" and
  "Genåbn" brings it back, `?tab=` survives a reload, module-off direct navigation is refused. Unique property and
  area names per run.

## Left for later

- "Klar til drift" checklist (N5, phase 8): the reserved slot.
- "Redigér stamdata": R7's dialog, wired by whichever merges second.
