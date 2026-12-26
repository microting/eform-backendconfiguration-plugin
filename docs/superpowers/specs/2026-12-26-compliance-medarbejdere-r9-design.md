# R9 (phase 8a): the new Medarbejdere view, build design

Status: design for roadmap step R9. Size L. Deps: N4 (EformBackendConfigurationBase 11.0.20, merged). The rulings are
in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`
(step R9 and the table of rulings). This spec does not reopen any of them. It turns R9 into files, contracts and tests.
Where it makes a choice that the phase 8 spec leaves open, the choice is marked *(my call)*.

## Hard rule

**No existing tenant may see any change in what they already use.**

- Everything new is admin only and sits behind the Compliance (ny) switch: one new controller with
  `[Authorize(Roles = EformRole.Admin)]` and `[ServiceFilter(typeof(ComplianceModuleFilter))]` under
  `api/backend-configuration-pn/compliance-module`, and one new route `workers` in
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module/compliance-module.routing.ts`
  (already behind `AuthGuard`, `IsAdminGuard`, `complianceModuleGuard`). The reflection test
  `ComplianceModuleControllersTests` covers the new controller without being edited.
- The old Medarbejdere page (`modules/property-workers/`), its dialogs, endpoints and refusals are not touched.
- `WorkerProfiles` and `WorkerRoles` are read and written only by the new view. A new assembly-wide guard
  (`PartEightTableGuard`, the same mechanism as `PartFiveTableGuard`) fails the integration run if any other test reads
  or writes `WorkerProfiles` or `WorkerGroupSettings` (`WorkerRoles` is the same seeded reference data for every tenant, so the guard leaves it
  out).
- The one change existing tenants can notice is the assign-document fix (below).

## Scope

Built: Oversigt with the tabs Aktive and Ophørte; Opret; Redigér; Ophør; Genansæt; initials; the roles lookup; the
assign-document fix.

Not built here (each is its own roadmap step): Hold anywhere (EB4); welcome SMS (X4); "Slet permanent" and "Slet
valgte" (X3); photo upload (N7: Redigér shows the initials avatar only); Grupper page, Miljøteam and the banner (R11);
coverage pre-check and takeover (R10); Funktioner matrix (R12); bulk bar (R13); import (N6).

## The assign-document fix (code review, lands first)

