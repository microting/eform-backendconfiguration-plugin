# Egenkontrol ▸ Program on Skallen's model, on top of today's rollouts: design (E0)

Date: 2026-12-28
Status: draft for René's review. Step E0 of the Compliance (ny) correction plan; it specifies E1 to E5.

Decision: René's answer to card GAP-program is **B**: "Skallen's screens and two-step run on top of today's
rollouts". Sets, rollouts, runs and control task links stay the data model. The screens, the words and the run follow
Skallen. Where Skallen and today's rules disagree, this spec names it and either makes a call or asks René.

"Today" claims were checked against this repository at `origin/stable` `a40a2fcd9` and eform-backendconfiguration-base
at `origin/master` `5dcc59c` (package 11.0.26, the version the plugin references). Plugin paths without a prefix are
under `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`; `CM/` is
`eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module/`; base paths are under
`Microting.EformBackendConfigurationBase/Infrastructure/`. "Skallen" is the original Skallen for M6 (artifact
570e17fe-5ff3-46e2-9792-5ede9020f72e), read from the saved copy of `adm/kontroller_batch.html` (Program, Ny kontrol,
the run), `adm/kontroller_mine.html` (Planlægning), `adm/kontroller_opsaet.html` (Miljøtilsyn setup),
`adm/nedlaeg.js` (closing a tank) and `adm/mt-version.js` (versions).

## Intent

Today Program is a set rail with a template table, "Kopiér til egen" and a one-step "Udrul til ejendomme" dialog, and
Planlægning is one property's controls in a table. Skallen has a list of **Kontroller** (Miljøtilsyn first, then the
customer's own), a two-step **Ny kontrol**, a two-step **run** (Vælg ejendomme → Planlæg) that is saved into
Planlægning as a **setup**, a Planlægning that lists those setups and opens one property at a time, and a three-step
**Miljøtilsyn setup** per property (control plan, environmental technology and slurry tanks; stall sections with slurry
removal; a template per task). E1 to E5 build that on today's tables: a Skallen "control" is a control set, a "run"
is the set's rollout run, a "setup" is the rollout, and a "task" on a property is a control task link with its
ordinary task.

## Scope

In: Program (E1), the run and Planlægning (E2), the Miljøtilsyn setup (E3, E4), the Miljøtilsyn version banner (E5),
and the Kalender wording that names controls and tasks (G21).

Out: eBoard and SOP; the app (its gaps are in the gap analysis); the 28 Miljøtilsyn templates themselves (S3, blocked
on Niels); the menu (M1, M2) and page chrome (P1), which E1 builds on; Status and Rapporter (P5).

## Constraints

- **Admin only.** Every endpoint keeps `[Authorize(Roles = EformRole.Admin)]` and `ComplianceModuleFilter` (404 while
  the switch is off). The pages stay behind `IsAdminGuard` and `complianceModuleGuard`. The whole roadmap is admin
  only until René says otherwise.
- **Switch off: nothing changes.** No new startup work, background job or menu row runs for a tenant with the switch
  off. Every new table is read only by compliance-module endpoints. The one shared code path that changes, the
  rollout run (`Services/ComplianceRollouts/`), is reached only through those endpoints.
- **History is never lost.** A control with rounds is closed, never deleted (part 3, section 7). A closed area or
  tank keeps its controls' history (`SharedLocationService.CloseAsync`, `Services/SharedAreas/SharedLocationService.cs:571`).
- **Seeded areas are never moved.** The old seeded `Areas` ("03. Flydelag" and the rest), their `AreaRules` and the
  old tank tasks are never re-parented, edited or stopped. The Miljøtilsyn setup may only read them.
- Migrations only in eform-backendconfiguration-base, scaffolded with `dotnet ef migrations add` and reviewed for
  noise. New tables, nullable columns on compliance-only tables (no rows outside 855), enum values with no DDL.
- Existing tests are not edited. English identifiers, Danish UI text, i18n in da, en, de and uk.

## Today in production

A read-only scan of every tenant database on 2026-12-28 found the switch on for one tenant only, 855. 855 has the
locked set Miljøtilsyn (one template, Vandsystem), **no own set, no rollout, no control task link and no shared
area**. No other tenant has a row in any of these tables. So no tenant has a run that E2 to E4 must carry over, and the
carry-over rules below exist for correctness (the switch can be turned on elsewhere before E2 ships), not for data
that is there today.

## Words

| Skallen | Today's model | Danish UI after E1 |
|---|---|---|
| Kontrol (Miljøtilsyn, an own control) | `ControlSet` (base `Data/Entities/ControlSet.cs:33`) | Kontrol |
| Opgave in a control | `ControlSetTemplate` row (`ControlSetTemplate.cs:31`) with its `ControlTemplate` | Opgave |
| Kørsel N | `ControlRolloutRun` with `RunNumber` (`ControlRolloutRun.cs:30-34`) | Kørsel N |
| Opsætning in Planlægning | `ControlRollout` (`ControlRollout.cs:33`) with its `ControlRolloutProperties` | Opsætning |
| Opgave on a property | `ControlTaskLink` (`ControlTaskLink.cs:36`) and its `AreaRulePlanning` | Opgave |
| Tjekliste / skabelon | `ControlTemplate` and its eForm (`ControlTemplate.cs:35`) | Tjekliste (P1) |
| Medarbejdergruppe | SDK tag through `AreaRulePlanningWorkerTag` | Medarbejdergruppe |
| Staldafsnit, gyllebeholder | `PropertyLocation` (`PropertyLocation.cs:34`), kind Stable or Outdoor | Staldafsnit, gyllebeholder |
| Kontrolsæt, kontroller (Kalender) | the same sets and links | kontrolsamlinger, opgaver (G21) |

