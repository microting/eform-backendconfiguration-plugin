# R12 (8e): Medarbejdere › Opsætning (Funktioner) v1: design

Status: design for roadmap step R12. Size M. Deps: R9 (`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-medarbejdere-r9-design.md`)
and N3 (`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-n3-matrix-apply-design.md`),
both merged. The rulings are in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`
(step R12, M5, M6). This spec reopens none of them. Where it makes a choice that the phase 8 spec leaves open, the
choice is marked *(my call)*. Kemi untick: open for René, built as option B (below). Kemi has no users in production or
test, so any of the three options is low risk.

## Hard rule

**No existing tenant may see any change in what they already use.**

- Everything new is admin only and behind the Compliance (ny) switch.
- API: one new controller with `[Authorize(Roles = EformRole.Admin)]` and
  `[ServiceFilter(typeof(ComplianceModuleFilter))]` under `api/backend-configuration-pn/compliance-module`. The
  reflection test `ComplianceModuleControllersTests` covers it without being edited.
- Angular: one new route `compliance-module/workers/setup`, a sibling of `compliance-module/workers`, with `AuthGuard`,
  `IsAdminGuard` and `complianceModuleGuard`.
- Every write goes through the shared code the old Medarbejdere dialog and the Kemi › Rettigheder page use. The matrix
  shows and writes today's flags; nothing new is stored (M5). There is no new write path, no migration and no new table.
- The old Medarbejdere page, its dialog, its endpoints, the Kemi pages and their endpoints are not touched.

## Rulings used

| Id | Ruling | Here |
|----|--------|------|
| M5 | Funktioner is a facade over today's flags in v1. | Writable: Adhoc, Arkiv, Kemi. Read-only: Timeregistrering, Halebid, Compliance. eBoard "kommer senere". Beskeder and Udstyr disabled. No "rollens standard". |
| M6 | Compliance is read-only in v1. | Ticked and greyed for every active worker with property access, tooltip "Styres af grupper i Kontroller". |
| E7 / N3 | The draft lives in the browser tab; apply re-checks. | `sessionStorage` through N3's `browser-draft.storage.ts`; the server re-reads every cell before it writes. |
| Q-EB7, X6 | eBoard waits for the eBoard phase. | The eBoard column shows "kommer senere", with no cells to tick. |
| R17 | Role standards come later. | No "Uden eget valg har medarbejderen rollens standard". |

## Screen

Route `compliance-module/workers/setup`, page id `complianceWorkerFunctionsPage`. It is reached from a new
"Opsætning" button (`#complianceWorkersSetupLink`) on the Medarbejdere header, next to "Grupper". This mirrors
Ejendomme's "Opsætning" link. The module tabs mark "Medarbejdere".

- **Header** "Compliance (ny) › Medarbejdere › Opsætning". Lead: "Giv medarbejderne adgang til funktionerne på én
  gang. Ændringerne er en kladde, indtil du trykker Godkend og overfør."
- **Toolbar:** "Søg navn, initialer eller lønnr.", Rolle (all, or one role), Gruppe (all, or one group), and
  "n af N medarbejdere".
  - *(my call)* The filters run in the browser over the one GET, so the column header and row copy act on exactly
    the rows that are shown.
  - The phase 8 spec's `?roleId=&tagId=` query is not needed. Tenants have tens of workers, and R9's list is
    unpaged too.
- **Matrix:** active workers (not resigned) by name.
  - The first column holds the name, plus "INI · Rolle" in small text, and the row-copy icon.
  - Then one column per function, in Skallen's order: Compliance, Adhoc, Arkiv, Halebid, eBoard, Kemi,
    Timeregistrering, Beskeder, Udstyr. Each header has its icon and name, as Skallen draws it.
- **Writable cells (Adhoc, Arkiv, Kemi):** a checkbox. Blue means the worker gets access, red means it is removed,
  as Skallen and N3 colour them.
  - A writable cell is locked when the shared save would refuse it. A locked cell is greyed and gives the reason in
    its tooltip; the server refuses it the same way.
    - Adhoc on, for a worker with no property: "Medarbejderen har ingen ejendom".
    - Adhoc off, for a worker with open Adhoc tasks: "Medarbejderen har åbne opgaver i Adhoc". Why: the old dialog
      disables its toggle on the same rule, `HasWorkOrdersAssigned`.
    - Arkiv on, for a worker with no login e-mail: "Arkiv kræver en e-mail til login". Why: the old dialog refuses an
      empty or generated `…invalid@…` address for Arkiv.
    - Kemi on, for a worker with no property: "Medarbejderen har ingen ejendom".
    - Kemi off, for a worker with Kemi Admin on a property: "Kemi-administrator: rettes under Kemi" (option B).
    - Kemi off, for a worker with Remove, Stock or ManageLocations on a property: "Kemi-rettigheder: rettes under Kemi".
      Kemi honours those flags without View, so taking View and Register would leave real access.
  - "Property" here always means a live property-worker row on a live (not removed) property.
