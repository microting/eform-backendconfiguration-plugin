# Control sets and rollout: design (Compliance part 3 of 6)

Date: 2026-12-17
Status: draft for René's review

"Today" claims were checked against: this repository on `feat/compliance-templates` at `3de58aca7` (part 1 merged;
part 2 design and plan only, no part 2 product code yet), eform-backendconfiguration-base on `feat/control-templates`
at `5ee2702` (part 2's tables) and eform-service-backendconfiguration-plugin on `feat/field-frequency` at `94e4c02`.
Paths without a repository name are in this repository, under
`eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`. Base paths are under
`Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities/`.

## Intent

Part 2 gave the module its templates. Part 3 puts them to work. An administrator gathers templates in control sets
(the fixed set "Miljøtilsyn" ships with the module), rolls a set out to many properties at once, and plans each
property's controls on a new tab: start date, worker group and state. A rollout can be run again after the set or a
template changes, and it then updates the controls it made instead of making new ones. Each property keeps one list
of its own areas (stables, rooms, outdoor items such as slurry tanks), which every module can use, and can add its
own points to a control.

What a rollout makes is an ordinary task: an `AreaRule`, an `AreaRulePlanning` and a `Planning`, exactly as the task
wizard makes them. The calendar, the task list, the Compliance page, the reports and the Monday email see them with
no new code path (Q4). The module adds one link row per task that says which control it is and what state it is in.

Everything is behind part 2's per-tenant switch. With it off, nothing is different.

## Goals

1. Control sets with ordered templates, the locked set "Miljøtilsyn" included, on the tab "Program" (C1).
2. One shared list of areas per property, with "used in" per module (C6, Q3).
3. A rollout of one set to many properties, which creates tasks safely and returns each new task's id without
   touching today's calendar create path (C2, C3).
4. Each task's repeat rule worked out from its template's most frequent field (C9).
5. A rollout run again updates its own tasks and shows what is new, changed or left out (C4).
6. The property's own points as a second form on the same control (C5).
7. The tab "Planlægning": start date, worker group (groups only, with members on the property) and state (C7, C8,
   Q5).
8. Clean-up when a property is deleted; controls in the calendar, the reports and the Monday email (C10, Q4).

## Non-goals

- Logbooks, eBoard tasks and the M6-CRM import (Q10: their own phase after part 3).
- Moving Halebid, Kemi and eBoard onto the shared areas (part 6). Part 3 builds the list; only "Compliance (ny)"
  uses it.
- Running field conditions, unit and limits in the app, SOP and signature fields, the "Status" tab (part 4).
- Any change to today's screens for properties, workers, calendar and task list.

**Anti-goals.** Part 3 must not change today's `CreateTask` paths, the task list's batch actions, the Monday email of
a tenant without controls, or any existing task. It does not turn existing tasks or slurry-tank area rules into
controls.

**It has failed if** a tenant with the switch off sees anything different; if two tasks created at the same moment
are mixed up; if running a rollout twice makes twin tasks; if closing a control loses its history; or if a
non-administrator can reach "Program" or "Planlægning".

## Constraints

- The binding rule: "At no time should any existing tenant experience any change in what they already use." Every
  new path checks the switch first, except clean-up, which runs only when control rows exist (C10).
- Migrations only in eform-backendconfiguration-base, only `CreateTable`/`CreateIndex`. No new column on an existing
  table, no SDK schema change.
- Existing tests are not edited. A recorded test that has to change is a stop.
- Part 1's rule: field frequencies work only on tasks with compliance on and without cloud deploy. Every control task
  is created with `ComplianceEnabled = true`.
- English identifiers, Danish UI text. Playwright follows this repository's `CLAUDE.md`.

## Today

| Topic | What the code does |
|---|---|
| Calendar create | `BackendConfigurationCalendarService.CreateTask` (`Services/BackendConfigurationCalendarService/BackendConfigurationCalendarService.cs:1770`) refuses a task without a worker or a team (`:1796-1802`) and calls `taskWizardService.CreateTask` (`:1844`), which returns no id. It then **finds its task as the newest live `AreaRulePlanning` on that property whose `AreaRule` has `CreatedInGuide` and the same `EformId`** (`:1855-1862`), so two creates of one form on one property at the same time can each find the other's task. It then writes repeat end, weekday and day of month, the description, a `CalendarConfiguration`, the worker-tag links, and reconciles (`:1864-1948`); nothing found means success with id 0 (`:1951-1958`) |
| Wizard create | `BackendConfigurationTaskWizardService.CreateTask` (`Services/BackendConfigurationTaskWizardService/BackendConfigurationTaskWizardService.cs:391`) fills missing translations (`:420`), saves a task nobody can perform as inactive (`:439-442`), creates the `Planning` with `Enabled` from the status (`:479-503`), its sites, tags and names (`:505-551`), then one `AreaRule` with `CreatedInGuide = true` in "01. Log books" with its single `AreaRulePlanning` (`:553-625`). The planning's id is known in memory after `areRule.Create`, but the method returns only an `OperationResult` (`:634`). The two databases share no transaction |
| Batch copy | `BackendConfigurationTaskListService.Copy` (`Services/BackendConfigurationTaskListService/BackendConfigurationTaskListService.cs:815`) copies many tasks to **one** property, worker and board, inactive (`:884`), each through `calendarService.CreateTask` (`:911`) in `RunPerTask` (`:1139-1159`). UI: `eform-client/.../task-list/components/modals/batch-copy-modal/batch-copy-modal.component.ts` |
| Activate and pause | `SetStatus` (`:211-220`) builds the update model and calls `calendarService.UpdateTask`; deactivating retracts only open rounds, completed rounds and their `Compliance` rows stay (`:177-209`). `ChangeStartDate` (`:274`), `ChangeRepeat` (`:315`), `Rename` (`:542`) and `Delete` (`:935`) use the same rail. `UpdateTask` refuses a model with neither sites nor teams (`:2038-2045`) |
| Task row | `AreaRulePlanning.Status` is the active flag (base `AreaRulePlanning.cs:68`); repeat fields at `:34-66`; part 1's cycle columns at `:101-105`. `RepeatType`: Day 1, Week 2, Month 3, Year 4 (`Infrastructure/Enums/RepeatType.cs`) |
| Slurry tanks | Area "03. Flydelag" is `AreaTypesEnum.Type2`, "En gyllebeholder pr. linje" (`Infrastructure/Data/Seed/Data/BackendConfigurationSeedAreas.cs:130-145`). Each tank is an `AreaRule` with the T2 fields `Alarm` and `Type` (base `AreaRule.cs:48-50`), set in `Infrastructure/Helpers/BackendConfigurationAreaRulesServiceHelper.cs:113-123`. A tank is a task template, not a place |
| Sections | Only Halebid has places: `TailBiteLocation` (base `TailBiteLocation.cs:29-36`: `PropertyId`, `ParentId`, `Name`, `SortOrder`, `QrCode`), a tree rooted at the property (`Services/TailBite/TailBiteSetupService.cs:107-110`) |
| Worker groups | `AreaRulePlanningWorkerTag` links a task to an SDK tag (base `AreaRulePlanningWorkerTag.cs:3-11`). `CalendarAssignmentResolver.ResolveEffectiveSiteIdsAsync` (`Services/CalendarAssignmentReconciliation/CalendarAssignmentResolver.cs:61`) adds the tag's live members **on the task's property** (`:89-106`) via `GetLiveMemberSiteIdsOnPropertyAsync` (`Services/WorkerTagMembership/WorkerTagMembershipService.cs:266`). A team-only task keeps its status while the team has no member (#1322, wizard `:435-442`) |
| Property delete | `BackendConfigurationPropertiesService.Delete` (`Services/BackendConfigurationPropertiesService/BackendConfigurationPropertiesService.cs:252`) walks the property's `AreaProperties` (`:305`) and deletes the area rules of **those areas only** (`:326-328`) with their plannings and cases (`:372-434`), then the rest (`:458-510`). Log-book tasks go only if that area is linked to the property |
| Worker delete | `BackendConfigurationAssignmentWorkerService.Delete` (`Services/BackendConfigurationAssignmentWorkerService/BackendConfigurationAssignmentWorkerService.cs:324`) is first-user only (`:330-338`) and is refused while the worker is named on, or reached through a live tag on, an active event (`:349-380`) |
| Calendar | `GetTasksForWeek` reads every live task of the property, inactive ones drawn dimmed (`:180-193`); a task without a board goes on the property's first board (`:172-178`, `:878`) |
| Monday email | eform-service-backendconfiguration-plugin `ServiceBackendConfigurationPlugin/Scheduler/Jobs/SearchListJob.cs`: Mondays only (`:452`), one email per property (`:457-460`), rows from `BuildStatusEmailListsAsync` (`:740`) over the property's `Compliance` rows. "Ansvarlig" is the items-planning `PlanningSites` (`:801-806`, `:838-840`), so a team-only task shows no one |
| Part 2 (designed) | `ComplianceModuleSwitch`, `ComplianceModuleFilter`, admin-only "Compliance (ny)", tables `ControlFolders`, `ControlTemplates`, `ControlTemplateFields`, `FieldRules`, `ControlTranslationEdits` (base migration `20261216172713_AddControlTemplates`); template forms `IsHidden` and left out of the plugin's pickers |

## Approaches

### How a rollout creates a task and learns its id (C3)

| | A. Id-returning wizard core (chosen) | B. Today's calendar `CreateTask` | C. Lock per property and form |
|---|---|---|---|
| How | The wizard's create body moves into `CreateTaskCoreAsync`, which also returns the new `AreaRulePlanning.Id`; public `CreateTask` drops it | Loop it, as batch copy does | A named lock around create-and-find |
| For | No guessing; the calendar path is not touched | No new code | No refactor |
| Against | The wizard body moves one level down: a characterisation test must prove the rows are the same | Keeps the mix-up; needs an assignee at creation | Cannot stop a user's create on another pod; still guesses |

The calendar's guess stays as it is and cannot hit a control task: template forms are in no create picker (part 2,
section 3), so no calendar task shares a control's form.

### Where shared areas live (C6)

| | A. New `PropertyLocations` tree (chosen) | B. Reuse `TailBiteLocations` | C. Area rules, as tanks today |
|---|---|---|---|
| For | Owned by no module; Halebid moves in at part 6 with the same shape | No new table | Exists |
| Against | A second tree until part 6 | Needs a column on an existing table; Halebid's root and QR rules leak to all | A tank is a template, not a place; one place can't serve two modules |

### The property's own points (C5)

| | A. Second task with its own form (chosen) | B. Per-property copy of the form | C. Extra fields on the shared form |
|---|---|---|---|
| For | The template's form stays shared, so locked updates reach every property; reports per form work | One task for the worker | One task |
| Against | The worker sees two tasks for one control | The copy loses template updates; reports split | The SDK has no per-property field visibility |

## Design

### 1. Switch and gating

- Every new controller has `[Authorize(Roles = EformRole.Admin)]` and part 2's `ComplianceModuleFilter` (404 while
  off). "Program" and "Planlægning" sit under part 2's route, after `IsAdminGuard` and `complianceModuleGuard`.
