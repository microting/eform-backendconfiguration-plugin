# Templates: design (Compliance part 2 of 6)

Date: 2026-12-16
Status: draft for review

"Today" claims were checked against: this repository at `0dfa7e649` (stable), eform-sdk and
eform-backendconfiguration-base at origin/master (2026-12-15), eform-angular-frontend at origin/stable
(`d663fe852`), eFormApi.BasePn at origin/master and flutter-eform at origin/master. Paths without a
repository name are in this repository, under `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`.

## Intent

Part 1 put a frequency on each SDK field. Part 2 gives the new Compliance module its first screen: a page
"Skabeloner" where an administrator keeps control templates in folders, gives each template a type, builds its
fields with frequency, unit, limits and conditions, sees it as the app will show it, and gets the texts
translated. Microting ships its own locked templates with each release.

A template is an ordinary SDK form (`CheckList` with `Field`s) plus one row that says where it lies and what it
is. Tasks, answers, reading and reports keep working on the form as today. No second engine, no second set of
field tables.

The module starts here, so this part also brings the per-tenant switch. It is off for every tenant, and with it
off nothing is different: no menu entry, no template rows, no startup work, no changed endpoint.

## Goals

1. A per-tenant switch, off by default, that gates everything in parts 2 to 5.
2. A menu entry "Compliance (ny)", visible only to administrators from the moment it exists.
3. Folders, types and templates on the page "Skabeloner".
4. An editor that sets type, text, required, options, unit, limits, frequency and conditions per field.
5. Microting's locked templates reach every tenant with the switch on, and are updated in place by new releases
   without touching any answer.
6. Texts translated automatically, and a preview as the app shows the form.

## Non-goals

- Using a template on a task, control sets and rollout (part 3). In part 2 a template is not deployed anywhere.
- Running the conditions, sending unit and limits to the app, signature, SOP and info fields in the app (part 4).
- Draft and publish versions of a tenant's own templates (see open question 2).
- Shared lists ("Fælles lister") and the app's "Hændelser" from card #5559.
- The SOP library from card #5505.

**Anti-goals.** Part 2 must not change the existing "Compliance" entry or page, the host's form editor, the
host's "Mine eForms" list, the forms seeded at startup, the app, or any existing form. It does not let a tenant
turn an existing eForm into a template: that form may already be in use by tasks.

**It has failed if** a tenant with the switch off can see, or find in the menu editor, anything new; if a
non-administrator ever sees "Compliance (ny)"; or if a locked template update changes or hides an answer.

## Constraints

- The binding rule: "At no time should any existing tenant experience any changes in what they already are
  using." Every new path checks the switch first.
- Migrations only in eform-backendconfiguration-base (part 2 has none in eform-sdk), and only
  `CreateTable`/`CreateIndex`. No existing column or row changes.
- Existing tests are not edited. A recorded test that has to change is a stop.
- Part 1's rule holds: no field gets a frequency until every host that opens forms runs the SDK with frequencies.
  The switch is turned on for a tenant only after that.
- English identifiers, Danish UI text. Playwright follows this repository's `CLAUDE.md` (bounded waits, no
  retries).

## Today