- **Read-only cells:** greyed checkboxes that do not change.
  - Timeregistrering, ticked when the worker has a live AssignedSite. Tooltip: "Sættes under Redigér medarbejder".
    Why: a bulk untick would mark the worker's AssignedSite rows as removed.
  - Halebid, ticked when the worker works on a property with Halebid on. Tooltip: "Følger ejendommens Halebid".
  - Compliance, ticked when the worker has a live property (M6). Tooltip: "Styres af grupper i Kontroller".
- **eBoard, Beskeder, Udstyr:** a greyed header and one cell spanning the shown rows, with no checkboxes
  *(my call: one text, not a greyed box per row)*. eBoard says "kommer senere"; Beskeder and Udstyr say "Ikke en del
  af denne version".
- **Column header** of a writable function, as N3 and Skallen do it: when every shown, unlocked cell is on, each is
  set off; otherwise each one that is off is set on. Locked cells are never changed. When cells were skipped, the
  toolbar says "n celler er låst og ikke ændret".
- **"Kopiér række"** (the copy icon, shown on row hover): copies the row's Adhoc, Arkiv and Kemi draft values to every
  other shown row, except where a cell is locked. It shows the same "n celler er låst og ikke ændret".
- **Draft bar:** N3's `ComplianceDraftBarComponent`, with `scopeLabel` "medarbejdere": "+n · −m i kladden på k
  medarbejdere · kladde, ikke overført endnu", "Fortryd ændringer" and "Godkend og overfør".
