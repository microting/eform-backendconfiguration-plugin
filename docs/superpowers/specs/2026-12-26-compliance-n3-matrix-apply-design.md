# N3 (7b): Ejendomme › Opsætning bulk apply, browser draft and a shared "Godkend og overfør": design

Status: decided. This spec details step N3 of
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`
("the phase 7 spec"). It builds on R5
(`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-r5-area-matrix-design.md`)
and reopens none of René's rulings (E1, E3, E7, X1). Where the phase 7 spec is silent, the choices below are marked
"(choice)".

## Hard rule

New, admin only, behind the Compliance (ny) module (API 404 while off). Old pages and endpoints are not touched. Every
area write goes through the existing `SharedLocationService` paths: the add is the create-from-type path, the remove is
R3's "Afslut". There is no new write path and no migration. Nothing changes on a property outside the request.

## Rulings used

| Id | Ruling | Here |
|----|--------|------|
| E1 | Areas keep their own names; a Betegnelse helper names new ones. | An add names the area with `AreaDesignation` ("Slagtesvin", then "Slagtesvin 2"). Area 1 is never renamed "… 1". |
| E3 | Remove = close (`ClosedAt`); bulk never closes live controls; a cell with 2+ areas asks which one. | Untick closes through R3's close and never passes `closeControls`. Live controls, an open outbreak or placed chemicals refuse the cell. A cell with 2+ areas opens a per-area list. |
| E7 | Cells count typed top-level areas; the draft lives in the browser; apply re-checks. | `sessionStorage`, per user and tenant. Every change carries the cell's count when it was first changed; the server refuses a cell whose count is no longer that. |

## Screen

Route `compliance-module/properties/setup` (R5's page). R5's header, search, "Viser x–y af n", paging and empty states
stay as they are. N3 adds:

- **Lead text** (Skallen): "Ændringerne er en kladde, indtil du trykker Godkend og overfør." under R5's lead.
- **Category chips** in the toolbar: "Vis:" Stalde, Rum, Udendørs. Each one shows or hides its column group. At least
  one stays on. Only kinds that have a type get a chip. Not stored.
- **Editable cells** (Skallen variant A):
  - Each cell holds a checkbox and, when the draft count is above 0, the count as a small button ("1", "2"). 0 shows an
    empty, unticked cell, as in R5.
  - Ticking an empty cell sets it to 1. Unticking a cell set to 1 sets it to 0.
  - The count button always opens the **cell dialog** (choice), and unticking a cell whose current count is 2 or more
    opens it too, instead of clearing the cell (E3). The dialog lists the cell's areas ("Slagtesvin", "Slagtesvin 2")
    with an "Afslut" checkbox each, and "Nye områder" with − and + (0 up to 20 minus the current count) to add more.
    A cell either closes or adds, never both: while an "Afslut" is ticked the stepper is off, and the other way round.
    Closing an area closes the open areas below it too (R3's close); the dialog says so.
  - Cell colours: blue = more than now (adds), red = fewer than now (closes), as Skallen.
- **Column header** (type name) sets the column on every shown row (Skallen): when every shown row has a draft count
  of 1 or more, each is set to 0; otherwise each one at 0 is set to 1.
- **"Kopiér række"** (the copy icon after the property name) copies the row's draft counts in the shown columns to every
  other shown row (choice: hidden categories are not changed, since the user cannot see them).
- Neither bulk action lowers a cell whose current count is 2 or more (E3): such a cell is left as it is, and the
  toolbar says "n celler med 2 eller flere områder er ikke ændret. Vælg i cellen, hvilke der skal afsluttes."
- **Draft bar** (shared component, one instance, under the matrix): "+n · −m i kladden på k ejendomme · kladde, ikke
  overført endnu", "Fortryd ændringer" and "Godkend og overfør". With no change: "Ingen ændringer. Ret i matricen,
  intet overføres, før du godkender."
- **"Godkend og overfør"** opens the shared dialog (below) with the diff per property, as Skallen's: "+ Slagtesvin ×2 ·
  − Vaskerum". Then the result: "Overført til ejendommene: 2 tilføjet, 1 afsluttet." and the refused cells with their
  reason and the area they name ("Afvist: Vaskerum på Hedegård: Området har aktive kontroller (Vaskerum)."), and any
  type default a property could not take. After the apply the whole draft is cleared, refused cells included, and the
  matrix is read again (choice, as Skallen: the user re-does a refused cell from the fresh counts).

### The draft (E7)

- Kept in `sessionStorage` under `bcpn.compliance.area-matrix.draft.<draftScope>`. `draftScope` comes with the
  matrix (`GET area-matrix`): the first 16 hex digits of SHA-256 over the tenant's database name and the user id, so
  two users or two tenants in the same browser never share a draft. It only separates drafts; it is no security
  boundary. A tab has its own `sessionStorage`, so the draft survives a reload of the tab and is
  gone in a new tab or session. When the storage is missing or throws, the draft still works but is not kept.
- One entry per changed cell: `{ propertyId, typeId, propertyName, typeName, expectedCount, targetCount,
  closeLocationIds }`, the PUT's names. `expectedCount` is the count the cell had when it was first changed. An entry whose target is back at its expected count
  (and closes nothing) is dropped.
- The draft spans every page and search: changing the search or the page keeps it, and the bar counts all of it.
- A stored draft that does not parse is ignored and removed.

### Shared components (for R12, Medarbejdere › Opsætning)

- `ComplianceApproveTransferDialogComponent` (`components/approve-transfer-dialog/`): a MatDialog that knows nothing
  about areas. Input: a title, a lead, groups (`{ title, items: [{ label, change: 'add' | 'remove', count }] }`) and an
  `apply()` that returns `{ summary, refused: [{ title, label, message }] }`. It shows the diff, "Tilbage til kladden"
  and "Godkend og overfør", then a busy state, then the result (summary and refused list) and "Luk". A failed apply
  shows the error and lets the user go back or try again. It closes with `true` once an apply has answered.
- `ComplianceDraftBarComponent` (`components/draft-bar/`): the bar's text and its two buttons, from `plus`, `minus`
  and `scopeCount` inputs and `scopeLabel`, the translation key of the counted word ("ejendomme" here, "medarbejdere"
  for R12), with `undo` and `approve` outputs.
- `browser-draft.storage.ts` (`services/`): read, write and clear a JSON draft under a key in `sessionStorage`,
  every access wrapped.

## API

### GET (R5's, one field added)

`GET api/backend-configuration-pn/compliance-module/area-matrix` answers as R5, plus `draftScope` (string).

### GET a cell's areas

`GET api/backend-configuration-pn/compliance-module/area-matrix/cell?propertyId=&typeId=` →
`OperationDataResult<List<{ id, name }>>`: the areas a cell counts (`AreaMatrixService.TopLevelOpen`, of the type, on the
property), by sort order, then name, then id. Empty for an unknown property or type.

### PUT the draft

`PUT api/backend-configuration-pn/compliance-module/area-matrix`

```
body   { changes: [{ propertyId, typeId, targetCount, expectedCount, closeLocationIds?: [int] }] }
answer OperationDataResult<AreaMatrixApplyResult>
AreaMatrixApplyResult {
  added, closed,                                            // totals over every applied cell
  applied: [{ propertyId, typeId, added, closed, note }],   // note: a type default left off (the create's message), or ""
  refused: [{ propertyId, typeId, reason, message, detail }] // reason: localization keys, comma separated; message: as shown; detail: the area's name, or ""
}
```

A refused cell answers HTTP 200 inside the result (as the bulk "Bruges i" endpoint), so the screen keeps the reasons;
the dialog shows `message`, `detail` and the non-empty `note`s, tests read `reason`. A missing body, more than 5000
changes (choice) or the same (property, type) twice is a 400 for the whole request (`AreaMatrixTooManyChanges`,
`AreaMatrixDuplicateCell`).

**Server rules.**

1. Changes are grouped by property, in property id order; within a property they run in type id order, so two applies
   take the area type row locks (the create path's `RequireChoosableAsync`) in the same order and cannot deadlock.
2. Each property runs in **one** `SharedAreaWriter` write: inside Halebid's property lock where Halebid is set up,
   else one transaction, as every single area write. The shared writer is not changed. Inside it, as the apply's own
   first statement in both branches, the apply locks the property's row in `Properties` (`SELECT Id FROM Properties
   WHERE Id = … FOR UPDATE`), so two applies on the same property run one after the other and the second re-reads the
   first one's counts (choice: an apply-only lock; a single "Områder" write does not take it, so a single write racing
   an apply on a non-Halebid property is guarded only by the count re-check, as today).
3. Each cell runs under a savepoint. A refused cell is rolled back to its savepoint alone, the change tracker is
   cleared (every cell re-reads what it checks), and the cell is named in `refused`; the property's other cells still
   commit. The writer may run the property's work again on a transient failure, so the work builds its applied and
   refused lists afresh on every attempt.
4. A failure of the whole property write refuses each of its cells, and none of them is listed as applied: the
   writer's `SharedLocationChangedRefresh` (the commit may or may not have landed: reload and check) and
   `ComplianceLocationNotFound` (Halebid removed meanwhile) keep their keys; anything else is the generic
   `ComplianceTemplatesUnexpectedError` and goes to Sentry. The other properties go on ("one property failing does not
   roll back another").
5. Per cell, in this order:
   - `targetCount` outside 0–20: `AreaMatrixTargetInvalid` (choice; Skallen caps at 9).
   - The property is not live: `ComplianceLocationPropertyNotFound`. The type is not live and open: the area type refusals
     (`AreaTypeNotFound`, `AreaTypeClosed`).
   - Re-read the cell's count (`TopLevelOpen`). When it is not `expectedCount`: `AreaMatrixCountChanged`.
   - `targetCount` equal to the count: nothing, and the cell is not listed.
   - **Add** (`targetCount` above the count): `closeLocationIds` must be empty, else `AreaMatrixChooseArea`.
     `targetCount − count` creates go through the create-from-type path, at the top (no parent), with the type's
     default modules (copied once). Each name is `AreaDesignation.WithDesignation(type, AreaDesignation.Suggest(...))`
     over every non-removed area with no parent, open and closed (closed ones keep their names), plus the areas the cell
     counts (which may hang under the Halebid root or a closed parent), with "the property has the type" when any
     non-removed area on it has the type. It is read again before each add, so the second add of a new cell is
     "<type> 2". A default the property cannot take (Halebid where it is not set up) is left off and named in `note`,
     as the single create's message does.
   - **Close** (`targetCount` below the count): the areas to close are `closeLocationIds` when given: they must be
     distinct, exactly `count − targetCount` many and all among the cell's areas, else `AreaMatrixChooseArea`. Without
     them a cell of count 1 closes its area, and a cell of count 2 or more is `AreaMatrixChooseArea` (E3). Each area
     closes through the inner part of R3's close, which never closes a control. As the single "Afslut", live controls
     anywhere in the area's open subtree answer first (`ComplianceLocationHasLiveControls`), then an open outbreak
     (`SharedLocationHasOpenOutbreak`), then placed chemicals (`SharedLocationLiveChemicals`). Any of them refuses the
     cell, and `detail` names the cell's area (the top of that subtree).

## Code layout

- `Services/SharedAreas/AreaMatrixApplyService.cs`: the PUT, and the draft scope that the controller sets on the GET's
  answer. Registered with `AreaMatrixService`.
- `Services/SharedAreas/AreaMatrixService.cs`: `CellAreasAsync` (the cell's areas), on `TopLevelOpen`. Its constructor
  stays as it is.
- `Services/SharedAreas/SharedLocationService.cs`: the part of create-from-type and of the close that runs inside the
  write moves, unchanged, into internal methods (`CreateFromTypeInWriteAsync`, `CloseInWriteAsync`), plus
  `RunInWriteAsync`. The public `CreateAsync` and `CloseAsync` keep everything they do outside the write (the close's
  pre-checks and control closing) and call those methods in their own write, so a single write does exactly what it
  did. The matrix checks live controls itself before `CloseInWriteAsync`, to keep the single close's order of reasons.
- `Controllers/AreaMatrixController.cs`: the PUT and the cell GET.
- Angular: `area-matrix` (editable input mode; R5's read-only rendering stays the default),
  `area-matrix-cell-dialog`, `approve-transfer-dialog`, `draft-bar`, `models/compliance-area-matrix-draft.ts` (pure
  draft functions), `services/browser-draft.storage.ts`, and the page wiring.
- i18n: the new keys in da, enUS, deDE and ukUA.

## Tests

- **Integration** (`ControlSets/AreaMatrixApplyServiceTests.cs`, Testcontainers):
  - An add names "<type>" then "<type> 2"; area 1 keeps its name; the type's default modules are copied.
  - Adding to a cell that already has "<type>" makes "<type> 2", and a closed "<type> 2" makes "<type> 3".
  - Untick with live controls is refused (`HasLiveControls`), names the area and closes nothing.
  - Untick with an open Halebid outbreak is refused (`HasOpenOutbreak`).
  - `CountChanged` when the count moved after the draft.
  - `ChooseArea` for a count of 2 without ids, and with ids outside the cell; with the right ids those areas close.
  - A refused cell does not roll back the property's other cells; an unexpected error in one property does not roll
    back another.
  - Properties outside the request are unchanged; the cell GET lists the cell's areas.
- **Unit** (vitest): the draft functions (toggle, column set, copy row, the E3 skip, undo, totals, changes), the
  storage (scope, corrupt draft, no storage), the approve dialog (diff, apply, result with refusals, error), the draft
  bar, the cell dialog, the editable matrix and the page (draft restored, chips, apply sends the changes then clears
  and reloads). R5's specs stay as they are.
- **Playwright** (shard zp, new file `compliance-ejendomme-matrix-apply.spec.ts`; its names carry a random suffix, so it shares nothing with R5's):
  - A draft survives a reload in the same tab and is gone in a new tab.
  - Approve adds "<type>" and "<type> 2" on one property and nothing on the other.
  - A cell whose count changed after the draft (an area added through the API) is named in the result dialog.
  - CI screenshots `n3-area-matrix-draft.png`, `n3-approve-transfer.png` and `n3-approve-transfer-result.png` into the zp folder.

## What existing tenants see

Nothing. The page and the endpoints are behind the Compliance (ny) switch; no old page, endpoint or table changes, and
a single "Områder" write runs the same code as before.

## Not in N3

- An eBoard column (EB2); a draft stored on the account (E7); import (E5).
- The Medarbejdere › Opsætning matrix (R12), which reuses the dialog, the bar and the storage.