- Each rollout request checks the switch before it creates a task, so turning it off mid-rollout stops at the next
  property.
- **Switch turned off with running controls** *(our call)*: the tasks go on running. They are ordinary tasks, and
  silently stopping checks is worse than leaving them in today's calendar. The pages are gone; the link rows stay.
- Not gated: the clean-up (section 9) and the email lookup (section 10). Both are driven by rows that exist only
  where controls were made, and must keep working if the switch is turned off later.
- No new background job and no new startup work. Part 2's publisher, which already runs when the switch is on, also
  publishes the locked set.

### 2. Data

One migration per step that needs tables, all `CreateTable`/`CreateIndex`, each table with its `...Versions` table
and the `PnBase` columns. SDK and items-planning ids are loose keys, as in part 2. Enums go in the base's constants
namespace (part 1 found that `PnBase.MapVersion` skips types in the entities namespace).

**p3s1 `AddControlSets`**

- `ControlSets`: `Name` (varchar 250), `Description` (varchar 1000, null), `IsLocked`, `SourceKey` (varchar 100,
  null, unique), `SourceVersion` (null), `SourceSetId` (null: the set a copy came from), `PublishClaimedAt` (null).
- `ControlSetTemplates`: `ControlSetId` (FK), `ControlTemplateId` (FK), `SortOrder`, `AppliesTo`
  (`ControlAppliesTo { Property = 0, EachStable = 1, EachRoom = 2, EachOutdoor = 3 }`), `FallbackRepeatType` and
  `FallbackRepeatEvery` (null; section 6). Unique (`ControlSetId`, `ControlTemplateId`, `AppliesTo`).

