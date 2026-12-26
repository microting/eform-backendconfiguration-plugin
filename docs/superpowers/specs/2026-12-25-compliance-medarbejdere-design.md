# Medarbejdere under Compliance (ny): design (phase 8)

Status: decided (25 December, roadmap step N1). Every question for this phase has been answered by René (M1-M9,
X2-X5, E8 and the follow-up rulings HIRE, M9 and M2). This spec writes those rulings down as a build plan. It does not
reopen any of them. Phase 7 (Ejendomme) is
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`;
the designer's divergence list is
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-divergences-for-niels.md`.

## Hard rule

**No existing tenant may see any change in what they already use.** Everything new sits behind the Compliance (ny)
module (`ComplianceModuleEnabled`) and is admin only:

- API: every new controller has `[Authorize(Roles = EformRole.Admin)]` and `[ServiceFilter(typeof(ComplianceModuleFilter))]`
  under `api/backend-configuration-pn/compliance-module`.
- Angular: new routes in
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module/compliance-module.routing.ts`
  behind `AuthGuard`, `IsAdminGuard`, `complianceModuleGuard`; a "Medarbejdere" module tab, no new menu row (E8).
- The old Medarbejdere page
  (`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eform-client/src/app/plugins/modules/backend-configuration-pn/modules/property-workers/`),
  its dialogs, its refusals and its endpoints behave exactly as today.
- Turning the module on writes nothing: no Miljøteam tag, no standard groups, no team (M9, M3, M2).
- New tables are read only by the new view. Old tag lists read only the SDK `Tags` table, so SDK teams never show
  there.

## Sources

The Medarbejdere analysis, René's answers, the roadmap with its `resolved` follow-ups, the code review and the screen
and flow diffs (kept outside the repo). Step ids are roadmap ids; answer ids are René's rulings.

## Rulings this phase builds on

| Id | Ruling | What it means here |
|----|--------|--------------------|
| M1 | One role per employee now; rights later with Niels; Leder stays as is. | `WorkerProfile.RoleId`; the role grants nothing in v1. The Leder flag (`LederAssignment`) is not shown or changed. |
| M2 (follow-up) | Teams are generic SDK tables `Team` / `TeamMember` (step F1T); the plugin keeps `BoardTeamStald(TeamId, PropertyId, PropertyLocationId, SortOrder, ClosedAt)` in eform-backendconfiguration-base (EB1). | Phase 8 has no Hold at all. The SDK tables exist (empty) from F1. From EB4 Hold reads them. |
| M3 | Standard groups are add-only, by an explicit "Opret standardgrupper" with a preview; nothing deleted. | R11. |
| M4 | The new view gets the takeover rule; the old page keeps the old refusal. | R10 pre-check and move-then-save; shared refusals unchanged. |
| M5 | Funktioner is a facade over today's flags. | R12: Adhoc, Arkiv, Kemi writable; Timeregistrering, Halebid read-only. |
| M6 | Compliance column read-only in v1. | Ticked and greyed, "Styres af grupper i Kontroller". |
| M7 | New worker fields live in eform-backendconfiguration-base; phone stays on SDK `Worker.PhoneNumber`. | N4 only; no TimePlanning or SDK release for worker fields. |
| M8 | Import follows Opret: a missing group is a warning. | N6. |
| M9 (follow-up) | Miljøteam is a locked system group, created on first use of the new view or by "Opret standardgrupper"; an existing "Miljøteam" tag is adopted by name once, then looked up by id. "Gem uden at tildele" allowed; the banner stays. | R11. |
| HIRE (follow-up) | "Ansættelsesdato" is required on Opret only; Redigér warns. | `HireDate` stays nullable. |
| X2 | 48-hour period: store only. | `ReferencePeriodMonths`, read by nobody. Push to TimePlanning later is T48 (not scheduled). |
| X3 | Photo upload only when logged in; no "Slet permanent". | N7; Ophørte offers only "Genansæt". |
| X4 | "Don't do anything here" (welcome SMS). | No SMS checkbox, no sending code. |
| X5 | Roles are a small list that can grow; Niels gives the final names. | `WorkerRole` lookup seeded with six names. |

## Dependency facts (M7)

The compile-time and runtime graphs are one-way: backendconfiguration depends on timeplanning (it opens the
TimePlanning database and writes `AssignedSite`), and nothing in timeplanning, the SDK or BasePn references
backendconfiguration. So every new field goes into eform-backendconfiguration-base, keyed by the SDK site id (like
`LederAssignment.SiteId`). `AssignedSite` is a poor home: its row is soft-deleted when time registration is unticked.
The SDK and the plugin are separate databases on the same server: no cross-database FK and no shared transaction.

## Step N4 (8a): base release B

**Repo.** `/home/rene/Documents/workspace/microting/eform-backendconfiguration-base` (one migration, then the
cascade to the hosts and the plugin). No TimePlanning or SDK release.

**Tables** (each with the base's usual `CreatedAt`, `UpdatedAt`, `WorkflowState`, `CreatedByUserId`,
`UpdatedByUserId`, `Version`, plus a `*Version` table):

- `WorkerProfile`: `Id`, `SiteId` (int, unique, the SDK site id), `RoleId` (int, null, FK `WorkerRole`), `HireDate`
  (date, null), `ReferencePeriodMonths` (int, null, 4 or 12), `ResignReason` (small int, null, the five Skallen
  choices), `ResignReasonText` (string, null, for "Andet"), `Initials` (string(3), null, unique), `PhotoKey`
  (string, null).
- `WorkerRole`: `Id`, `Key`, `Name`, `SortOrder`, `IsLeader`, `WorkflowState`. Seeded by the migration with Ejer,
  Produktionschef, Driftsleder, Afsnitsleder, Medarbejder, Elev/medhjælper (X5). Teamleder is not seeded until Niels
  decides. A rename is a data change, not a release.
- `WorkerGroupSetting`: `Id`, `TagId` (int, unique, the SDK tag id), `Description` (Ansvarsområde, null), `Kind`
  (0 = Normal, 1 = Miljoeteam).

Not here: phone (SDK), team tables (SDK, F1T), an eBoard flag (Q-EB7), the unique `(PropertyId, WorkerId)` index on
`PropertyWorkers` (base release C, L2, after R13 has cleaned duplicates).

**Tests.** Integration (CI): migration up on a tenant with data, seed rows present, old pages unaffected. Service:
the service host starts with the new base.

## Step R9 (8a): new Medarbejdere view

**Deps.** N4. Size L.

**Screens.**
- **Oversigt, tabs Aktive / Ophørte** (route `workers`). Columns: photo or initials, "initialer · lønnr.", Rolle,
  Mobilnummer, Grupper (+n), Ejendomme grouped by town ("Eksempel 2 · Grupperet efter by"), Funktioner ("n af N",
  no "· standard"), Sprog, Ansat, 48 t. Filters: search, Rolle, Gruppe, Ejendom, Sprog. Workers made on the old page
  show "—" for role, hire date and 48 t. No Hold column, filter or chip (until EB4). Ophørte shows the Ophørt date
  and årsag and offers only "Genansæt" (X3).
- **Opret medarbejder.** Sections Person (Rolle, default Medarbejder; Lønnummer; "Ansættelsesdato *"), Kontakt,
  "Adgang og grupper", Tid (Timeregistrering, "Referenceperiode for 48 timers reglen"). No Hold select, no welcome
  SMS. Field errors for a mobile or lønnr. already used by another active worker. Warning when no group: "Medarbejderen
  er ikke i en gruppe og får derfor ingen opgaver i Adhoc og Kontroller. Du kan godt gemme."
- **Redigér medarbejder.** Same sections, plus the photo box (N7) and "Ophør medarbejder". "Ansættelsesdato" is not
  required; an empty one shows "Ansættelsesdato mangler" (HIRE).
- **Ophør medarbejder.** "Sidste arbejdsdag" and "Årsag (valgfri)", the "Det sker ved ophør" box. Text drops "eller
  slettes derfra".

**Save path.** Opret and Redigér call today's `CreateDeviceUser` / `UpdateDeviceUser` (SDK site and worker,
`PropertyWorker`, `AssignedSite` written as today), then upsert `WorkerProfile`. Ophør and Genansæt go through the
shared helper that writes both SDK `Worker.Resigned/ResignedAtDate` and `AssignedSite`, because the start-up sync in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/EformBackendConfigurationPlugin.cs`
makes `AssignedSite` the master and would revert a one-sided write. Ophør sends an empty tag set and stores
`ResignReason`. Uniqueness of mobile and lønnr. is checked only on saves from the new view; existing duplicates stay
saveable on the old page.

