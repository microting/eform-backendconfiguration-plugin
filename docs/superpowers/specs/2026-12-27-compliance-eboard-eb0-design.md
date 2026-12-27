# eBoard on the hold plan (phase 9b, roadmap EB0), part 1: Plan and Hold

Status: the first part of the design for roadmap step EB0 (phase 9b-0, docs only). It covers the data model, the
Hold page and "Ret hold", the web Plan, and the cross-cutting rules. Dagens overblik, the app's "Mine opgaver" and
Rapport wait on Niels' redraw (Q-EB1); their sections below are placeholders. EB0 is done when those three are
filled in from the redraw.

Deps: Q-EB1, Q-EB4, Q-EB7, M2, X6, N1, F1T (merged: eform-sdk v11.0.4).

Rulings recorded here (answers on the M6 questions page and the consequences page, collection `open`):

- **Q-EB1.** eBoard is built on the hold plan (Skallen `eboard/grupper.html`) only. Holds are columns; a task is a
  placement in a hold's column and goes Ledig → Taget (the first worker to take it) → Udført. The old per-employee
  board (`kalender-ny.html`, `arbejdsopgaver-uge.html` as it is) is not built.
- **Q-EB2.** Only people who already have access to the property can join a hold. eBoard never grants property
  access and never deploys anything to a device.
- **Q-EB3.** Done points are stored by field id. Open tasks follow the published checklist; done tasks keep what was
  ticked.