**p3s2 `AddPropertyLocations`**

- `PropertyLocations`: `PropertyId`, `ParentId` (null, self FK), `Kind` (`PropertyLocationKind { Stable = 1,
  Room = 2, Outdoor = 3 }`), `Name` (varchar 250), `SortOrder`, `QrCode` (varchar 32, null). Index (`PropertyId`,
  `ParentId`). `TailBiteLocation`'s columns plus `Kind`.
- `PropertyLocationModules`: `PropertyLocationId` (FK), `Module` (`LocationModule { Compliance = 1, TailBite = 2,
  Chemicals = 3, Board = 4 }`). Unique on both. A live row means "used in" that module.

**p3s3 `AddControlRollouts`**

- `ControlRollouts`: `ControlSetId` (FK), `Name`, `DefaultStartDate`, `DefaultWorkerTagId`, `StartHour`, `Duration`,
  `LastRunId` (null).
- `ControlRolloutProperties`: `ControlRolloutId` (FK), `PropertyId`, `WorkerTagId` (null: overrides the default).
  Unique (`ControlRolloutId`, `PropertyId`).
- `ControlRolloutRuns`: `ControlRolloutId` (FK), `RunNumber`, `StartedAt`, `FinishedAt` (null), counts `New`,
  `Changed`, `Unchanged`, `LeftOut`, `Failed`, `ErrorText` (null). Unique (`ControlRolloutId`, `RunNumber`).