**Initials.** Computed on create: three characters, a digit on a clash, unique across resigned workers too, never
changed once stored. Legacy workers are back-filled on the first index of the new view, ordered by hire date then
site id. Report initials of old Compliance rows are computed, not stored, so they do not change.

**API.**
- `GET compliance-module/workers?tab=active|resigned&search=&roleId=&tagId=&propertyId=&language=&page=&pageSize=`
- `GET compliance-module/workers/{siteId}`, `POST compliance-module/workers`, `PUT compliance-module/workers/{siteId}`
- `POST compliance-module/workers/{siteId}/resign` `{ lastWorkingDay, reason, reasonText, takeovers? }`
- `POST compliance-module/workers/{siteId}/rehire`
- `GET compliance-module/worker-roles`

**Code review fix that lands here.** Assign Create in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/Infrastructure/Helpers/BackendConfigurationAssignmentWorkerServiceHelper.cs`
adds `DocumentProperty.Id` instead of `DocumentId`, so the wrong documents are redeployed. Fix as Update does, with a
test where the two ids differ.

**Flows.** Opret: fields → Ansættelsesdato required → groups and access → no group: warning → mobile and lønnr.
unique? → `CreateDeviceUser` as today → `WorkerProfile` and initials → shown in Aktive. Genansæt: Ophørte › ⋮ →
shared helper → Resigned cleared → active, and the start-up sync keeps it.

**Tests.** Unit: initials (clash, resigned, never changes), HIRE rule per path. Integration: save path order, a
restart does not revert Ophør or Genansæt, uniqueness only on the new path, the document-id fix, module-off 404.
Playwright: tabs, filters, "—" for legacy workers, Opret without date refused, Redigér warns, old page unchanged.

## Step R11 (8b): Grupper, Ansvarsområde, Miljøteam, "Opret standardgrupper"

**Deps.** R9.

**Screens.**
- **Medarbejdere › Grupper.** The group list on SDK tags plus `WorkerGroupSetting`: name, Ansvarsområde, members,
  a warning when one person covers a property alone, read-only "Åbne opgaver i Kontroller – hvem kan løse dem" per
  property. "Ny gruppe" (Navn, Ansvarsområde). Delete only when empty. Names are unique among groups (holds join the
  check at EB4).
- **Miljøteam** is shown locked: the plugin refuses its rename and delete. A rename from the host's "Redigér
  etiketter" dialog is accepted (the plugin cannot stop it); a host delete is detected and the page offers
  "Miljøteam er slettet udefra · Opret Miljøteam igen".
- **"Opret standardgrupper"** opens a preview of the eight names (Teknik og vedligehold, Foder, Vask og hygiejne,
  Sundhed og medicin, Levering og logistik, Gylle, Kontor, Mark), marks the ones that already exist by name (they are
  skipped) and notes "Opretter også Miljøteam, hvis den mangler". Creates on click only. Old groups are never deleted
  or re-pointed (M3).
- **Banner on Oversigt:** "‹n› ejendom mangler en medarbejder fra Miljøteam · ‹ejendom› · Tildel", with the "Tildel
  Miljøteam på ‹ejendom›" dialog.

**Miljøteam on first use (M9).** The Grupper and Oversigt pages call `POST compliance-module/worker-groups/miljoeteam/ensure`
when they open, and "Opret standardgrupper" calls the same code *(my call: an explicit POST keeps every GET
read-only)*. Ensure: if a `WorkerGroupSetting` with `Kind = Miljoeteam` points at a live tag, done; else adopt a live
tag named "Miljøteam" once, else create the tag; then write `WorkerGroupSetting(TagId, Kind = Miljoeteam)`. From then
on lookup is by id. Switching the module on calls nothing.

**API.** `GET/POST/PUT/DELETE compliance-module/worker-groups`, `GET compliance-module/worker-groups/standard/preview`,
`POST compliance-module/worker-groups/standard`, `POST compliance-module/worker-groups/miljoeteam/ensure`,
`GET compliance-module/worker-groups/coverage?propertyId=`.

**Tests.** Integration: ensure is idempotent, adopts by name once, then follows the id after a host rename; host
delete detected; standard groups skip existing names and delete nothing; plugin refuses Miljøteam rename and delete;
switching the module on writes no tag (old "Etiketter" filter unchanged). Playwright: preview, banner and Tildel.

## Step R10 (8c): coverage pre-check and takeover (groups only)

**Deps.** R9, R11. Size L.

**Rule.** A group with open tasks on a property must keep at least one active member with access there. The
pre-check covers Adhoc group assignments, `ControlRollout(Property)` groups and old-calendar `PlanningSites`. Holds
join at EB4 by reading SDK `TeamMembers`. The last Miljøteam member prompts for a successor; "Gem uden at tildele"
stays allowed.

**Screen ("Vælg, hvem der overtager").** Shown before Redigér, Ophør and bulk changes in the new view when a change
would leave a gap. Lists each gap (property, group, open count) with candidates; the admin picks a successor or saves
without one where allowed. Text: "En gruppe med opgaver på en ejendom skal altid have mindst én aktiv medarbejder med
adgang dertil."

**Commit order.** Move first, then the shared save or resign: the leaving worker's direct `PlanningSites` and the
Compliance (ny) assignments move to the successor, who is given property access if needed; only then the same
shared save the old page uses. A failure halfway leaves extra coverage, never missing coverage. The shared refusals
(worker delete, resign, property unassign through `ActiveEventsAssignedTo`) are not forked and stay the safety net;
the old page keeps the old refusal (M4).

**API.** `POST compliance-module/workers/coverage-check` `{ siteId, removedTagIds, removedPropertyIds, resign }` →
`{ gaps: [{ propertyId, tagId, source, openCount, candidates }], miljoeteamGaps }`. The save, resign and bulk calls
take `takeovers: [{ propertyId, tagId, successorSiteId }]`.

**Tests.** Integration: each source creates a gap; move-then-resign with a forced failure after the move leaves the
worker unresigned and the successor assigned; the old page still refuses as today. Playwright: the dialog on
Redigér, Ophør and bulk.

## Step N5 (8d): "Klar til drift" on the property card and the overview tag

**Deps.** R6, R7, R11.

Server-computed items for a property: Stamdata (adresse, CHR, CVR), Stalde og områder, Medarbejdere med adgang,
Mindst én fra Miljøteam (the Miljøteam group by `WorkerGroupSetting` id), Kontroller sat op (Compliance). The eBoard
item ("Medarbejdere på eBoardet") is hidden until the eBoard phase. Card shows "Klar til drift: n af m" with the
list; the overview shows "n af m" or "Klar".

**API.** `GET compliance-module/properties/{id}/readiness`; the overview list gets `readyCount` and `readyTotal`.

**Tests.** Integration per item. Playwright: card and tag.

## Step R12 (8e): Medarbejdere › Opsætning (Funktioner) v1

**Deps.** R9, N3 (shared draft and "Godkend og overfør").

**Screen.** Matrix workers × functions, filters Rolle and Gruppe, column-header ticks, row copy, browser draft,
"Godkend og overfør". Writable: Adhoc (`PropertyWorker.TaskManagementEnabled` on all the worker's properties), Arkiv
(security group), Kemi (one tick = View + Register, `ChemicalWorkerPermission`). Read-only: Timeregistrering (set in
Opret/Redigér; a bulk untick would soft-delete `AssignedSite`), Halebid (follows property access on an enabled
TailBite property), Compliance (M6, "Styres af grupper i Kontroller"). eBoard shows "kommer senere" (later "Hold:
‹navn›", EB4). Beskeder and Udstyr are disabled (not in this plugin). No "rollens standard" (R17). The dialog no
longer says "gælder i WebM6 og AppM6".

**API.** `GET compliance-module/worker-functions?roleId=&tagId=`, `PUT compliance-module/worker-functions`
`{ changes: [{ siteId, adhoc?, archive?, chemical? }] }` → `{ applied, refused: [{ siteId, reason }] }`. The bulk PUT
reuses the single-worker code path per worker.

**Tests.** Integration: each writable flag matches what the old dialog writes; read-only cells cannot be written;
refusal list ("ingen ejendom med Kemi"). Playwright: draft, dialog, read-only cells.

## Step R13 (8f): bulk Tildel ejendom, gruppe, sprog on one shared assign service

**Deps.** R10.

**Screen.** Bulk bar on Oversigt: "Tildel ejendom", "Tildel gruppe" (Tilføj / Erstat / Fjern; "Erstat" without
"(hold bevares)"), "Tildel sprog". Group and property changes run the R10 pre-check first.

**Shared assign service (code review).** Assign Create today has no dedupe, no live checks and no compensation. One
service, used by R9 as well: skip or revive existing rows, require a live property and site, remove this call's rows
when the document or work-order deploy fails. The unique `(PropertyId, WorkerId)` index follows in base release C
(L2).

**API.** `POST compliance-module/workers/bulk/properties`, `.../bulk/groups`, `.../bulk/language`
`{ siteIds, ids, mode, takeovers? }` → per-worker result.

**Tests.** Integration: repeat assign makes no second row; removed property refused; forced deploy failure removes
the call's rows; pre-check runs. Playwright: bulk bar and results.

## Step N6 (8g): employee import (CSV / XLSX)

**Deps.** R9, R11, R13. Size L.

Three steps as drawn, 12 columns without the Hold part. A server dry run returns per row Klar / Fejl / Findes
allerede (keyed on mobile). A missing group is a warning and the row stays Klar (M8); an unknown group offers inline
"Opret X". Roles match by name or key. New rows follow Opret (Ansættelsesdato required), existing rows follow Redigér
(warning). Commit reuses the Opret path per row and the R13 assign service. No SMS (X4). CSV and XLSX templates.

**API.** `POST compliance-module/workers/import/dry-run` (multipart) → `{ token, rows }`;
`POST compliance-module/workers/import/commit` `{ token }`; `GET compliance-module/workers/import/template?format=csv|xlsx`.

**Tests.** Unit: parser and row status. Integration: dry run writes nothing; commit equals N Opret calls; missing group
is a warning. Playwright: the three steps.

## Step N7 (8h): employee photo

**Deps.** R9.

"Vælg fil" and "Fjern billede" in Redigér through an authenticated, admin-only endpoint; the avatar in the list.
Storage reuses the S3 pattern of
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/Services/BackendConfigurationAdhocService/S3AdhocPhotoStorage.cs`;
the key goes in `WorkerProfile.PhotoKey`. Not built: the QR link, the no-login phone page, "Tag billede med mobil",
"Slet permanent" (X3).