| Topic | What the code does |
|---|---|
| Menu list | `GetNavigationMenu` (`EformBackendConfigurationPlugin.cs:1088`) returns one fixed list. `SeedDatabase` hands it to `PluginMenuSyncService.Run` at every startup (`:2544`), which adds any entry whose `MenuTemplate` the tenant has never had (`Services/PluginMenuSyncService/PluginMenuSyncService.cs:84-122`). The host also adds a missing `MenuTemplate` for every listed entry at startup (eform-angular-frontend `eFormAPI.Web/Services/PluginsManagementService.cs:214-265`), and enabling the plugin loads the whole list. So anything in the list reaches every tenant |
| "Compliance" entry | `EformBackendConfigurationPlugin.cs:2149-2235`: E2EId `backend-configuration-pn-compliance-report`, link `/plugins/backend-configuration-pn/compliance-report`, position 13, no permissions |
| Admin only menu | The host shows a row without security groups to every user (eform-angular-frontend `Services/MenuService.cs:716-736`) and skips the filter for admins (`:95`). The host gives every menu row security group 1 in `MigrateDb`, which runs before the menu load at the NEXT startup (`eFormAPI.Web/Program.cs:85-86`, `:196-216`). `ApplyAdminOnlyOnce` (`PluginMenuSyncService.cs:207-254`) adds "eForm admins" only once a row exists, so on a fresh install the notifications entry is open to all until the next boot (`:236-239`) |
| Per-tenant flags | Rows `BackendConfigurationSettings:<Name>` in `PluginConfigurationValues`, read with a safe default and never seeded (`Services/BackendConfigurationAdhocService/Access/AdhocSettings.cs:16`, `:57`); written with an upsert, because `IPluginDbOptions.UpdateDb` cannot reach them (`Controllers/AppVersionPolicyController.cs:66-70`). A duplicate row takes the plugin down (`PluginMenuSyncService.cs:46`, `:252-256`) |
| Admin gates | Controller: `[Authorize(Roles = EformRole.Admin)]` (`Controllers/NotificationLogController.cs:16`). Route: `IsAdminGuard` (`eform-client/.../backend-configuration-pn.routing.ts:250-251`). Filter: `AdhocAccessFilter` (`Controllers/AdhocAccessFilter.cs`) |
| Menu editor | The host's menu editor lists every `MenuTemplate` with a link of an enabled plugin (eform-angular-frontend `Services/MenuService.cs:146-147`). The template is the sync's "offered once" marker (`PluginMenuSyncService.cs:42-47`) |
| Form pickers | `core.TemplateItemReadAll` returns every top-level form and does not filter `IsHidden` (eform-sdk `SqlController.cs:421-466`). The host's pickers use it (eform-angular-frontend `Services/Security/EformGroupService.cs:72`, `:219`, `Services/EFormService.cs:395`). The plugin's Angular pickers (task wizard, area rules, calendar, task list) instead call the host's `templates/index`, which hides `IsHidden` forms (`Services/EFormService.cs:98`) |
| Forms | One list with tags in the host. The list hides `IsHidden` forms (eform-angular-frontend `Services/EFormService.cs:98`); the edit action needs `!isLocked && isEditable` (`eforms-page.component.html:203-215`). eform-sdk `CheckList.cs:98` `OriginalId`, `:118-122` `IsLocked`, `IsEditable`, `IsHidden` |
| Number fields | eform-sdk `Field.cs:68-76`: `UnitName`, `MinValue`, `MaxValue`, `MaxLength`, `DecimalCount`. Part 1 added `FrequencyUnit` and `FrequencyEvery` (`:110-112`). The app contract has no unit or limits (`Protos/events.proto:455-477`) |
| Host editor | `UpdateVisualTemplate` (eform-angular-frontend `Services/Eform/EFormVisualEditorService.cs:262`) calls `UpdateFields` (`:570`), which loads the tracked `Field` (`:575`), assigns the properties it knows (`:586-606`) and saves (`:788`). It never assigns `FrequencyUnit`/`FrequencyEvery`, so **it keeps a frequency it doesn't know**. Delete is a soft delete (`:895`), and new fields get no frequency (`:1218`), which is "always" |
| Fixed forms | `SeedEForms` (`EformBackendConfigurationPlugin.cs:360`, called at `:324`) creates a form only if no form has its `OriginalId` (`:451-454`). If one exists it rewrites flags only (`:473-499`). Fields are never updated |
| Reading a form | `SqlController.SubChecks` (eform-sdk `Infrastructure/SqlController.cs:1718`) skips removed fields for every case, completed ones too (`:1764-1767`), and needs a translation row per language (`:1743`, `:1847`: `FirstAsync`) |
| Translation | `TaskTranslationFiller.FillMissingAsync` (`Services/TaskTranslation/TaskTranslationFiller.cs:66`) resolves the host's `ITranslationService` (eFormApi.BasePn `Abstractions/Translation/ITranslationService.cs:16`) per call (`:372`), caps failures at two. The host's `TranslationService.TranslateText` (eform-angular-frontend `Services/TranslationService.cs:34`) has a CI sentinel key that returns `[xx] text` |
| App fields | flutter-eform `packages/microting_mobile/lib/features/events/presentation/widgets/form_fields_block.dart`: renders Text, Number, CheckBox, SingleSelect, MultiSelect, Date, Comment, Picture (`:213-258`). `None` (info text) is treated as layout and **not shown at all** (`:180-183`). Signature, ShowPdf and the rest show "unsupported" (`:268`) |
| App mapping | `EventsGrpcService.MapToFormField` (`Services/GrpcServices/EventsGrpcService.cs:641`) turns a read form into the app's `FormField` |