One rollout per set: from E2 a set has at most one live rollout, "its run". Today a set can have several
(`ComplianceRolloutsController.cs:22-34`, chosen in `CM/components/rollout-dialog/rollout-dialog.component.html:18`).
A set that already has more than one (none in production) keeps them: Start uses the newest, and Planlægning lists
each as its own setup under its own name.

## 1. Program: the Kontroller list (E1)

Skallen `kontroller_batch.html`, `liste()`. Today `CM/components/program-page/program-page.component.html:1-80`
(set rail with the logbook rail inside it, `:36-67`; set editor, `:69-78`) and `CM/components/set-editor/set-editor.component.html` (template table
`:34`, "Gælder for" `:125`, Kopiér til egen `:139`, Udrul `:147`).

```
Egenkontrol                                                              [+ Ny kontrol]
Program · Planlægning · Kalender · Status · Rapporter
Her fastlægger du, hvilke kontroller hver ejendom skal have ... Næste trin er Planlægning.
┌ Kontroller ──────────────────┬ Opretter ─────────────────────────────┬ Senest gemt ─────────────┬────────────────────────────┐
│ (eco) Miljøtilsyn 🔒          │ Kontrolplan, miljøteknologi,          │ 3. jan. 2027             │ [▶ Start] [↺ Nulstil kørsel]│
│ Gemmes i Planlægning som      │ gyllebeholdere og staldafsnit med     │ Kørt 2 gange · 4 ejendomme│ [Kopiér til egen]          │
│ Miljøtilsyn                   │ gylleudslusning                       │                          │                            │
├ (new_releases) Ny version 2 af Miljøtilsyn ... [Kør Miljøtilsyn] [Ikke relevant for os]   (E5)                                │
│ (dynamic_feed) Vandrunde      │ Egen kontrol · 3 opgaver              │ Ikke kørt endnu          │ [▶ Start] [↺ Nulstil kørsel]│
│                               │ Vandsystem, Ventilation, Siloer       │                          │ [✎ Redigér] [🗑]            │
└───────────────────────────────┴───────────────────────────────────────┴──────────────────────────┴────────────────────────────┘
Logbøger (when logbooks are on)
```

| Skallen element | Built on | Rule |
|---|---|---|
| "Opretter" column | Miljøtilsyn: a fixed Danish text (Skallen `KOR[0].hvad`). Own control: "Egen kontrol · N opgaver" and the first four task names, "og N mere" | Skallen's "Opretter" is what the control **creates**, not who made it |
| "Senest gemt" | The rollout's last `ControlRolloutRun.StartedAt`, "Kørt N gange" = its highest `RunNumber`, "· M ejendomme" = live `ControlRolloutProperties` | "Ikke kørt endnu" without a run |
| Miljøtilsyn row first, locked | The locked set (`ControlSet.IsLocked`, `SourceKey = "miljoetilsyn"`, published by `Services/ComplianceControlSets/LockedSets/LockedSetPublisher.cs:31` from `Resources/ComplianceSets/miljoetilsyn.json`) | Never renamed, edited or deleted, as today (409) |
| Miljøtilsyn "Start" | Opens the Miljøtilsyn setup (section 5), not the two-step run | Skallen `KOR[0].side` |
| Own control "Start" | Opens the two-step run (section 3) | |
| "Nulstil kørsel" | New `POST rollouts/{id}/reset` (section 8) | Disabled until the control has run; asks first with Skallen's text |
| "Kopiér til egen" | `POST sets/{id}/copy`, `ComplianceControlSetService.CopyAsync` (`Services/ComplianceControlSets/ComplianceControlSetService.cs:153`) | Kept on the Miljøtilsyn row (plan, Q-S3). The copy is an own control: each distinct template once, applying to the property (call 4) |
| "Redigér" | Opens "Ny kontrol" with the set (section 2) | Own controls only |
| Slet | `DELETE sets/{id}` (`ComplianceControlSetService.cs:132`) | Changed: allowed after a run (call 5) |
| "Ny version" banner | Section 7 (E5) | |
| Logbook rail | `app-compliance-logbook-rail` (`program-page.component.html:64-66`) | Kept, as a "Logbøger" block under the list, when `flags.logbooks()` |
| "Sættet er opdateret, kør igen" | `UpdatedSinceLastRun` (`ComplianceControlSetService.cs:69`) | Shown as "Ændret siden sidste kørsel" in "Senest gemt" for own controls; Miljøtilsyn uses the banner |

API: `GET sets` (`ListAsync`, `:34`) gains, per set, `rolloutId`, `runCount`, `lastRunAt`, `propertyCount`,
`taskNames` (first four) and `kind` (`miljoetilsyn` or `own`). No new endpoint for the list.

## 2. "Ny kontrol" and "Redigér kontrol" (E1)

Skallen `editor()`: "1 Navngiv" (Navn på kontrollen *) and "2 Vælg opgaver" (N valgt), templates grouped by folder
path with a "Vælg alle i <mappe>" box per folder, "Uden mappe" last, and the note "Hver valgt skabelon bliver en
opgave i kontrollen. Skabelonerne i Miljøtilsyn vises ikke her – de køres under Miljøtilsyn." Buttons Annullér and
"Gem opsætning".

| Rule | Built on |
|---|---|
| Name required, unique among own controls, "Miljøtilsyn" reserved (case ignored) | `ControlSetValidator` (`Services/ComplianceControlSets/ControlSetValidator.cs`); new check for "Miljøtilsyn" |
| At least one task | New check, "Vælg mindst én opgave." |
| Templates offered: scheduled controls (`ControlTemplateType.ScheduledControl`) outside the locked Miljøtilsyn folder, by `ControlFolder` path | Today's template list (`GET templates`); the folder tree is the one Tjeklister shows |
| Save | Today two calls (`POST sets`, then `PUT sets/{id}/templates`, `ReplaceTemplatesAsync`, `:179`); E1 makes it one `POST sets` with templates, so a failed second call cannot leave an empty set |
| Order | The order ticked; no drag in Skallen, so none in E1 |
| "Gælder for" | Not in Skallen's editor. See open question R2 |

