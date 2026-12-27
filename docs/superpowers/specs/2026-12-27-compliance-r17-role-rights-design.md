# Compliance (ny) R17: role rights, role standards in Opsætning, template rights (phase 9a)

Status: draft, 27 December. Roadmap step R17 (phase 9a). Deps N4, R9, R12 and L1 are merged. Q-S10 puts this step
after the Logbook phase and before eBoard (9b). **The rights per role are René's and Niels's decision.** This spec
proposes a default and lists every real choice under "Open points for René". Nothing is built until those choices
are made.

Paths are relative to `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/` unless they say
otherwise. `PN` stands for `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`, and `CM` for
`eform-client/src/app/plugins/modules/backend-configuration-pn/modules/compliance-module`.

## Intent

Today a role on a worker (`WorkerProfile.RoleId`, N4/R9) is only a label (M1: "one role per employee now; rights
decided later with Niels; Leder stays as is"). R17 gives the role three meanings, each opt-in:

1. **Role standards (R17a).** Each role has a standard set of functions. In Medarbejdere › Opsætning an admin can
   apply it to workers. The overview shows "· standard" when a worker's functions match it.
2. **Template rights and "Egen" (R17b).** Top management (Ejer, Produktionschef) changes the tenant's checklists.
   Operations management (Driftsleder) may use and copy them, and may create and edit its own ("Egen") eBoard
   tasks. This is Niels's rule from 12 December in the Skallen copy, `adm/kontroller_skabeloner.html`.
3. **Web access per role (R17c, P4 re-scoped).** P4 kept roles out (step p4s7, "admin only, roles later"). Here a
   leading role with a web login gets a property-scoped part of Compliance (ny), meaning Status, reports, "Udfør fra
   kontoret" and Skabeloner, on its own properties only.

Design source: René's copy "Skallen for M6 (kopi)" (19 December): `adm/fn-data.js` (role standards),
`adm/opsmed.html` (Opsætning) and `adm/kontroller_skabeloner.html` (Vis som, Egen, locks). The Skallen copy has no
role × right matrix. The only rights it draws are the template rights.

## What exists today

| Topic | Code |
|---|---|
| Roles | `WorkerRole(Key, Name, SortOrder, IsLeader)` in eform-backendconfiguration-base is seeded reference data with six roles: Ejer, Produktionschef, Driftsleder, Afsnitsleder, Medarbejder, Elev/medhjælper. `IsLeader` is read only for display (`PN/Services/ComplianceWorkers/ComplianceWorkersService.cs:103`). One role per worker, keyed by SDK site id. |
| Functions | R12 is a facade over today's flags, and nothing new is stored (`PN/Services/ComplianceWorkers/ComplianceWorkerFunctionsService.cs`). Adhoc (`PropertyWorker.TaskManagementEnabled`), Arkiv (security group "Kun arkiv") and Kemi (`ChemicalWorkerPermission`) are writable. Timeregistrering, Halebid and Compliance are read-only. Writes go worker by worker under R10's lock through the old dialog's code. |
| Leder | This is the only role-like flag that grants rights today. `LederAssignment(SiteId, EformUserId)`. `ILederService.IsLederOrAdminAsync` checks it live per request, never from a JWT claim (`PN/Services/Leder/ILederService.cs`). It drives Adhoc leader rights on the properties of the Leder's sites (`PN/Services/BackendConfigurationAdhocService/Access/AdhocAccessResolver.cs`, `AdhocPolicy.cs`) and archive management (`PN/Controllers/ArchiveManagerAttribute.cs`). |
| Web login ↔ worker | A login maps to SDK sites by e-mail (`PN/Services/ArchiveAccess/CallerSites.cs`). Web access is the "eForm users" security group, and archive-only access is "Kun arkiv". `PluginManagedSecurityGroupNames` in `PN/Infrastructure/Helpers/BackendConfigurationAssignmentWorkerServiceHelper.cs:138` lists the groups the plugin may manage. |
| Compliance (ny) gate | Every controller under `api/backend-configuration-pn/compliance-module` has `[Authorize(Roles = EformRole.Admin)]` and `ComplianceModuleFilter`. `PN/../BackendConfiguration.Pn.Test/Controllers/ComplianceModuleControllersTests.cs` pins this by reflection. The Angular routes have `[AuthGuard, IsAdminGuard, complianceModuleGuard]`, pinned exactly by `backend-configuration-pn.routing.spec.ts` and `CM/components/properties-page/properties-page.route.spec.ts`. The menu entry is created with the "eForm admins" group (`PluginMenuSyncService.EnsureAdminOnlyLink`, which takes a group name). |
| Templates | `ControlTemplate(CheckListId, ControlFolderId, Type, IsLocked, SourceKey, SourceVersion, SourceTemplateId, …)`. Types: ScheduledControl = 1, Logbook = 2, eBoard-opgave = 3 (EB3 makes it creatable). Microting templates are `IsLocked` (PUT answers 409) and offer "Kopiér til egen". There is no owner field. |
| Switch pattern | `PN/Services/ComplianceLogbooks/LogbooksSwitch.cs` plus `PN/Controllers/LogbooksFilter.cs`: a per-tenant flag in `PluginConfigurationValues`, off by default and never seeded. |

## What changes

R17 ships as three plugin releases (a → b → c) and one small base release before b. Each release is useful on its own.

### R17a: role standards in Opsætning

- **Standards table in code.** This follows Skallen ("Microting ejer listen over funktioner"). `RoleStandards` is a
  static map from `WorkerRole.Key` to the writable functions, so a rename (a data change) does not break it. The
  proposed content is in the matrix below (open point 6). The read-only functions are never applied.
- **Applied only by an explicit action** (no live fallback, see open point 6):
  - In Opsætning, a new toolbar button "Brug rollens standard" works on the shown (filtered) workers. It writes the
    differences into the existing browser draft. "Godkend og overfør" then applies them through R12's
    `ApplyAsync`, with the same refusals and the same lock. Nothing is written without the dialog.
  - On the row, "· standard" is shown when the writable functions equal the role's standard. Otherwise the row says
    "afviger". A worker without a role shows nothing.
- No new table and no migration. `GET compliance-module/worker-functions` gains `roleStandard: string[]` per row
  (additive).

### R17b: template rights and the "Egen" owner mark

- **Base release R17** (eform-backendconfiguration-base, one migration): `ControlTemplate.OwnerKind` (int, null) and
  `ControlTemplate.OwnerUserId` (int, null). `null` = global, the meaning of every existing row. `1` = Egen, with the
  creating login in `OwnerUserId`. `CreatedByUserId` cannot be used: `ComplianceTemplateService` never sets it
  (`:213`, `:442`). No back-fill.
- **One policy class**, `PN/Services/ComplianceAccess/TemplateRights.cs`. It plays the role `AdhocPolicy` plays for
  Adhoc and is the only place that decides:
  - `MayEditGlobal` = admin or level Top.
  - `MayEdit(template)` = `MayEditGlobal`, or (`OwnerKind == Egen` and level ≥ Drift).
  - `MayCopy(template)` = `MayEditGlobal`, or (level Drift and the template's type is eBoard-opgave).
  - `MayCreate(type)` = `MayEditGlobal`, or (level Drift and type eBoard-opgave). Drift saves get `OwnerKind = Egen`.
  - `MayDelete` = not `IsLocked` and `MayEdit`.
  - Folders (create, rename, delete tree), move and the locked-folder actions: `MayEditGlobal` only.
  - SOP file upload/delete, preview, usage and the draft saves (`IComplianceTemplateDraftService`) follow `MayEdit`
    of their template, so no side path bypasses the rule.
- **Caller plumbing.** The template, folder and draft services gain an optional `TemplateCaller(level, userId)`
  parameter. The admin controllers pass nothing, which means "admin", so they do not change behaviour and still
  write `OwnerKind = null`. Only the `compliance-access` controllers (R17c) pass a caller. Until R17c ships, R17b's
  rules are reachable only by tests.
- In code the eBoard-opgave type is `ControlTemplateType.BoardTask` (3).
- **Angular (`CM/components/templates-page`, `template-editor`, `template-type-dialog`):**
  - an "Egen" chip with the tooltip "Oprettet af driftsledelsen. Kan rettes af driftsledelsen.";
  - for a Drift user, the lock tooltip "Kun Ejer eller Produktionschef kan ændre skabeloner";
  - in the type dialog, the cards other than eBoard-opgave are disabled with "Driftsledelsen kan kun oprette
    eBoard-opgaver."
  - Admins see none of this, except the chip on Egen rows. Skallen's mock-only "Vis som" and "Nulstil mine
    ændringer" are not built.
- Until EB3, Drift can only read and copy (open point 7).

### R17c: web access per role (P4 re-scoped)

- **Rights levels in code.** `RoleLevels` maps `WorkerRole.Key` to `None | Drift | Top` (proposal below, open
  point 1). New roles from Niels need one line here plus a seed row.
- **Tenant switch** `ComplianceRoleRightsSwitch`, off by default. It is read like `LogbooksSwitch` (it counts only
  while the module is on). Unlike the logbook flag, an admin writes it: the new admin controller
  `ComplianceRoleRightsController` under `compliance-module/role-rights` (admin + `ComplianceModuleFilter`, so the
  existing reflection test covers it unedited) offers `GET preview` and `PUT {enabled}`. The write uses the same
  insert-once-then-update as `ComplianceModuleSwitchService`. The status controller and model are not touched. Before it is turned on, a preview lists every login that would gain access, with its
  role, level and properties: "Disse 3 personer får adgang til Compliance (ny) på deres ejendomme". The dialog has
  "Annullér" and "Slå til".
- **Resolving the caller.** New scoped `IComplianceRoleAccess`, live per request like `ILederService` and never from
  a claim:
  - an admin is level Top on every property;
  - for anyone else, the switch must be on and the login active (`CallerSites.ResolveAsync`, not
    `AllWorkersResigned`). Its level is the highest level among the live sites' live `WorkerProfile` rows with a
    live `WorkerRole`. Its properties are all live `PropertyWorkers` rows of those sites. This is the leader-style
    set, not filtered by `TaskManagementEnabled`, so unticking Adhoc does not remove web access (open point 2).
- **Menu and group.**
  - The group "Compliance (ny) adgang" is created through the helper's `GetOrCreateSecurityGroupId`, with a new arm
    that gives it the plugin-access claim (`backend_configuration_plugin_access`), as "Kun arkiv" has. Without it,
    the plugin layout's `PermissionGuard` refuses the login.
  - `EnsureAdminOnlyLink` leaves an existing menu item alone, so a new `PluginMenuSyncService.LinkGroup/UnlinkGroup`
    adds or removes the group's `MenuItemSecurityGroup` row on the existing item. `ComplianceModuleSwitchService.
    TurnOnAsync` re-links it when the role-rights switch is on, because module off deletes the item.
  - The membership sync is the only writer of the group. It runs when the switch changes, on a role save in R9/N6
    and at startup, and covers logins at level ≥ Drift. Turning the switch off empties it. The old page's per-flag
    code touches only its own named groups.
  - The group is added to `PluginManagedSecurityGroupNames`, so the old Medarbejdere page still treats these logins
    as plugin-managed (open point 3).
- **API.** A new route prefix, `api/backend-configuration-pn/compliance-access`, outside the pinned
  `compliance-module` prefix. Every controller there has `[Authorize]`, `ComplianceModuleFilter` and a new
  `ComplianceRoleRightsFilter`, which answers 404 while the switch is off and 403 below Drift. A new reflection test,
  `ComplianceAccessControllersTests`, pins this. The endpoints:
  - `GET me` returns `{ level, propertyIds, templateRights }`;
  - Status: `control-status/sets`, `sets/{id}` and `controls/{linkId}/rounds`. The aggregates are counted over the
    caller's properties only, and a set with none of them is not listed;
  - Rapporter: `reports/render` (download) for the caller's properties only. The saved reports, the monthly
    auto-update and the archive stay admin-only, because they are tenant-wide;
  - office registration (`Udfør fra kontoret`) on rounds of the caller's properties;
  - Skabeloner: the template, folder, SOP and draft calls, each through `TemplateRights` (R17b).

  Each endpoint calls the existing service with an optional property scope or caller. A null value is today's
  behaviour.
- **Angular.** A new route tree `compliance-access/...` with `[AuthGuard, complianceAccessGuard]`. The guard reads
  `GET compliance-access/me`. It reuses the Status, Reports and Skabeloner page components in a scoped mode: the
  service base URL comes from an injection token, the module tabs show only those three pages, and the property
  pickers list only `me.propertyIds`. The tree sits inside the plugin layout (so `PermissionGuard` applies), and the
  guard sets `ComplianceFeatureFlagsStore` as `complianceModuleGuard` does. The menu entry still links to
  `compliance-module/templates`. `backend-configuration-pn.routing.ts` gains one `canMatch` on the
  `compliance-module` route that sends non-admins to `compliance-access/templates`. The existing `canActivate`
  arrays, which the route specs pin, are unchanged, and `IsAdminGuard` keeps guarding the admin tree. Typed URLs
  of the admin-only siblings (`compliance-module/workers` and so on) still hit `IsAdminGuard`.
- **Not opened to roles** (admin only, as today): Program and rollouts, Planlægning, Områder, Ejendomme,
  Medarbejdere, Grupper, Opsætning, the shared calendars, the switches.
- **The app is unchanged.** What a worker sees and may do in the eForm app stays the same: controls follow groups,
  Adhoc follows Leder and `TaskManagementEnabled`, and logbooks follow `ILogbookWorkerAccess`. M6 stays deferred
  (open point 9).

### Proposed default matrix

Admins (role or "eForm admins") have every right everywhere, as today.

| Role | Level | Web Compliance (ny) | Status + report download | Udfør fra kontoret | Global templates | Copy templates | Own (Egen) eBoard-opgaver | Role standard (R17a) |
|---|---|---|---|---|---|---|---|---|
| Ejer | Top | own properties | ✓ | ✓ | create, edit, delete | ✓ | ✓ | Adhoc, Arkiv, Kemi |
| Produktionschef | Top | own properties | ✓ | ✓ | create, edit, delete | ✓ | ✓ | Adhoc, Arkiv, Kemi |
| Driftsleder | Drift | own properties | ✓ | ✓ | read | eBoard only | ✓ | Adhoc, Arkiv, Kemi |
| Afsnitsleder | Drift | own properties | ✓ | ✓ | read | eBoard only | ✓ | Adhoc, Kemi |
| Medarbejder | None | – | – | – | – | – | – | Adhoc |
| Elev/medhjælper | None | – | – | – | – | – | – | Adhoc |

Reasoning:

- Top and Drift follow Niels's template rule word for word.
- Giving Drift Status, reports and "Udfør fra kontoret" on its own properties is what P4's Q7 asked for ("roles per
  property for top and operations management"). It only reads or registers, and never changes the program.
- Medarbejder works in the app only, which matches Skallen, where no staff role has web functions.
- The standards are Skallen's `fn-data.js`, mapped onto the seeded names:
  - roles that are not in Skallen's table (Ejer, Driftsleder) get everything;
  - Afsnitsleder follows Fodermester/Teamleder (Kemi, no Arkiv);
  - staff get Adhoc.

## What existing tenants see

**Nothing changes unless an admin acts.**

- **With Compliance (ny) off:** every new endpoint answers 404, no new route can be reached, no group is created and
  the menu is unchanged.
- **With the module on and the role-rights switch off:** the module is admin-only, exactly as today. R17a adds only
  the "Brug rollens standard" button and the "· standard"/"afviger" text in Opsætning. The button writes nothing
  until "Godkend og overfør" is pressed. The R17b chip appears only on Egen rows, which need the switch on and
  EB3.
- **When an admin turns the switch on:** after the preview, the listed logins see "Compliance (ny)" in the menu with
  the reduced tabs. No one else sees a change.
- **Never touched:** the old Medarbejdere page, its Leder flag and refusals, the old Compliance page, Adhoc, Arkiv,
  Kemi › Rettigheder, the app, and the legacy Halebid path. Existing templates keep `OwnerKind = null` (global),
  which is what they mean today.

## Tests

- **Unit.**
  - `TemplateRights`: every cell of the matrix, locked never deletable.
  - `RoleStandards` and `RoleLevels`: every seeded key has an entry, and an unknown key gives None and no standard.
  - The `ComplianceAccessControllersTests` reflection test (`[Authorize]`, both filters, no `[AllowAnonymous]`), and
    a module-off baseline for the `compliance-access` prefix like `ComplianceModuleBaselineTests` (every action 404).
  - The existing `ComplianceModuleControllersTests` stays unedited and green.
- **Integration (Testcontainers MariaDB locally, CI the gate):**
  - The base migration on a tenant with templates, with every row `OwnerKind` null.
  - `IComplianceRoleAccess`:
    - the switch off gives 404;
    - a login with no site gives 403;
    - the highest level of several sites wins;
    - properties come from live `PropertyWorkers` only;
    - a resigned worker is refused.
  - A scoped status or report does not return another property's rounds.
  - Office registration on a foreign property is refused.
  - Group sync on switch on and off, on a role change and after module off/on (the menu link is restored), with
    the group's claim and the old page's managed-login rules unchanged.
  - An Egen template keeps `OwnerUserId`. A Drift caller cannot reach a global template through folder move, SOP or
    draft.
  - "Brug rollens standard" through `ApplyAsync` writes what the old dialog writes.
- **Angular (vitest):**
  - `complianceAccessGuard`;
  - scoped tabs;
  - the template chip, lock tooltip and disabled type cards per level;
  - the existing route specs stay unedited.
- **Playwright (CI):**
  - module-off baseline unchanged (N8);
  - a Driftsleder login with the switch off sees no menu entry;
  - with the switch on it sees Status, Rapporter and Skabeloner for its property only and cannot open
    `compliance-module/program`;
  - "Brug rollens standard" → draft → "Godkend og overfør".

## Open points for René

Each point lists options, impact and a recommendation. "Visible" means a screen changes; those points get a
before/after page before René decides.

1. **Role names and their level.** The N4 seed has six roles: Ejer, Produktionschef, Driftsleder, Afsnitsleder,
   Medarbejder, Elev/medhjælper. The 19 December copy of Skallen has seven: Ejer, Driftsleder, Fodermester,
   Staldmedarbejder, Markmedarbejder, Administration, Teknik og vedligehold. Its template rule names Driftsdirektør,
   where the page says Produktionschef.
   - A: keep the seed and the levels in the matrix now. Rename later if Niels wants; that is only data, because the
     levels are keyed by `Key`.
   - B: move to the seven names now. This needs a data migration that renames and adds rows, plus a mapping for
     workers who already have a role, and a level for each new name.

   Recommendation: A, with the final names asked of Niels. Visible: only for B (the Rolle dropdown).
2. **Which properties a role sees.**
   - A: only the properties the worker is on (live `PropertyWorkers`), like Leder and the app.
   - B: Top sees every property, and Drift its own.

   A keeps one rule and leaves access under the admin's existing property ticks. B saves the admin from adding an
   Ejer to every property. Recommendation: A. Visible: no (same screens, different properties listed).
3. **How a role reaches the web.**
   - A: only workers who already have a web login. A plugin-managed group "Compliance (ny) adgang" puts the menu
     entry in front of them.
   - B: a leading role creates a web login automatically.
   - C: the admin adds the group by hand in the host's security groups.

   A grants nothing beyond what the admin already gave (a login) plus the switch. B creates accounts silently. C is
   error-prone and invisible in Compliance (ny). Recommendation: A. Visible: yes (the menu entry for those logins).
4. **Turning rights on.**
   - A: a per-tenant switch, off by default, with a preview of who gains what.
   - B: rights take effect as soon as a role is set.

   B breaks the no-change rule for tenants who set roles in R9/N6 already. Recommendation: A. Visible: yes (the
   switch and the preview dialog).
5. **Leder and role.**
   - A: keep them separate in v1, so Leder still drives Adhoc and Arkiv management and the role drives Compliance
     (ny).
   - B: a Drift or Top role also counts as Leder.
   - C: convert Leder flags into roles.

   B and C change Adhoc and Arkiv rights for existing workers, which is the no-change rule again. A leaves two
   concepts that an admin must keep in step. Recommendation: A, revisited after eBoard. Visible: no.
6. **Role standards: where and how.**
   - A: a fixed table in code. It is applied only by "Brug rollens standard" through the draft, and Opsætning shows
     "· standard"/"afviger".
   - B: Skallen's live fallback: store an own choice per function, so that no choice means the standard. This needs
     a new table, and the old page would show values the new view derives.
   - C: as A, but each tenant can edit the standards per role. This needs a new page and a table.

   Also confirm the proposed content in the matrix. Recommendation: A. Visible: yes (the "Brug rollens standard"
   button and the "· standard"/"afviger" text in Opsætning; Opret is unchanged).
7. **What Drift may own ("Egen").**
   - A: eBoard-opgave only (Niels, 12 December). The chip and creation appear with EB3, and before that Drift only
     reads and copies.
   - B: eBoard-opgave and Logbog, so the chip appears now.
   - C: every type.

   B and C let operations management create checklists outside top management's control, which goes against
   Niels's rule. Recommendation: A. Visible: yes (the chip, the disabled type cards and the lock tooltip).
8. **Who edits an Egen template.**
   - A: any Drift or Top user (Skallen: "Kan rettes af driftsledelsen").
   - B: only its creator, plus Top.

   A matches the mock. B protects one leader's work from another (it uses `OwnerUserId`). Recommendation: A. Visible: no.
9. **What unticking Compliance on a worker means (M6, deferred "with the role rights").**
   - A: defer again and keep it read-only.
   - B: unticked means the worker cannot be picked for controls, enforced on the server.
   - C: the app also hides controls and logbooks.

   B and C collide with the group-based rollout and the coverage rule, and C needs an app release.
   Recommendation: A. Visible: no for A, yes for B and C.
10. **Admin-only pages for Top.** In the proposal, Program, Områder, Ejendomme and Medarbejdere stay admin-only.
    - A: keep them admin-only.
    - B: Top also gets Program and rollouts on its properties.

    B is a bigger scope, because the rollouts and the calendar would need property scoping. Recommendation: A.
    Visible: yes for B (more tabs for Top).

## Release order

R17a needs no base change and ships first, once René settles points 1 and 6. The base release
(`ControlTemplate.OwnerKind`, `OwnerUserId`) and its cascade come before R17b. R17c comes last.