- `ControlTaskLinks`, one row per task a rollout made:
  - `ControlRolloutId` (FK), `PropertyId`, `ControlTemplateId`, `PropertyLocationId` (null) and `LocationKey` (not
    null: the place's id, or 0 for the whole property).
  - `Part` (`ControlTaskPart { Main = 1, OwnPoints = 2 }`), `Generation` (from 1).
  - `AreaRulePlanningId` (0 while being created), `ItemPlanningId`.
  - `State` (`ControlState { NotStarted = 1, Running = 2, Paused = 3, Closed = 4 }`), `ClosedAt` (null).
  - What the rollout last wrote: `WrittenCheckListId`, `WrittenName`, `WrittenRepeatType`, `WrittenRepeatEvery`,
    `WrittenWorkerTagId`.
  - `LastRunId`, `LastChange` (`ControlChange { New = 1, Changed = 2, Unchanged = 3, LeftOut = 4 }`),
    `PendingChange` (varchar 1000, null).
  - **Unique (`PropertyId`, `ControlTemplateId`, `LocationKey`, `Part`, `Generation`)**, without
    `ControlRolloutId`. `LocationKey` is not null because MySQL lets NULLs repeat in a unique index. Indexes on
    `AreaRulePlanningId` and `ItemPlanningId`.
- `ControlTemplateDrafts`: `ControlTemplateId` (FK, unique), `ModelJson` (longtext): draft and publish, which René
  put in part 3 (part 2, decision 2).

**p3s5 `AddControlOwnPoints`**

- `ControlOwnPointForms`: `ControlTemplateId` (the own-points template), `ForControlTemplateId` (the main one),
  `PropertyId`, `LocationKey`. Unique (`PropertyId`, `ForControlTemplateId`, `LocationKey`).

*Our call:* one template is one control per property and place, whichever rollout brought it — because two sets
must not give a worker the same check twice. A second set with the same template reports "findes allerede via
<rollout>" and skips it.

### 3. Control sets and "Program" (C1, p3s1)

- `ComplianceControlSetService`: list, create, rename, delete, add and remove templates, order, `AppliesTo`,
  fallback rhythm. Locked sets are read-only (409) and offer "Kopiér til egen".
- **Miljøtilsyn** ships as `Resources/ComplianceSets/miljoetilsyn.json`: `key`, `version`, texts, and template
  `key`s with `appliesTo` and order. Part 2's `LockedTemplatePublisher` publishes sets after templates, with the
  same claim (`PublishClaimedAt`, unique `SourceKey`), and matches templates by `ControlTemplates.SourceKey`. A key
  not shipped yet is skipped and logged, so the set grows with the library (part 2, decision 3).
- A newer set version updates the set in place and never touches a rollout *(our call)*. "Program" shows "Sættet er
  opdateret, kør udrulningen igen".
- Part 2's "in use" checks: a template in a set or with a live link cannot be deleted; a set with a rollout cannot
  be deleted (409).
- **Draft and publish.** A tenant's template without live links saves straight to its form, as in part 2. With a
  live link, "Gem" writes `ControlTemplateDrafts` and the editor shows "Kladde"; "Udgiv" runs part 2's save path with
  the draft. Workers never see half an edit.

```
Compliance (ny) › Program                                   [+ Nyt sæt]
┌ Sæt ───────────────┐  Skabelon          Gælder for      Rytme                         Felter
│ Miljøtilsyn 🔒  16 │  Vandsystem        Ejendommen      Hver måned (Vandmåler aflæst)    3
│ Egne             2 │  Gyllebeholder     Hver udendørs   Hver 3. måned                    5
│ [+ Nyt sæt]        │  Fodersystem       Hver stald      Hver uge                         6
└────────────────────┘  [Kopiér til egen]   [Udrul til ejendomme ▸]
```

### 4. Shared areas (C6, Q3, p3s2)

- One tree per property of "Stald", "Rum" and "Udendørs", nested freely. Shared by all modules; each module is
  switched on per place by its `PropertyLocationModules` row (Q3). A place made in "Compliance (ny)" gets the
  Compliance row.
- Edited in "Planlægning" › "Områder", not in today's property screens *(our call)*, so no existing screen changes.
  Delete is soft; a place with live controls first asks "Luk kontrollerne på stedet?" and closes them, never deletes.
- "Hent gyllebeholdere" *(our call)* offers the names of the property's live Type2 area rules as "Udendørs" places.
  It only reads the old rows.
- A template with `AppliesTo = EachOutdoor` becomes one control per live outdoor place used in Compliance, named
  "<template> – <place>".

### 5. Rollout (C2, C3, C4, p3s3 and p3s4)

**The dialog** asks for properties, start date (default next Monday), worker group, and hour and length in the
calendar. *Our call:* a group is required per property — because `UpdateTask` refuses a task with no assignee
(`:2038-2045`), so a task without one could not even be renamed by the next run. The group must have live members on
each property (Q5); the dialog marks every property where it has none, and each must get another group or be left
out. The server checks again.

**Preview** (`POST rollouts/{id}/preview`) writes nothing. It works out the desired controls:

```
for each property P in the rollout
  for each set template T, in order
    for each place L that T applies to on P (or P itself)
      key (P, T, L, Main), name, form, rhythm (section 6), group
```

and compares them with the rollout's live links: New, Changed (with what), Unchanged, LeftOut, or Skipped ("findes
allerede via <rollout>"; all fields "Aldrig").

**One request per property** *(our call)*: the browser posts `runs/{runId}/properties/{propertyId}` one at a time and
shows "Ejendom 3 af 30" — because the wizard needs the request's user, a request of about 16 tasks is short, and an
idempotent request survives a closed browser: "Kør igen" finishes the rest.

**Creating one task:**

1. Insert the link with `AreaRulePlanningId = 0`. The unique key stops a second click, tab or pod; the loser reads
   the winner's link and moves on.
2. Build a `TaskWizardCreateModel`: the property's "00. Logbøger" folder, the template's `CheckListId`, names in
   every language from the template's `CheckListTranslations` plus " – <place>" (so the translation filler makes no
   calls), start date, rhythm, `Status = NotActive`, `HasWorkerTags = true`, `ComplianceEnabled = true`.