## Approaches

### Where the switch lives

| | A. Plugin flag row (chosen) | B. Base settings table | C. Host or SDK setting |
|---|---|---|---|
| How | `PluginConfigurationValues` row `BackendConfigurationSettings:ComplianceModuleEnabled` | New table `ComplianceModuleSettings` with one row | A host feature flag or SDK `Settings` value |
| For | The pattern Adhoc uses; no migration; missing row = off | Typed, versioned | One place for all plugins |
| Against | Must never be inserted twice | A migration and an empty table on every tenant for one bool | Changes the host or SDK for one module; wider blast radius |

### Template: wrapper table or columns on CheckList

| | A. Wrapper table in the base (chosen) | B. Columns on SDK `CheckList` | C. SDK folders and tags |
|---|---|---|---|
| How | `ControlTemplate` row points at `CheckList.Id`; `ControlFolder` is the tree | `TemplateType`, `ControlFolderId` on `CheckList` | Tags as types, SDK `Folders` as the tree |
| For | Owned by the module; nothing in the SDK form changes; switch-off tenants have no rows | One query, no cross-database join | No new tables |
| Against | Two databases: no foreign key, names read from the SDK in a batch | Every host's SDK gets module columns; `CheckList.FolderName` already exists and means something else | SDK folders are the app's device folders, and tags show in "Mine eForms": both visible to existing users |

### Updating a locked template

| | A. In place, by field key (chosen) | B. New CheckList per version | C. Install once (today) |
|---|---|---|---|
| How | Each shipped field has a stable key, stored in `ControlTemplateFields.FieldKey`. A new version updates the same rows; `Field.Update` writes `FieldVersion` | Each version is a new form; `ControlTemplate` moves to it | `SeedEForms` style |
| For | Answers keep their field ids; tasks keep their form; part 1 reads the frequency in force per date from `FieldVersions`, so cycles carry on | Old cases keep their exact old texts | Nothing new |
| Against | Old cases show the new label, as with any edit today. Keeping old labels on old answers is R8 (part 4) | Every task must be moved to the new form; reports span forms; part 1's cycles restart, so a 12-month field is due at once | Does not meet T5 |

Rules for A: a field's type never changes under the same key (a different question gets a new key; a test
fails the build otherwise). A field dropped from a version is never removed: `SubChecks` hides removed fields
from completed cases too, so their answers would vanish from view. How it is retired is in section 5.

### The editor

| | A. New editor in the plugin (chosen) | B. Extend the host's editor | C. Copy the host's editor |
|---|---|---|---|
| How | Standalone components on the new page; reuses the host's field type enum and translation pipe only | Inputs for frequency, limits and rules on the host components | Fork into the plugin and change it |
| For | The host is untouched; built for 8 field types, frequency and conditions; preview side by side | One editor | Fast start |
| Against | A second editor to maintain | Changes the host editor every tenant uses: breaks the binding rule | Copies 1,800 lines of service and its faults; drifts |

## Design

### 1. The switch (S1, S2)

- `ComplianceModuleSwitch.IsEnabledAsync(BackendConfigurationPnDbContext)` *(our call: name)*: true only for a
  live row with value `true`. Missing, removed or unparsable is off. Read per request (one indexed query).
- `PUT .../compliance-module/status` with `[FirstUserOnly]`. No screen sets it in part 2.
  - On: one statement that inserts the row with `true` unless a row exists, as `WriteMarker` does
    (`PluginMenuSyncService.cs:257`), followed by a single-statement `UPDATE ... SET Value = 'true'` for an
    existing row. `WriteMarker` itself only inserts `true`, so it can't be reused as is.
  - Off: a single-statement `UPDATE ... SET Value = 'false'`. Never an insert, so a missing row stays missing.
- Turning it **on**, in the same request: create the menu entry (section 2), write the flag, run the
  locked-template publisher (section 5).
- Turning it **off** *(our call)*: delete the entry's `MenuItem` **and** `MenuTemplate` rows, then write the
  flag. Without the template the host's menu editor shows nothing (`MenuService.cs:146-147`); because
  `GetNavigationMenu` is gated, neither the sync nor the host's template pass offers the entry again while it is
  off. If deleting the rows fails, the flag stays on and the request reports the error; if the flag write fails
  after the delete, the request reports the error and a repeated off completes it. Templates and folders stay
  and come back when the switch is turned on again.