- **Q-EB4 (René's wording, binding).** "Allow several holds per stald in the data model, but the interface allows
  only one for now."
- **Q-EB5.** Fravær is entered by hand in eBoard (EB5b), not read from TimePlanning.
- **Q-EB7.** Being a member of a hold is the eBoard access. There is no eBoard tick per employee.
- **M2 (binding).** A hold is a generic SDK `Team` with SDK `TeamMember`s (device users). The link from team to
  property and stald (`BoardTeamStald`) and everything else eBoard needs stays in eform-backendconfiguration-base.
- **X6.** No eBoard code, tables or switch before EB0, except the SDK team tables (F1T, already shipped).

Where this spec makes a choice the rulings leave open, it is marked *(my call)*. Open points for René are at the end;
each names the build this spec assumes, so planning is not blocked.

## Hard rule

**No existing tenant may see any change in what they already use.**

- Everything is admin only, behind the Compliance (ny) switch (`ComplianceModuleFilter`, `complianceModuleGuard`)
  **and** a new eBoard switch (EB2). New controllers carry `[Authorize(Roles = EformRole.Admin)]`,
  `[ServiceFilter(typeof(ComplianceModuleFilter))]` and, in addition, a new `EBoardFilter` (404 while the eBoard
  switch is off). `ComplianceModuleControllersTests` covers them by reflection, unedited.
- New routes only. No old page, old test or the legacy Halebid path changes, and old endpoints change only through EB2's guards, which act only while eBoard is on and a hold exists (R-6). The three specs that pin
  the module tab list are not edited; the new pages are reached by URL and by links from the new Medarbejdere and
  property pages *(my call, as R11 did)*.
- eBoard never writes `PropertyWorkers`, `SiteTags` or `Tags`, and never calls
  `BackendConfigurationAssignmentWorkerServiceHelper.Create`. Old access screens are never blocked by eBoard.

## Where each change lands

| Change | Repo | Step |
|---|---|---|
| `Team`, `TeamMember` (+ versions), Core team API | eform-sdk (shipped in v11.0.4, no further change) | F1T, done |
| `BoardTeamStald`, `BoardDayPart`, `BoardPlacement`, `BoardPlacementStep`, `BoardLoan`, `BoardAbsence` (+ versions), enums | eform-backendconfiguration-base, release D | EB1 |
| Board offered on stable areas, eBoard switch, untick/kind/close guards | plugin | EB2 |
| eBoard-opgave creatable in Skabeloner | plugin | EB3 |
| `BoardTeamService`, Hold page, "Ret hold", Opsætning column read-only | plugin | EB4 |
| Plan endpoints and page | plugin | EB5 |

No schema change is ever made in the plugin repo. A new eBoard need found later goes into a base table, never into
the SDK: the SDK team shape is frozen, and changing it costs an SDK migration and a full cascade.

## Data model

### SDK (as shipped in v11.0.4)

Checked on eform-sdk master (`eFormCore/Infrastructure/Data/Entities/Team.cs`, `TeamMember.cs`, migration
`20261225080805_AddTeams`, `SqlController.cs:9660-9885`):

- `Team : PnBase { Name (255), Description }`, `TeamMember : PnBase { TeamId FK Team, SiteId FK Site }`, both with
  version tables. Index on `(TeamId, SiteId)`, not unique. Rows are soft-deleted.
- Core API: `TeamCreate(name, description)` always inserts (never revives by name); `TeamRead`, `TeamReadAll`,
  `TeamUpdate`; `TeamDelete` removes the team and its live members; `TeamMemberAdd(teamId, siteId)` returns the
  live member id if there is one, otherwise inserts a new row (it does **not** revive a removed row, contrary to
  the roadmap note), and throws for a removed team or site; `TeamMemberRemove`; `TeamMemberRead(teamId)`.
- Each Core call is its own SDK commit. There is no batch read across teams.

Rule: eBoard **writes** teams and members only through the Core API. It may **read** `Teams`, `TeamMembers`, `Sites`
and `Workers` in one SDK query through `core.DbContextHelper.GetDbContext()`, as the plugin already does for tags
*(my call: TeamMemberRead per team would be one call per hold)*.

### Plugin base, release D (EB1)

All `PnBase` with version tables, in `BackendConfigurationPnDbContext`. SDK ids are stored as plain ints with no
foreign key, as `PropertyWorker.WorkerId` stores the SDK site id today (two databases, no cross-database FK).

- **`BoardTeamStald`** — the eBoard link of an SDK team.
  `TeamId` (SDK `Teams.Id`), `PropertyId` (FK Properties), `PropertyLocationId` (FK PropertyLocations, Restrict; the
  stald), `SortOrder`, `ClosedAt?`, `ClosedByUserId?`.
  Index on `(PropertyId, PropertyLocationId)` **not unique**, index on `TeamId`. No unique key anywhere (Q-EB4, and
  soft-deleted rows would block re-creating a hold).
- **`BoardDayPart`** — `PropertyId`, `No` (1..3), `StartMinutes`, `EndMinutes`. A property without rows uses the
  defaults 07:00–09:30, 10:00–12:00, 12:30–15:30 (the design's three tidsrum). No unique key; the service keeps one
  live row per property and No.
- **`BoardPlacement`** — one task in a hold's column.
  `PropertyId`, `TeamId` (SDK), `PropertyLocationId` (copied from the hold's stald when placed, so per-stald views
  and history never depend on one hold per stald), `Date` (date only), `DayPartNo` (1..3), `ControlTemplateId` (FK,
  an eBoard-opgave), `SortOrder`, `State` (`BoardPlacementState`: 0 Open = Ledig, 1 Taken = Taget, 2 Done = Udført),
  `TakenBySiteId?`, `TakenAt?`, `DoneBySiteId?`, `DoneAt?`, `TotalPointsAtDone?`, `Comment?` (1000).
  Indexes `(PropertyId, Date)` and `(TeamId, Date, DayPartNo)`.
- **`BoardPlacementStep`** — a ticked point (Q-EB3): `PlacementId` (FK), `FieldId` (SDK field id), `LabelAtDone`
  (the label as shown when ticked), `DoneBySiteId`, `DoneAt`. Written by the app (EB6); specified here so release D
  is complete.
- **`BoardLoan`** (Flyt ud/ind, EB5b) — `PropertyId`, `SiteId`, `FromTeamId`, `ToTeamId`, `Date`, `DayPartNo?` (null =
  the whole day).
- **`BoardAbsence`** (fravær, EB5b, Q-EB5) — `PropertyId`, `SiteId`, `Date`, `DayPartNo?` (null = the whole day),
  `Note?`. Per worker and property, not per hold, so it survives a move between holds.

Base release E (EB8) adds the Rapport tables (`BoardMissReason`, `BoardAction`, `BoardGoal`); their shape waits on the
Rapport redraw.

Hold data is keyed on the SDK `Team.Id`; a placement's stald id is only a copy for per-stald views.

## Rules

### R-1. One hold per stald in v1, many in the data (Q-EB4)

- `BoardTeamRules.MaxTeamsPerStable = 1` (pure, unit tested). On create, and on moving a hold to another stald, the
  service counts live, open `BoardTeamStald` rows on that `(PropertyId, PropertyLocationId)`, other than the hold
  itself. At the limit it answers **409 `HoldStaldTaken`** with the other hold's name. The check runs only inside the
  per-property lock (R-4).
- One live `BoardTeamStald` row per team (API rule). A team with no live row is not an eBoard hold and is ignored.
- Every read model is shaped for many: a stald carries `holds: [...]` (one item in v1). The Plan draws one band per
  hold, grouped by stald.
- v2 (EB10) raises or removes the constant (or makes it a per-property setting) and enables the picker. No
  migration and no API change.

### R-2. Membership is the access (Q-EB2, Q-EB7)

- A hold's **live members** are its live `TeamMember`s whose site is live and not resigned, **and** who have a live
  `PropertyWorker` on the hold's property. This is read in two steps: team ids from `BoardTeamStald`, members and
  sites in one SDK query, then `PropertyWorkers` in the plugin database.
- Adding a member who has no live `PropertyWorker` on the property answers **400 `HoldMemberNoAccess`**. Ret hold
  lists only people with access, plus one line: "Giv adgang til ejendommen under Medarbejdere først".
- One open hold per employee per property. Adding someone who is on another open hold on the same property **moves**
  them (Niels, 19.12, in `adm/medarbejdere.html`); the dialog says "Flyttes fra ‹hold›" before the save.
- Access removed through the old screens is never blocked. Such a member is filtered out on read. Ret hold shows
  them as "Har ikke længere adgang" with a Fjern button. Their Taget placements from today on show as Ledig, and a
  take may claim them (R-5, stale taker) *(my call: no background job)*.
- **Leaving a hold releases.** A member removed in Ret hold, or moved to another hold, has their Taget placements
  dated today or later on the old hold set back to Open, in the same lock and plugin transaction as the membership
  change. Only a live member (or a worker lent in) may release or mark done, as for take.
- Duplicate live `TeamMember` rows (the SDK index is not unique) are collapsed on read.
- The last live member cannot be removed by hand (**409 `HoldLastMember`**, "eneste på ‹hold›"). The rule binds
  only removals in Ret hold and on the Hold page. A hold left with no live members by an outside change shows
  "Holdet har ingen medarbejdere".
- Grupper stay SDK tags and are never shown on the board. A hold is never a tag, so no hold appears in an old tag
  picker, the "Etiketter" filter or TimePlanning.

### R-3. SDK first, plugin second, with compensation

The SDK and the plugin are separate databases (`<n>_SDK`, `<n>_eform-backend-configuration-plugin`), so a hold
write is two or more commits. Order and compensation, all inside the per-property lock:

1. **Create hold:** validate (stald, name, members) → `TeamCreate` → insert `BoardTeamStald` → `TeamMemberAdd` per
   member (moves: add to the new hold, then `TeamMemberRemove` from the old one).
   If the `BoardTeamStald` insert fails: `TeamDelete`, then rethrow. If a member write fails after the link exists
   and at least one member is in, the hold stays and the answer is `HoldPartlySaved` (200 with a warning) listing who
   was not added; a retry is safe because `TeamMemberAdd` is idempotent. If no member got in, the link is removed,
   `TeamDelete` runs and the error is returned (a hold never starts empty). `PUT {id}/members` uses the same rule
   per member: what was written stays, the rest is listed in `HoldPartlySaved`, and a move is compensated as in 2.
2. **Move a member:** add to the new team first, then remove from the old one. If the remove fails, remove the new
   membership again (compensation) and answer the error. A reader that finds a person on two open holds on one
   property (a failed compensation) uses the newest membership and logs a warning.
3. **Rename / description:** `TeamUpdate` only. **Stald change:** `BoardTeamStald`, and in the same plugin
   transaction the copied `PropertyLocationId` on the hold's Open and Taken placements dated today or later. Done
   and past placements keep the old stald as history.
4. **Close hold:** plugin only. `ClosedAt` and the removal of its Open and Taken placements dated today or later
   happen in one plugin transaction (R-6), so no take lands between them. The SDK team and its members stay as
   history.
5. **Delete hold:** only while it has no placements at all: remove `BoardTeamStald`, then `TeamDelete`. Otherwise
   only Luk is offered.

A failed compensation leaves an SDK team with no live link. eBoard ignores it (R-1) and logs it; nothing else reads
teams yet.

No SDK call runs inside an EF execution strategy that can retry the work *(my call: a retry would repeat a committed
SDK write)*. The plugin part of each step is its own short transaction, run through `strategy.ExecuteAsync` as
`TailBitePropertyLock` does: once the commit has started, the work is never re-run, and a failure then answers
`EBoardConflict` ("may have been saved; refresh and check").

### R-4. The per-property lock

- `BoardPropertyLock.RunAsync(propertyId, work)` takes a MySQL named lock `eboard-property:<id>:<database>` on the
  plugin connection, with a 15 s timeout. It is a new helper modelled on `InboxNamedLock` (which takes only fixed
  names): the per-property name is bound as a parameter, never spliced into SQL, and released in `finally`. If the
  release fails, the connection is disposed and its pool cleared rather than returned to the pool still holding the
  lock *(my call: pooling would otherwise keep it)*. Timeout answers **503 `EBoardBusy`**.
- A named lock, not the roadmap's `FOR UPDATE` on `Properties` (open point 3).
- Held by every hold, member and stald-change write, and by every placement write that touches more than one row
  (place, move, remove, Kopiér uge, Tidspunkter). The work inside stays small: validation, the SDK calls, one plugin
  transaction.
- It does not make the SDK and plugin writes atomic (R-3 covers that). It only stops two writes on one property from interleaving.

### R-5. The claim race (take first)

"Den første, der tager en opgave i appen, får den." Specified here so the app (EB6) and Niels' redraw agree.

- **Take** is one conditional update, with no lock needed:
  `UPDATE BoardPlacements SET State = Taken, TakenBySiteId = @site, TakenAt = @now WHERE Id = @id AND State = Open
  AND TakenBySiteId IS NULL AND WorkflowState <> 'removed'`. One row changed: the caller won. None: re-read and
  answer **409 `PlacementTaken`** with the taker's name ("taget af ‹navn›"), or **409 `PlacementGone`** when it was
  removed or moved.
- **Stale taker.** If the re-read shows a taker who is no longer a live member (R-2), the server takes the
  per-property lock and runs the same update with `State = Taken AND TakenBySiteId = @staleTaker` in place of the
  Open condition, so a task shown as Ledig can really be taken.
- **History.** The conditional update and the `BoardPlacementVersions` row (with `Version`, `UpdatedAt` and the
  updater set in the update itself) run in one short plugin transaction, so every take, release and done is
  versioned like a `PnBase.Update`.
- The membership check and the take are not atomic: a member removed a moment earlier can still win a take. That
  is accepted; leaving a hold releases their placements again (R-2).
- Before the update the server checks that the caller may take it: a live member of the placement's hold (R-2), or
  lent to that hold for that date and tidsrum (EB5b), and not absent then.
- The same site taking again is a no-op success (an app resend from the outbox).
- **Offline:** the first take that **reaches the server** wins, whatever time the phone recorded *(my call: simple,
  and nobody can win by a wrong phone clock)*. The loser's outbox reply carries the 409, and the app shows "taget af
  en anden".
- Every other state change is also conditional on the state the caller saw: release (Taken → Open, by the taker or
  the office), done (Taken → Done, by the taker), office remove (Open only, or Taken after a confirm). So an office
  edit and an app take can never both win.

### R-6. A stald that closes or leaves eBoard

EB2 refuses unticking Board, and changing the kind of a Board area, while an open hold points at it (`ModuleInUse`,
`KindLockedByBoard`). Closing (Afslut) or deleting the stald closes its hold: open and taken placements dated today
or later are removed, done ones stay. While the eBoard switch is on, these guards and the Afslut hook take the same
per-property lock as hold writes, so an untick or Afslut cannot slip between a hold's validation and its link
insert. With the switch off, or with no hold on the property, the old area endpoints behave exactly as today. Niels
has not drawn the closed-stald case; it goes on his list (N1).

### R-7. Names

A hold name is trimmed, 1..255 chars, unique (ignoring case) among open holds on the same property; two properties
may both have "Hold 1". It may not equal a live worker-group name, and from EB4 the Grupper page's name check also
refuses a live hold name (R11 spec: "Holds join the check at EB4"). Both checks are one SDK query.

## Hold (EB4)

### Server

`BoardTeamService` (one service for the Hold page and Ret hold), controller `ComplianceBoardTeamsController` under
`api/backend-configuration-pn/compliance-module/eboard/teams`:

| Call | What it does |
|---|---|
| `GET ?propertyId=` | Holds on the property (or all properties): name, description, stald (name, colour from the area type, palette fallback by sort order), members (name, initials, role, leader flag, "Har ikke længere adgang"), closed flag. Holds as a list per stald. |
| `GET options?propertyId=` | The open stalde of the property ticked Board, each with `holds: [...]` (the picker disables a taken stald and names its hold); the people with live access, each with their current open hold on the property. |
| `POST` | Opret: `{ propertyId, propertyLocationId, name, description?, memberSiteIds[] }`, at least one member (open point 4). R-1, R-2, R-3, R-7. |
| `PUT {id}` | Name, description, stald (R-1 on a stald change). |
| `PUT {id}/members` | `{ add: [], remove: [] }` in one call under the lock; moves per R-2. |
| `POST {id}/close` | Luk (R-3.4, R-6). A closed hold frees its stald and its members. No reopening in v1 (open point 5). |
| `DELETE {id}` | Only a hold that never had a placement (R-3.5). |

Errors: `HoldStaldTaken` 409, `HoldStaldNotOnBoard` 400 (stald closed, not a stable or not ticked Board),
`HoldMemberNoAccess` 400, `HoldLastMember` 409, `HoldNameInUse` 409, `HoldPartlySaved` (200 with a warning), `HoldNotFound` 404,
`EBoardBusy` 503.

Leaders are marked from the worker's role in `WorkerProfile` (N4: Ejer, Driftsleder, Fodermester), listed first. The
mockup's CSS class bug is not copied.

R12's Opsætning eBoard column changes from "kommer senere" to read-only "Hold: ‹navn›" or "–", with a link to the
Hold page. N5's "Medarbejdere på eBoardet" item stays hidden until EB5.

### Angular

- New route `compliance-module/eboard/teams` (`AuthGuard`, `IsAdminGuard`, `complianceModuleGuard`, a new
  `eBoardGuard`), linked from the Medarbejdere page while the eBoard switch is on. Holds grouped by property: name,
  stald chip in its colour, member avatars, Ret, Luk.
- **Opret hold / Ret hold** — one standalone dialog, also opened from a hold's name on the Plan: property (fixed when
  opened from the Plan), stald picker (a taken stald is disabled with "har holdet ‹navn›"), name, description,
  members from people with access with Tilføj/Fjern (no drag), "Flyttes fra ‹hold›" before the save, "eneste på
  ‹hold›" on the last member's Fjern. No "Uden adgang" group and no "Får adgang, hvis du tilføjer dem" (Q-EB2).
- New service `BoardTeamsService`; existing page components never inject it (the gating pattern from the L0 spec),
  so no existing spec needs a provider.

### Tests (EB4)

- Unit: `BoardTeamRules` (max per stald, name rules, last member, move detection).
- Integration (Testcontainers MariaDB, then CI): create → SDK team + link + members; `HoldStaldTaken` with a second
  hold on the stald and after the first is closed (allowed again); `HoldMemberNoAccess`; move between holds; last
  member; compensation with a Core double that fails after `TeamCreate` (no live link, SDK team removed); access
  removed through the old assignment path → member filtered out, old path unchanged; switch off → 404.
- vitest: dialog (disabled stald, move note, last-member note), page list.
- Playwright: Opret hold with a taken stald disabled, Ret hold, Luk. Fail-fast rules from the plugin CLAUDE.md.

## Plan (EB5)

The design (`eboard/grupper.html`): a week grid, days × three tidsrum as rows, one column band per hold in its
stald's colour. Each band has "Holdets opgaver" ("Alle på holdet ser dem") and one 46 px column per member; large
holds fold to one column when the screen is narrow ("Tilpas til skærm"). eBoard-opgaver are dragged from a tray into
a cell. A placement shows Ledig, the taker's initials, or ✓ and the initials. A cell is red when it has more Ledig
tasks than people present.

### Server

Controller `ComplianceBoardPlanController` under `…/compliance-module/eboard`:

| Call | What it does |
|---|---|
| `GET properties` | Properties with at least one open stald ticked Board. No unfiltered fallback. |
| `GET plan?propertyId=&weekStart=` | Day parts, the days, stalde with `holds: [...]` (band colour, live members with leader flag, placements per date × tidsrum with state and taker), and the tray: eBoard-opgave templates (EB3) that are published. Week = ISO, Monday first. |
| `POST placements` | `{ teamId, date, dayPartNo, controlTemplateId }`. A drop on a member's cell sends that member's hold ("lands in the hold the member works in then"; in EB5 always the home hold, with loans from EB5b). Copies the stald id (data model). |
| `PUT placements/{id}` | Move to another cell or hold, Open only. |
| `POST placements/{id}/release` | "Frigiv til gruppen": Taken → Open (R-5). |
| `DELETE placements/{id}` | "Fjern opgaven": Open, or Taken with `confirm=true`. Done placements cannot be removed. |
| `GET/PUT day-parts?propertyId=` | Tidspunkter: three parts, start < end, in order, no overlap. |
| `POST copy-week` | Kopiér uge `{ propertyId, fromWeek, toWeek, mode: add \| replace }`: copies placements only, as Open, to holds that are still open. `replace` removes only the target week's Open placements; Taken and Done stay *(my call)*. One plugin transaction under the lock. |

A closed hold is drawn, read-only, in any week that holds its placements, so past weeks keep their history.
Periode, Vend tabellen, Tilpas til skærm and folding are client-only. The plan is per property and shared; no
per-user plan storage.

A placement makes its template "in use" for Q-S2: `ControlTemplateUsage.IsPlacedOnBoardAsync` (an Open or Taken
placement names it), so its type is locked and a delete is refused.

Placing is refused on a closed hold, a date in the past *(my call)*, or a template that is not an eBoard-opgave.

### Angular

New route `compliance-module/eboard` (same guards as the Hold page): property picker, week navigation ("I dag", ‹ ›,
"Uge 51 · 14.–18. dec"), the grid, the tray, drag and drop (CDK), the placement popover (Ledig / Taget af ‹navn› /
Udført af ‹navn›; Frigiv til gruppen; Fjern opgaven), Tidspunkter dialog, Kopiér uge dialog, Periode, Vend tabellen,
Tilpas til skærm with auto-fold. "Administrér hold" links to the Hold page; a hold's name opens Ret hold. An empty
property shows "Ingen hold på ‹ejendom›" with a link to the Hold page. Stalde and Medarbejdere tabs (read-only) also
come in EB5. Ships to a customer only together with EB6.

Not in the Plan from the design: the "Simulér appen" buttons and "Start forfra" (demo only), the option strip, the
SOP-bibliotek picker in v1, and "Markér udført" from the office (open point 2).

### Tests (EB5)

- Unit: day-part validation, ISO week math, copy-week rules.
- Integration: plan read (two holds on two stalde, a member without access filtered out), place / move / remove,
  release, two parallel takes → exactly one wins and the other gets `PlacementTaken` (R-5), take by a non-member
  refused, Kopiér uge add and replace (Taken stays), template in use refused for type change and delete, stald
  closed → its hold closed and future placements removed.
- vitest: grid model (bands, folding, red cell), popover states.
- Playwright: place a task by drag, move it, release it, Kopiér uge, Tidspunkter.

## Dagens overblik (EB7) — waits on Niels' redraw

Placeholder. Built only from the redraw on the hold plan (Q-EB1). Fixed already: it reads the plan's placements,
groups by stald and then by hold, and "Giv til …" is a placement handover under R-4 and R-5.

## App "Mine opgaver" (EB6) — waits on Niels' redraw

Placeholder. Built in flutter-eform behind a capability (Q-S5), from the redraw. Fixed already: the server decides
who was first (R-5), done points are sent by field id (Q-EB3), offline uses the outbox, and only members of a hold
(or workers lent to it) see anything (R-2).

## Rapport (EB8) — waits on Niels' redraw

Placeholder. Built from the redraw, over placements and "Hvad mangler?" reasons, grouped by stald and then by hold,
with base release E.

## The steps this unblocks

- **EB1** base release D (the tables above) and the cascade.
- **EB2** Board on stable areas behind the eBoard switch; guards (R-6).
- **EB3** eBoard-opgave in Skabeloner (needs L1).
- **EB4** Hold page and Ret hold (this spec, "Hold").
- **EB5** web Plan (this spec, "Plan"); **EB5b** Flyt ud/ind and fravær on `BoardLoan` and `BoardAbsence`.
- **EB6, EB7, EB8** after the redraw fills in the placeholders; **EB9** planning across properties; **EB10** v2,
  several holds per stald (R-1).

## What existing tenants see

Nothing. The SDK team tables have existed, empty, since v11.0.4. Release D adds empty plugin tables. The eBoard
switch is off by default and is counted only while the Compliance (ny) switch is on; with it off, every new endpoint
answers 404 and no new page or link is shown. Nothing changes on any old page, in the old tag lists or on devices
unless an admin turns eBoard on and creates a hold.

## Open points for René

Each gives the options, the impact and the recommendation; the spec assumes the recommendation.

1. **Weekends on the Plan (visible).** The design shows Monday–Friday only.
   - A. Monday–Friday, as drawn. Weekend work cannot be planned.
   - B. All seven days. Every week is 21 rows, so the grid is taller and Niels should redraw it.
   - C. Monday–Friday by default, with a "Vis weekend" toggle. The data allows any date either way.
   - **Recommended: C.**
2. **"Markér udført" from the office (visible).** The design's popover lets the office mark a taken task done.
   - A. Not in v1: only the taker marks it done in the app, with the points ticked. Status % stays honest.
   - B. Allowed, recorded as done by the taker with the office user noted, and no points ticked.
   - **Recommended: A.**
3. **How the per-property lock is taken (not visible).**
   - A. A MySQL named lock per property, as `InboxNamedLock` does. Old property edits never wait.
   - B. `SELECT … FROM Properties … FOR UPDATE`, as the roadmap note says. Old property edits can wait behind an
     eBoard write.
   - **Recommended: A.**
4. **Can a hold be created with no members (visible).** The Plan draws "Ingen medarbejdere endnu".
   - A. At least one member at create; the empty state appears only when access is removed elsewhere.
   - B. A hold can start empty and members are added later.
   - **Recommended: A.**
5. **What a closed hold keeps (visible on the Hold page).**
   - A. Luk is final; the hold shows under "Lukkede hold" with its history, and a new hold is created instead.
   - B. A closed hold can be reopened if its stald is still free.
   - **Recommended: A.**

## Not built in EB0–EB5

- The old per-employee board, its stald leader and the tablet mode (Q-EB1).
- Granting property access from Ret hold (Q-EB2).
- An eBoard tick per employee (Q-EB7).
- Two holds on one stald (v1 rule, R-1).
- A hold as a worker group or an SDK tag (M2).
- Per-user plan storage.