**API.** `PUT`, `DELETE`, `GET compliance-module/workers/{siteId}/photo` (GET streams through the API, never a public
URL).

**Tests.** Integration (Garage S3 in CI): upload, replace, remove, non-admin refused, module-off 404. Playwright:
upload and avatar.

## What phase 8 does not build

Hold page, Hold column, filter and select, "Intet hold" (EB4); welcome SMS (X4); QR photo and "Slet permanent" (X3);
role standards and rights per role (R17); deleting or merging old groups (M3); seeding at switch-on (M9); a
function-driven web menu.

## How EB4 later touches this view (M2)

Hold tab, column, filter and select read SDK `TeamMembers` (one SDK query with Site, Worker and SiteTag) and the
plugin `BoardTeamStald` for the property (second step, batched by id lists). Group and hold names become one SDK
uniqueness check over Tags and Teams. R10's pre-check adds holds. Hold create writes the SDK Team first, then
`BoardTeamStald`, and deletes the SDK team if the second write fails. Nothing in phase 8 writes teams.

## Release

N4 (base release B and cascade) first, then plugin releases in roadmap order: R9, R11, R10, N5, R12, R13, N6, N7.

## Source notes (contradictions between the inputs, not resolved here)

- M2: the answer file's analysis recommends plugin tables (`BoardTeam`, `BoardTeamMember`); René's binding note and
  the roadmap say SDK `Team` / `TeamMember`. This spec follows René.
- M9: René's first answer accepted the question's "created when the switch is turned on"; the follow-up ruling says
  created on first use, nothing at switch-on. This spec follows the follow-up.
- T48 dependencies: the Medarbejdere analysis lists X2 and Q-EB5; the roadmap lists N4. Not scheduled either way.

## Open risks

- Takeover crosses the SDK, plugin and TimePlanning databases; there is no single transaction, so the move-then-save
  order is the protection.
- Initials back-fill order for legacy workers without hire dates (hire date, then site id).
- From EB4 Hold reads two databases; keep reads batched, never per row.
- `/home/rene/Documents/workspace/microting/eform-timeplanning-base` has committed ProjectReferences next to its
  PackageReferences; harmless now, relevant if T48 ever needs a TimePlanning base release.