- `ComplianceModuleFilter` (`IAsyncActionFilter`) on every new controller answers 404 while off. Every new
  controller also has `[Authorize(Roles = EformRole.Admin)]`. `GET .../compliance-module/status` is the only
  new action without the filter; it returns `{ enabled: false }`.
- Angular: `complianceModuleGuard` (functional `CanActivateFn`) on the new route, after `IsAdminGuard`;
  off redirects to the start page.
- No new background job. The startup step in section 5 returns before any other query when the switch is off.

### 2. The menu entry (S3)

- `GetNavigationMenu(serviceProvider)` reads the switch through the provider and appends "Compliance (ny)" only
  when it is on. `SeedDatabase` calls an internal `BuildNavigationMenu(bool complianceModuleOn)` with the flag
  it reads from its own context, because it passes no provider today (`:2544`). *(Our call:)* both read with a
  safe default: any exception counts as off.
  With it off the list is identical to today's, so neither the sync nor the host's template pass writes a row.
- Entry: link, E2EId `backend-configuration-pn-compliance-module`, link
  `/plugins/backend-configuration-pn/compliance-module/templates`, at the end of the root menu. Names: da
  "Compliance (ny)", en "Compliance (new)", de "Compliance (neu)", uk "Відповідність (нова)". The existing
  "Compliance" entry is not touched.
- **The trap.** The switch-on request creates the `MenuTemplate`, the `MenuItem` and its `MenuItemSecurityGroup`
  ("eForm admins") in one transaction, through a new `PluginMenuSyncService.EnsureAdminOnlyLink`. The row never
  exists without its group, so the next-startup fix-ups (`Program.cs:196-216`, `ApplyAdminOnlyOnce`) are never
  needed. If the tenant has no "eForm admins" group the request fails and the flag is not written.
- `EnsureAdminOnlyLink` reuses a `MenuTemplate` that already exists (the template is the "offered once" marker,
  `PluginMenuSyncService.cs:42-47`, so `Run` would skip it), and creates the `MenuItem` and its group whenever
  the item is missing, also when the template is there. A template can exist when an earlier off failed halfway,
  or when the host's template pass ran while the switch was on.
- The entry is a single link; parts 3 and 4 add tabs ("Program", "Planlægning", "Status") on the page.

### 3. Data

*(Our call:)* everything new lives in **eform-backendconfiguration-base**, so part 2 has no SDK schema change.
Ids of SDK rows (`CheckListId`, `FieldId`, `FieldOptionId`) are loose keys without a foreign key, because the
SDK is another database. One migration, `AddControlTemplates`:

- `ControlFolders` and `ControlFolderVersions`: `Name` (varchar 250), `ParentId` (int, null, self FK),
  `SortOrder` (int), `IsLocked` (bool), `SourceKey` (varchar 100, null, unique), plus the `PnBase` columns.
  Shaped like `AdhocFolder`.
- `ControlTemplates` and `ControlTemplateVersions`: `CheckListId` (int), `ControlFolderId` (int, null, FK),
  `Type` (int), `IsLocked` (bool), `SourceKey` (varchar 100, null, unique), `SourceVersion` (int, null),
  `SourceTemplateId` (int, null: the template a copy was made from), `PublishClaimedAt` (datetime, null), plus
  the `PnBase` columns. Index on `CheckListId`. *(Our call:)* `CheckListId = 0` while a template is being
  created, and every list and lookup excludes 0.
- `ControlTemplateFields` and versions: `ControlTemplateId` (int, FK), `FieldId` (int), `FieldKey`
  (varchar 100), `SourceFieldKey` (varchar 100, null: the field in the source template of a copy),
  `RetiredInVersion` (int, null), plus `PnBase`. Unique (`ControlTemplateId`, `FieldKey`).
- `FieldRules` and `FieldRuleVersions` (with `FieldRuleId`): `FieldId` (int), `Condition` (int),
  `ConditionValue` (varchar 255, null), `Action` (int), `ActionValue` (varchar 255, null), `DisplayIndex` (int),
  plus `PnBase`. Index on `FieldId`.
- `ControlTranslationEdits` and versions: `ControlTemplateId` (int, FK), `LanguageId` (int), `TextKind` (int:
  template name, template description, field label, field description, option text), `SubjectId` (int: the
  `CheckListId`, `FieldId` or `FieldOptionId`), plus `PnBase`. Unique on all four. A live row is the "manually
  edited" marker for that text in that language *(our call)*.