3. Call `CreateTaskCoreAsync`, which returns the id read from `areRule.AreaRulesPlannings[0]` after `areRule.Create`
   (wizard `:625`).
4. `ControlTaskWriter`, by that id, writes the weekday (`ApplyRuleWeekday`, `:5765`), a `CalendarConfiguration`
   with `BoardId = null` (the first board) and the rollout's hour and length, and the group's
   `AreaRulePlanningWorkerTag`. `ApplyRuleWeekday` and `SnapWeeklyNextExecutionToRule` (`:5696`) become
   `internal`, unchanged. No reconcile: the task is inactive.
5. Write the ids and the `Written...` values on the link, `LastChange = New`.

**The wizard change.** `CreateTask`'s body moves unchanged into `internal CreateTaskCoreAsync`, returning
`(OperationResult, int AreaRulePlanningId)`; `CreateTask` returns its `.Result`. No caller is edited.

**A crash between steps 1 and 5** leaves a link with id 0. The next run takes such a link older than ten minutes and
looks for live `CreatedInGuide` tasks on the property with the template's form, created after the link, that no link
points at. One: adopted. None: created. More: the link is marked Failed with the ids; nothing is guessed. Only
rollouts make tasks with a template form, so a match is ours.

**Running again (C4):**

| Compared with what was last written | State | Does |
|---|---|---|
| No link | | New: created |
| All equal | any | Unchanged |
| Name or form differs | not Closed | `taskListService.Rename`; `ApplyEformChangeToSeries` (wizard `:1486`) for a new form |
| Rhythm or group differs | NotStarted | `ChangeRepeat`, or `UpdateTask` with the new group |
| Rhythm or group differs | Running, Paused | `PendingChange` set, applied on "Anvend" (section 7; open question 1) |
| | Closed | Untouched |

A live link that is no longer desired (template out of the set, place deleted, property out of the rollout) gets
`LeftOut`. NotStarted: its task has no rounds and is deleted with `DeleteTaskDeferredRetraction`. Running or Paused:
never stopped by a rollout; listed under "Udeladt" with "Luk" (open question 2).

The comparison is with what the rollout last **wrote**, not with the task, so a name or group the admin changed in
today's task list is not reset; only changes from the set or template are applied, and the preview warns when one
would overwrite a local edit.

### 6. Repeat rule from the most frequent field (C9)

Worked out from the template's live fields at each run:

1. Fields with "Aldrig" are left out; fields with "Altid" are in every round and do not set the rhythm.
2. Any weekly field: `RepeatType = Week`, `RepeatEvery` = fewest weeks. Weeks always win over months.
3. Otherwise the fewest months: 1, 3 or 6 give `Month` with that `RepeatEvery` and the day of month from the start
   date (wizard `:476`); 12 gives `Year`, every 1 *(our call: reads as "Hvert år")*. Part 1 counts whole months on
   monthly and yearly tasks, so each field lands in its round.
4. All "Altid": the set template's fallback rhythm (open question 4).
5. All "Aldrig": skipped, "Ingen felter vises".

The result goes only into today's repeat fields, so the scheduler, calendar, overdue rounds and part 1's cycles work
as for any task.

### 7. State and "Planlægning" (C7, C8, p3s6)

| From | To | On the task | Rule |
|---|---|---|---|
| NotStarted | Running | `ChangeStartDate` if changed, then `SetStatus(active)` | Start date set; group has live members (Q5) |
| Running | Paused | `SetStatus(inactive)`: open rounds retracted, completed kept | |
| Paused | Running | `SetStatus(active)` | Q5 again |
| any but Closed | Closed | `SetStatus(inactive)` if active; **not deleted**; `ClosedAt` set | |
| Closed | | final; "Opret igen" makes a new control with `Generation + 1` | |

- Every action goes through today's task-list rail with one id. No new write path to a task.
- **Closed keeps the history**: completed rounds, cases and `Compliance` rows survive deactivation (`:177-209`), and
  the inactive task stays for reports.
- **Resume** behaves as today: dates passed during the pause come back overdue (part 1). The dialog says so.
- **The task decides, the link remembers** *(our call)*. Control tasks can still be edited, paused or deleted in
  today's calendar and task list. The tab shows the effective state: link Running + task inactive is "Sat på pause
  uden for Compliance"; link NotStarted or Paused + task active is "Kører (startet uden for Compliance)"; a removed
  task is "Slettet uden for Compliance", which a re-run does not recreate and "Opret igen" does. The link follows at
  the next action.
- **Groups (C7, Q5).** Only groups are offered, and only those with live members on the property
  (`GetLiveMemberSiteIdsOnPropertyAsync`). The server checks on start, resume and group change. A group that later
  loses its last member is not blocked; as for any team-only task (#1322) the task runs and reaches nobody, and the
  tab warns "Gruppen har ingen medarbejdere på ejendommen".
- **Pending changes** show as "Ændret i skabelonen: Hver uge → Hver måned [Anvend]". "Anvend" runs `ChangeRepeat`
  from the next round's date, which restarts part 1's field cycle there; the dialog says so.

```
Compliance (ny) › Planlægning     Ejendom [Ejendom A ▾]  [Områder]  [Start valgte] [Sæt på pause] [Luk]
☐ Kontrol         Sted     Rytme        Start       Gruppe      Status         Ændring
☐ Vandsystem      –        Hver måned   06-01-2027  Staldfolk   Kører          –
☐ Gyllebeholder   Tank 2   Hver 3. md.  06-01-2027  Staldfolk   Ikke startet   Ny
☐ Fodersystem     Stald 1  Hver uge     —           Staldfolk   Ikke startet   Ændret [Anvend]
   + Egne punkter (2)
Udeladt: Ventilation (Kører) [Luk]
```

### 8. The property's own points (C5, p3s5)

- "Egne punkter" opens part 2's editor on a new hidden template (`SourceTemplateId` = the main one, no folder) with a
  `ControlOwnPointForms` row. Part 2's lists leave out these templates.
- Its task is a link with `Part = OwnPoints`, made as in section 5 with the main control's start date, rhythm, group
  and state, named "<control> – egne punkter". Every state action applies to both, main first.
- *(Our call)* an own field may not be more frequent than the control's rhythm: "Feltet kan ikke vises oftere end
  kontrollen". Locked template updates never touch own points.
- Administrators only in part 3 (open question 3).

### 9. Clean-up (C10, p3s7)

**Property deleted.** One line at the end of `BackendConfigurationPropertiesService.Delete`, after the property is
deleted (`:508-510`): `await controlCleanup.PropertyDeletedAsync(id)`.

- First one indexed existence query over `ControlTaskLinks`, `ControlRolloutProperties`, `PropertyLocations` and
  `ControlOwnPointForms`. None: return.
- Otherwise every linked task still live (today's delete misses log-book tasks when the area is not linked,
  `:326-328`) goes through `DeleteTaskDeferredRetraction`, then links, rollout properties, own-point templates and
  their forms, and places with module rows are soft-deleted. As for every other task today, deleting a property
  removes its history.
- A failure is logged to Sentry and does not undo the property delete; a later call finishes it.

**Worker deleted** *(our call: no new code)*. Controls name groups, never workers. Today's refusal (`:349-380` in the
worker service) covers control tasks like any team task. A group's last member leaving shows as section 7's warning;
a deleted SDK group shows "Gruppen findes ikke længere".