Today's `+ Nyt sæt` bar (`program-page.component.html:13-28`) and the set editor's add bar (`set-editor.component.html:113-137`)
go. Locked sets never open the editor.

## 3. The run of an own control (E2)

Skallen `koersel()`. Today `CM/components/rollout-dialog/` (one step: Navn, Startdato `:35`, Arbejdsgruppe `:39`,
Klokkeslæt `:48`, Varighed `:56`, property table `:69`), `rollout-preview/` and `rollout-run-progress/`.

**Step 1, Vælg ejendomme.** Search over address, CHR and owner; a table Adresse, Postnr., By, CHR, Ejer, sortable;
"Vælg alle viste", "Fravælg alle"; "N af M valgt". Data from R7's property overview (`GET properties`,
`Controllers/CompliancePropertiesController.cs:28`; `Property.Street`, `ZipCode`, `City`, `CHR`, `OwnerName`, base
`Property.cs:37`, `:91-97`). "Næste" refuses an empty choice ("Vælg mindst én ejendom.").

**Step 2, Planlæg.** "Planlæg N opgaver på M ejendomme". One row per task (set row): Opgave (with "N felter"), Mappe,
Startdato *, Medarbejdergruppe *. Above the table: "Startdato på alle" with "Sæt på alle" and "Nulstil startdatoer";
"Medarbejdergruppe på alle" with "Sæt på alle" and "Nulstil medarbejdergrupper" (Skallen's "Sæt på alle" fills only
the empty ones). The group list shows each group as "<navn> (n af M)": n is how many of the chosen properties the
group has a live member on (`WorkerTagMembershipService.GetLiveMemberSiteIdsOnPropertyAsync`, through today's
`GET rollouts/group-check`, `ComplianceRolloutService.CheckGroupAsync`, `Services/ComplianceRollouts/ComplianceRolloutService.cs:197`).
Groups with no member on any chosen property are not offered. A row whose group misses some properties shows
"Har ikke adgang til X af M ejendomme – tildeles dér i Planlægning". "Gem i Planlægning" refuses missing dates or
groups with Skallen's three texts. On a rerun the info box says "Kørslen er kørt før. Når du gemmer, opdateres samme
opsætning i Planlægning, og ændringerne markeres på ejendomskortene. Opgaver, der er startet, ændres ikke."

**What "Gem i Planlægning" does.**

1. Create the set's rollout if it has none (`POST rollouts`, `CreateAsync`, `:140`), named after the set, or update
   it (`PUT rollouts/{id}`, `UpdateAsync`, `:158`): the chosen properties, and per task its start date and group in
   the new `ControlRolloutTemplates` (section 9). `DefaultStartDate` and `DefaultWorkerTagId` get the first task's
   values, so old readers keep working. `StartHour` and `Duration` keep their stored values, 7 and 1 for a new
   rollout (`rollout-dialog.component.ts:35-36`) (call 3).
2. Start a run (`POST rollouts/{id}/runs`, `StartRunAsync`, `:329`) and post each property in turn
   (`RunPropertyAsync`, `:362`), with today's progress component.
3. Go to Planlægning with the setup open (Skallen sets `M6MINEAABN`).

**Changes to the run.**

- `ControlDesiredStateBuilder.BuildAsync` (`Services/ComplianceRollouts/ControlDesiredStateBuilder.cs:25`) takes the
  group per task from `ControlRolloutTemplates`, then the property's own group, then the default (`:26-32` today).
- **A group with no member on the property** (call 1, Skallen `mk`): the control is made there with no group,
  `WrittenWorkerTagId = 0`, and Planlægning shows "Ikke tildelt". `RunPropertyAsync` no longer fails the whole
  property for it (`:385-396` today). `ControlTaskWriter.WriteAsync` (`Services/ComplianceRollouts/ControlTaskWriter.cs:30`)
  writes no `AreaRulePlanningWorkerTag` for group 0 (`:69-74`). The task is inactive, as every new control
  (`ControlTaskCreator.cs:103-131`), so nothing reaches a device. Start stays refused until the control has a group
  with members (`CompliancePlanningService.cs:377-396`). Because `UpdateTask` refuses a task with no assignee, a rerun
  that changes the name, form or rhythm of a groupless NotStarted control deletes it
  (`DeleteTaskDeferredRetraction`, as `LeaveOutAsync` does, `ComplianceRolloutService.cs:601-660`) and creates it
  again; it has no rounds.
- **Start date per task.** The task's start date is the task's planned date (section 4); `ControlTaskCreator`
  (`:103`) reads it from `ControlRolloutTemplates` instead of `rollout.DefaultStartDate`.
- **Rerun** keeps today's comparison with what was last written (`ControlChangeApplier`,
  `Services/ComplianceRollouts/ControlChangeApplier.cs:33-34`): NotStarted controls take the new name, form, rhythm,
  start date and group; Running and Paused ones get a pending change, which Skallen shows as "Kørsel N foreslog …
  – ikke ændret, fordi opgaven er startet". Start date joins the compared values (written to the link, section 9).
- **Left out** (a property or task no longer in the run) keeps today's rule (`ExistingLinks.LeftOut`,
  `ComplianceRolloutService.cs:916`, and `LeaveOutAsync`, `:601`):
  NotStarted is deleted (no rounds), Running and Paused are kept and marked "Ikke med i kørsel N – opgaven er
  beholdt" (call 6).
- Step 1 of a rerun starts with the properties of the last run ticked (call 7). Skallen starts empty.
- **Validation** (`ValidateAsync`, `ComplianceRolloutService.cs:790-822`): with `templates[]` in the request, the
  per-task rows are checked instead of `DefaultStartDate` and the per-property group; a group of 0 is allowed (the
  "Ikke tildelt" case), and step 2's dates must be today or later on every run, rerun included. The defaults are
  written from the first task row; the Miljøtilsyn rollout stores today and group 0 (base `ControlRollout.cs:41-43`
  are not nullable).
