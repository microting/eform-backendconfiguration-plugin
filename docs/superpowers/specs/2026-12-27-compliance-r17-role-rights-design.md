# Compliance (ny) R17: role rights, role standards and the leader rule (phase 9a)

Status: updated 27 December with René's answers (decision page "Open decisions – Compliance (new) and CI, 26.12",
cards R17-*), including R17-names2 A, R17-switchon A and R17-menu A, and the admin-only rule (René, 27.12: "The
entire roadmap is admin only until told specifically otherwise"). Roadmap step R17 (phase 9a). Deps N4, R9, R12 and
L1 are merged. eBoard is no longer part of the roadmap (René, 27 December), so this spec has no eBoard step,
function, hold or template rule in it. No point is open.

Paths are relative to `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/` unless they say
otherwise. `PN` stands for `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`, and `CM` for
`eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module`.

## Intent

Today a role on a worker (`WorkerProfile.RoleId`, N4/R9) is only a label (M1: "one role per employee now; rights
decided later with Niels; Leder stays as is"). R17 gives the role two meanings. Both work only after an admin turns
a per-customer switch on:

1. **Leader rule.** A role from Afsnitsleder up (Ejer, Produktionschef, Driftsleder, Afsnitsleder) counts as Leder,
   as Skallen draws it, **in the app only**: role leader = app only; web stays tick-only (admin-only rule, René
   27.12). Leder drives Adhoc leader rights and Arkiv management today; on the web those keep following the tick.
2. **Role standards.** Each role has a standard set of functions. A worker with no own choice for a function has
   the role's standard, and Medarbejdere › Opsætning shows it as "· standard".

R17 does **not** open Compliance (ny) on the web to anyone but admins. René (R17-login C): "It stays only admin until
told otherwiser [sic] specifically."

Design source: the original "Skallen for M6" (Niels, 21 December): `adm/medarbejdere.html` (roles, LEDER),
`adm/fn-data.js` (role standards), `adm/opsmed.html` (Opsætning) and `adm/kontroller_skabeloner.html` (template
rights).

### Skallen check (27.12)

The real Skallen was read on 27 December. The earlier draft was based on René's 19 December copy.

- The roles are now exactly the six seeded roles (Niels, 21.12): Ejer, Produktionschef, Driftsleder, Afsnitsleder,
  Medarbejder, Elev/medhjælper. `LEDER` = Ejer, Produktionschef, Driftsleder, Afsnitsleder.
- Niels's line in `adm/medarbejdere.html`: "Rettigheder (hvem må hvad) gennemgås senere og er ikke koblet til rollen
  endnu." Skallen has not settled the rights yet. It does confirm that rights come from the role, not from hold or
  group: "Hverken hold eller grupper giver rettigheder (det gør rollen)."
- The standards in `adm/fn-data.js` give the writable functions exactly the content René confirmed (see R17b).
- Everything Skallen ties to eBoard is out: the "eboard" function, hold (an eBoard-only group), the template type
  "eBoard-opgave", and Drift's own ("Egen") eBoard templates ("Driftsledelsen kan kun oprette eBoard-opgaver").

## Decisions (27.12)

| Card | Answer | What it means here |
|---|---|---|
| R17-names | B, "Move to the seven Skallen names now" | Superseded by R17-names2. |
| R17-names2 | A | Keep the six seeded roles. Nothing to build; R17c is dropped. |
| R17-switchon | A | On switch-on the role standard's gains are applied and nothing is taken away (R17b). Closes open point 1. |
| R17-menu | A | The Compliance (ny) menu entry is hidden from non-admins whatever groups they are in: the plugin keeps it on exactly the "eForm admins" group (R17a). |
| R17-props | A | Only the properties the worker is on. Today this applies to the leader rule (Leder is per site). It would also scope any later web access. |
| R17-login | C, with René's note | Compliance (ny) on the web stays admin-only. No plugin-managed group, no automatic logins. See "Web access". |
| R17-switch | A | A switch per customer, off by default, with a "who gains what" preview. |
| R17-leder | B | A role from Afsnitsleder up counts as Leder, only once the switch is on, and in the app only (admin-only rule, René 27.12). |
| R17-standard | B | Live fallback: no own choice means the role's standard, shown as "· standard". No button, no "afviger". |
| R17-egen | A | Drift owns nothing. It reads and copies only. No "Egen" mark. |
| R17-edit | A | Moot: there are no Egen templates under R17-egen A. |
| R17-untick | A | Deferred. The Compliance tick stays read-only. |
| R17-pages | A | Program, Områder, Ejendomme and Medarbejdere stay admin-only. Under R17-login C this only describes what a hand-added group would see (see "Web access"). |

## Role names (R17-names2 A: the six seeded roles)

René answered R17-names B, but that card was written from the 19.12 copy. In the real Skallen, Niels moved to the
six seeded roles on 21.12. René answered R17-names2 A: keep the six roles we have. Nothing is built for names: the
seed, the Rolle dropdown and every key below stay as they are. R17c (the seven 19.12 names) is dropped.

Both rights in this spec are keyed by role, not by name. The leader rule reads `WorkerRole.IsLeader`, and the
standards are keyed by `WorkerRole.Key`. So R17a and R17b are built on the six keys.

## What exists today

| Topic | Code |
|---|---|
| Roles | `WorkerRole(Key, Name, SortOrder, IsLeader)` in eform-backendconfiguration-base is seeded reference data with six roles. The keys are `owner`, `production-manager`, `operations-manager`, `section-manager`, `employee` and `apprentice`. `IsLeader` is 1 for the first four, which is exactly Skallen's `LEDER`. Today it is read only for display (`PN/Services/ComplianceWorkers/ComplianceWorkersService.cs:103`). One role per worker, keyed by SDK site id. |
| Functions | R12 is a facade over today's flags, and nothing new is stored (`PN/Services/ComplianceWorkers/ComplianceWorkerFunctionsService.cs`). Adhoc (`PropertyWorker.TaskManagementEnabled`), Arkiv (written through `UpdateDeviceUser`) and Kemi (`ChemicalWorkerPermission`; a tick is View + Register, R12-kemi B) are writable. Timeregistrering, Halebid and Compliance are read-only. Writes go worker by worker under R10's lock, with R12's refusals. |
| Leder | `LederAssignment(SiteId, …)`, one row per SDK site. `LederAssignmentStore` (`PN/Services/Leder/LederAssignmentStore.cs`) is its only owner. Its reads are `LiveSiteIdsAsync`, `AnyLiveSiteAsync`, `AnySiteLederAsync` and `IsSiteLederAsync`. Rights readers: `ILederService.IsLederOrAdminAsync` (live per request, never from a JWT claim), Adhoc access (`AdhocAccessResolver.cs`, `AdhocPropertyWorkers.cs`), Adhoc notifications (`BackendConfigurationAdhocService.Notifications.cs`), archive management (`PN/Controllers/ArchiveManagerAttribute.cs`), and the worker-tag rights in `BackendConfigurationAssignmentWorkerServiceHelper.cs`. Display reader: the old Medarbejdere page's Leder read-back (`BackendConfigurationAssignmentWorkerService.cs:621`). |
| Compliance (ny) gate | Every controller under `api/backend-configuration-pn/compliance-module` has `[Authorize(Roles = EformRole.Admin)]` and `ComplianceModuleFilter`, pinned by `ComplianceModuleControllersTests`. The Angular routes have `[AuthGuard, IsAdminGuard, complianceModuleGuard]`, pinned by the route specs. The menu entry is created with the "eForm admins" group. |
| Templates | `ControlTemplate(…, Type, IsLocked, …)`. Microting templates are `IsLocked` and offer "Kopiér til egen". There is no owner field, and R17 adds none. Type 3 (`ControlTemplateType.BoardTask`) exists in code, but R17 gives it no rule because eBoard is out. |
| Switch pattern | `PN/Services/ComplianceLogbooks/LogbooksSwitch.cs` plus `PN/Controllers/LogbooksFilter.cs`: a per-tenant flag in `PluginConfigurationValues`, off by default and never seeded. |

## What changes

### R17a: the role-rights switch, the preview and the leader rule

- **Switch.** `ComplianceRoleRightsSwitch`, a per-tenant flag in `PluginConfigurationValues`, off by default and
  never seeded. It is read like `LogbooksSwitch`, so it counts only while the module is on. An admin writes it
  through a new admin controller, `ComplianceRoleRightsController` under `compliance-module/role-rights` (admin +
  `ComplianceModuleFilter`, so the existing reflection test covers it unedited). The controller offers
  `GET preview` and `PUT {enabled}`, using the same insert-once-then-update as `ComplianceModuleSwitchService`.
- **Where.** A "Rolle-rettigheder" toggle in Medarbejdere › Opsætning (admin-only, as the page is). Turning it on
  opens the preview dialog first, with "Annullér" and "Slå til". Turning it off asks for a plain confirmation.
- **Preview ("who gains what").** It lists every worker who gains something, by name, role and property, with one
  line per gain:
  - "bliver leder i appen" on the properties of that worker's sites (R17-props A): the app-side leader rights only;
  - from R17b on, each function the role standard would add.
  It also counts the workers who keep a right that differs from their standard (R17b). Nobody loses a right by
  turning the switch on.
- **Leader rule (R17-leder B; role leader = app only; web stays tick-only, admin-only rule, René 27.12).** In the
  app, a worker's site counts as a Leder site when:
  - it has a live `LederAssignment` row (today's tick), **or**
  - the switch is on and the site has a live `WorkerProfile` whose live `WorkerRole` has `IsLeader`.

  The union is one separate read, `LederAssignmentStore.AppLederSiteIdsAsync`, which only app and device paths
  call: Adhoc access for an app actor (`AdhocAccessResolver`, when `actor.Channel == App`), the app's live audience
  (`AdhocPropertyWorkers.AppRoleSiteIdsAsync`) and the leader push and e-mail notifications
  (`BackendConfigurationAdhocService.Notifications.cs`). The existing reads `LiveSiteIdsAsync`, `AnyLiveSiteAsync`,
  `AnySiteLederAsync` and `IsSiteLederAsync` stay tick-only and unchanged, so every web right keeps reading the
  tick alone: `ILederService.IsLederOrAdminAsync` (archive management, `[ArchiveManager]` / `CanManage`, worker-tag
  editing D-L12), Adhoc for a web user (`AdhocActor.WebUser`) and the old Medarbejdere page's Leder read-back.
  There is no flag parameter: a web path cannot pick up the role by accident. The H2 login protection
  (`WorkerHasLederSiteAsync` / `LoginHasLederSiteAsync`) reads the app union, so a non-admin cannot move the login of
  a worker who holds app leader rights. It only refuses and grants nothing, and it is gated on the switch like the
  rule itself, so with the switch off it is today's tick check. The switch is
  read like `LogbooksSwitch` and only while it is on are `WorkerProfiles` read, so a tenant with the module off reads
  nothing new. A resigned worker is not a leader (the gRPC resolver refuses a resigned worker, and the preview
  lists active workers only). The rule is checked live per request, like today's Leder.
- **Old code.** The Adhoc access resolver, the app audience and the notifications switch to the app read. The old
  page and every web reader are untouched; what the old page shows stays exactly as today.
- **How the two combine.**
  - Switch off: today's tick alone, unchanged.
  - Switch on: the tick still counts. A ticked Medarbejder stays Leder, and a role leader without a tick becomes one
    in the app. On the web nothing changes.
  - The role never writes, clears or converts a `LederAssignment` row. The old Medarbejdere page's Leder checkbox
    still shows and writes only the stored tick.
  - Turning the switch off takes away only the role-derived leader rights. Ticks are untouched.
- **Opsætning.** With the switch on, the row's Rolle cell shows "Leder (fra rollen)" for a role-derived
  leader without a tick, so the admin can see why the worker has leader rights in the app.
- **Menu (R17-menu A).** `PluginMenuSyncService.KeepOnlyAdminGroup` keeps the Compliance (ny) link on exactly the
  "eForm admins" group: any other group an admin added by hand is removed, and a missing admin group is added back.
  It runs at every startup sync (while the module is on) and at every switch-on. No host change.
- No base change and no migration.

### R17b: role standards as a live fallback (R17-standard B)

- **Standards map in code**, keyed by `WorkerRole.Key` (Microting owns the function list, as Skallen says). Only the
  writable functions are listed, and the read-only functions are never applied:

  | Role (key) | Standard |
  |---|---|
  | Ejer (`owner`), Produktionschef (`production-manager`), Driftsleder (`operations-manager`) | Adhoc, Arkiv, Kemi |
  | Afsnitsleder (`section-manager`) | Adhoc, Kemi |
  | Medarbejder (`employee`), Elev/medhjælper (`apprentice`) | Adhoc |

  An unknown key has no standard, so its worker keeps today's flags.
- **Own choices (base release).** A new table `WorkerFunctionChoices(SiteId, Function, Enabled)` with its Versions
  twin in eform-backendconfiguration-base. It holds a row only where a worker's function differs from the role
  standard. No back-fill, because the switch-on step below writes it.
- **Effective value** of a writable function:
  - switch off, or no role: today's flag, exactly as now;
  - switch on and a role: the own choice if there is one, otherwise the role's standard.
- **Enforcement stays on today's flags.** Adhoc, Arkiv, Kemi, the app and the old pages keep reading the same flags.
  A standards sync writes the effective values into the flags through R12's `ApplyAsync`, under the same lock and
  with the same refusals. Arkiv is written through `UpdateDeviceUser`, as R12 does today. A refused cell (for example
  a Kemi cell R12 locks) is stored as an own choice and listed in the sync result (the preview, or the save dialog's
  result). The sync runs:
  - when the switch is turned on, after the preview;
  - when a worker's role is saved (R9 Redigér, N6 import, bulk Tildel), for that worker;
  - when an Opsætning change is approved ("Godkend og overfør").
- **Turning the switch on (R17-switchon A).** For each worker with a role, a flag that is on where the standard is
  off is kept and stored as an own choice, so nobody loses a right. A flag that is off where the standard is on is a
  gain. It is listed in the preview and written by the sync.
- **Changes made elsewhere.** The old Medarbejdere page and Kemi › Rettigheder write the flags and are not touched.
  So one rule guards every later sync: before the sync writes a flag, it compares the flag with the worker's
  effective value *before this event* (for a role change, the old role's standard). A flag that differs and has no
  own choice was changed elsewhere. It is stored as an own choice and not overwritten. No "last synced" value is
  stored.
- **In Opsætning** (switch on), a function with no own choice shows "· standard" after its tick. An own choice shows
  only the tick. There is no "Brug rollens standard" button and no "afviger" text. Ticking a cell back to the
  standard deletes the own choice, so the worker follows the standard again. A worker without a role shows nothing
  extra.
- **On a role change**, the functions with no own choice follow the new role's standard, and own choices stay. The
  save dialog says which functions will change.
- `GET compliance-module/worker-functions` gains `roleStandard: string[]` and `ownChoice: string[]` per row
  (additive).
- **Build notes (R17b, 27.12).**
  - The writes are R12's, moved unchanged into `PN/Services/ComplianceWorkers/WorkerFunctionWriter.cs`.
    `ComplianceRoleStandardsSync` runs them under R10's lock.
  - Turning the switch on does not read old own choices. It applies `flag || standard` and stores the own choices
    afresh from the flags, so nothing reads `WorkerFunctionChoices` while the switch is off, the preview included.
  - A worker's first role (Opret, the import, or Redigér from no role) is treated like switch-on: gains only.
  - A change to no role or to an unknown key runs no sync.
  - Bulk Tildel sets no role, so the role saves are Opret, Redigér and the import.
  - The Redigér dialog shows the change before Gem through `GET role-rights/role-change`. After Gem it shows what was
    written and refused as notes.
  - If Opret finds the lock busy, the worker is still saved, and a note says that the standard was not applied.
  - A role save (`ComplianceRoleStandardsSync.SaveRoleAsync`) writes the role and the role standard's functions
    together, ordered so that a failure leaves fewer rights, never more. The function writes cannot join one
    transaction: Arkiv goes through UpdateDeviceUser into the SDK's database, Adhoc through the assignment Update,
    which deploys eForms through the SDK, and Kemi through Kemi's own transaction. The order is:
    1. The revokes are written.
    2. One plugin-database transaction commits the profile (the role) and the `WorkerFunctionChoices` rows.
    3. The grants are written.
  - If the save fails before the commit, the old role stays and only revokes have landed. The next save plans again
    from the committed role, the own choices and the flags (there is no remembered key), and it reaches the same result.
  - A grant that does not land after the commit stays off, becomes an own choice, and is named in the notes.
  - A PUT that turns the switch on while it is already on changes nothing.
  - At switch-on, a worker whose writes fail is refused and logged, and the remaining workers still run.
  - R17-switchon A ("nothing is taken away") holds only when the switch is turned on, and for a worker's first role.
    On a later role change the old standard's functions without an own choice go and the new one's come.

### Template rights (R17-egen A, R17-edit A)

Admins have every template right, as today, and only admins reach Compliance (ny) (see "Web access"). So R17 builds
no template-rights code now. The rule René chose is kept here for the day web access opens:

- Top (Ejer, Produktionschef) creates, edits and deletes the customer's templates and folders.
- Drift (Driftsleder, Afsnitsleder) reads and copies. It owns nothing, so there is no "Egen" mark, no
  `OwnerKind`/`OwnerUserId` column and no base migration for templates. A Drift copy becomes an ordinary customer
  template, which only Top or an admin can change afterwards.
- Skallen is stricter: its Drift may copy only eBoard templates, so with eBoard out it copies nothing. René's
  answer (A) allows copying, and this spec follows René.

### Web access (R17-login C: admin-only)

- Compliance (ny) on the web stays admin-only. Controllers, routes and guards are unchanged, and the existing
  reflection and route specs stay as they are. The menu entry stays on the "eForm admins" group alone (R17-menu A).
- R17 creates no plugin-managed security group and no web logins. It adds nothing to `PluginManagedSecurityGroupNames`
  and opens no `compliance-access` API or route tree. The switch grants no web access.
- A host security group an admin adds to the menu item by hand is removed again at the next sync (R17-menu A), so
  no non-admin sees the entry, whatever groups they are in.
- **If René opens the web later**, R17-props A and R17-pages A give its scope: leading roles see Status, report
  download, "Udfør fra kontoret" and Skabeloner, on the properties they are on only. Program, Områder, Ejendomme
  and Medarbejdere stay admin-only. The template rights above apply. That is a later step (R17d), not scheduled.

### Not changed

- The app: controls follow groups, logbooks follow `ILogbookWorkerAccess`, and Adhoc follows the flags and the
  Leder sites.
- Unticking Compliance on a worker stays read-only (R17-untick A, M6 deferred again).
- The old Medarbejdere page, its Leder checkbox and refusals, the old Compliance page, Kemi › Rettigheder and the
  legacy Halebid path.

## What existing customers see

**Nothing changes unless an admin turns the switch on.**

- **With Compliance (ny) off:** the switch endpoint answers 404, and nothing else is new.
- **With the module on and the switch off:** everything is exactly as today. Opsætning shows the "Rolle-rettigheder"
  toggle, set to off. There is no "· standard" text, no role-derived leader and no sync.
- **When an admin turns the switch on:** after the preview, the listed workers become leaders in the app on their
  properties and get the listed standard functions. Nobody loses a right. Nobody gains anything on the web, and no
  one gets web access to Compliance (ny).
- **When an admin turns it off again:** role-derived (app) leader rights end at once. The flags keep the values they have,
  and nothing is written back.

## Sub-steps

| Step | Content | Waits on |
|---|---|---|
| R17a | Switch, preview dialog, leader rule (`IsLeader` ∪ tick, switch-gated, app only), "Leder (fra rollen)" in Opsætning, menu kept on "eForm admins" (R17-menu A). Plugin only. | Nothing |
| R17b-base | `WorkerFunctionChoices` + Versions table, one migration, base release and cascade. | Nothing |
| R17b | Standards map keyed by role key, live fallback, standards sync through `ApplyAsync`, "· standard" in Opsætning, function gains in the preview. | R17a (switch, preview), R17b-base |
| R17c | Dropped (R17-names2 A). | — |
| R17d | Web access for leading roles (scoped Status, reports, "Udfør fra kontoret", Skabeloner and template rights). Not scheduled. | René saying explicitly that the web opens (R17-login note) |

R17a ships first and can ship on its own. R17b follows its base release.

## Tests

- **Unit.**
  - The leader rule: tick only, role only, both, the switch off (role ignored), a resigned worker, a role without
    `IsLeader`, the old page's read-back still tick-only, and the web tick-only: a role leader with a web login and
    the switch on is not Leder (`IsLederOrAdminAsync()` false, Adhoc web actor no leader property, store reads
    false), while the same worker in the app is.
  - The menu: a hand-added group (with a non-admin member) is removed at startup and at switch-on.
  - The standards map: every seeded key has an entry, and an unknown key gives no standard.
  - Effective value: switch off, no role, own choice, no own choice.
  - The existing `ComplianceModuleControllersTests` stays unedited and green and covers the new controller.
- **Integration (Testcontainers MariaDB locally, CI the gate):**
  - Switch on and off. The Adhoc access, notifications and archive management of a role leader follow the switch,
    and a tick keeps working in both states.
  - The preview lists exactly what the switch-on writes.
  - Switch-on keeps every flag that is on (no loss) and writes the gains through `ApplyAsync`.
  - A role change moves the functions without an own choice and keeps own choices.
  - A flag changed on the old page is kept as an own choice, never overwritten.
  - The base migration on a tenant with workers adds the table and changes no row.
- **Angular (vitest):** the toggle and preview dialog, "· standard" and "Leder (fra rollen)" in Opsætning, and
  ticking back to the standard. The existing route specs stay unedited.
- **Playwright (CI):** module-off baseline unchanged (N8); switch off gives today's Opsætning; switch on → preview →
  "Slå til" → "· standard" shown.

## Open points for René

None. Open point 1 (switch-on) is answered by R17-switchon A, and the role names by R17-names2 A.
