# R2 (phase 6f): Områder follow-ups

Spec: `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`
("Prerequisites from phase 6", R2; rulings E1, E2) and
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-21-compliance-area-types-design.md`.
Skallen reference: `adm/omraader.html` and `adm/omr-data.js` in "Skallen for M6 (kopi)". Everything stays behind
`ComplianceModuleFilter` / admin; no migration, no change to any existing endpoint's shape.

## Tasks

1. **Name key `\s - _ .`** (`AreaTypeRules.NameKey`). The new key is only stored after a collision check against
   every live and closed type (its stored key and its name under the new key). A rename that collides is refused
   (`AreaTypeNameTaken`). An update that keeps the name keeps the stored key when the new key would collide, so a
   pair that only differs by `_` or `.` stays editable. Unit: key cases. Integration: `Fare_stald` / `Fare.stald`
   collide with `Farestald`; a legacy pair keeps its keys on update; a rename onto it is refused.
2. **Per-kind defaults and colour** (panel). A new type gets its kind's "Standard for nye" (Stald: Compliance,
   Halebid; Rum and Udendørs: Compliance) and, as a stable type, the first palette colour no type uses (first colour
   when all are taken). The section header shows "Standard for nye: …". Columns: Compliance first, Halebid; no
   eBoard (EB2); Adhoc joins after 6c. Unit (vitest): defaults and next colour.
3. **Counts line** "n navne · Bruges på n ejendomme": `GET area-types/usage` → `{ typeCount, propertyCount }`.
   Open types only; properties = live properties with a live area of an open type. Integration test.
4. **Bulk module ticks** `PUT properties/{propertyId}/shared-locations/modules` with
   `{ locationIds, module, enabled }` → `{ changed, unchanged, refused: [{ locationId, reason, message }] }`. Each row
   goes through `SharedLocationService.SetModulesAsync` in its own write (the per-row rules: closed upward, in use,
   kept below, needs a module); ticks run parents first, unticks children first, so a subtree can be ticked or
   unticked in one call. A row on another property, or not live, is refused `LocationNotFound`. Integration tests;
   Angular service method + spec.
5. **Betegnelse helper** (`area-name-suggestion.ts`): `suggestDesignation`, `nameWithDesignation`,
   `suggestAreaName` built from them; names compared under the `\s - _ .` key. "+ Nyt sted" with a type shows a
   "Betegnelse" field that fills the name (the name stays editable; E1: area 1 is never renamed). A C# twin
   `AreaDesignation` for N3's server-side create. Unit tests on both sides.
6. **Playwright** (CI): counts line, new type's defaults and colour, Betegnelse field.
