# Medarbejdere › coverage pre-check and takeover (R10, phase 8c): design

Status: design for roadmap step R10, "Coverage pre-check and takeover endpoint (groups only): move first, then
resign". Deps: R9 (merged, PRs #1674–#1677) and R11 (merged, PRs #1679, #1681, #1684). It builds on:

- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`,
  section "Step R10 (8c)", and ruling M4;
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-medarbejdere-r9-design.md`;
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-grupper-r11-design.md`.

The Skallen screens are "En ejendom står uden Miljøteam" (`mtadv` in René's copy "Skallen for M6 (kopi)",
`adm/medarbejdere.html`) and "Vælg, hvem der overtager" (`dkadv`, as recorded on the M6 answers page).

## Hard rule (M4)

- **The old page is unchanged.** The old Medarbejdere page and its endpoints keep the old refusal and nothing else.
- **The shared refusals are not forked.** These are the refusals for resign, worker delete, and property unassign
  through `ActiveEventsAssignedTo`. They stay inside the shared save as the safety net. Every R10 write runs through
  the same shared calls the old page uses: `UpdateDeviceUser` and the property assignment `Update`.
- **New code is reached only from the new view.** It sits under `api/backend-configuration-pn/compliance-module`, is
  admin only, and answers 404 while the module is off. A tenant without the module reads none of the tables below.
- **No migration.** R10 adds no table and no column.

## The rule

A group with tasks on a property must keep at least one active member with access there. A worker who is the last such
member must not leave that coverage unless someone takes it over.

A worker **loses coverage of (property P, group T)** when they are a live member of T, have access to P, and the
change ends one of those:

- **Ophør**: every pair the worker covers.
- **Redigér**: the pairs whose group is taken off (`removedTagIds`) or whose property is taken off
  (`removedPropertyIds`).

"Live member" is the shared rule of `IWorkerTagMembershipService`. "Access" is a live `PropertyWorker`.

A lost pair is a **gap** when nobody else covers it afterwards. That means no other live member of T with access to P,
leaving out every worker in the same request who loses that pair. There are two kinds of gap.

- **Required.** The group has responsibilities on P. They are counted per source:
  - `controls`: live `ControlTaskLink`s on P with `AreaRulePlanningId > 0`, `State != Closed` and
    `WrittenWorkerTagId = T`. These are R11's "Åbne opgaver i Kontroller".
  - `rollouts`: live `ControlRolloutProperty` rows on P of a live rollout whose group
    (`WorkerTagId ?? rollout.DefaultWorkerTagId`) is T. A rerun of such a rollout refuses a group without members
    on the property (`GroupHasNoMembers`), so it counts even with no open control. Decision: a rollout counts.
  - `calendar`: live, active (`Status`) old-calendar tasks (`AreaRulePlanning`) on P with a live
    `AreaRulePlanningWorkerTag` for T.
  - `adhoc`: open Adhoc tasks on P with a live `AdhocTaskGroupAssignment` for T. "Open" uses the Adhoc list's own
    rule: In progress, or New/Unspecified and neither completed nor archived, plus "Til fordeling".
- **Miljøteam.** T is the live Miljøteam group (by its `WorkerGroupSetting` id, R11) and has no responsibilities on
  P. A successor is offered, but the admin may go on without one: "Ophør uden at tildele" / "Gem uden at tildele"
  (M9). When Miljøteam also has responsibilities on P, the gap is required (kind `required`).

Holds are not part of R10. They join at EB4 by reading SDK `TeamMembers`.

### Not covered by R10 (open question to René; the recommendation is what is built)

- **Direct calendar assignments** (`PlanningSites` naming the leaving worker). These are not moved. The pre-check runs
  the same shared query the refusal uses, `ActiveEventsAssignedTo`. On Ophør it checks every property. On Redigér it
  checks the removed properties, with no tags, just as the shared assignment `Update` checks. When it finds one, it
  answers the shared message (`WorkerStillAssignedToEventsCannotResign` /
  `WorkerStillAssignedToEventsCannotUnassignProperty`) **before any move**. So a takeover is never written for a save
  that the shared save would refuse anyway. The shared save still runs its own check.
- **Direct Adhoc assignments** (`AdhocTaskAssignment.WorkerId`). These are per person, not per group, and stay as
  they are today.

## Commit order: move first, then the shared save

A save or Ophør with takeovers runs in this order:

0. **Lock and validate.** The whole step runs under one named lock (`compliance-worker-coverage`, the MySQL named
   lock the groups page uses), so two admins on the new view cannot each resign one of a pair's last two members on
   the other's cover; the second waits and then sees the gap. The old page does not take the lock (M4). Then R9's own
   validation of the request runs (`WorkerValidation.Resign`, or the save validation with employee number, role and
   properties), so a request R9 would refuse moves nothing.
1. **Recompute the gaps** on the server for this change. The browser's list is only a proposal.
2. **Check the direct calendar assignments** (above). On a refusal, nothing has been written yet.
3. **Check the takeovers.**
   - Every required gap needs a takeover `{ propertyId, tagId, successorSiteId }`.
   - A Miljøteam gap needs a takeover, or `skipMiljoeteam = true`.
   - Only takeovers for current gaps are read. A takeover for a pair that is no longer a gap is ignored, unchecked,
     because someone else covered it in the meantime.
   - The successor of a current gap must be an active worker and not the leaving one. Otherwise the answer is
     `ComplianceWorkerTakeoverInvalid`, and nothing is written.
   - `skipMiljoeteam` lets Miljøteam gaps without a takeover through; Miljøteam gaps that have one are still moved.
   - While a gap is unresolved, the answer is the coverage refusal (see API), and nothing is written.
4. **Move.** For each successor, in site id order:
   - If they lack access to one of the properties of their takeovers, the shared assignment `Update` runs with their current
     properties plus the new ones (and their current time and task flags).
   - Their model is then read again.
   - `UpdateDeviceUser` runs with their current groups plus the taken-over ones.

   This is R11's "Tildel Miljøteam" order, so the successor never sits in a group without access to the property. The
   code is one helper, `WorkerJoin`, which R11's assign now calls too; R11's existing tests cover that path unchanged.
   `UpdateDeviceUser` reconciles the calendar only for the groups it adds. A successor who was in the group already
   and got only the property access would miss the group's deployed tasks, so after the moves the takeover runs the
   same reconcile (`ReconcileEventsForWorkerTagsAsync`) for the taken-over groups. Reconcile is idempotent.
5. **The shared save.** Then the unchanged R9 call runs, exactly as the old page saves. For Ophør that is
   `ComplianceWorkersService.ResignAsync` (`UpdateDeviceUser` with `Resigned` and no groups). For Redigér it is
   `UpdateAsync` (`UpdateDeviceUser`, then the assignment `Update`).

**A failure halfway leaves extra coverage, never missing coverage.** If a move fails, the shared save is not reached
and the leaving worker keeps everything. If the shared save refuses or fails after the moves, the successors keep the
groups and access they were given, and the leaving worker is unchanged. The answer then is the shared save's own
refusal.

Because of the lock, two saves on the new view cannot leave a gap neither admin saw. A save on the old page at the
same moment can, as it can today; the old page is not changed (M4).

## API

All calls are under `api/backend-configuration-pn/compliance-module`, admin only, and answer 404 while the module is
off.

| Call | Body | Answer |
|---|---|---|
| `POST workers/coverage-check` | `{ siteId, removedTagIds?, removedPropertyIds?, resign }` | `WorkerCoverageModel` |
| `POST workers/{siteId}/resign` | R9's `{ resignedAt, reason, reasonText? }` plus `takeovers?`, `skipMiljoeteam?` | `WorkerResignResultModel { coverage? }` (was a plain `OperationResult`; success is unchanged) |
| `PUT workers/{siteId}` | R9's `WorkerSaveModel` plus `takeovers?`, `skipMiljoeteam?` | R9's `WorkerSaveResultModel` plus `coverage?` |

`WorkerCoverageModel`:

- `gaps: [{ propertyId, propertyName, tagId, tagName, kind, openCount, rollouts }]`, where `kind` is `required` or
  `miljoeteam`, `openCount` counts open controls, old-calendar group tasks and open Adhoc group tasks, and `rollouts`
  counts the rollouts using the group there;
- `candidates: [{ siteId, name, roleName?, propertyIds }]`: every active worker except the leaving ones, sorted by
  name. The browser splits them per gap into "Har adgang til ‹ejendom›" and "Andre – får adgang".

This supersedes the phase 8 `source`/`miljoeteamGaps`/per-gap `candidates` shape; no ruling changes.

**The coverage refusal** answers HTTP 200, `success = false`, an **empty message** and the coverage in the model. The
empty message is there because the host's `ApiBaseService` shows every non-empty refusal message as an error toast,
and here the step is part of the flow, not an error. Every other refusal keeps its localised message. The
coverage-check call itself always answers `success = true`.

R13 (bulk Tildel) reuses the same service with several workers in one change. That is why the gap rule leaves out
"every worker in the same request". The internal call takes a list of changes, and the endpoint takes one.

### Code

- New: `Services/ComplianceWorkers/ComplianceWorkerCoverageService.cs`, which holds the gaps, the check and the
  move, and `WorkerJoin.cs`, the access-then-group helper.
- The controller's Resign and Update go through the new service, which calls R9's service last.
- The constructors of `ComplianceWorkersService` and `ComplianceWorkerGroupsService` do not change, so their
  fixtures do not change.
- `ComplianceWorkersService.ValidateSaveAsync` becomes `internal` (no signature change) so the takeover validates
  first.
- New refusal keys go in `Resources/localization.json` in every shipped locale: `ComplianceWorkerTakeoverInvalid`
  and `ComplianceWorkerBusy` (the lock was not granted in 15 seconds).

## Screens

The takeover step is one standalone component, `ComplianceWorkerTakeoverComponent`
(`components/workers-page/takeover/`). It is shown **inside** the dialog that was saving, replacing its content as
Skallen does, so no second dialog opens.

- **Ophør dialog.** "Ophør" posts as today. On the coverage refusal, the dialog shows the takeover step.
- **Redigér dialog.** "Gem" puts as today. On the coverage refusal, the dialog shows the takeover step.

Layout:

- **Title.** "Vælg, hvem der overtager" when a required gap exists. Otherwise Skallen's "En ejendom står uden
  Miljøteam" / "‹n› ejendomme står uden Miljøteam".
- **Text.**
  - Required: "En gruppe med opgaver på en ejendom skal altid have mindst én aktiv medarbejder med adgang dertil."
    ('eller et hold' is dropped until EB4, M2.)
  - Miljøteam: "‹navn› er den sidste fra Miljøteam på denne ejendom / disse ejendomme. Vælg, hvem der overtager
    Miljøteam, før ophøret gemmes / ændringen gemmes."
- **One row per gap.** "‹gruppe› på ‹ejendom› · ‹n› åbne opgaver" (or "· bruges i en udrulning" when only rollouts
  count, or "· Miljøteam"). Each row has a select "Vælg medarbejder …" with the optgroups "Har adgang til ‹ejendom›"
  and "Andre – får adgang" (sorted by name, Danish collation).
- **Note.** "Overtagelse: ‹navn› kommer i gruppen og får adgang til ejendommen, hvis vedkommende ikke har den.
  Derefter gemmes."
- **Direct calendar assignments** (when the shared refusal comes back) are shown as the dialog's error, as today.
- **Buttons.**
  - "Tilbage" goes back to the form, with the choices kept.
  - "‹Ophør/Gem› uden at tildele" is shown only when every gap is a Miljøteam gap, and sends `skipMiljoeteam` with
    no takeovers.
  - The primary button is "Overtag og ophør" / "Overtag og gem". It is enabled once every required gap has a choice,
    and sends the chosen takeovers. When a Miljøteam row is left empty it also sends `skipMiljoeteam`, as Skallen's
    "Tildel (x af n)" allows.
- A second coverage refusal (the gaps changed meanwhile) shows the new list with the choices that still fit.
- **Ids.** `#complianceWorkerTakeover`, `#complianceWorkerTakeoverTitle`, `.complianceWorkerTakeoverGap` (one per
  gap), `#complianceWorkerTakeoverSelect-‹propertyId›-‹tagId›`, `#complianceWorkerTakeoverBackBtn`,
  `#complianceWorkerTakeoverSkipBtn` and `#complianceWorkerTakeoverSaveBtn`.
