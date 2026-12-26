# Medarbejdere › bulk Tildel ejendom, gruppe, sprog on one shared assign service (R13, phase 8f): design

Status: design for roadmap step R13, "Bulk Tildel ejendom, gruppe, sprog through the pre-check, on one shared assign
service". Deps: R10 (merged, PRs #1687 and #1688). It builds on:

- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`,
  section "Step R13 (8f)";
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-medarbejdere-r9-design.md`;
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-grupper-r11-design.md`;
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-takeover-r10-design.md`.

The Skallen screens are the bulk bar and the three "Tildel" dialogs of `adm/medarbejdere.html` in René's copy "Skallen
for M6 (kopi)".

The roadmap note: "Assign Create has no dedupe, no live checks and no compensation; build one shared assign service
(also used by R9 once it exists) that skips or revives existing rows, requires a live property and site, and removes
this call's rows when the deploy fails. The unique (PropertyId, WorkerId) index follows in base release C (L2). Drop
'(hold bevares)'."

## Hard rule

- **The old pages are unchanged.** The old Medarbejdere page and its endpoints (`AssignmentWorkerController` Create and
  Update, the old bulk tag edit `BulkUpdateWorkerTags`) keep calling
  `BackendConfigurationAssignmentWorkerServiceHelper.Create` / `Update` exactly as today. Existing tenants see nothing
  different. See "Open question 1".
- **New code is reached only from the new view.** The bulk calls sit under
  `api/backend-configuration-pn/compliance-module`, are admin only, and answer 404 while the module is off.
- **The shared saves are not forked.** Every group and language change runs through `UpdateDeviceUser`, every property
  removal through the shared assignment `Update`, as Redigér does. Their refusals stay the safety net.
- **No migration.** R13 adds no table, column or index. The unique `(PropertyId, WorkerId)` index is L2 (base
  release C), not R13.

## The shared assign service

`Infrastructure/Helpers/PropertyWorkerAssignHelper.cs`, one static `AssignAsync`, reached through a new method on the
shared service, `IBackendConfigurationAssignmentWorkerService.Assign(PropertyAssignWorkersModel)`, which answers an
`OperationResult` like the old Create. Adding a method to the interface changes nothing for its present callers. It
gives one worker access to a list of properties, with the `TaskManagementEnabled` the caller passes: R9 Opret passes
false (as today), the bulk passes the worker's current flag (as `WorkerJoin` does).