### 10. Calendar, reports and the Monday email (Q4, p3s7)

- **Calendar, Compliance page, task list**: control tasks are ordinary `CreatedInGuide` tasks with a
  `CalendarConfiguration` and compliance on, so they show with no change; NotStarted ones dimmed (`:180-193`).
- **Reports** *(our call)*: the plugin's report pickers include a template form used by a live control task. The
  wizard and calendar still leave template forms out for new tasks; the edit modal keeps the form of the task being
  edited.
- **Monday email**: control rounds are `Compliance` rows, so `BuildStatusEmailListsAsync` counts them under the same
  headings with no change. NotStarted, Paused and Closed controls have no open rounds.
- **"Ansvarlig"** *(our call)*: the column lists only explicit sites (`:801-806`), empty for a control. The builder
  in eform-service-backendconfiguration-plugin looks up `ControlTaskLinks` by `ItemPlanningId` once per property and
  shows the group's name on control rows. No link rows: every row is built as today, including today's blank column
  for team-only tasks.

### 11. API

All under `api/backend-configuration-pn/compliance-module`, admin only, 404 while the switch is off.

| Method and path | Does |
|---|---|
| `GET/POST sets`, `PUT/DELETE sets/{id}`, `POST sets/{id}/copy`, `PUT sets/{id}/templates` | Sets and their templates; locked 409 |
| `GET/POST properties/{id}/locations`, `PUT/DELETE locations/{id}`, `POST properties/{id}/locations/import-tanks` | Places and module rows |
| `GET/POST rollouts`, `PUT rollouts/{id}`, `POST rollouts/{id}/preview` | Rollouts and their diff |
| `POST rollouts/{id}/runs`, `POST rollouts/{id}/runs/{runId}/properties/{propertyId}` | Start a run; run one property, idempotent |
| `GET planning?propertyId`, `POST planning/actions` | Controls with effective state; start, pause, resume, close, apply, group, start date |
| `POST controls/{id}/own-points`, `PUT templates/{id}/draft`, `POST templates/{id}/publish` | Own points; draft and publish |

## Order and release

| Step | Base | Plugin | Service |
|---|---|---|---|
| p3s1 Control sets (C1) | `AddControlSets` | sets, "Program", Miljøtilsyn, in-use checks | |
| p3s2 Shared areas (C6) | `AddPropertyLocations` | places, module rows, tank import | |
| p3s3 Roll out (C2, C3, C9) | `AddControlRollouts` | `CreateTaskCoreAsync`, writer, rhythm, preview, runs, drafts | |
| p3s4 Run again (C4) | | diff, crash adoption, left-out | |
| p3s5 Own points (C5) | `AddControlOwnPoints` | own-points template and task | |
| p3s6 Planning (C7, C8) | | "Planlægning", states, group rule, pending changes | |
| p3s7 Clean-up and emails (C10, Q4) | | clean-up hook, report pickers | "Ansvarlig" lookup |

Each base migration is released before its plugin step; the service step follows the release cascade. Part 2 is
merged and on the pilot before p3s3. Only the pilot tenant has the switch on until part 4.

## Tests

### Baseline: switched-off tenants see no change

1. **Recorded outputs.** Before p3s1, record against a seeded Testcontainers database (random port, never 3306)
   the JSON of `GetNavigationMenu`, calendar `GetTasksForWeek` and `Index`, task list and task wizard index, the
   Compliance page, `GetWorkerTags`, the plugin's form pickers and `BuildStatusEmailListsAsync` for three
   properties. Every step must reproduce them byte for byte with the switch off.
2. **Wizard characterisation.** Before the extraction, record every row `TaskWizard.CreateTask` writes for five
   inputs (sites, team only, inactive, monthly, yearly). After it the rows are equal apart from ids and timestamps.
3. **No new queries.** An EF command interceptor runs the whole existing integration suite with the switch off and
   fails on any statement naming a new table, except the clean-up's existence query. Every new table ends empty.
4. **Property delete** without controls writes exactly today's rows (row diff recorded before p3s7).
5. **Playwright, switch off:** no "Program" or "Planlægning", their URLs redirect, a seeded property's calendar and
   task list show the recorded tasks.

### Counts per step