- Enums, in the base's constants namespace (not the entities one: `PnBase.MapVersion` skips those types, as
  part 1 found): `ControlTemplateType { ScheduledControl = 1, Logbook = 2, BoardTask = 3 }` ("Planlagt
  kontrol", "Logbog", "eBoard-opgave" in the roadmap mockup; only `ScheduledControl` can be created in part 2),
  `FieldRuleCondition { Equals = 1, NotEquals = 2, BelowMin = 3, AboveMax = 4, OutsideLimits = 5 }`,
  `FieldRuleAction { RequirePhoto = 1, RequireComment = 2, CreateFollowUp = 3, SendReminder = 4 }`,
  `ControlTextKind`. `ConditionValue` holds an option key or an invariant number; `ActionValue` holds days.
- Rules are stored only. Nothing reads them in part 2; they run from part 4 (Q8: in the current app).
- The template's name and texts live only in the SDK (`CheckListTranslations`), never copied.

A template's form is a parent `CheckList` with one child page, as the host's editor creates
(`EFormVisualEditorService.cs:176-204`), with `IsHidden = true` so it stays out of "Mine eForms", and for
locked templates `IsLocked = true`, `IsEditable = false`.

**Form pickers** *(our call)*. The SDK's form list does not filter `IsHidden` (`SqlController.cs:421-466`),
so the host's pickers (`EformGroupService.cs:72`, `:219`, `EFormService.cs:395`) show template forms. In part 2
this is accepted, and only for tenants with the switch on: they are pilot tenants that chose the module.
Switched-off tenants have no template rows, so every picker returns exactly what it returns today.

- Each template form gets the existing SDK tag "Compliance (ny)" (a `Tag` and a `Tagging` row, created when the
  switch is turned on), so it is easy to spot. Tags already exist: no schema change, no SDK release.
- The plugin's own pickers (task wizard, report pickers and every other form list in this plugin) leave out
  every `CheckListId` in `ControlTemplates`.
- Follow-up: hiding them from the host's pickers needs a change to the host or the SDK, outside part 2.

### 4. Service and editor (T1 to T4, T8)

- `ComplianceTemplateService` writes SDK rows through the SDK entities (`Create`/`Update`, so versions are
  written), as the host's editor does. One page per template in part 2.
- Field types offered: exactly the eight the app renders (`form_fields_block.dart:213-258`). Signature, ShowPdf
  and info text ("None", which the app hides) are not offered until part 4 (T8). The server refuses others.
- Frequency ("Vis feltet"): Altid (null), Hver uge, Hver 2./3./4. uge, Hver måned, Hver 3./6./12. måned,
  Aldrig. These are the values part 1 supports.
- Number: unit, minimum, maximum, decimals, into the existing columns (T3).
- Conditions ("Betingelser"): per field, a list of "if the answer is X / is not X / below the minimum / above
  the maximum / outside the limits, then require a photo / require a comment / create a follow-up in N days /
  send a reminder in N days". Validation *(our call)*: `Equals` and `NotEquals` only on CheckBox, SingleSelect
  and MultiSelect; the limit conditions only on Number; days 1 to 365.
- Locked templates are read-only; `PUT` answers 409. Tenants cannot rename locked folders, and locked templates
  cannot be moved *(our call)*.
- "Kopiér til egen" makes an editable copy in a tenant folder: a new form, `SourceTemplateId` set, fresh field
  keys, and each field's `SourceFieldKey` set, so part 3 can line copies up with their source *(our call)*. No
  later release touches a copy.
- Delete is soft (`ControlTemplate` and the form). Part 3 adds "in use" checks.

### 5. Microting's locked templates (T5, Q2: with each release)

- Shipped as embedded JSON in `Resources/ComplianceTemplates/`, one file per template: `key`, `version`, folder
  path, type, Danish (and optionally English) texts, and fields with `key`, type, required, options with keys,
  unit, limits, frequency and conditions.
- `LockedTemplatePublisher` runs when the switch is turned on and at each startup in `Configure`, wrapped like
  the other startup steps (`EformBackendConfigurationPlugin.cs:1018-1026`). Off: one flag read and return. On:
  one query compares shipped `version` with `SourceVersion` and does nothing when all are current.
- New template: insert the `ControlTemplate` with `SourceKey` and `CheckListId = 0` first (the unique index
  stops a second pod), then create the form, then set `CheckListId`. Locked folders are matched by `SourceKey`
  the same way *(our call)*.
- A locked template whose row was soft-deleted is revived, with its form, when it is published again, never
  inserted twice *(our call)*.
- Newer version: claim the row with `UPDATE ... SET PublishClaimedAt = now WHERE Id = @id AND
  (PublishClaimedAt IS NULL OR PublishClaimedAt < now - 10 min)`; only the pod that updated a row goes on. Then,
  field by field, by `ControlTemplateFields.FieldKey`: update texts, required, options, unit, limits and
  frequency; create new keys; mark dropped keys retired; replace rules. Write `SourceVersion` last and clear the
  claim. Each step is idempotent, so a crash halfway is finished by the next start.
- Never touched: `FieldValues`, `Cases`, the form's id, tasks, and any copy.
- **Old answers keep their old labels** only from R8 (part 4). Until part 4, locked updates ship only to the
  pilot tenant: the switch is on nowhere else.

**Retiring a field** *(our call)*. Retirement with frequency "never" is allowed only after an audit of every
reader that ignores frequency. The plan's first task does that audit:

1. Hosts and services on an SDK without frequencies (the host, eform-debian-service, other plugins' hosts).
2. `SqlController.CheckRead` for cases without `CaseExcludedField` rows: part 1 writes them only for tasks with
   compliance on and without cloud deploy.
3. App versions before part 4.
4. The PDF, Word and Excel exporters: `ComplianceReportEformProjector`, `BackendConfigurationReportService`,
   the host's case PDF and Docx exports, and the SDK's `FieldValueReadList` and `CaseUpdateFieldValues`.

Until the audit passes, a retired field stays on new rounds with its old frequency (`RetiredInVersion` set, the
field itself unchanged), and only the editor marks it "udgået".

### 6. Translation (T6)

- On every save, and by the publisher: name, description, field labels, field descriptions and option texts in
  Danish are translated into every other active SDK language.
- A text with a live `ControlTranslationEdits` row (the user edited it in that language) is never overwritten,
  also not by a later Danish change *(our call)*. Saving a text in a non-Danish language writes the marker.
- `TemplateTranslationFiller`, modelled on `TaskTranslationFiller` (same optional `ITranslationService`, same
  cache per text and target, same stop after two failures). `TaskTranslationFiller` is not changed.
- Every active language always gets a row, with the Danish text when translation fails, because reading a form
  needs one per language (`SqlController.cs:1743`, `:1847`).

### 7. Preview (T7)

`GET .../templates/{id}/preview?languageId=` reads the form with `Core.TemplateRead` and maps it with the same
code the app gets (`EventsGrpcService.MapToFormField`, made `internal static`, unchanged), plus unit and limits
for the label ("Vandmåler aflæst (m³)"). It shows only the saved state *(our call)*: unsaved edits appear
after "Gem". The web draws it as a phone with the app's card per field type.

## API

All under `api/backend-configuration-pn/compliance-module`, admin only, 404 while the switch is off except
`GET status`.

| Method and path | Does |
|---|---|
| `GET status` / `PUT status` | Read / set the switch (`PUT` first user only) |
| `GET folders` | Tree with template counts |
| `POST folders`, `PUT folders/{id}`, `DELETE folders/{id}` | Create, rename or move, delete when empty. Locked folders refuse rename, move and delete |
| `GET templates?folderId&type&search` | List: type, name, first fields, folder, field count, locked |
| `GET templates/{id}` | Editor model: texts per language, fields with frequency, unit, limits, options and rules |
| `POST templates` | New template (name, type, folder) |
| `PUT templates/{id}` | Save the editor model; translates; 409 when locked or when moving a locked template |
| `POST templates/{id}/copy` | Editable copy into a folder, with fresh field keys, `SourceTemplateId` and `SourceFieldKey` |
| `DELETE templates/{id}` | Soft delete; locked refuse |
| `GET templates/{id}/preview?languageId` | The saved form as a `FormField` list, as the app gets it |
| `GET field-types` | The eight offered types |

## UI

**Skabeloner** (`compliance-module/templates`):

```
Compliance (ny) › Skabeloner                                  [+ Ny tjekliste]
[Alle] [Planlagt kontrol] [Logbog] [eBoard-opgave]   Søg [__________]
┌ Mapper ─────────────┐  Type              Skabelon                 Mappe          Felter
│ Alle skabeloner  28 │  Planlagt kontrol  Fodersystem              Kontrolplan 🔒   6
│ ▸ Miljøtilsyn    16 │                    Doseringer kontrolleret…
│   ▸ Kontrolplan   8 │  Planlagt kontrol  Vandsystem               Kontrolplan 🔒   3
│ ▸ Egne            4 │  Planlagt kontrol  Ugetjek stald            Egne             5
│ [+ Ny mappe]        │                                        row menu: Redigér · Kopiér til egen · Slet
└─────────────────────┘
```

**Redigér skabelon** (`compliance-module/templates/:id`):

```
Skabeloner › Vandsystem                    Sprog [Dansk ▾]   [Annuller] [Gem]
┌ Skabelon ─────────────────────────────┐ ┌ Sådan ser den ud i appen ┐
│ Navn [Vandsystem]  Type [Planlagt…▾]  │ │ ☐ Drikkenipler virker     │
│ Mappe [Kontrolplan ▾]                 │ │ Vandmåler aflæst (m³) [ ] │
│ ≡ Drikkenipler virker  Ja/Nej  Altid  │ │ ☐ Ingen utætheder         │
│ ≡ Vandmåler aflæst     Tal     1 md.  │ └───────────────────────────┘
│   Felttype [Tal]  Enhed [m³]  Min [0]  Maks [300]  Vis feltet [Hver måned ▾]
│   Betingelser: Over maks → [Kræv kommentar] [Opfølgning om 3 dage]  [+ Betingelse]
│ [+ Felt]                              │
└───────────────────────────────────────┘
```

A locked template opens read-only with "Microting-skabelon, kan ikke redigeres" and the button "Kopiér til egen".

## Cards #5559 and #5505

- **#5559 Egne skabeloner** wants tenant-built templates for "hændelser", a field editor with live phone preview,
  machine translation, shared lists, draft/publish, who-and-where, follow-up and a report. Part 2 is its
  foundation: the same `ControlTemplate` (type `Logbook`), folders, editor, translation and preview. Proposal:
  #5559 is rescoped to what is left (shared lists, publish lifecycle if still wanted, the app's Hændelser,
  follow-up, report) and is blocked by P2; it must not build its own template tables.
- **#5505 Compliance SOP** wants an SOP library with versions, SOP in calendar tasks, app and report. Part 2
  builds none of it. Proposal: part 4's SOP field (T8) points at #5505's library, so #5505's library comes
  before part 4's SOP field, and #5505 drops any template editor of its own.

## Order and release

0. Plugin: the reader audit for retiring a field (section 5).
1. eform-backendconfiguration-base: `ControlFolders`, `ControlTemplates`, `ControlTemplateFields`, `FieldRules`,
   `ControlTranslationEdits`, release. No SDK release: part 2 changes nothing in eform-sdk.
2. Plugin: switch, filter, guard, menu entry (one pull request, with the baseline tests).
3. Plugin: folders, templates, editor, translation, preview, the "Compliance (ny)" tag, and the exclusion in
   the plugin's own pickers.
4. Plugin: locked-template publisher and the first shipped templates.

Part 1's plugin work is merged before step 2. The switch is turned on for the pilot tenant only after step 4 and
after every host that opens forms runs the SDK with frequencies. Until part 4 it stays on the pilot only.

## Tests

- **SDK:** no schema change; the recorded `CheckRead` tests pass unchanged against the new plugin.
- **Base:** create and update copy every column to the version tables, `FieldRule.Condition` and `Action`
  included; the migration keeps existing rows (as `FieldCycleMigrationUTest`); a second `SourceKey`, a second
  (`ControlTemplateId`, `FieldKey`) and a second translation marker are refused.
- **Unit:** the switch reads off for a missing, removed, `"false"` and garbage row; `BuildNavigationMenu(false)`
  serialises equal to a recording of today's `GetNavigationMenu(null)`, and `(true)` adds exactly one entry;
  every shipped template uses only the eight types, unique keys, and keeps each key's type against a recorded
  key→type list; rule validation (`Equals`/`NotEquals` only on CheckBox and the select types, limits only on
  Number, days 1 to 365); `SeedDatabase`'s flag read counts an exception as off; the translation filler's
  failure cap and that it never overwrites a marked text.
- **Integration (Testcontainers), switch off (baseline):** every new action answers 404 and `GET status` false;
  after `SeedDatabase` and a host-style template pass no `MenuTemplate` or `MenuItem` has the new E2EId; no
  `ControlFolders`, `ControlTemplates` or new `CheckLists`; the startup publisher makes no SDK query; every form
  picker (host, task wizard, reports) returns the same list as before; existing `PluginMenuSyncServiceTests`
  pass unchanged.
- **Integration, switch on:** the request creates the entry with the "eForm admins" group in the same
  transaction, before any restart; off deletes the `MenuItem` and the `MenuTemplate` and a later startup sync
  adds neither; on again with a leftover template reuses it and creates the item with its group; on, off, on
  leaves one flag row; failure: if deleting the menu rows fails the flag stays on and the call errors, and if the
  flag write fails after the delete a repeated off completes it; a tenant without the group gets an error and
  stays off; template forms carry the "Compliance (ny)" tag and are in none of the plugin's pickers; the publisher creates templates once with two concurrent
  runs, matches locked folders by `SourceKey`, and revives a soft-deleted locked template instead of inserting;
  a version 2 with a new, a changed and a dropped field keeps every `FieldValue`, the form id and the field ids,
  writes `FieldVersions`, and keeps the dropped field on new rounds with its old frequency, marked retired;
  locked `PUT` and moving a locked template give 409; a copy has fresh keys with `SourceFieldKey` and is not
  updated by a later version; preview equals `EventsGrpcService`'s fields for a case of the same saved form.
- **Jest:** the guard redirects when off; the editor offers eight types and part 1's frequency values; the
  conditions section; the preview draws each type; locked mode is read-only.
- **Playwright** (CI): with the switch off, the menu has no "Compliance (ny)", "Compliance" keeps its name,
  link and place, the new URL redirects, and "Mine eForms" shows the same rows. With it on (set by API in
  setup), an admin sees the entry and a non-admin does not, without a restart; build a template with a folder,
  frequency, unit, limits and a condition; translation through the CI sentinel key; preview; a frequency set in
  the new editor survives a save in the host's editor opened by URL.
- **App:** one run with the current app: a case of a template's form on a test device shows all eight types and
  no "unsupported".

## Risks to existing tenants

| Risk | Mitigation |
|---|---|
| The new entry reaches every tenant through the menu sync or the host's template pass | Listed only when the switch is on; baseline test |
| A non-admin sees the entry until the next startup | Row, template and group created together at switch-on; test without restart |
| The existing "Compliance" entry moves or changes | Menu with the switch off equals a recording of today's |
| The base migration changes existing data | `CreateTable`/`CreateIndex` only, no SDK schema change; migration test on a database with rows |
| A second flag row takes the plugin down | One-statement insert; off-on-off test |
| Startup gets slower or fails | Off: one flag read. On: one version check; wrapped, logged to Sentry |
| Template forms appear in "Mine eForms" | `IsHidden = true`; only on switch-on tenants anyway |
| Template forms appear in existing form pickers (`TemplateItemReadAll` ignores `IsHidden`) | Switch-off tenants have no rows: baseline tests show their pickers unchanged. Switch-on (pilot) tenants see them in the host's pickers, tagged "Compliance (ny)" *(our call)*; the plugin's pickers leave them out; hiding them in the host is a follow-up needing a host or SDK change |
| The entry lingers in the menu editor after switch-off | `MenuItem` and `MenuTemplate` both deleted; the gated menu list stops the sync re-adding it |
| The host's editor drops a frequency | Verified it doesn't (`EFormVisualEditorService.cs:575-788`); Playwright pins it; templates are hidden from its list |
| A locked update hides or changes answers | In place by key, never remove; a retired field stays on new rounds until the reader audit passes; updates reach only the pilot until R8 in part 4; integration test |
| Shared code changes | Only `MapToFormField` visibility and the new menu builder overload; existing tests unchanged |

## Decided by René (16 December 2026)

1. **Who turns the switch on:** Microting, through the first-user-only `PUT status`. No screen in part 2; a screen comes with part 6's "switch per module".
2. **Draft and publish for a tenant's own templates:** not in part 2. Added in part 3, when a saved template starts reaching workers.
3. **First Microting template:** one pilot, "Vandsystem", to prove publishing and updating. The real library follows when its content is ready.
4. **Who may build templates:** administrators only in part 2.