- **One template is one control per property and place**, whichever rollout made it (part 3, `ExistingLinks.Classify`,
  `ComplianceRolloutService.cs:875-898`). Two controls that share a template, or a copy of Miljøtilsyn run on a
  property that already has Miljøtilsyn, skip that task there. Step 2 shows such a task as "Findes allerede via
  <opsætning> på N af M ejendomme" (call 15).
- A NotStarted control with no planned date gets the task start date next Monday counted from the run date.

The preview step (`rollout-preview/`) goes; step 2's info box and the change marks in Planlægning replace it.
`POST rollouts/{id}/preview` stays for tests and for the Miljøtilsyn setup's save (section 6).

## 4. Planlægning (E2)

Skallen `kontroller_mine.html`. Today `CM/components/planning-page/planning-page.component.html` (property select
`:9`, Områder `:15`, Start/Pause/Genoptag/Luk `:20-33`, table `:85-109`), `GET planning?propertyId`
(`CompliancePlanningService.GetAsync`, `Services/CompliancePlanning/CompliancePlanningService.cs:50`) and
`POST planning/actions` (`ApplyAsync`, `:196`).

**The list of setups.** Lead: "Her bliver programmet til opgaver. Åbn en samling og en ejendom, sæt startdato og
tildel (fx Miljøteam), tilføj evt. egne punkter, og tryk Start planlagte. Miljøtilsyn står altid øverst." Table
Navn, Ejendomme, Opgaver, Planlagt ("Alle" or "n af m"), Kører ("n", "n på pause"), Gemt; rename (not Miljøtilsyn,
which shows a lock) and delete per row. "Kørt N gange · Ændringer fra seneste kørsel" under the name. A row unfolds
into one card per property: address, CHR, "N opgaver", chips "n kører", "n på pause", "n ikke startet", and the run
marks "Ny ved kørsel N" / "Ændret ved kørsel N: …" / "Ikke med i kørsel N". Empty state: "Du har ingen gemte
opsætninger endnu." with "Gå til Kontroller" (G20).

New `GET planning/setups`: per live rollout, its name, set kind, property count, task count, planned count (start
date and group set), running and paused counts, last run (number, date, counts) and, per property, the counts and
the change mark. One query per table, no N+1.

**A property's tasks.** "← Planlægning", the address, the setup name, the summary chips, the change banner with
"Markér som set" (stored per rollout property, section 9), "Startdato på alle" with "Sæt på alle uden startdato",
"Start planlagte" (starts every NotStarted task with a date and a group), and a card per task:

| Skallen | Built on |
|---|---|
| Name and type line ("Kontrol · <mappe>", "Gyllebeholder · åben, alarm") | Link `WrittenName`; type from the set row's folder or the tank |
| Tjekliste (N felter), "Bygger på skabelon 🔒 <navn>", the fields with their frequency | The template's fields, as `GET templates/{id}` shows them |
| "Egne punkter (n)", "Redigér egne punkter" | Part 3's own points: `POST controls/{linkId}/own-points` (`Controllers/ComplianceOwnPointsController.cs:20`) and the template editor. Our own points are a second task (part 3, C5); the card shows them as one |
| Tildelt (group chips, "Tilføj"), only groups with members on the property, with the member count | `ChangeGroup` (`CompliancePlanningService.cs:463`), members rule unchanged. Skallen allows several groups; we keep one per control (call 8) |
| Startdato | New `SetPlannedStartDate` action on NotStarted: writes the link and, through `ChangeStartDate`, the inactive task; `ChangeStartDate` (`:474`) on Running and Paused. A planned date that has passed shows "Startdatoen er passeret" and is not started by "Start planlagte" until it is changed (Start's `RequireNotPast`, `:381`) (call 16) |
| Status: Planlagt / Ikke startet / Kører / På pause / Afsluttet – beholder nedlagt | `ControlEffectiveStateReader` (`Services/CompliancePlanning/ControlEffectiveStateReader.cs`) plus "planned" = date and group set |
| Start opgave, Sæt på pause, Genoptag | `Start` (`:377`), `Pause` (`:397`), `Resume` (`:402`) |
| Nedlæg / Genopret beholder | Section 6, same action as in the Miljøtilsyn setup |
| Pending change "Anvend" | `ApplyPending` (`:421`), unchanged |
| Kalender over frister | A link to today's shared calendar for the property (`Controllers/ComplianceSharedCalendarController.cs`); no new code |

`GET planning` gains an optional `rolloutId` and returns, per row, the planned start date and the setup it belongs
to. Today's one-property table and its property select go; the "Områder" button goes too (it is in the menu after M1).

## 5. Miljøtilsyn: the property list and step 1 (E3)

Skallen `kontroller_opsaet.html`. Nothing like it exists today; the nearest are the property card
(`CM/components/property-card-page/`, R6) and the area matrix (`CM/components/area-matrix-page/`, R5 and E7).

**The property list.** "← Program", "(eco) Miljøtilsyn", the lead "Vælg de ejendomme, der skal opsættes, og tryk
Opsæt valgte. Trin 1 er Kontrolplan, Miljøteknologi og Gyllebeholdere. Trin 2 er staldafsnit med gylleudslusning.
Ejendommene kommer fra Administration › Ejendomme. Kontrollerne oprettes ud fra opsætningen." Filters Alle / Ikke
opsat / Opsat, search and Postnr.; a table Ejendom, Kontrolplan (n), Miljøteknologi (n), Gyllebeholdere (n),
Staldafsnit (n), Status; "Opsæt valgte". "Opsat" means the property is in the Miljøtilsyn rollout
(`ControlRolloutProperties`). Properties come from R7 (`GET properties`). Skallen's M6-CRM import on this page is
out: properties are made in Ejendomme (R7, CVR lookup `Controllers/CompliancePropertiesController.cs:50`).

**Step 1, Kontrolplan, miljøteknologi og beholdere.** One row per chosen property, one tick column per element, and
a tank cell.

- **Elements are the Miljøtilsyn set's rows.** A Kontrolplan column is a set row whose template is in the locked
  folder "Miljøtilsyn › Kontrolplan" (and its subfolders); Miljøteknologi likewise. The column title is the
  template's Danish name. Until S3 ships, 855 shows one column, Vandsystem; the columns grow with the set's versions
  (call 9). An element new in the latest version is marked "Ny i vN" and is off everywhere (E5).
- A tick is a live `ControlSetupElements` row (section 9) for (rollout, property, set row, place 0). A row header box
  ticks all, with the mixed state.
- **Gyllebeholdere.** One line per open tank: name, Åben / Lukket, alarm, "Nedlæg" (and "Genopret" under the closed
  ones), and "Tilføj beholder". A tank is a `PropertyLocation` of kind Outdoor with the Compliance module row and a
  `PropertyTanks` row (section 9). Adding one writes both. A tank that has had a task cannot change type here; it
  shows "Skift type" (section 6). A tank uses the Compliance module row; `LocationModule.TankTasks` stays unused.
- **Old tanks** (open question R3): the property's live Type2 area rules in "03. Flydelag" are read, never changed
  (today's read is `ComplianceLocationService.GetTankNamesAsync`,
  `Services/ComplianceLocations/ComplianceLocationService.cs:159`; their type and alarm are `AreaRule.Type` and
  `AreaRule.Alarm`, base `AreaRule.cs:48-50`).
- "Næste" saves step 1 (`PUT miljoetilsyn/setup`, section 10) and goes to step 2.

## 6. Miljøtilsyn steps 2 and 3 (E4)

**Step 2, Staldafsnit med gylleudslusning.** Only properties with the element Gylleudslusning ticked; the others
are named ("N har ikke og er ikke med her"). "Opret mange med fortløbende numre på N markerede ejendomme": Navn,
Fra, Til, "Opret N på M", "Slet alle oprettede" (with "Ja, slet N på M" / "Fortryd"), the quick picks Klima 1–10,
Slagte 1–12, Fare 1–6, Løbe 1–4, Smågrise 1–8, and per property its sections as chips with × and "Tilføj".

- A stall section is a `PropertyLocation` of kind Stable with the Compliance module row (shared areas, part 6), made
  through `SharedLocationService` so the names are unique per parent and the Områder page shows it. A section is "on"
  for Gylleudslusning by a `ControlSetupElements` row with its `PropertyLocationId`.
- The property's existing open stables are offered as chips to tick (call 10), so a stable Halebid already has is not
  made twice.
- × on a section with no control removes the element row and soft-deletes the area if nothing else uses it; a section
  with a control is closed through `SharedLocationService.CloseAsync(id, closeControls: true)` (`:571`), which keeps
  the history. "Slet alle oprettede" does the same per section. When `CloseAsync` refuses (an open Halebid outbreak or
  placed chemicals, `:589-590`), the element row is still removed (no further Gylleudslusning control), the area stays
  open, and the refusal text is shown on the chip.
- The Gylleudslusning set row gets `AppliesTo = EachSelectedStable` (section 9): one control per ticked section,
  "Gylleudslusning: <afsnit>", and no "Drift af gylleudslusning" control (Skallen `opsOpgaver`).

**Step 3, Vælg skabelon.** The property bar ("Skabeloner til <ejendom>" or "N ejendomme" with chips), "🔒 Gemmes som
Miljøtilsyn" and "Gem opsætning". Per group (Kontrolplan, Miljøteknologi, Gyllebeholdere) a row per element in use:
the task name ("Kontrol af vandsystem", "Drift af gyllekøling", "Gylleudslusning pr. staldafsnit"), "<element> · N
ejendomme", a template select ("Til <element>" first: the set row's own template; then every scheduled template by
folder; last "Ingen skabelon – opgaven oprettes ikke"), and the first three points. "Anden skabelon på enkelte
ejendomme" unfolds a table Ejendom / Skabelon ("Som alle (<navn>)", any template, "Ingen skabelon – opgaven oprettes
ikke her"), and the header counts "N afviger".

