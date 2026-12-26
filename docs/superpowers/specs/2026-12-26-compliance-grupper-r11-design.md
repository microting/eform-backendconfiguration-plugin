# R11 (phase 8b): Grupper, Ansvarsområde, Miljøteam, "Opret standardgrupper": build design

Status: design for roadmap step R11. Size M. Deps: R9 (merged, PRs #1674-#1677) and N4
(EformBackendConfigurationBase 11.0.20, `WorkerGroupSetting`). The rulings are in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`
(step R11, M2, M3, M9). This spec does not reopen them. It turns R11 into files, contracts and tests. Where it makes
a choice the phase 8 spec leaves open, the choice is marked *(my call)*. The R9 build spec,
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-medarbejdere-r9-design.md`,
gives the patterns reused here.

## Hard rule

**No existing tenant may see any change in what they already use.**

- Everything new is admin only and sits behind the Compliance (ny) switch. There is one new controller,
  `ComplianceWorkerGroupsController`, with `[Authorize(Roles = EformRole.Admin)]` and
  `[ServiceFilter(typeof(ComplianceModuleFilter))]` under `api/backend-configuration-pn/compliance-module`.
  `ComplianceModuleControllersTests` covers it by reflection, without being edited.
- There is one new route, `compliance-module/worker-groups`. It is a sibling in
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eform-client/src/app/plugins/modules/backend-configuration-pn/backend-configuration-pn.routing.ts`
  with `AuthGuard`, `IsAdminGuard` and `complianceModuleGuard`, declared before `compliance-module`, as R9's `workers`
  route is. It adds no module tab: three existing specs pin the tab list, and that decision is pending. The page is
  reached by URL and by a link on R9's Medarbejdere page.
- **Turning the module on writes nothing (M9).** Miljøteam and the standard groups are written only by the new view:
  on its first use, by "Opret standardgrupper", or by an explicit action. The old "Etiketter" filter and the old
  Medarbejdere page are unchanged until an admin uses the new view.
- The old worker-tags endpoint (`GET api/backend-configuration-pn/worker-tags`) and its rule ("a tag is a worker group
  iff it has a live member") are not touched.
- `WorkerGroupSettings` is read and written only from the `ComplianceWorkers` test namespace. R9's
  `PartEightTableGuard` already guards it, and it is not edited.
- Group membership is written only through the shared `UpdateDeviceUser`, the same save as the old page and R9's
  Redigér. The property access added by "Tildel Miljøteam" is written only through the shared assignment `Update`.
  The new service never writes `SiteTags` or `PropertyWorkers` itself.

## Scope

Built here:
- the Grupper page: list, detail, Ny gruppe, Navn and Ansvarsområde edits, Slet when empty, members with Tilføj and
  Fjern, and "Åbne opgaver i Kontroller – hvem kan løse dem";
- Miljøteam: ensure on first use, lock, and repair after a delete from outside;
- "Opret standardgrupper" with a preview;
- the Miljøteam banner and the "Tildel Miljøteam på ‹ejendom›" dialog.

Not built here:
- Stald on a group and every eBoard text on the Grupper page (EB4: holds are SDK teams, M2, not groups);
- the "… står uden Miljøteam" prompt before a save or Ophør, and the takeover (R10);
- bulk Tildel gruppe (R13);
- "Klar til drift" (N5).

## What counts as a group

The SDK has one `Tags` table and no discriminator. A tag is a group on the new page when it has a live member (the
existing rule, from `IWorkerTagMembershipService.GetTagIdsWithLiveMembersAsync`) **or** a live `WorkerGroupSetting`.
The second clause makes a group created on this page visible before anyone joins it. Only live tags
(`WorkflowState == created`) are listed, as in the old list. Template tags with no members stay out, as today.

Members are the live members of the tag, from `GetLiveMemberSiteIdsByTagAsync` (live site, not resigned). They are
shown with name, initials (from `WorkerProfile`, else none) and role.

## Data

N4's `WorkerGroupSetting(TagId unique, Description, Kind)`, with `Kind` 0 = Normal and 1 = Miljoeteam. No migration.

- `Description` is the Ansvarsområde. It is free text, trimmed, at most 500 chars *(my call)*, and empty means null.
- A setting row is written the first time the new view saves anything about a tag: create, Ansvarsområde, standard
  groups, or Miljøteam. A legacy group gets one on its first Ansvarsområde edit. Before that, it shows an empty
  Ansvarsområde.
- **Names.** A name is trimmed and 1..255 chars (the SDK column). It must be unique among groups (as defined above),
  ignoring case: `ComplianceWorkerGroupNameInUse` (ruling R11). An eForm template tag with the same name does not
  block it. Holds join the check at EB4.
- New tags are written as `new Tag { Name }.Create(sdkDb)`. They do not go through `Core.TagCreate`, which revives a
  removed tag that has the same name, together with its old id and memberships *(my call)*.
- Every write that can create or rename a tag (create, rename, standard groups, ensure, repair) runs under one MySQL
  named lock on the plugin database. The lock is `compliance-worker-groups`, held through the existing
  `InboxNamedLock.RunAsync` helper with the new name, held as a constant in the new service (no edit to the inbox
  file). So two tabs of the new view can never create the same name or two Miljøteams. The lock does not cover the
  host's or the archive's own tag creation (`inbox-tag-create`), so a duplicate against a tag made there is still
  possible, as it is today. A lock that is not granted within 15 s answers `ComplianceWorkerGroupBusy`.
- A setting row that already exists for a tag, removed or not, is revived and updated, never inserted again: `TagId`
  is unique and unfiltered.

## Miljøteam (M9)

`MiljoeteamStore` in `Services/ComplianceWorkerGroups/`:

- **State.** The live setting with `Kind = Miljoeteam` has one of three states:
  - `missing`: there is no such setting;
  - `ok`: it points at a live tag;
  - `deletedOutside`: it points at a tag that was removed or no longer exists.
- **Ensure** (`POST worker-groups/miljoeteam/ensure { repair: false }`). The Grupper page calls it when it opens,
  the Oversigt banner calls it when it opens, and "Opret standardgrupper" calls it too. A GET stays read-only. It
  answers the state together with the banner's coverage (below), so each page needs one call. It writes only when the
  state is `missing` (or on repair), and the fast path (`ok`) takes no lock.
  - `ok`: nothing is written.
  - `missing`: it adopts the lowest-id live tag whose trimmed name equals "Miljøteam" (ignoring case), or else creates
    the tag "Miljøteam". Then it writes the setting with `Kind = Miljoeteam`. When the adopted tag already has a
    Normal setting, that row's `Kind` is changed. This is the one adoption by name. From then on the lookup is by
    `TagId`, so a rename in the host's "Redigér etiketter" is followed.
  - `deletedOutside`: nothing is written. The page shows "Miljøteam er slettet udefra · Opret Miljøteam igen".
- **Repair** (the same call with `{ repair: true }`, "Opret Miljøteam igen", acts only from `deletedOutside`). An admin action, so it may look up
  by name again *(my call: the name must stay unique)*. It adopts a live tag named "Miljøteam" if one exists, or else
  creates one. The old setting is removed and the new target gets the Miljoeteam setting. The members of the deleted
  tag are not restored.
- **Lock.** The plugin refuses to rename or delete Miljøteam: `ComplianceWorkerGroupLocked`. Its Ansvarsområde can
  still be edited *(my call)*. On the Grupper page it has no Navn field, no Slet and no member editing. The page shows
  the Skallen sentence: "Gruppen er låst: der skal være mindst én fra Miljøteam pr. ejendom, og det styres under
  Redigér på den enkelte medarbejder." People join Miljøteam through Redigér or "Tildel Miljøteam".
- A rename in the host cannot be stopped and is accepted. A delete in the host is detected as `deletedOutside`.

## Standard groups (M3)

`WorkerGroupNames` (pure, unit tested, also the name rules) holds the eight names in this order: Teknik og vedligehold, Foder, Vask og
hygiejne, Sundhed og medicin, Levering og logistik, Gylle, Kontor, Mark.

- `GET worker-groups/standard/preview` returns `[{ name, exists }]` plus `miljoeteamMissing`. A name exists when a
  group already has it, compared the same way as in the uniqueness check. It stays a server call because the list on
  the page does not carry every tag name the POST re-checks against.
- The dialog lists the names. New ones are ticked, and existing ones are greyed with "findes allerede – springes
  over". The dialog says "Opretter også Miljøteam, hvis den mangler (overtager en eksisterende 'Miljøteam'-etiket)",
  and the button reads "Opret ‹n› grupper".
- `POST worker-groups/standard { names }` runs under the lock. It accepts only names from the list, skips every name
  that exists by then, creates a tag and a Normal setting with a null Ansvarsområde for each remaining name, then runs
  Ensure. It answers `{ created, skipped }`. Nothing is deleted or re-pointed, and old groups stay as they are.

## Group detail

- **Ny gruppe** (`POST worker-groups { name, description }`): Navn *, Ansvarsområde ("Hvad tager gruppen sig af?").
  Errors are "Skriv et navn." (`ComplianceWorkerGroupNameRequired`) and the name check. The success message is
  "‹navn› er oprettet. Tryk Tilføj ud for de medarbejdere, der skal være med."
- **Redigér** (`PUT worker-groups/{tagId} { name, description }`): Navn and Ansvarsområde are saved by one Gem button
  *(my call: Skallen saves as you type, but the other compliance pages have explicit saves)*.
- **Slet** (`DELETE worker-groups/{tagId}`) is allowed only when the group is empty. It is refused while the group has
  a live member: "Tag medarbejderne ud af gruppen først" (`ComplianceWorkerGroupNotEmpty`). It is also refused while
  the group is in use (`ComplianceWorkerGroupInUse`) *(my call: deleting it would leave tasks that reach nobody)*:
  a live `ControlRollouts.DefaultWorkerTagId`, a live `ControlRolloutProperties.WorkerTagId`, a live
  `ControlTaskLinks.WrittenWorkerTagId` with `State != Closed`, or a live `AreaRulePlanningWorkerTags.TagId` (the old
  calendar's group tasks). Slet soft-deletes the
  SDK tag and the setting.
- **Members.** "I ‹gruppe› ‹n›" lists the members, with Fjern on each (Normal groups only). "Alle medarbejdere ‹n›"
  has "Søg navn eller initialer" and a Tilføj button on each non-member (active workers only, read from R9's
  `GET workers`, so no new read).
  - `POST worker-groups/{tagId}/members/{siteId}` and `DELETE …/members/{siteId}`. Each one reads the worker's current
    model from `IndexDeviceUser`, adds or removes the tag id, and calls `UpdateDeviceUser`, as R9's Redigér does.
  - The shared save's refusals answer as on the old page.
  - Removing the last group is allowed, with R9's "ikke i en gruppe" note (M2). Skallen's "skal være i mindst én
    gruppe" block is not built.
  - Miljøteam members are edited only through Redigér and Tildel.
- **"Åbne opgaver i Kontroller – hvem kan løse dem"** is read-only and comes with each row of `GET worker-groups`
  (no own call). It lists
  each property that has open Compliance (ny) controls for the group. An open control is a live `ControlTaskLink` with
  `AreaRulePlanningId > 0`, `State != Closed` and `WrittenWorkerTagId = tagId`. Each property shows its count and the
  group's live members on that property (`GetLiveMemberSiteIdsByPropertyAndTagAsync`, one batched call):
  - with no member: "Ingen";
  - with one member: "Kun ‹navn› – overvej én mere";
  - otherwise the names.
- In the list, a group with an open-tasks property that only one member covers gets the subtitle "Kun én kan løse
  opgaverne på en ejendom". The list computes it for every group at once: a fixed number of queries (tags, the
  membership lookups, one grouped `ControlTaskLinks` read), never one per group or property.

## Banner and "Tildel Miljøteam"

- **Coverage** comes with the answer of Ensure: `{ state, tagId, name, propertyCount, without: [{ id, name, city }] }`. It
  covers all live properties, as Skallen does (`mtMangler` is computed over every property), and a property counts as
  covered when an active Miljøteam member has access to it. While `state != ok` the list is empty.
- **Banner** `ComplianceMiljoeteamBannerComponent` (`#complianceMiljoeteamBanner`) is shown on Aktive.
  - With properties missing a member, it shows "‹n› ejendom mangler / ejendomme mangler en medarbejder fra Miljøteam",
    then "Regel: Der skal være mindst én medarbejder fra Miljøteam pr. ejendom, så de lovpligtige opgaver bliver
    kontrolleret og kvitteret. Klik Tildel for at vælge en.", then one tile per property ("‹navn› · ‹by› · Tildel").
  - With every property covered, it shows "Miljøteam er på alle ‹N› ejendomme." and the rule sentence.
  - With `deletedOutside`, it shows the repair line.
- **Dialog** `ComplianceAssignMiljoeteamDialogComponent`, titled "Tildel Miljøteam på ‹ejendom›". The candidates come
  from R9's `GET workers` (Aktive, with their groups and properties): active workers who are not in Miljøteam, split in
  the browser into two sections.
  - "Medarbejdere med adgang til ejendommen (‹n›)" has checkboxes, each "‹navn› · ‹rolle› · ‹grupper›".
  - "Vælg blandt alle andre medarbejdere (får adgang til ejendommen)" is folded, with "Søg navn". It starts open when
    nobody has access, with "Ingen aktive medarbejdere har adgang til ejendommen. Vælg en nedenfor – vedkommende får
    adgang til ejendommen og kommer i Miljøteam."
  - Saving with no choice gives "Vælg mindst én medarbejder."
  - **Confirm** calls `POST worker-groups/miljoeteam/assign { propertyId, siteIds }`. For each worker, in order: if the
    worker lacks access, the shared assignment `Update` runs with the current properties plus this one (and the
    current time and task flags, as in R9; the list must carry every current property because the assignment
    `Update` removes the ones it does not list). Then the worker's model is read again, so the flags the assignment
    wrote are not overwritten by a stale model, and `UpdateDeviceUser` runs with Miljøteam added to the tags. The order
    is the reverse of R9's Redigér on purpose: the worker never sits in Miljøteam without access to the property.
  - A refusal stops at that worker and returns the shared message. The workers before it stay saved.
  - The success message is "‹navne› er nu i Miljøteam på ‹ejendom›."
- **Hooking it into Oversigt.** The banner, and the switch of R9's Gruppe picker and filter to the new list (so empty
  new groups can be picked), need one added provider in the existing R9 unit spec `workers-page.component.spec.ts`.
  That is an edit to an existing test, so it waits for René's decision. Until then the banner component and dialog are
  built and tested on their own, and Oversigt gets only a plain link to Grupper (`#complianceWorkersGroupsLink`).