- **"Godkend og overfør":** N3's `ComplianceApproveTransferDialogComponent`, titled "Godkend og overfør til
  medarbejderne".
  - Lead: "Følgende overføres til medarbejderne (kolonnen Funktioner i Medarbejdere)." (M5: no "gælder i WebM6 og
    AppM6".)
  - One group per worker ("+ Adhoc · − Kemi").
  - Result: "Overført: n ændringer på k medarbejdere." Then the refused cells: "Kemi på ‹navn›: ‹reason›".
  - After the apply, the whole draft is cleared and the matrix is read again, as in N3.

### The draft

- It is kept under `bcpn.compliance.worker-functions.draft.<draftScope>`, through `readBrowserDraft`,
  `writeBrowserDraft` and `clearBrowserDraft`. `draftScope` comes with the GET, from the same function as N3's
  (SHA-256 over the tenant's database name and the user id), so drafts of other users and tenants never mix.
- There is one entry per changed cell, `{ siteId, fn: 'adhoc' | 'archive' | 'chemical', value }`: the PUT's shape. An entry
  whose value is back at the current value is dropped.
- When the matrix is read, a stored entry is dropped if its worker is gone, its cell is now locked, or its value now
  equals the current one.
- A stored draft that does not parse is ignored and removed.
- *(my call)* There is no "expected" value. A cell is binary, so a draft entry always means "the opposite of what was
  there". When someone else made the same change meanwhile, the server finds nothing to do and counts the cell as
  done.

### Layout fix in the shared dialog (N3)

In "Godkend og overfør" each row's title (property or worker) runs straight into its change text, with no space
between them. The cause is that the row uses `gap-8`, a class that does not exist in the host's styles.

Skallen sets the two in columns: the title in a column at least 200 px wide, then the changes, with a hairline under
each row. The fix changes only `approve-transfer-dialog.component.html`:

- the row becomes `d-flex align-items-baseline gap-12`, with an inline bottom border;
- the title gets the inline style `min-width: 200px; flex: none`;
- the changes get the inline style `flex: 1; min-width: 0`, so a long list wraps inside its column.

The other `gap-8` uses in the plugin (Adhoc, Kemi) have the same fault. They are not part of R12.

Text and structure stay the same, so N3's vitest spec and its zp Playwright spec (`compliance-ejendomme-matrix-apply.spec.ts`)
pass unchanged. The Ejendomme dialog gets the same two columns.

## API

All calls are under `api/backend-configuration-pn/compliance-module`, admin only, and answer 404 while the module is
off.

### GET

`GET worker-functions` → `OperationDataResult<WorkerFunctionsModel>`

```
WorkerFunctionsModel { draftScope, rows: WorkerFunctionsRow[] }
WorkerFunctionsRow {
  siteId, firstName, lastName, initials?, employeeNo, roleId?, roleName?, tagIds: [int],
  compliance, adhoc, archive, halebid, chemical, timeRegistration,   // bool: what the worker has now
  locks: { adhoc?, archive?, chemical? }                             // the localised reason a cell is locked, or null
}
```

Every value comes from the same `IndexDeviceUser` read that Oversigt and the old page use:

- `AdHocApp.HasAccess` (a live PropertyWorker with `TaskManagementEnabled`);
- `ArchiveApp.HasAccess` (a live "Kun arkiv" membership);
- `ChemistryApp.HasAccess` (View or Admin on a live property);
- `HalebidApp.HasAccess`;
- `TimeApp.HasAccess`;
- for Compliance (M6), a live property.

So Opsætning, Oversigt's "n af 6" and the old page's app columns always agree. Profiles and roles are joined in one
batched query, as in R9. The lock reasons are computed here, from the same rules the PUT uses.

### PUT

`PUT worker-functions`

```
body   { changes: [{ siteId, fn: 'adhoc' | 'archive' | 'chemical', value: bool }] }
answer OperationDataResult<WorkerFunctionsApplyResult>
WorkerFunctionsApplyResult {
  applied,                                    // cells written, plus cells already at their value (on purpose: done)
  refused: [{ siteId, fn, reason, message }]  // reason: localisation key; message: as shown
}
```

These make the whole request a 400, and nothing is written:

- a missing or empty body;
- more than 5000 changes (as N3);
- an `fn` that is not adhoc, archive or chemical;
- the same (siteId, fn) twice.

A refused cell answers HTTP 200 inside the result, as in N3.

**Server rules.**

1. The call runs under the per-tenant worker lock from R10 (`ComplianceWorkerCoverageService.LockedAsync`), as R13's
   bulk calls do, so it never runs at the same time as Redigér, Ophør or a bulk Tildel of the new view. The old page
   does not take this lock. The workers are handled in site id order, and each is read again just before its writes,
   so a save never sends back a model older than that read (a change on the old page in between is kept).
2. An unknown, removed or resigned worker refuses all of their cells (`ComplianceWorkerNotFound`).
3. These refuse one cell, before anything is written, by the same rules that lock the cell on screen:
   - `ComplianceWorkerFunctionsNoProperty` (Adhoc or Kemi on, with no live property);
   - `ComplianceWorkerFunctionsAdhocOpenTasks` (Adhoc off, with open Adhoc tasks);
   - `ComplianceWorkerFunctionsArchiveNeedsLogin` (Arkiv on, with no real e-mail);
   - `ComplianceWorkerFunctionsChemicalAdmin` (Kemi off, with Admin on a property; option B);
   - `ComplianceWorkerFunctionsChemicalRights` (Kemi off, with Remove, Stock or ManageLocations on a property).
4. A cell whose value already equals the current one is counted as applied, and nothing is written.
5. **Adhoc**: the assignment `Update` the old dialog's save ends with, on the worker's current properties and the
   current `TimeRegistrationEnabled`, with the new `TaskManagementEnabled`. It owns the flag: it writes every one of
   the worker's property rows and deploys or retracts the Adhoc eForms. Its refusal refuses the cell.
   *(my call)* `UpdateDeviceUser` is not called for Adhoc. That call also writes the flag, but it selects the rows by
   the SDK worker id instead of the site id (a bug on stable, sent to René as WORKER-id), and an Adhoc change split
   over two calls could leave the flag written without the eForms.
6. **Arkiv**: `UpdateDeviceUser` on the worker's model as `IndexDeviceUser` returns it, so every field the matrix does
   not show keeps its value, as R13's bulk Tildel sprog does. It writes the "Kun arkiv" membership. It also does what
   every save of the worker does (site name, device resync, time registration settings written back unchanged).
   Its refusal refuses the cell.
   Every write (Adhoc, Arkiv, Kemi) reads the worker again right before it, because another cell's write of the same
   worker may run first and take a while: a worker no longer active then refuses the cell (`ComplianceWorkerNotFound`),
   and the Adhoc and Arkiv saves are built from that fresh read.
7. **Kemi**: for each of the worker's live properties, through `IChemicalInventoryService.SetWorkerPermissionsAsync`
   as `ChemicalCaller.Web(userId)`, the same call Kemi › Rettigheder makes.
   - The call replaces all six flags, so the stored row is read first. Tick: View and Register on, the other four
     flags as stored.
   - Untick (option B): View and Register off.
   - The call throws on a refusal; a thrown refusal refuses the cell with its message. Properties already written stay
     written, as a Rettigheder save on that property would leave them.
8. A safety net: each written cell is read back from `IndexDeviceUser`. A cell that did not end at its target is
   refused with `ComplianceWorkerFunctionsNotApplied`. Why: UpdateDeviceUser answers success but skips its group
   work when the login cannot be touched, and a worker may have an e-mail but no login.

A failed assignment `Update` can leave the flag written on some rows; the cell is refused and shown, and the next read
shows what was stored.

### The Kemi untick (open for René)

M5 decides that a tick is View and Register; it does not decide what an untick does. The options, sent to René:

- **(A)** clear all six flags;
- **(B)** clear View and Register, and lock a worker who has Admin;
- **(C)** clear View, Register and Admin.

The recommendation, and what is built, is **B**: it writes exactly what a tick gives and never removes a right set
under Kemi. A or C is a one-function change.

## Code layout

- `Services/ComplianceWorkers/ComplianceWorkerFunctionsService.cs`: GET and PUT.
- `Services/ComplianceWorkers/WorkerFunctionRules.cs`: pure functions for the lock reasons and the validation, unit
  tested.
- `Controllers/ComplianceWorkerFunctionsController.cs`.
- `Infrastructure/Models/ComplianceWorkers/WorkerFunctionsModels.cs`.
- The draft scope moves to one shared static, `ComplianceDraftScope.For(db, userId)`. `AreaMatrixApplyService.DraftScope()`
  becomes a one-line call to it, so N3 answers the same.
- Angular, under `modules/compliance-module/components/worker-functions-page/`:
  - `ComplianceWorkerFunctionsPageComponent`;
  - `models/compliance-worker-functions-draft.ts`, pure draft functions (toggle, column, copy row, prune, totals,
    changes);
  - `models/compliance-worker-functions.models.ts`;
  - `services/compliance-worker-functions.service.ts`.
- The "Opsætning" button on `workers-page.component.html` opens the page.
- The route goes in `backend-configuration-pn.routing.ts`, declared before `compliance-module/workers`.
- i18n: new `Compliance worker functions: …` keys in da, enUS, deDE and ukUA.
- No new global SCSS. The matrix reuses the area matrix's table classes and the compliance pages' existing styles.

## Tests

- **Unit** (`BackendConfiguration.Pn.Test`): `WorkerFunctionRules`, covering each lock reason, a cell already at its
  value, the duplicate site, an empty change and the size cap.
- **Integration** (Testcontainers, `ComplianceWorkers/ComplianceWorkerFunctionsServiceTests.cs`):
  - Adhoc on and off writes `PropertyWorker.TaskManagementEnabled` on every one of the worker's properties, as the
    old dialog's two calls do.
  - Arkiv on and off adds and removes the "Kun arkiv" membership.
  - Kemi on sets View and Register on every property and keeps the other flags; Kemi off clears View and Register.
  - Each refusal reason, with nothing written for that cell while the worker's other cells still apply.
  - Kemi on a worker whose only property was removed is locked (no live property).
  - A worker outside the request is unchanged.
  - The GET values equal the old index's app flags.
  - The module switch is off: 404 (through the existing reflection test).
- **Unit** (vitest): the draft functions; the page (draft restored and pruned, locked cells never changed by the
  column or the row copy, the apply sends the changes then clears and reloads). The dialog's two columns are checked by
  the CI screenshots, not by vitest (jsdom does no layout).
- **Playwright** (CI, shard zp, new file `compliance-medarbejdere-funktioner.spec.ts`, names with a random suffix):
  - The read-only cells cannot be changed, and eBoard says "kommer senere".
  - A draft survives a reload in the same tab.
  - "Godkend og overfør" shows the diff. After the apply, the Oversigt Funktioner count for the worker moved by the
    number of applied cells.
  - A locked Arkiv cell (a worker without e-mail) cannot be ticked.
  - CI screenshots `r12-funktioner.png`, `r12-funktioner-draft.png`, `r12-approve-transfer.png` and
    `r12-approve-transfer-result.png` go into the zp folder. N3's `n3-approve-transfer.png` shows the dialog fix.

## What existing tenants see

Nothing: everything here, the Ejendomme dialog's two columns included, is behind the Compliance (ny) switch.

## Not in R12

- Role standards and "· standard" (R17).
- The eBoard column as "på hold" (EB4), and the deep link from eBoard (EB5).
- Beskeder and Udstyr (other modules).
- A web menu driven by functions.
- A draft stored on the account (E7).