`BackendConfigurationAssignmentWorkerServiceHelper.Create` in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/Infrastructure/Helpers/BackendConfigurationAssignmentWorkerServiceHelper.cs`
collects the documents of every newly assigned property like this:

```csharp
if (!documentIds.Contains(document.DocumentId))
{
    documentIds.Add(document.Id);   // DocumentProperty.Id, not the document's id
}
```

`Update` does the same with `document.DocumentId`. The fix is that one token, as `Update` does it.

What existing tenants see:

- **Before.** Assigning a worker to a property through Create (the old page's "Opret medarbejder" with properties
  ticked, or the old assign endpoint `POST api/backend-configuration-pn/properties/assignment`) looks up the Document whose id equals the
  `DocumentProperty` row id. That is a different document or none. When it is another document, its cases are
  deleted on every worker's device and redeployed (to that document's own properties), and the property's real
  documents are not sent to the new worker. When it is none, nothing happens and the worker still gets no documents.
  So the new worker is missing the property's documents in "26. Dokumenter", and an unrelated document can be
  re-sent to other workers.
- **After.** The property's own documents are redeployed, exactly as `Update` (editing an existing worker) already
  does: each of them is deleted and re-sent on the devices of every worker on its properties, the new worker included,
  and no other document is touched. So on a property with documents, existing workers see those document cases
  re-sent when a colleague is assigned through Create, as they already do when one is assigned through Update.
- **Web pages:** nothing visible changes. The Medarbejdere and Dokumenter pages show the same before and after; the
  difference is on the devices (which documents are sent). This is the only place the spec states it.

Test first: an integration test where `DocumentProperty.Id != DocumentId` (both ids set explicitly, above every id in
use, so they cannot collide), with a second document whose id equals the `DocumentProperty.Id` and which has a
`DocumentSite` of another worker. Red on stable: the right document gets no `DocumentSite` for the new worker and the
other document's site row is removed. Green after the fix. No existing test pins the bug (no integration test puts a
`DocumentProperty` on a property before calling Create).

## Data

N4's tables, no migration in R9.

- `WorkerProfile(SiteId unique, RoleId?, HireDate?, ReferencePeriodMonths?, ResignReason short?, ResignReasonText?,
  Initials varchar(3) unique, PhotoKey?)`, keyed by the SDK `Sites.Id`.
- `WorkerRole(Key, Name, SortOrder, IsLeader)`, six seeded rows; the default role on Opret is the row with
  `Key = "employee"` (Medarbejder).
- `ResignReason` values *(my call, the five Skallen choices in Skallen's order)*: 1 Fratrådt efter eget ønske,
  2 Afskediget, 3 Sæsonansættelse slut, 4 Pension, 5 Andet. `ResignReasonText` is stored only with 5, max 250 chars.
  An enum `WorkerResignReason` in the plugin names them; the numbers are the stored contract.

## Initials

`WorkerInitials` (pure, unit tested) in `Services/ComplianceWorkers/`:

- Base *(my call, it gives every example in Skallen)*: the first letter of the first name and the first two letters of
  the last name, upper case, letters only (Æ, Ø, Å kept; other characters dropped). Mette Lund → MLU, Ivan Petrenko →
  IPE, Lars Bjerg → LBJ. A short last name borrows from the first name, then pads with X.
- Clash with any stored initials (resigned and removed workers included, the index is unfiltered): the third
  character becomes 2..9, then the last two become 10..99. Mette Lunde after Mette Lund → ML2.
- Computed once, when the profile row is first written, and never changed by a later rename.
- Legacy workers (no profile yet): `GET workers` stays read-only and lists them with no initials ("—"). Their profile,
  and so their initials, is written on their first Redigér, Ophør or Genansæt in this view. A unique-index race with a
  parallel save is caught and the initials are computed again (three attempts).

## Save path

The new service `ComplianceWorkersService` never writes SDK, login or TimePlanning rows itself. It calls the
existing `IBackendConfigurationAssignmentWorkerService`, the same code the old page uses, then writes `WorkerProfile`.

- **Opret** `POST workers`: validate (below) → `CreateDeviceUser` with first name, last name, e-mail, phone,
  employee no., language, tags, time registration, the old page's defaults for everything else → assign `Create`
  with the ticked properties (`TaskManagementEnabled` false, as the old dialog's default) → `WorkerProfile` with role,
  hire date, 48 t and initials. A failure after the SDK site exists keeps the worker (as the old page does) and
  returns the message; the profile is written on the next Redigér or index.
- **Redigér** `PUT workers/{siteId}`: read the worker's current `DeviceUserModel` from `IndexDeviceUser` (the same row
  the old dialog round-trips, so every field the new view does not show keeps its value), overlay the new view's fields,
  `UpdateDeviceUser`, then assign `Update` with the ticked properties, then upsert `WorkerProfile`. The shared
  refusals (worker still on an active event, Leder rules, phone rules) answer as on the old page.
- **Ophør** `POST workers/{siteId}/resign` `{ resignedAt, reason, reasonText? }`: the current model with
  `Resigned = true`, `ResignedAtDate = resignedAt`, `Tags = []` → `UpdateDeviceUser`, the shared helper that writes
  both SDK `Worker.Resigned/ResignedAtDate` and TimePlanning `AssignedSite.Resigned/ResignedAtDate`. Only on success
  are `ResignReason` and `ResignReasonText` stored. The old refusal ("still assigned to active events") stays the
  safety net; R10 adds the takeover in front of it later.
- **Genansæt** `POST workers/{siteId}/rehire`: the current resigned model with `Resigned = false` → `UpdateDeviceUser`
  → `ResignReason` and `ResignReasonText` cleared. Tags and properties stay as they are (empty after an Ophør from
  the new view).
- **Start-up sync.** `EformBackendConfigurationPlugin` copies `AssignedSite.Resigned/ResignedAtDate` onto the SDK
  worker at every start, so a one-sided write would be reverted. Both calls go through the shared helper, which writes
  `Resigned` on both sides and the same `ResignedAtDate` on Ophør. On Genansæt and Redigér the helper stores
  `AssignedSite.ResignedAtDate = null` and the model's date (`DateTime.MinValue`, the model cannot carry null) on the SDK
  worker, exactly as the old page's saves do; the next start sets the SDK date to null, which changes nothing visible.
  The start-up code is not touched. The integration tests assert the condition the sync depends on: after Ophør and
  after Genansæt, SDK `Worker.Resigned` equals `AssignedSite.Resigned`, and after Ophør the two dates are equal.

### Validation (new view only)

- Fornavn and Efternavn required; Mobilnummer required on Opret (Skallen "Mobilnummer *").
- **HIRE:** `hireDate` required on Opret, refused with `ComplianceWorkerHireDateRequired`. Optional on Redigér; the read model
  carries `hireDateMissing` so the dialog shows "Ansættelsesdato mangler".
- At least one property ("Adgang til ejendomme *"), as Skallen marks it.
- Lønnr. must not belong to another active (not resigned, not removed) worker: `ComplianceWorkerEmployeeNoInUse`.
  Checked only here; the old page keeps saving existing duplicates. A mobile number another worker uses is already
  refused by the shared save (`PhoneIsAlreadyInUse`), on both pages, so the view adds no check of its own.
- `referencePeriodMonths` in {4, 12} or null; `roleId` a live role; `reason` 1..5 or null; `reasonText` only with 5.
- No group: allowed. The dialog shows "Medarbejderen er ikke i en gruppe og får derfor ingen opgaver i Adhoc og
  Kontroller. Du kan godt gemme." (M2 wording.)

## API

All under `api/backend-configuration-pn/compliance-module`, admin, 404 while the module is off. A refusal answers HTTP
200 with `success = false` and a localised message, like the other compliance controllers
(`ComplianceModuleResponses`).

| Call | Body / query | Answer |
|---|---|---|
| `GET workers` | `tab=active\|resigned, search, roleId, tagId, propertyId` | `{ rows: WorkerListRow[], activeCount, resignedCount }` |
| `POST workers` | `WorkerSaveModel` | `{ siteId, initials, warnings }` |
| `PUT workers/{siteId}` | `WorkerSaveModel` | `{ siteId, initials, warnings }` |
| `POST workers/{siteId}/resign` | `{ resignedAt, reason, reasonText? }` | |
| `POST workers/{siteId}/rehire` | | |
| `GET worker-roles` | | `[{ id, key, name, sortOrder }]` |

`WorkerListRow`: `siteId, firstName, lastName, initials, employeeNo, roleId?, roleName?, phone, email,
timeRegistrationEnabled, tags: [{id,name}], properties: [{id, name, city}], functionsOn, functionsTotal, languageCode,
hireDate?, hireDateMissing, referencePeriodMonths?, resignedAt?, resignReason?, resignReasonText?`. The dialogs open
from the row; there is no single-worker GET. The pickers use the existing reads: properties from
`GET api/backend-configuration-pn/properties/dictionary`, groups from `GET api/backend-configuration-pn/worker-tags`,
languages from the host's language list (as the old dialog does). Only the roles list is new.

`WorkerSaveModel`: `firstName, lastName, roleId?, employeeNo, hireDate?, phone, email, languageCode, tagIds,
propertyIds, timeRegistrationEnabled, referencePeriodMonths?`.

The list is in memory over `IndexDeviceUser`: two calls per request (`ShowResigned` false and true, because one call
returns one tab; both tab counts need both), `RefreshAppVersions` off, joined with the profiles
and roles in two batched queries. The page is not paged in R9 *(my call: the old page is not paged either, and tenants
have tens of workers)*.

## Screens

New components under `modules/compliance-module/components/workers-page/`:

- `ComplianceWorkersPageComponent` (route `workers`), page id `complianceWorkersPage`.
  - Header "Medarbejdere", primary "Opret medarbejder" (`#complianceWorkersCreate`).
  - Tabs "Aktive n" and "Ophørte n" (`#complianceWorkersTab-active`, `-resigned`).
  - Filters: "Søg navn, mobil eller lønnr.", Rolle, Gruppe, Ejendom, Sprog, "Nulstil". "Viser n af N".
  - Aktive columns: Navn (initials avatar, name, "MLU · 1021"), Rolle, Mobilnummer, Grupper (first two, then "+n"),
    Ejendomme grouped by town ("Grindsted 3 · Vejen 1", a tooltip lists the names; a property without a town counts
    under its name), Funktioner "n af 6" (Compliance, Adhoc, Arkiv, Halebid, Kemi, Timeregistrering, as the old page's
    app columns read them; no "· standard"), Sprog, Ansat (MM-YYYY), 48 t ("4 m" / "12 m"), ⋮ (Redigér, Ophør).
  - Ophørte columns: Navn, Rolle, Grupper, Ansat, Ophørt ("30-11-2026 · Sæsonansættelse slut"), ⋮ (Genansæt only).
    Text above: "Ophørte medarbejdere har ikke adgang til AppM6. Deres timer og registreringer bliver stående."
  - Workers made on the old page show "—" for Rolle, Ansat and 48 t.