## API

All calls are under `api/backend-configuration-pn/compliance-module`, admin only, and answer 404 while the module is
off. A refusal answers HTTP 200 with `success = false` and a localised message, through `ComplianceModuleResponses`,
as R9 does.

| Call | Body / query | Answer |
|---|---|---|
| `GET worker-groups` | | `{ groups: WorkerGroupRow[] }` |
| `POST worker-groups` | `{ name, description? }` | `{ tagId }` |
| `PUT worker-groups/{tagId}` | `{ name, description? }` | |
| `DELETE worker-groups/{tagId}` | | |
| `POST worker-groups/{tagId}/members/{siteId}` | | |
| `DELETE worker-groups/{tagId}/members/{siteId}` | | |
| `GET worker-groups/standard/preview` | | `{ names: [{ name, exists }], miljoeteamMissing }` |
| `POST worker-groups/standard` | `{ names }` | `{ created, skipped }` |
| `POST worker-groups/miljoeteam/ensure` | `{ repair }` | `{ state, tagId?, name?, propertyCount, without }` |
| `POST worker-groups/miljoeteam/assign` | `{ propertyId, siteIds }` | `{ names }` |

`WorkerGroupRow` is `tagId, name, description?, kind (normal | miljoeteam), locked, members: [{ siteId, name,
initials?, roleName? }], openTasks: [{ propertyId, propertyName, count, members }]`. The member count and the
"Kun én" subtitle are derived in the browser.