- **Texts and styling.** The texts are translation keys `Compliance takeover: …` in da, en-US, de-DE and uk-UA. The
  styling reuses the compliance dialogs' classes, with no new SCSS.

The resign and worker dialogs gain only the error branch and the step. Their success paths and calls are unchanged.
So the existing unit specs (`resign-dialog.component.spec.ts`, `worker-dialog.component.spec.ts`,
`workers-page.component.spec.ts`, `workers-page.miljoeteam.spec.ts`) stay as they are. New behaviour gets new spec files.

## Tests

No existing test file is edited.

- **Unit** (vitest, new files):
  - `takeover.component.spec.ts`: titles for required and Miljøteam-only gaps, the split into optgroups, the enabled
    state, skip shown only for Miljøteam, and the emitted takeovers;
  - `resign-dialog.takeover.spec.ts`: a coverage refusal shows the step, and "Overtag og ophør" posts again with the
    takeovers;
  - `worker-dialog.takeover.spec.ts`: the same for Gem.
- **Unit** (`BackendConfiguration.Pn.Test`, new): `WorkerCoverageRulesTests` for the pure parts: which pairs a change
  loses, required against Miljøteam, the resolution check (missing, skip, stale takeover ignored, the leaving worker
  as successor refused).
- **Integration** (CI). A new fixture, `ComplianceModuleSwitchOnWorkerTakeoverTests`, in namespace
  `…Integration.Test.ComplianceWorkers` on `LederWorkerTestBase`. It reads the rollout and control tables
  (NewTableGuard switch-on prefix) and the WorkerGroupSettings (PartEightTableGuard namespace), so it passes both
  guards and neither is edited.
  - Each source (control, rollout, calendar group task, Adhoc group task) makes a required gap for the last member,
    and none when a second member with access exists.
  - The last Miljøteam member gives a Miljøteam gap. Resign with `skipMiljoeteam` resigns.
  - Ophør without takeovers is refused with the coverage model, and nothing is written.
  - Ophør with a takeover moves first: the successor gets the property access and the group, then the worker is
    resigned.
  - A forced failure after the move leaves the worker unresigned and the successor assigned. The test seam is an
    `internal` init-only property `AfterMove` (a callback, null in production) that runs between the move and the
    shared save; the test uses it to add a direct calendar assignment, so the shared resign refuses. No constructor
    changes for it.
  - A successor already in the group, missing only the property access, gets the access, and the reconcile runs.
  - A direct calendar assignment refuses with the shared key before any move, and the successor is unchanged.
  - Redigér removing a group or a property makes the gap. A stale takeover is ignored.
  - The old page's resign is unchanged: `UpdateDeviceUser` with `Resigned` and the worker's empty groups (as R9
    sends them) still resigns the last member of a group with tasks, and still refuses only on direct assignments.
- **Playwright** (CI, shard zp, new `compliance-medarbejdere-takeover.spec.ts`). Setup goes through the API: a
  property, a group with an open Compliance control (seeded through the existing rollout API or the DB helper), two
  workers.
  - Ophør of the last member shows the step. "Overtag og ophør" with the other worker resigns, and the successor now
    has the group.
  - Redigér taking the group off shows the step.
  - The Miljøteam-only case shows "Ophør uden at tildele".
  - A screenshots spec writes `takeover-ophoer`, `takeover-redigeer` and `takeover-miljoeteam` into the zp artifact
    folder.

## Before and after

One claude.ai page built from the CI screenshots. Before is R9's Ophør, which resigns the last member silently and
leaves the group's tasks with nobody. After is the takeover step on Ophør and Redigér, and the Miljøteam-only step.

## Left for later

- R13 bulk Tildel calls the same service with several workers.
- EB4 adds holds as a source.
- Moving direct calendar and Adhoc assignments is a later step, if René wants it.
- R11's "Tildel Miljøteam" has the same reconcile hole for a member who only gets access; it is not changed here.