- `ComplianceWorkerDialogComponent` (Opret and Redigér), sections Person (Fornavn *, Efternavn *, Rolle, Lønnummer,
  Ansættelsesdato), Kontakt (Mobilnummer, E-mail, Sprog i appen), Adgang og grupper (Medarbejdergrupper, Adgang til
  ejendomme *), Tid (Timeregistrering Ja/Nej, "Referenceperiode for 48 timers reglen" 4 / 12 måneder with "Tjek
  overenskomst for valg af referenceperiode."). Redigér adds the initials avatar ("Uden billede vises initialerne
  MLU") and "Ophør medarbejder". No Hold, no SMS box.
- `ComplianceWorkerResignDialogComponent`: "Sidste arbejdsdag", "Årsag (valgfri)" with the five reasons and a text field
  for "Andet", the "Det sker ved ophør" box with its four lines, the last one without "eller slettes derfra".
- Genansæt asks for confirmation ("Genansæt ‹navn›?") through the plugin's existing confirm dialog pattern; no new
  dialog component.
- Styling reuses the compliance pages' existing classes (tables, tabs, dialogs); no new global SCSS.
- The "Medarbejdere" module tab: pending René. Adding it changes two existing unit specs that pin the tab list
  (`module-tabs.component.spec.ts` lines 29-33, `areas-page.component.spec.ts` lines 203-204,
  `planning-page.component.spec.ts` line 440). Until that is decided the page
  is reached by URL and R9 ships without the tab.

Texts are translation keys `Compliance workers: …` in da, en-US, de-DE and uk-UA (as the other compliance keys).

## Tests

- **Unit** (`BackendConfiguration.Pn.Test`): `WorkerInitials` (base, Danish letters, short names, clash 2..9 then
  10..99, clash with a resigned worker's initials); the save validator (HIRE per path, 48 t values, reason text only
  with Andet, at least one property).
- **Unit** (vitest): the town grouping and the Funktioner text.
- **Integration** (CI, namespace `BackendConfiguration.Pn.Integration.Test.ComplianceWorkers`, on
  `LederWorkerTestBase`):
  - the document-id fix (failing first);
  - Opret writes the SDK worker, the property links and the profile with initials; without hire date it is refused
    and nothing is written;
  - Redigér without hire date saves; a field the view does not show (web access, Leder flag) keeps its value;
  - mobile or lønnr. of another active worker is refused on the new path and still saved by the old helper;
  - Ophør writes SDK worker and AssignedSite with the same flag and date and stores the reason; Genansæt clears the
    flag on both sides and clears the reason;
  - Ophør of a worker on an active event is refused with the shared key and stores no reason;
  - Redigér of a worker made on the old page writes its profile with initials and warns that the hire date is missing;
  - `PartEightTableGuard` for WorkerProfiles and WorkerGroupSettings (WorkerRoles is reference data seeded by the base migration, so it is
    not guarded). It repeats the mechanism of `PartFiveTableGuard` in a new file rather than
    sharing a base class, because extracting one would edit an existing test file.
- **Playwright** (CI, shard zp, `compliance-medarbejdere.spec.ts`): module off → `workers` route refused and the API
  404; Opret without Ansættelsesdato refused, with it the row shows in Aktive with initials; Redigér of a worker made on
  the old page shows "Ansættelsesdato mangler" and "—" in the list; Ophør moves it to Ophørte with the årsag;
  Genansæt moves it back; filters by search and Rolle. The
  NEW_PAGES harness gains `medarbejdere-aktive`, `medarbejdere-ophoerte`, and dialog screenshots (Opret, Redigér,
  Ophør) are captured by the spec into the same artifact folder.

## Before and after

One claude.ai page with the new screens from the CI screenshot artifact (Aktive, Ophørte, Opret, Redigér, Ophør), and
for the assign fix the note from its section.