This refines the phase 8 list: `coverage?propertyId=` folds into the answer of `miljoeteam/ensure` (all properties),
"Opret Miljøteam igen" is `ensure` with `repair`, and the two member calls are added. No ruling changes.

## Screens

New components:
- under `modules/compliance-module/components/worker-groups-page/`: `ComplianceWorkerGroupsPageComponent` (page id
  `complianceWorkerGroupsPage`), `group-dialog/` (Ny gruppe) and `standard-groups-dialog/`;
- under `modules/compliance-module/components/miljoeteam-banner/`: the banner and `assign-dialog/`.

The service is `compliance-worker-groups.service.ts` and the models are `compliance-worker-groups.models.ts`.

The page layout:
- The header reads "Compliance (ny) › Medarbejdere › Grupper", with a link back to Medarbejdere, the button
  "Opret standardgrupper" (`#complianceWorkerGroupsStandard`) and the primary "Ny gruppe"
  (`#complianceWorkerGroupsCreate`).
- On the left, the groups, A–Å with Miljøteam first. Each shows its name, a lock for Miljøteam, the member count, and
  a subtitle: the Ansvarsområde up to its first "." or ",", or "Kun én kan løse opgaverne på en ejendom".
- On the right, the detail of the chosen group (Navn, Ansvarsområde, Gem, Slet, then the members, then "Alle
  medarbejdere", then the open tasks). Miljøteam shows its locked text instead of the fields and the editors.
- The repair line, when `deletedOutside`, has "Opret Miljøteam igen" (`#complianceMiljoeteamRepair`).

Styling reuses the compliance pages' existing classes (cards, lists, tabs, dialogs) and adds no new global SCSS. The
texts are translation keys `Compliance groups: …` in da, en-US, de-DE and uk-UA. The new refusal keys go in
`Resources/localization.json` in every shipped locale.

## Tests

- **Unit** (`BackendConfiguration.Pn.Test`): `WorkerGroupNames` (the standard names and their order, the exists
  flags with case and space differences, trim, required, length, case-insensitive equality, the Ansvarsområde rule).
- **Unit** (vitest): the subtitle text, the coverage text and the banner wording (one vs many properties).
- **Integration** (CI, namespace `BackendConfiguration.Pn.Integration.Test.ComplianceWorkers`, on
  `LederWorkerTestBase`). The service reads `ControlTaskLinks` and the rollout tables, which `NewTableGuard` allows
  only in `ControlSets` or in classes named with a part 2 switch-on prefix, while `PartEightTableGuard` allows
  `WorkerGroupSettings` only in `ComplianceWorkers`. So the fixture is named `ComplianceModuleSwitchOnWorkerGroupsTests`:
  it passes both guards and neither is edited.
  - Ensure creates once and is idempotent, with two parallel calls giving one Miljøteam.
  - Ensure adopts a live "Miljøteam" tag by name, and after a rename of that tag outside the plugin it still finds it
    by id.
  - After the tag is removed outside the plugin, Ensure reports `deletedOutside` and writes nothing, and Repair
    creates a new tag and points the setting at it.
  - The plugin refuses Miljøteam rename and delete, and its Ansvarsområde saves.
  - Standard groups skip existing names, delete nothing and create Miljøteam.
  - Create refuses a duplicate name, ignoring case.
  - Delete is refused while the group has a member or is used by a rollout, and deletes when empty.
  - Tilføj and Fjern go through `UpdateDeviceUser`, so the old worker-tags list shows the group once it has a member.
  - Open tasks lists a property with the group's open control and its one member.
  - Coverage lists a property without a Miljøteam member and drops it after Assign. Assign of a worker without access
    also adds the property access.
  - Module switch-on writes no tag: the SDK `Tags` count is unchanged after `ComplianceModuleStatus` turns the module
    on.
- **Playwright** (CI, shard zp, `compliance-grupper.spec.ts`):
  - With the module off, the `worker-groups` route is refused and the API answers 404.
  - The page opens, and Miljøteam is shown locked.
  - "Opret standardgrupper" shows the preview with an existing name skipped, creates the rest, and they are listed.
  - Ny gruppe, then Tilføj a worker, then Slet is refused, then Fjern, then Slet works.
  - The banner and Tildel are covered by the component's vitest until the Oversigt hookup is decided.
  - A separate `compliance-grupper-screenshots.spec.ts` writes `grupper-oversigt`, `grupper-miljoeteam`,
    `grupper-standard-preview` and `grupper-ny-gruppe` with `captureNewPage` into the zp artifact folder.

## Before and after

One claude.ai page with the new screens from the CI screenshot artifact. Every screen is new, so "before" is
"page did not exist" (the URL is refused while the module is off, as today).
