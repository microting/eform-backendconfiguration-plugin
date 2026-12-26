# R4: an Adhoc follow-up from Compliance (ny) carries the control's shared area

Status: design for roadmap step R4, narrow. Size S. It replaces the wide "6c" (closed PR #1691, base PR #917 reverted
in base PR #918). R14 (tank tasks onto shared areas) is dropped.

## Scope

From the roadmap note: "Only make the server-side Adhoc create accept an area, so 4c (C1) can pass the control's area
into a follow-up (today ControlRuleConsequences.cs:138-152 sends no area and no photos). Picks through
SharedAreaStore.LiveAndOpen."

René's rulings (2026-12-26):

- No existing seeded area (e.g. "03. Flydelag") and no existing Adhoc area is moved or linked anywhere.
- Adhoc has no areas of its own for this. New Adhoc tasks from Compliance (ny) use the same shared areas as
  Compliance (`PropertyLocations`, live and open, on a live property).
- Adhoc otherwise stays as it is.

Not in scope: no switch, no link or migration run, no tank hooks, no settings page, and no photos on rule follow-ups.
Adhoc screens and the app do not show the area yet.

## Hard rule

**No existing tenant may see any change in what they already use.**

- The Adhoc screens, the app, the Adhoc areas and every existing task behave exactly as today. `AdhocTaskEntity.AreaId`
  (the FK to `AdhocAreas`) is never written by this step.
- The only new input is an optional field on the existing follow-up create (`AdhocFollowUpCreateModel`). A caller that
  does not send it gets exactly today's behaviour and today's rows.
- The area is accepted only while the Compliance (ny) module is on.

## Schema (René chose option A)

`AdhocTaskEntity.AreaId` can only point at an `AdhocArea`, so the task cannot hold a shared area without a schema
change. René chose a new table rather than a new column on `AdhocTasks`:

- `AdhocTaskPlaces`: `AdhocTaskId` (unique, FK to `AdhocTasks`, restrict) and `PropertyLocationId` (FK to
  `PropertyLocations`, restrict), plus the `PnBase` columns.
- `AdhocTaskPlaceVersions`: its versions twin, no FKs.
- Migration `AdhocTaskPlaces` in eform-backendconfiguration-base. It only creates tables and indexes, and no existing
  table, column or row changes. It is released as the next base version after the revert tag.

## Server

1. `AdhocFollowUpCreateModel.PropertyLocationId` (`int?`). When it is set, `CreateFollowUp` checks that the module is on
   and that the area is in `SharedAreaStore.LiveAndOpen(db, propertyId)`. If either check fails it throws
   `ArgumentException` (param `PropertyLocationId`) before anything is written, like the other optional fields.
2. The insert writes one `AdhocTaskPlace` row next to the task, in the same transaction. A repeat with the same
   `SourceRef` answers with the first task and writes nothing.
3. `ControlRuleConsequences` (an app completion) and the office registration (`ComplianceOfficeRegistrationService`)
   pass the control's area (`ControlTaskLink.PropertyLocationId`). The new `ControlFollowUpArea.OfAsync` reads it
   through `LiveAndOpen` once per case.
   - A control on the property itself sends no area.
   - A control whose area was closed or removed since sends no area, so the follow-up is still made.

## Which areas a task may carry

Any live, open area on the live property: `LiveAndOpen(db, propertyId)` with no module filter. An area does not need an
"Adhoc" tick in "Områder". Reasons:

- René's ruling: Adhoc uses the same areas as Compliance, with no areas of its own.
- The only caller passes its control's area, and a rollout puts controls only on Compliance areas. The "Adhoc" tick
  is offered only behind the dropped 6c switch (`SharedLocationService.AvailableModules`), which is off for every
  tenant. Requiring the tick would silently drop the area on every follow-up.

As a result there is no per-area opt-out for Adhoc. That is harmless for now, because nothing in Adhoc lists or shows
the area. `AvailableModules` and its switch are not changed.

## Tests (new only; no existing test is edited)

- Base: `AdhocTaskPlacesMigrationUTest` checks that the migration comes right after `SharedAreasKemi`, that it only
  creates tables and indexes, that existing tables and rows are unchanged, the keys and column types, and that Down
  removes only the new tables.
- Plugin: `ControlSets/Rules/ControlFollowUpAreaTests`.
  - Create: an open area is kept beside the task with no Adhoc area; no area means no row; a repeat writes no second
    row.
  - Refused: an area of another property, a closed or removed area, and any area while the module is off.
  - Follow-ups: a control on an area gives its rule follow-up that area; a control on the property gives no area; an
    area closed since gives a follow-up without an area; with the office registration, the deviation follow-up and
    the rule follow-up both carry the area.
- All of these are DB tests and run in CI only.

## Left for later

- Showing the area on Adhoc screens and in the app (a visible change, so it needs its own decision).
- Photos on rule follow-ups.
- Copying a task does not copy its `AdhocTaskPlace`.