| Step | Base | Unit | Integration | Jest | Playwright | Proves |
|---|---|---|---|---|---|---|
| p3s1 | 3 | 8 | 10 | 4 | 2 | Version tables; unique keys; locked 409; copy; publisher once under two runs, by key, missing keys skipped, no rollout touched; in-use checks; draft and publish |
| p3s2 | 2 | 4 | 7 | 3 | 1 | Tree, kinds, module rows; other modules' places hidden; tank import only reads; delete closes controls |
| p3s3 | 2 | 12 | 14 | 4 | 2 | Rhythm rules 1-5; characterisation; 50 parallel creates on one property and form each get their own task; a parallel calendar create is not mixed up; second click loses; Q5 server-side; no translation calls; switch off mid-run stops |
| p3s4 | 0 | 6 | 10 | 2 | 1 | Second run creates nothing; changes by state; pending on running; local edits kept; left-out handling; adoption of 0, 1, 2 orphans; closed untouched |
| p3s5 | 1 | 3 | 6 | 3 | 1 | Hidden from "Skabeloner"; follows main; frequency limit; locked updates don't touch it |
| p3s6 | 0 | 8 | 9 | 5 | 2 | Every transition and refusal; effective states; closed keeps rounds and `Compliance` rows; warnings; non-admin refused |
| p3s7 | 0 | 3 | 8 | 1 | 1 | Clean-up returns after one query; deletes with rows; failure logged; report pickers; email counts by state and names the group; baseline 3-4 |
| **Total** | **8** | **44** | **64** | **22** | **10** | |

## Risks to existing tenants

| Risk | Mitigation |
|---|---|
| The extraction changes what `CreateTask` writes | Body moved, not edited; characterisation test; existing tests unchanged |
| The calendar's guess finds a control task | No calendar task can share a template form; parallel-create test |
| Property delete slower or failing | One existence query without control rows; errors logged, never thrown |
| Monday email changes | No link rows, same lists; recorded-output test |
| New tables read on switched-off tenants | Interceptor test over the whole suite |

## Gaps, rulings and open questions

### Gaps found in today's code

1. `CalendarService.CreateTask` finds its task by guessing (`:1855-1862`). Part 3 leaves today's callers as they
   are (binding rule); fixing it for everyone is a separate decision.
2. Property delete leaves log-book tasks when that area is not linked (`:305`, `:326-328`). Part 3 cleans up only
   control tasks.
3. The Monday email's "Ansvarlig" is empty for team-only tasks (`SearchListJob.cs:801-806`). Part 3 fills it only for
   controls.

### Rulings (our calls, summarised)

- Id-returning wizard core, calendar untouched — because it is the only option that does not guess.
- One control per property, template and place; `LocationKey` 0, not NULL — because twins must be impossible.
- One request per property, no background job — because it keeps the user's context and survives a closed browser.
- A group at rollout — because a task without an assignee cannot be updated later.
- Closed keeps its inactive task; switch off leaves controls running; today's screens may still edit control tasks —
  because each alternative loses history or changes today's screens.
- Group name in "Ansvarlig" for controls only — because other rows must stay as they are.

### Open questions

None. René answered all four on 17 December 2026; see "Decided by René" items 8 to 11.

## Decided by René

1. **Shared areas (Q3):** shared by all modules, each module switched on for itself ("Fælles for alle moduler,
   hvert modul slås til for sig"), per property.
2. **Where controls show (Q4):** everywhere: today's calendar, the reports and the Monday email ("Vis dem alle
   steder").
3. **Groups without members (Q5):** a worker group with no members on the property may **not** be chosen ("Nej").
4. **Out of part 3 (Q10):** logbooks, eBoard tasks and the M6-CRM import get their own phase after part 3.
5. **Halebid, Kemi and eBoard** are not in production and may change freely; part 6 moves them onto the shared
   areas, as its own phase alongside part 4.
6. **The binding rule:** no existing tenant experiences any change in what they already use; everything is behind
   the per-tenant switch, off by default. Two hooks run for every tenant but act only when control rows exist: the
   clean-up at the end of property delete, and the Monday email's group lookup; without control rows each ends after
   one read and changes nothing.
7. **From part 2 (16 December):** Microting turns the switch on; draft and publish for own templates comes in part
   3; the first Microting template is the pilot "Vandsystem"; only administrators build templates.
8. **A changed rhythm on a running control (17 December):** it waits for "Anvend" per control. Applying restarts part
   1's field cycle, so someone chooses when.
9. **Running controls left out of a set or rollout (17 December):** they keep running and are listed under "Udeladt"
   until an administrator closes them. A rollout never stops checks without a person deciding.
10. **Who adds a property's own points (17 December):** administrators only in part 3; the property's managers (Leder)
    as well from part 6, with the per-module switch.
11. **A template whose fields are all "Altid" (17 December):** the set editor asks for a fallback rhythm, default
    "Hver måned".