1. **Live checks, before any write.**
   - The SDK site must exist and be live (`WorkflowState != Removed`). Otherwise `ComplianceWorkerNotFound`.
   - Every property must be live. Otherwise `ComplianceWorkerPropertyNotFound` (R9's key).
   - On a refusal, nothing is written.
2. **Dedupe and revive.** For each distinct property id:
   - a live `PropertyWorker` for `(PropertyId, WorkerId)` exists: **skipped**, and `Assign` leaves it exactly as it is
     (its `TaskManagementEnabled` too);
   - else a removed one exists: the newest (highest `Id`) is **revived**. It becomes `Created` again with the call's
     `TaskManagementEnabled` and `EntityItemId = null`. The old entity item was deleted with the unassign, and the
     work-order deploy makes a new one. Reviving instead of adding a row means L2's unique index finds no new
     duplicate;
   - else a new row is **created**, as the old Create does.
3. **Deploy**, for the created and revived rows only, the same way as the old Create (the code is a copy of
   its tail, not a shared extract, so the old Create stays byte for byte as it is):
   - each document of those properties is redeployed (`DocumentProperty.DocumentId`, the #1675 fix);
   - then `WorkOrderHelper.WorkorderFlowDeployEform` runs for those rows.
4. **Compensation.** When step 3 throws, this call's rows are removed again:
   - their work-order cases are retracted (`RetractEform`, new and ongoing), their entity items deleted and the
     property's device-user list renumbered, as the shared `Update` does for a removed property;
   - every created or revived row is deleted again (`Removed`);
   - the documents of step 3 are redeployed once more, so the other workers' document cases come back without this
     worker.

   Each compensation step is caught and logged on its own, so one failure does not stop the rest. The answer is the old
   Create's refusal, `ErrorWhileAssignmentsCreatingProperties`. Rows the call skipped are never touched.
The test seam is an optional `afterDeploy` delegate argument of `AssignAsync` (null in production). It runs after the
real deploy, and the integration test passes one that throws, so the compensation undoes a real deploy. No constructor
changes.

**Who uses it.**

- R9 Opret: `ComplianceWorkersService.CreateAsync` calls `workers.Assign` in place of `workers.Create`. For R9's
  inputs (a new site, distinct properties R9 has already checked) the result is the same rows, documents and work-order
  cases as today. What changes is the compensation on a failed deploy. R9 is behind the module switch, so no existing
  tenant sees it.
- R13 bulk "Tildel ejendom": every added property.
- Not used: the old pages (open question 1). Not used either: `WorkerJoin` (R10's takeover and R11's "Tildel
  Miljøteam"), which adds access through the shared `Update`, which already skips live rows. Moving it over is left
  for later, so R10's and R11's tests keep running the code they were written for.

## Bulk API

They run under R10's named lock (`compliance-worker-coverage`), so a bulk change and an Ophør or Redigér on the
new view never interleave.

| Call | Body |
|---|---|
| `POST workers/bulk/properties` | `{ siteIds, propertyIds, mode: "add" \| "replace", takeovers?, skipMiljoeteam? }` |
| `POST workers/bulk/groups` | `{ siteIds, tagIds, mode: "add" \| "replace" \| "remove", takeovers?, skipMiljoeteam? }` |
| `POST workers/bulk/language` | `{ siteIds, languageCode }` |

The answer is `WorkerBulkResultModel { results: [{ siteId, name, success, message? }], coverage? }`.

### Validation (400, nothing written)

- `siteIds` is not empty, and every id is an active worker (`ComplianceWorkerNotFound`).
- `propertyIds` / `tagIds` are not empty (`ComplianceWorkerBulkNothingChosen`, Skallen's "Vælg mindst én ejendom." /
  "Vælg mindst én gruppe."). The properties pass `Assign`'s live check once for the whole call, before any worker is
  written (`ComplianceWorkerPropertyNotFound`), and every tag is a live SDK tag (`ComplianceWorkerBulkGroupNotFound`).
- `mode` is one of the call's modes (`ComplianceWorkerBulkModeInvalid`).
- `languageCode` is an active SDK language (`ComplianceWorkerBulkLanguageInvalid`).

### What each mode changes, per worker

| Call / mode | Groups or properties after | What it loses (for the pre-check) |
|---|---|---|
| properties `add` | current ∪ chosen | nothing |
| properties `replace` | chosen | current − chosen |
| groups `add` | current ∪ chosen | nothing |
| groups `replace` | chosen | current − chosen |
| groups `remove` | current − chosen | current ∩ chosen |
| language | language = chosen | nothing |

A worker who would be in no group after `remove` or `replace` is allowed, as R11 decided for Grupper ("Skallen's 'skal
være i mindst én gruppe' block is not built"). The result then carries R9's note `ComplianceWorkerNoGroup` for that
worker. Miljøteam may be chosen like any group. Losing it runs the Miljøteam pre-check.

### Order

0. **Lock and validate** (above).
1. **Changes.** One R10 `CoverageChange` per worker who loses something (the table above).
2. **Direct calendar assignments.** For `properties replace`, R10's Redigér check (`ActiveEventsAssignedTo` on the
   lost properties, the shared `Update`'s own query) runs for every worker before any move. One hit refuses the whole
   call with the shared key, `WorkerStillAssignedToEventsCannotUnassignProperty`; the answer lists those workers, and
   nothing is written.
3. **Pre-check and move (R10).** R10's takeover step (`TakeOverAsync`, now `internal` and taking a list of changes;
   Ophør and Redigér pass one) runs once for all the changes: the gaps, the resolution, the moves first, then the
   reconcile. A pair is a gap only when nobody is left after *every* worker of the call who loses it. An unresolved gap
   answers the coverage refusal, and nothing is written. In `replace` and `remove` **every selected worker** is left
   out as a successor and as a candidate, not only those who lose something: the apply step rewrites their groups or
   properties and would undo a takeover given to them. R10's constructor, endpoints and behaviour do not change.
4. **Apply**, worker by worker in site id order, on the models read once after the moves.
   - properties: `Assign` with the chosen properties, then for `replace` the shared `Update` with exactly the chosen
     properties and the worker's time and task flags, as Redigér does (it sets the task flag on every live row, as
     today), so access is added before it is removed. After the loop, one calendar reconcile runs for the groups of
     every worker who got a property: a worker already in a group who gets access must also get the group's tasks
     there (the hole R10 found). The reconcile is idempotent.
   - groups and language: `UpdateDeviceUser` with the new groups or language, exactly as Redigér saves.
   - One worker's refusal or failure is recorded in `results`, and the next worker goes on. A failure halfway leaves
     extra coverage, never missing coverage: the moves are done first, and a worker whose save fails keeps what they
     had.

## Screens

The Medarbejdere view, tab Aktive (Ophørte gets no bulk bar: Skallen's "Slet valgte" is X3, not built).

- **Selection.** A checkbox column comes first.
  - Its header box selects or clears every row shown. A row's box selects that worker.
  - The selection is cleared after a bulk change. When the list reloads (a tab, a filter), only the selected
    workers still shown are kept.
  - Ids: `#complianceWorkersSelectAll`, `.complianceWorkerSelect` (one per row).
- **Bulk bar** (`#complianceWorkersBulkBar`), between the filters and the table:
  - "‹n› valgt", or with nothing selected "Vælg medarbejdere for at tildele ejendom, gruppe eller sprog";
  - the buttons "Tildel ejendom", "Tildel gruppe" and "Tildel sprog" (`#complianceWorkersBulkProperties`,
    `#complianceWorkersBulkGroups`, `#complianceWorkersBulkLanguage`), disabled while nothing is selected;
  - "Ryd valg" (`#complianceWorkersBulkClear`) while something is selected.
- **Dialog** `ComplianceWorkerBulkAssignDialogComponent` (`components/workers-page/bulk-assign/`), one component with
  three kinds.
  - **Tildel ejendom til ‹n› medarbejdere.** A property list with checkboxes and a search. Radios "**Tilføj adgang** ·
    de beholder de ejendomme, de har i forvejen" and "**Erstat adgang** · de får kun adgang til de valgte". Skallen's
    "Ejendomsgrupperne i chatten følger med af sig selv." is dropped: this plugin has no chat.
  - **Tildel grupper til ‹n› medarbejdere.** A group list with checkboxes. Radios "**Tilføj** · de beholder de grupper,
    de er i i forvejen", "**Erstat** · de er kun i de valgte grupper" and "**Fjern** · de tages ud af de valgte
    grupper". "Erstat" carries no "(hold bevares)" (holds are EB4). Skallen's stald warning is EB4 too and is not
    shown.
  - **Tildel sprog til ‹n› medarbejdere.** "Sprog i appen" select, with the note "Appen skifter sprog, næste gang
    medarbejderen åbner den."
  - Every kind lists the first ten names, then "og ‹n› mere".
  - Buttons: "Annullér" and "Tildel". "Vælg mindst én ejendom." / "Vælg mindst én gruppe." show as the dialog's error
    when nothing is chosen.
  - Ids: `#complianceWorkerBulkDialog`, `#complianceWorkerBulkMode-‹mode›`, `.complianceWorkerBulkOption` (one per
    property or group), `#complianceWorkerBulkLanguageSelect`, `#complianceWorkerBulkSaveBtn`,
    `#complianceWorkerBulkCancelBtn`, `#complianceWorkerBulkError`.
- **Takeover.** On the coverage refusal, the dialog shows R10's `ComplianceWorkerTakeoverComponent` in place of its
  form, in mode `save` ("Overtag og gem" / "Gem uden at tildele"). The leaving name is the worker's name for one worker,
  else "‹n› medarbejdere" (Skallen). "Tilbage" returns to the form with the choices kept. Confirming posts again with
  the takeovers. The component is not changed.
- **Result.** Once the call has answered, the dialog closes and the page shows Skallen's text in the success alert
  (`#complianceWorkersMessage`):
  - "‹n› medarbejdere har fået adgang til ‹ejendomme›." / "… har nu kun adgang til …";
  - "… er nu også i ‹grupper›." / "… er nu kun i …" / "… er taget ud af …";
  - "… har nu sproget ‹navn› (‹kode›)."

  ‹ejendomme› are the names when there are at most three, else "‹n› ejendomme". The count is the workers that
  succeeded. Workers that failed are listed in the error alert (`#complianceWorkersBulkFailures`), "‹navn›: ‹årsag›".
  Then the list and the Miljøteam banner reload.
- **Texts and styling.** The texts are translation keys `Compliance bulk: …` in da, en-US, de-DE and uk-UA. The
  styling reuses the compliance dialogs' and lists' classes, with no new SCSS. If the checkbox column needs a width
  rule, the existing table classes are searched first.

## Tests

No existing test file is edited. The page gains a column and a bar; if an existing spec counts the page's columns or
cells and breaks, it is reported, not edited.

- **Unit (C#, new `WorkerBulkRulesTests`).** The pure table above: each call and mode gives the right groups or
  properties after, and the right `CoverageChange`. Validation of empty lists and of modes.
- **Integration (CI), the shared assign service.** New fixture `ComplianceModuleSwitchOnPropertyWorkerAssignTests` in
  `…Integration.Test.ComplianceWorkers`, on `LederWorkerTestBase`:
  - a repeated assign makes no second row, and the skipped row keeps its task flag;
  - a removed row is revived (same `Id`, `Created`, `EntityItemId` null, the call's task flag) and no new row is added;
  - a removed property is refused, and nothing is written;
  - a removed site is refused, and nothing is written;
  - a forced failure after the real deploy removes the call's created and revived rows, leaves a skipped row
    untouched, and the other worker's document case is deployed again;
  - documents: a property with a document gives the new worker the document case (the #1675 behaviour, through the
    new service).
- **Integration (CI), bulk.** New fixture `ComplianceModuleSwitchOnWorkerBulkAssignTests`, same namespace and base. It
  reads the rollout and control tables (switch-on prefix) and WorkerGroupSettings (part 8 namespace), so both guards
  pass unedited:
  - properties `add` gives two workers the property, and a second call adds no row;
  - properties `replace` removes the others;
  - properties `replace` that leaves a gap (a group with a control) is refused with the coverage, and nothing is
    written; with a takeover it moves first, then applies;
  - groups `add`, `replace` and `remove`;
  - `remove` of the last Miljøteam member gives a Miljøteam gap, and `skipMiljoeteam` applies;
  - two workers of one call both losing the same pair: a single takeover resolves it;
  - a selected worker named as successor in `replace` or `remove` is refused (`ComplianceWorkerTakeoverInvalid`), and
    nothing is written;
  - the language is set on every worker;
  - a direct calendar assignment on a lost property refuses the whole call with the shared key, before any move;
  - a removed property or an unknown tag is refused (400).

  R9 Opret through the new service is covered by R9's existing fixture, unedited, and the single-change takeover by
  R10's.
- **Unit (vitest, new files).** `bulk-assign-dialog.component.spec.ts`: the kinds, the modes, the error when nothing is
  chosen, the coverage refusal switching to the takeover step and the post with takeovers. `workers-page.bulk.spec.ts`:
  selecting, select all, the bar's text and buttons, clearing on a tab change, and the result texts.
- **Playwright (CI, shard zp, new `compliance-medarbejdere-bulk.spec.ts`).** Setup goes through the API:
  - select two workers, "Tildel ejendom" (Tilføj): both rows show the property;
  - "Tildel gruppe" Erstat taking a group with an open control off its last member shows the takeover step; "Overtag og
    gem" applies;
  - "Tildel sprog" sets the language column.

  A screenshots spec writes `bulk-bar`, `bulk-ejendom`, `bulk-gruppe`, `bulk-takeover` and `bulk-sprog` into the zp
  artifact folder.

## Before and after

One claude.ai page built from the CI screenshots. Before is R10's Medarbejdere list, with no selection and no bulk bar.
After is the bulk bar, the three dialogs, and the takeover step on a bulk change.

## What existing tenants see

Nothing: see the hard rule and open question 1.

## Open questions to René (the recommendation is what is built)

1. **Route the old pages through the new service?** Doing so would change, for existing tenants:
   - a repeated assign of a property the worker already has would make no second `PropertyWorker` row (today:
     a second row, and a second work-order case and entity item);
   - assigning a removed property or a removed site would be refused (today: a row pointing at it);
   - a failed document or work-order deploy would remove the call's rows (today: the rows stay, half deployed).

   Recommendation: not in R13. Do it together with L2, behind golden tests that pin today's results for normal inputs,
   because L2's index forces the dedupe on the old pages anyway.
2. **Existing duplicate `PropertyWorker` rows.** The phase 8 spec said L2 comes "after R13 has cleaned duplicates". R13
   cleans none: deleting existing rows changes existing tenants' data. Recommendation: L2's migration step owns the
   cleanup (it must run before the index anyway), with its own report of what it merges.

## Left for later

- `WorkerJoin` (R10 takeover, R11 "Tildel Miljøteam") on the new service.
- Stald groups and holds in the bulk dialogs (EB4).
- N6 import reuses `Assign` for its commit.