- The choice for all is `ControlRolloutTemplates.ControlTemplateId` (null = the set row's own) or `NoTemplate`. The
  per-property choice is `ControlSetupElements.ControlTemplateId` or `NoTemplate` on the property's element row.
- **Tanks: the template is fixed by type.** A block "Beholdere pr. ejendom" lists each tank with 🔒 and the template
  of its type, "Skabelonen følger beholdertypen – åben eller lukket, med eller uden alarm – og kan ikke ændres her."
  The four types are four set rows with `AppliesTo` EachOpenTank, EachOpenTankWithAlarm, EachClosedTank and
  EachClosedTankWithAlarm, shipped in `miljoetilsyn.json` with S3's tank templates. A type with no row yet shows
  "Ingen skabelon – ingen kontrol" and makes no control.
- Skallen's "Eksempel B" (template library with inline point editing) is not built: Skallen marks it as an example,
  and templates are edited in Tjeklister.

**"Gem opsætning"** saves step 3, adds the chosen properties to the Miljøtilsyn rollout (created on first save, named
"Miljøtilsyn", locked name), runs it as section 3 does, and goes to Planlægning with Miljøtilsyn open. The controls are
made with **no planned start date** and with the group "Miljøteam" when exactly one group of that name (trimmed, case
ignored) has members on the property, else none (Skallen gives every Miljøtilsyn task `til:['Miljøteam']` and `start:''`) (call
11). Running Miljøtilsyn again with fewer properties marks the others "Ikke med i kørsel N"; their running tasks are
kept (section 3).

**How the desired controls are built for the Miljøtilsyn rollout** (`ControlDesiredStateBuilder`, new branch for a
rollout whose set has `SourceKey = "miljoetilsyn"` and `IsLocked`):

```
for each set row R of Miljøtilsyn, in order
  Property, EachStable, EachRoom, EachOutdoor:   if element (R, P, place 0) is live → one control on P
  EachSelectedStable:  if (R, P, 0) is live → one control per live element (R, P, stable L) with L open
  Each…Tank:           one control per open tank on P whose type matches R
  form = per-property choice ?? rollout choice ?? R's own template; NoTemplate at either level → skipped
  link key = (P, slot, place, Main, generation)
    slot = R.ControlTemplateId; for every tank row, the template of the first tank row (lowest SortOrder)
  rhythm = from the chosen form's fields; Danish name = Skallen's pattern with the slot template's Danish name
```

Keying the link on the set row's own template means a changed template choice is a **form change** on the same
control, which today's applier already handles: `ControlChangeApplier.ApplyAsync` (`ControlChangeApplier.cs:97-101`) runs
`ApplyEformChangeToSeries` at once, Running controls included (only name, rhythm and group wait for "Anvend").
Planlægning shows it as "Skabelon ændret: X → Y". Skallen instead keeps a started task's template ("ikke ændret,
fordi opgaven er startet"); we keep today's behaviour, and rounds done before keep their checklist (call 17). Tank
controls share one slot, so a tank's new type is a form change on the same control, not a new control. Names follow Skallen in Danish ("Kontrol af
<element>", "Drift af <element>", "Gylleudslusning: <afsnit>", "Kontrol af gyllebeholder <navn>"); other languages
keep today's "<template> – <place>" (`ControlNames.Build`, `Services/ComplianceRollouts/ControlNames.cs`).

**Nedlæg and Genopret a tank** (Skallen `nedlaeg.js`): a dialog with an optional reason. Nedlæg is
`SharedLocationService.CloseAsync(tankId, closeControls: true)` (`:571`): the area and its controls are closed, rounds
and reports kept, and the reason is stored on `PropertyTanks`. Planlægning then shows "Afsluttet – beholder nedlagt ·
Fra <dato> · <årsag> · udførte kontroller er bevaret". Genopret is `ReopenAsync` (`:659`); the next Miljøtilsyn run
makes a new control (`Generation + 1`), as "Opret igen" does today. Skallen's past date for Nedlæg is not offered:
`CloseAsync` closes now, as Afslut does everywhere (call 12). × (delete) only for a tank that never had a control.

**Skift type** on a tank with a control: Åben / Lukket, Med alarm, Gælder fra (today or earlier), Note. It writes
`PropertyTanks` (its versions are the history Skallen shows) and applies the new type's form to the control at once,
running or not, by calling `ApplyEformChangeToSeries` and writing `WrittenCheckListId` on the link (`ApplyPending`,
`CompliancePlanningService.cs:421-461`, handles only rhythm, group and name); rounds before keep the old checklist. With no
template for the new type the control is closed (as Nedlæg, reason "Ingen skabelon til typen").

## 7. Miljøtilsyn version banner (E5)

Skallen `mtv`: under the Miljøtilsyn row, "Ny version N af Miljøtilsyn – K nye kontroller: <navne>. Kør Miljøtilsyn
på de berørte ejendomme. De nye skabeloner ligger under Compliance › Tjeklister › Miljøtilsyn. Dine egne skabeloner og
opsætninger er ikke ændret." with "Kør Miljøtilsyn" and "Ikke relevant for os".

- The version is `ControlSet.SourceVersion` of the locked set (`LockedSetPublisher.cs:206`). Versions only add (set
  rows, templates, folders); the publisher already never touches a rollout (part 3, section 3).
- The new controls are the set rows whose `AddedInVersion` (section 9, written by the publisher) equals
  `SourceVersion`.
- Shown while the Miljøtilsyn rollout has run at least once, `SourceVersion` is greater than the dismissed version,
  and no property in the setup has a live element row for any new control (Skallen `mtvSet`). So it hides after
  dismissal or once a run switches a new element on somewhere. Dismissal is the plugin setting
  `BackendConfigurationSettings:ComplianceMiljoetilsynVersionDismissed` (the same table as the switch,
  `Services/ComplianceModule/ComplianceModuleSwitch.cs:18`), written by `POST miljoetilsyn/version/dismiss`. In
  step 1 the new elements carry "Ny i vN" and start off.

## 8. Nulstil kørsel and deleting a setup (E2)

Skallen deletes the setup in Planlægning with its properties, tasks, dates, groups and own points; the control and
its templates stay; the next run is "kørsel 1". For Miljøtilsyn it also clears every property's setup.

`POST rollouts/{id}/reset` (and the delete on a Planlægning row, which is the same action):

1. NotStarted controls: their tasks are deleted (`DeleteTaskDeferredRetraction`), links removed. Nothing is lost.
2. Running and Paused controls: open question R1.
3. The rollout, its properties, `ControlRolloutTemplates` and, for Miljøtilsyn, its `ControlSetupElements` are
   soft-deleted. Stall sections and tanks are areas and stay (they are shared and may hold history); the Miljøtilsyn
   list then shows the property as "Ikke opsat", and step 1 starts from its open tanks.
4. Runs are kept for the record; the next run makes a new rollout, so it is "Kørt 1 gang".

## 9. Data (base, eform-backendconfiguration-base)

Two migrations, both new tables (each with its `...Versions` table and the `PnBase` columns) plus three nullable columns, all on
compliance-only tables. Ids to SDK rows are loose keys, as in part 3.

**E2 `EgenkontrolRuns`**

- `ControlRolloutTemplates`: `ControlRolloutId` (FK), `ControlSetTemplateId` (FK), `StartDate` (date, null),
  `WorkerTagId` (null), `ControlTemplateId` (null: the template chosen for all, Miljøtilsyn step 3), `NoTemplate`
  (bool). Unique (`ControlRolloutId`, `ControlSetTemplateId`).
- `ControlTaskLinks.PlannedStartDate` (date, null): the start date the admin planned; null shows "–" and blocks
  Start. The task's own `StartDate` stays filled (with this date, or next Monday while it is null); the task is
  inactive until Start, which writes the planned date through `ChangeStartDate` as today.
- `ControlRolloutProperties.SeenRunNumber` (int, null): "Markér som set".
- `ControlSetTemplates.AddedInVersion` (int, null): the locked set version that added the row; null for own sets
  and for rows published before E2.

**E3 `MiljoetilsynSetup`**

- `ControlSetupElements`: `ControlRolloutId` (FK), `PropertyId`, `ControlSetTemplateId` (FK), `PropertyLocationId`
  (null, FK restrict), `LocationKey` (0 for the property), `ControlTemplateId` (null: as all), `NoTemplate` (bool).
  Unique (`ControlRolloutId`, `PropertyId`, `ControlSetTemplateId`, `LocationKey`). A live row means "on".
- `PropertyTanks`: `PropertyLocationId` (FK, unique), `IsOpen`, `HasAlarm`, `ChangedFrom` (date, null: "Gælder fra"
  of the last type change), `Note` (varchar 500, null), `ClosedReason` (varchar 500, null).

**Enums, no DDL** (`Const/ComplianceControlEnums.cs:33`): `ControlAppliesTo` gains `EachSelectedStable = 4`,
`EachOpenTank = 5`, `EachOpenTankWithAlarm = 6`, `EachClosedTank = 7`, `EachClosedTankWithAlarm = 8`. The set editor
never offers them; only `miljoetilsyn.json` uses them. `ControlPlanningAction` (plugin,
`Infrastructure/Models/CompliancePlanning/CompliancePlanningModels.cs:9`) gains `SetPlannedStartDate`, `StartPlanned` and `MarkSeen`
(after `Recreate = 8`, so from 9).

Release: base PR → NuGet → plugin PR, as the cascade order says. The enum values ship in E3's base PR, so E4 needs
no base release of its own.

## 10. API (all under `api/backend-configuration-pn/compliance-module`, admin only, 404 while off)

| Step | Method and path | Does |
|---|---|---|
| E1 | `GET sets` (more fields), `POST sets` with templates, `DELETE sets/{id}` (call 5) | Kontroller list, Ny kontrol |
| E2 | `PUT rollouts/{id}` with `templates[]` (start date, group per task) | Step 2 of the run |
| E2 | `POST rollouts/{id}/reset` | Nulstil kørsel, delete a setup |
| E2 | `GET planning/setups`; `GET planning?propertyId&rolloutId`; `POST planning/actions` (+ `SetPlannedStartDate`, `StartPlanned`, `MarkSeen`) | Planlægning |
| E3 | `GET miljoetilsyn/properties`; `GET/PUT miljoetilsyn/setup?propertyIds` (elements, tanks) | List and step 1 |
| E3 | `POST properties/{id}/tanks`, `PUT tanks/{id}`, `PUT tanks/{id}/close`, `PUT tanks/{id}/reopen` | Tanks; close and reopen call `SharedLocationService` |
| E4 | `PUT miljoetilsyn/sections` (create many, tick, remove); `PUT miljoetilsyn/templates` (choices for all and per property); `POST miljoetilsyn/save` | Steps 2 and 3, Gem opsætning |
| E4 | `PUT tanks/{id}/type` | Skift type |
| E5 | `GET miljoetilsyn/version`, `POST miljoetilsyn/version/dismiss` | Banner |

Endpoints that E2 makes unused (`POST rollouts/{id}/preview` from the UI, the rollout choice) stay; no endpoint is
removed.

## 11. Existing data and tenants

- **Switch off (every tenant but 855):** nothing changes. No page, menu row, startup step or job is added for them.
  The old tank tasks, `AreaRules` and seeded areas are only read, by an admin, on a tenant with the switch on.
- **855 (switch on):** the Miljøtilsyn row appears in place of the set rail (no banner before its first run); there are no rollouts,
  links or areas to carry over.
- **A rollout made before E2** (none in production): its properties and groups stay; E2 writes one
  `ControlRolloutTemplates` row per set row from `DefaultStartDate` and `DefaultWorkerTagId` the first time the
  rollout is next saved or run (never on a GET; until then the list falls back to the defaults in memory), and its
  links get `PlannedStartDate` = the task's start date for NotStarted controls. Running controls are untouched.
- **A set with several rollouts** (none in production): Start, Nulstil kørsel and "Senest gemt" use the newest;
  Planlægning lists every one.
- **A Miljøtilsyn rollout made before E3** (none in production): E3 writes an element row for every set row and
  property it made a control for, so the next run makes and leaves out nothing.
- The Status tab (`Services/ComplianceStatus/ControlScopeReader.cs`), the shared calendar and Rapporter read sets and
  links as today; no change.

## 12. Tests per step

| Step | Integration (Testcontainers, random port) | Angular / Playwright |
|---|---|---|
| E1 | list fields per kind; create with templates in one request; reserved name; delete after a run | specs on the editor steps; Playwright: Kontroller list, Ny kontrol, Redigér, Slet |
| E2 | run with a group per task; a property without access gets an unassigned control; rerun marks; groupless recreate; reset with NotStarted and Running controls; setups list counts; Start planlagte | Playwright: the whole run, Planlægning list → property → Start planlagte |
| E3 | element writes; tank create, close with history, reopen; old tanks only read; switch-off 404 | Playwright: the list with several properties, step 1 matrix |
| E4 | sections create many and remove (closing with history); overrides; tank type lock and Skift type on a running control; Gem opsætning | Playwright: steps 2 and 3 to Planlægning |
| E5 | add-only version shows the banner; dismissal per tenant; a run with a new element hides it | Angular spec on the banner |

## 13. Calls I made

1. Run, group without access on a property: the control is made there unassigned (Skallen), instead of today's
   failure of the property.
2. A groupless NotStarted control that must change is deleted and made again, because `UpdateTask` refuses a task
   with no assignee and the control has no rounds.
3. Klokkeslæt and Varighed leave the UI (G33, not in Skallen); stored values are kept, 7:00 and 1 hour for new runs.
4. "Kopiér til egen" of Miljøtilsyn makes an own control with each template once, applying to the property; tank and
   section rows have no meaning without the setup.
5. Slet on an own control that has run: allowed, as in Skallen. The set is soft-deleted; its setup stays in
   Planlægning (Skallen keeps it), can no longer be run, and is deleted with section 8's action. Today's 409
   (`ComplianceControlSetService.cs:135-138`) goes. The rollout endpoints answer 404 for a run of a removed set;
   Planlægning shows the setup under the rollout's name with "Kontrollen er slettet"; Status reads links as today.
6. Left-out NotStarted controls are deleted (today's rule, nothing lost) rather than kept as in Skallen; running
   ones are kept and marked, as in Skallen.
7. A rerun's step 1 starts with the last run's properties ticked.
8. One group per control, as today; Skallen's several groups per task are not built.
9. Miljøtilsyn's columns are the set's rows, so E3 ships before S3 with what the set has (Vandsystem on 855).
10. Step 2 offers the property's existing open stables as well as making new sections.
11. Miljøtilsyn controls are made with no planned date and with the group "Miljøteam" (trimmed, case ignored) where
    exactly one such group has members on the property; otherwise unassigned.
12. Nedlæg closes today, not from a past date.
13. Skallen's own-points model (one task, shared core plus local points) stays part 3's second task; the card shows
    both as one.
14. Skallen's "Eksempel B" and its M6-CRM import are not built.
15. A task whose template is already a control on a property through another setup is skipped there, as part 3
    decided, and step 2 says so.
16. A planned date that has passed blocks that task's start until it is changed; nothing moves dates by itself.
17. A changed template applies at once, running controls included (today's applier), not Skallen's "ikke ændret".
18. G21 (E1): in the Kalender strings `kontrolsæt` becomes `kontrolsamling(er)` and `kontroller` becomes `opgaver`,
    in da, en, de and uk (`eform-client/src/app/plugins/modules/backend-configuration-pn/i18n/da.ts:1972`, `:1973`,
    `:1999`, `:2002`, `:2030`, and their keys in the other three files). The property card's "Kontrolsæt" (`:2400`)
    becomes "Kontrol".

## 14. Open questions for René

**R1. Nulstil kørsel with running controls.** Skallen deletes everything, running tasks included. Our rule is that
history is never lost.

| Option | Impact |
|---|---|
| A. Close running and paused controls (rounds, cases and reports kept), delete NotStarted ones, remove the setup | Same screen as Skallen; history kept; the closed controls show in Status and Rapporter |
| B. Delete everything, as Skallen | Completed rounds and their reports disappear for that setup |
| C. Refuse while anything runs: "Sæt opgaverne på pause eller luk dem først" | Safest; an extra step |

Recommendation: A.

**R2. "Gælder for" on own controls.** Skallen's "Ny kontrol" has no "Gælder for"; today a set row can apply to each
stable, room or outdoor area (one control per area).

| Option | Impact |
|---|---|
| A. Drop it: own controls apply to the property; an existing row with another value keeps working, shown read only | Matches Skallen; per-area own controls are no longer made from the UI (none exist in production) |
| B. Keep it as a column in step 2 of "Ny kontrol" | Keeps part 3's per-area controls; a screen Skallen does not have |

Recommendation: A.

**R3. Tanks that already have old tank tasks.** A farm with the old "03. Flydelag" tank tasks that switches the
module on would get a second control per tank from Miljøtilsyn. The old tasks are never stopped (binding rule).

| Option | Impact |
|---|---|
| A. Step 1 shows the old tanks read only, "Kører i den gamle opsætning", and makes no Miljøtilsyn tank for them unless the admin adds it | No double checks; the admin decides per tank and stops the old task in the old module |
| B. "Hent gyllebeholdere" copies them as new tanks (name, type, alarm), reusing today's `ImportTanksAsync` (`ComplianceLocationService.cs:167`), and both run until the admin stops the old one | Quick setup; double checks until then |
| C. Ignore the old tanks | Simplest; the admin re-enters tanks and gets double checks |

Recommendation: A.

## 15. Builder check

A fresh reviewer read this spec as the builder of E1 to E5 and checked the file:line references against the code.
It raised 17 questions. Thirteen were minor and are settled in the text: the validation of per-task rows (section 3),
a template shared by two setups (call 15), tank controls on one slot (section 6), the form change applying at once
(call 17, after the reviewer showed `ControlChangeApplier.cs:97-101` does that today), Skift type calling
`ApplyEformChangeToSeries` directly, the refused close of a stall section, `AddedInVersion` for "Ny i vN", where the
rhythm and name come from, the deleted-set rule (call 5), no write on a GET, several rollouts per set, the G21 strings
(call 18), the Miljøteam match (call 11) and the start date of an unplanned task. It also corrected two references
(the logbook rail and the left-out rule). It tagged four for René: three are R1 to R3 above; the fourth, passed planned dates, I settled
as call 16 because it only blocks a start and never changes data. R1 blocks section 8, R2 the editor in E1, R3 the
tank cell in E3.

## 16. Order

| Step | Base | Plugin |
|---|---|---|
| E1 | none | Kontroller list, Ny kontrol, Kalender wording |
| E2 | `EgenkontrolRuns` | run, Planlægning, reset |
| E3 | `MiljoetilsynSetup` | property list, step 1, tanks |
| E4 | none (enum values came with E3) | steps 2 and 3, Skift type, Gem opsætning |
| E5 | none | banner, dismissal |
