# Status, rules and reports: design (Compliance part 4 of 6)

Date: 2026-12-19
Status: approved

"Today" claims were checked against: this repository on `stable` at `099a30173` (part 3 merged),
eform-backendconfiguration-base at `8f85ef7` (part 3's tables), eform-service-backendconfiguration-plugin at the
part 3 checkout, eform-sdk at master, and flutter-eform at origin/master `aa244e95` (2026-12-17). Paths without a
repository name are in this repository, under `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`.
Base paths are under `Microting.EformBackendConfigurationBase/Infrastructure/`. App paths are under
`packages/microting_mobile/lib/`.

## Intent

Part 3 made controls: ordinary tasks with one link row each. Part 4 makes them useful to the office and to the
authorities. The office sees how far each control set has come, property by property, down to the single round. It
can register a round a worker did on paper. The conditions that part 2 stored start to run: when a worker answers,
the app asks for a photo or a comment on the spot, and the server makes an Adhoc follow-up or a reminder. Finally the
office gets one report per CHR number, and a saved report keeps itself up to date in the archive every month.

Nothing here adds a second engine. A round is still an SDK case and a `Compliance` row. A follow-up is an ordinary
Adhoc task. A reminder goes through the eForm app's existing task-reminder outbox. A report is built by today's
export pipeline and stored by today's archive. Part 4 adds new tables that say which control, round and rule each of
those belongs to.

Everything is behind part 2's per-tenant switch; with it off, nothing is different. Releases: see "Order and release".

## Goals

1. The tab "Status": per control set, done percentage, rounds not done and open follow-ups, with drill-down to the
   single round (R1, p4s3).
2. "Udfør fra kontoret": the office registers a round for a worker; both the worker and the registrar are stored
   (R2, p4s4).
3. Conditions run when a worker answers: the server checks them, and a new app asks for photo or comment on the spot
   (R5, p4s1).
4. Number fields' unit and limits, and signature, SOP and info fields, work in the app (T3, T8, p4s1).
5. An answer creates an Adhoc follow-up, with optional group and urgency, linked to its control (R6, p4s2).
6. An answer creates a reminder to the worker in the eForm app (R7, p4s2).
7. One report per CHR number with controls only, where old answers keep the field names they were given under
   (R3, R8, p4s5).
8. A saved report updates itself in the archive each month (R4, p4s6).

## Non-goals

- Roles per property (R9, step p4s7). Part 4 is admin-only, like the rest of the module; roles are decided later.
- Bulk registration from the office (the mock's alternatives G and H). Only the single-round dialog is built.
- CSV of the control report. The mock has PDF and archive only, and the matrix layout gives no CSV for free.
- "Fulgt op / ikke fulgt op" on reminders. Part 4 shows only "påmindelse <dato>"; `ControlRuleHits` keeps the
  reminder date, so it can be added later.
- Logbooks and eBoard tasks in Status (their own phase after part 3).
- Any change to today's Compliance page, its overview, its report or its export.

**Anti-goals.** Part 4 must not change what a worker sees on a form without conditions, how an old app completes a
task, what `CompleteEvent` answers an old app, today's Compliance overview numbers, the M6 follow-up endpoint, the
Adhoc app's reminders, or any file already in the archive.

**It has failed if** a tenant with the switch off sees anything different; if an app version in the field cannot
finish a task it could finish before; if a retried completion makes two follow-ups; if a failed follow-up or reminder
makes a completion fail; if an external report shows who in the office registered a round; or if a monthly update
writes over a file that is not its own.

## Constraints

- The binding rule: no existing tenant may experience any change in what they already use. Every new path checks
  `BackendConfigurationSettings:ComplianceModuleEnabled` first (`Services/ComplianceModule/ComplianceModuleSwitch.cs:18`).
- Migrations only in eform-backendconfiguration-base, only `CreateTable`/`CreateIndex`. No new column on any
  existing table, part 2 and 3 tables included. No SDK schema change, no SDK release.
- Old app versions keep working. New proto fields and enum values are optional and added with new numbers only; no
  `contract_version` bump.
- Existing tests are not edited. A recorded test that has to change is a stop.
- All projects on .NET 11. English identifiers, Danish UI text. Playwright follows this repository's `CLAUDE.md`.

## Today

| Topic | What the code does |
|---|---|
| Module gate | Every module controller is `[Authorize(Roles = EformRole.Admin)]` with `ComplianceModuleFilter` (404 while off), e.g. `Controllers/CompliancePlanningController.cs:15-17`. Angular: tabs `'templates' \| 'program' \| 'planning'` (`eform-client/.../compliance-module/components/module-tabs/module-tabs.component.ts:8`), routes in `compliance-module.routing.ts:13-26`, parent guard `AuthGuard, IsAdminGuard, complianceModuleGuard` |
| Control and state | One `ControlTaskLink` per task (base `Data/Entities/ControlTaskLink.cs`). The current control is the highest `Generation` per template, place and part (`Services/CompliancePlanning/CompliancePlanningService.cs:64-65`); own points follow the main control (`:291-302`). The shown state comes from `ControlEffectiveStateReader.Read` (`Services/CompliancePlanning/ControlEffectiveStateReader.cs:15-26`), not from the stored state |
| Round to control | No direct column. `Compliance.PlanningId` = `AreaRulePlanning.ItemPlanningId` = `ControlTaskLink.ItemPlanningId`; the report service joins this way (`Services/BackendConfigurationComplianceReportService/BackendConfigurationComplianceReportService.cs:460`, `:641`) |
| Percentage today | `Overview` (`:1367`) runs the shared `BuildCandidateSet` (`:410`), then the pure `Aggregate` (`:1462`). Done = SDK case `Status == 100` (`:582-585`), including a case done by another worker (#1371, `:587-608`). Due = dated before today, or today and done (`:1503-1514`). A round done late is due and done, so late already counts as done. A completed round is placed in the window by its done date (`:625`). `Percent` rounds away from zero (`:1585`). `CandidateFilter` (`:2062`) has no planning filter |
| Done date | `Cases.DoneAt` is the user-editable done date, not the server's completion time: `CompleteEvent` sets `DoneAt` and `DoneAtUserModifiable` to the same chosen date (`Services/GrpcServices/EventsGrpcService.cs:1944-1945`), and so does the office `Update` (`Services/BackendConfigurationCompliancesService/BackendConfigurationCompliancesService.cs:488-489`) |
| Office completion today | `PUT compliances/cases` and `cases/calendar` (`Controllers/CompliancesController.cs:92-113`), `[Authorize]` only. `Update` (`BackendConfigurationCompliancesService.cs:313`) soft-deletes the `Compliance` row (`:462`), updates the case and sets `foundCase.SiteId = model.SiteId` (`:504`). It loads the logged-in user (`:319`) and stores it nowhere |
| Follow-ups | `CreateFollowUp` (`Services/BackendConfigurationAdhocService/BackendConfigurationAdhocService.FollowUp.cs:24`, interface `IBackendConfigurationAdhocService.cs:68`) checks `SourceRef` (`:125`) under a named lock, with no unique index (`:175-176`), and inserts an Adhoc task "Til fordeling" with creator "Kontrol i AppM6" (`:140-171`, `AdhocFollowUp.cs:17`). The model has no group, urgency, assignee or deadline (`Infrastructure/Models/Adhoc/AdhocFollowUpModels.cs:12-24`), but the task has `Urgent`, `DeadlineDate` and group rows (base `AdhocTaskEntity.cs:41`, `:115`; `AdhocTaskGroupAssignment.cs:30-37`). Its only caller is the external M6 module over `POST adhoc/admin/follow-ups` (`Controllers/AdhocController.cs:477-482`) |
| Reminders | `AdhocReminderJob` pushes only to the separate Adhoc app (eform-service-backendconfiguration-plugin `Scheduler/Jobs/AdhocReminderJob.cs:70`, `:117`). The eForm app's reminders: `TaskReminderPlanner` (`Services/TaskReminders/TaskReminderPlanner.cs:289-294`, a `BackgroundService`) writes `TaskNotification` rows through `TaskNotificationOutbox` (base `Helpers/TaskNotificationOutbox.cs`), which accepts only known kinds (`:106`, today only `task_due`); `Kind` is 16 characters (base `TaskNotification.cs:65`). The service's `TaskReminderDeliverer` sends every claimed row as `task_due` (`Infrastructure/TaskReminders/TaskReminderDeliverer.cs:241-245`) and gives up at `PlannedStartUtc` (`:199`). The planner reconciles only `task_due` rows (`TaskReminderPlanner.cs:605`). Contract: `docs/task-reminders-contract.md` |
| Rules | `FieldRules` rows (base `Data/Entities/FieldRule.cs:31-45`): `FieldId`, `Condition`, `ConditionValue` and `ActionValue` (both varchar 255), `Action`, `DisplayIndex`; written by position (`Services/ComplianceTemplates/ComplianceFormWriter.cs:123-150`). For a follow-up or reminder `ActionValue` holds the days (`ComplianceTemplateValidator.cs:166`). Nothing reads rules yet. Template fields are limited to eight types (`ComplianceTemplateValidator.cs:27-34`) |
| App wire | `FormField` has fields 1-7 only (`Protos/events.proto:455-477`). `CompleteEventRequest` ends at `request_id = 10` (`:227-254`). Capabilities are listed in `GetServerInfo` (`Services/GrpcServices/EventsGrpcService.Contract.cs:46-72`), e.g. `"app_version_policy"`, without a contract bump |
| CompleteEvent | `EventsGrpcService.CompleteEvent` (`EventsGrpcService.cs:1480`) writes the bundled answers (`:2019-2106`, canonicalised by `CanonicalizeFieldValueAsync`, `:4555`), one event-level comment (`:2112-2125`), then the closure cascade |
| Number limits | Written to SDK `Fields.UnitName`, `DecimalCount`, `MinValue`, `MaxValue` (`ComplianceFormWriter.cs:182-193`). The case read the app mapping uses does not carry them; `MapToFormField` (`EventsGrpcService.cs:864`) works on that read and passes a ShowPdf field's stored value as `value` (`:895-897`) |
| Photos | `UploadPhoto` binds only to Picture fields: by slot to the first Picture field (`FindPictureFieldIdAsync`, `:4797`) or by an explicit field id that must be Picture (`ValidateClientPictureFieldIdAsync`, `:4877`) |
| App files | `Documents.GetAttachment(event_id, source, index)` (`Protos/documents.proto:6-30`) returns a file's bytes after checking the worker's access to the task's property; only source `CALENDAR_FILE` is served, others are refused (`Services/GrpcServices/DocumentsGrpcService.cs:24-34`, `:45-66`) |
| App | `form_fields_block.dart` renders eight types (`:220-268`), shows "unsupported" for the rest (`:268`) and hides `None` (`:181`). Finish checks only required fields (`features/events/domain/event_form_summary.dart:138`, `task_page.dart:270`). Local schema version 21 (`core/db/app_database.dart:143`) |
| Export | `BackendConfigurationComplianceExportService.Export` (`Services/BackendConfigurationComplianceExportService/BackendConfigurationComplianceExportService.cs:87`) takes view mode overview, details or report, CSV or PDF (`:94-111`); PDF is Word plus `soffice` (`:216`); landscape exists in the Word writer (`ComplianceExportWordWriter.cs:511-520`). The report service reads the request user's language (`BackendConfigurationComplianceReportService.cs:107`, `:1637`). Labels come from the current field |
| Label history | SDK `FieldTranslationVersion` and `FieldOptionTranslationVersion` keep every text with `Version` and `UpdatedAt` (eform-sdk `eFormCore/Infrastructure/Data/Entities/`). `Field.Label` is normally null; texts live in translations |
| Archive | `FileArchiver.ArchiveAsync` (`Services/FileArchive/FileArchiver.cs:50`) always makes a new `File` and returns its id. A `File` has one `UploadedData` (base `UploadedData.cs:33`). No replace |
| Claims | `LockedTemplatePublisher` claims a row with a conditional `ExecuteUpdate` on `PublishClaimedAt` (null or stale) (`Services/ComplianceTemplates/LockedTemplates/LockedTemplatePublisher.cs:491-492`). `TaskReminderPlanner` and `LiveFeedReader` have no claim; `LiveFeedReader` accepts duplicate work across replicas (`Services/LiveFeed/LiveFeedReader.cs:72`) |

## Approaches

### Release shape

| | A. Three releases 4a, 4b, 4c (chosen) | B. One branch, as part 3 |
|---|---|---|
| For | The office gets Status early with no app release. The server side of rules is live before the new app is in the stores. Reports wait for real data | One plan, one review |
| Against | Three merges of the base | The app release blocks everything; the largest risk (CompleteEvent) ships with the rest |

### Linking a follow-up to its control

| | A. New link table (chosen) | B. Parse `SourceRef` |
|---|---|---|
| For | Joins cleanly; counts per control; its unique key guards against twins | No table |
| Against | One more table | Text parsing; M6 sets its own refs on the same column |

### Reminders in the eForm app

| | A. Task-reminder outbox, new kind (chosen) | B. `AdhocReminderJob` | C. Make a one-off calendar task |
|---|---|---|---|
| For | Reaches the eForm app; existing opt-in, delivery, retries | Exists | No push code |
| Against | Small change in base, deliverer and contract | Pushes only to the Adhoc app | A task per reminder; reminds only tasks with a start time |

### Where the monthly update runs

| | A. `BackgroundService` in the plugin (chosen) | B. Job in the service plugin | C. Service job calls the plugin |
|---|---|---|---|
| For | Renderer, `soffice` and `FileArchiver` live there; the plugin already runs `TaskReminderPlanner` and `LiveFeedReader` this way | Has a scheduler | Keeps scheduling in the service |
| Against | Several web pods: needs a claim | Cannot use the renderer or the archive (it references only the base) | A new message contract for a monthly job |

## Design

### 1. Switch and gating

- New controllers are `[Authorize(Roles = EformRole.Admin)]` with `ComplianceModuleFilter`. The tab "Status" and
  the reports screen sit under part 2's route and guards.
- In `CompleteEvent` and `MapToFormField`'s caller, the switch is read first (cached, as part 2's switch is). Off:
  no new table is read, no new field is filled, the code path is today's.
- Unit, limits and rules go on the wire only for forms that are control templates (`CheckListId` in
  `ControlTemplates`), never for other forms, even on a switched-on tenant. An existing form's units therefore never
  change what a worker sees.
- The monthly updater acts only when the switch is on and a saved report has auto-update on.
- **Switch turned off later** *(our call)*: rules stop running and the pages go; follow-ups, reminders already planned
  and archive files stay. They are ordinary rows.

### 2. Data

One migration per step that needs tables, all `CreateTable`/`CreateIndex`, each table with its `...Versions` table and
the `PnBase` columns. SDK, Adhoc and archive ids are loose keys. Enums go in the base's constants namespace.

**p4s3 `AddControlRuleHits`** (4a)

- `ControlRuleHits`, one row per consequence of an answer: `ControlTaskLinkId`, `PropertyId`, `ComplianceId`,
  `MicrotingSdkCaseId`, `FieldId`, `FieldRuleId` (0 = a deviation from the office), `Action` (`FieldRuleAction`),
  `Source` (`ControlHitSource { App = 1, Office = 2 }`), `EvidenceMissing` (bool), `AdhocTaskId` (null), `RemindOn`
  (date, null), `Text` (varchar 1000, null). **Unique (`MicrotingSdkCaseId`, `FieldId`, `FieldRuleId`)**: the one
  idempotency guard (section 6). Indexes on `ControlTaskLinkId` and `AdhocTaskId`.

**p4s4 `AddControlOfficeRegistrations`** (4a)

- `ControlOfficeRegistrations`: `MicrotingSdkCaseId` (unique, the only lookup key), `RegisteredByUserId`,
  `RegisteredByName` (varchar 250: kept because users can be deleted, and the name must still show), `RegisteredAt`,
  `Note` (varchar 1000, null). The worker and the done date are on the SDK case. Keyed by the case id, because
  `Update` soft-deletes the `Compliance` row (`:462`).

**p4s5 `AddControlReports`** (4c)

- `ControlReports`: `ControlSetId`, `Name` (varchar 250), `ArchiveFolderId`, `PropertyIdsJson` (text, null = all
  properties of the set), `ExcludedTemplateIdsJson` (text, null = none), `ControlFolderId` (null: the chosen area),
  `PeriodKind` (`{ YearToDate = 1, CalendarYear = 2, Free = 3 }`), `PeriodYear` (null), `PeriodFrom`, `PeriodTo`
  (null), `DateFormat` (`{ DayMonthName = 1, WeekdayDate = 2, Date = 3 }`), `TableLayout` (`{ DatesInColumns = 1,
  DatesInRows = 2 }`), `Orientation` (`{ Portrait = 1, Landscape = 2 }`), `Content` (int flags: key figures,
  sub-controls, comments and reminders, deviations, image appendix), `AutoUpdate`, `NextRunOn` (date, null),
  `ClaimedAt` (null), `LanguageId`, `CreatedByUserId`. *(Our call)* lists as JSON text, not child tables: they are
  read and written only as a whole.
- `ControlReportFiles`: `ControlReportId`, `PropertyId`, `Year`, `FileId` (the archive `File.Id`), `UpdateCount`,
  `LastCutOff` (date), `ClosedAt` (null). **Unique (`ControlReportId`, `PropertyId`, `Year`).**

No table for rule options: group and urgency go into `FieldRules.ActionValue` (section 6).

### 3. Status (R1, p4s3)

**Endpoint.** `GET control-status?from=...&to=...` and `GET control-status/sets/{id}?from=...&to=...` (not `status`, which is the module switch). A new `ComplianceStatusService`; the
old `Overview` is not called and not changed.

**Which rounds.** For a set: its rollouts' links, current generation, own points rolled into their main control as
the planning tab does. The rounds are the `Compliance` rows whose `PlanningId` is one of the links' `ItemPlanningId`.
They are read by today's `BuildCandidateSet` with one new optional filter, `PlanningIds` on `CandidateFilter` (null =
today's behaviour, so Overview is unchanged). That keeps #1371 (done by another worker), #1325 (hidden overdue) and
the removed-row rules identical to the Compliance page. A new pure aggregate groups by set, property, group, area and
control.

**Levels.**

- Group ("Kontrolområde") = the template's top-level `ControlFolder`; templates in subfolders roll up to it.
- Area = the control's `PropertyLocation` (part 3); a control on the whole property sits directly under its group.
  Grey dashed when the set expects an area kind the property does not have.
- Kontrolpunkter = the number of control tasks: `ControlTaskLink` rows of the current generation (own points rolled
  into their main control, not counted twice).

**Numbers.**

- Udført n/N and Udført %: done due rounds over due rounds, with today's due rule. A round done late counts as done.
- Ikke udført: due rounds not done ("ligger stadig på telefonen").
- Åbne opf.: `ControlRuleHits` with an `AdhocTaskId` whose task is not Done or Archived and not removed. Follow-ups M6
  made have no hit row and are not counted.
- *(Our call)* a round counts in the period its **deadline** falls in, done or not. A December round done on
  2 January counts as done in December. `BuildCandidateSet` is called with the period's end widened to today (its
  existing deadline reach finds early completions), and the new aggregate keeps only rows whose own
  `Compliance.Deadline` is in the period; the candidate's done-date placement (`:625`) is not used. Overview is not
  changed, so Status and the Compliance page may differ for a round done after its period. Cheap to change later.
- *(Our call)* a closed control keeps its past rounds in the numbers; paused and not-started controls have no new
  rounds. The state column uses `ControlEffectiveStateReader`.

**Screen.** Tab "Status" after "Planlægning", with one filter "Periode": År til dato, Kalenderår (this and last), or
Valgfri periode (Fra, Til). The set table as in the mock: Kontroller, Ejendomme, Kontrolpunkter, Udført (bar and
n/N), Udført %, Ikke udført, Åbne opf. Miljøtilsyn first with its lock. Drill-down: set → property (name and CHR) →
group → area → control; a click on Udført opens a side panel with the control's sub-controls and one row per round
(date, chip, deviations with Adhoc id, "påmindelse <dato>", initials, and internally "reg. af kontoret"). Colours
from tokens: green at 95 % or more, yellow 85-94 %, red under 85 %, grey dashed when the area does not exist on the
property. Only the default view "Træ pr. ejendom" is built *(our call)*; the mock's two other views can come later.

```
Compliance (ny) › Status                                Periode [År til dato ▾]
Kontroller        Ejendomme  Kontrolpunkter  Udført            Udført %  Ikke udført  Åbne opf.
Miljøtilsyn 🔒        12          184        ███████░ 412/431    96 %      19 📱         4
 ▾ Ejendom A · CHR 12345
   ▾ Kontrolplan
       Vandsystem                            ████████  12/12    100 %       –           –
       Gyllebeholder – Tank 2                █████░░░   5/7      71 %       2 📱        1 [Åbn i Adhoc]
```

### 4. "Udfør fra kontoret" (R2, p4s4)

- The red "Ikke udført" chip on a round opens one dialog *(our call: the simplest of the mock's alternatives; bulk
  later, if at all)*: property, control and planned date; "Udført af" (required, pre-filled with the worker who did
  this control most often); "Udført dato" (not in the future); an optional note.
- *(Our call)* the dialog shows the round's fields as the app does, with the same field types (those part 1 shows
  that round): a Number needs a value, a select picks an option, a CheckBox is ticked. Required fields are enforced
  for template forms. Each field has a toggle "Afvigelse" with a note.
- `POST rounds/{complianceId}/office-registration`. The server checks the switch, that the round belongs to a live
  control, that the date is not after today, and that the worker is a live site on the property.
- It builds a `ReplyRequest` (`SiteId` = the chosen worker, `DoneAt` = the date, the entered values in
  `ElementList`) and calls today's `BackendConfigurationCompliancesService.Update` unchanged with
  `source = compliance`. It does not use the old compliances-table entry, which sends `siteId = NaN`.
- After success it writes `ControlOfficeRegistrations` with the logged-in user. The worker is on the SDK case as
  today; the registrar is only in the new table.
- An "Afvigelse" needs a note. It is stored only in `ControlRuleHits` (`FieldRuleId` 0, `Source = Office`, note in
  `Text`); nothing extra goes into the SDK case. It makes a follow-up through section 6's path, assigned to the
  chosen worker, due in seven days.
- **Follow-up model (lands here, in 4a).** `AdhocFollowUpCreateModel` gets optional `AssigneeSiteId`, `DeadlineDate`
  and `CreatorName`. All null: exactly today's task, so M6 sees no change. With an assignee the task starts as "Ny"
  instead of "Til fordeling", with the assignment row, and notifies its people as a normal Adhoc create does *(our
  call)*. p4s2 later adds only group and urgency.
- From 4b the same rule evaluation as the app (section 5) runs on the office's answers, with `Source = Office`. In
  4a no rules run.
- External reports show the worker's initials only. "reg. af kontoret" shows only in the Status side panel and the
  internal view.

### 5. Rules when a worker answers (R5, T3, T8, p4s1)

**Templates.** The allow-list (`ComplianceTemplateValidator.cs:31-34`) gains Signature, ShowPdf and None. Picture is
already in it. New validator rules: a `RequirePhoto` rule is valid only if the template has a Picture field shown
"Altid" *(our call: so the photo always has a slot, whatever part 1's frequency hides that round)*. A Signature field
may be required.

**SOP (ShowPdf)** *(our call)*. The admin uploads the PDF in the template editor. It is stored through the SDK's
existing ShowPdf storage path, so the field's value is the storage hash, not a public link, and it already reaches the
app as `value` (`EventsGrpcService.cs:895-897`). The app fetches it through the existing authenticated
`Documents.GetAttachment`, with a new enum value `FIELD_PDF = 4` and `index` = the field id. The server checks the
worker's access to the task's property as for calendar files, and that the field is a ShowPdf field of the task's
form, then returns the bytes. No new RPC. Locked templates carry no SOP in part 4.

**Wire (all optional, new numbers).**

```proto
message FormField {          // 1-7 as today
  optional string unit = 8;
  optional string min_value = 9;     // invariant "2.5"
  optional string max_value = 10;
  optional int32 decimals = 11;
  repeated FieldRuleWire rules = 12;
}
message FieldRuleWire { int32 id = 1; int32 condition = 2; string condition_value = 3; int32 action = 4; }
message CompleteEventRequest {   // 1-10 as today
  optional bool rules_aware = 11;
}
enum AttachmentSource {          // documents.proto, 0-3 as today
  FIELD_PDF = 4;
}
```

- Capability `"field_rules"` in `GetServerInfo`, as `app_version_policy` was added. No `contract_version` bump. The
  app shows the SOP button only when the capability is listed.
- The server reads unit, limits and decimals from SDK `Fields` by `FieldId` (one query per form, cached by
  `CheckListId`). No SDK change.
- `condition_value` is sent as the app sees it: an option's index for selects, "1"/"0" for CheckBox. The server
  always compares the canonical value (option key, "checked"/"unchecked") after `CanonicalizeFieldValueAsync`.
- **`rules_aware` has one purpose:** a client that does not send it gets a required Signature field as not required,
  because an old app cannot fill it and could not finish. The server may log it; nothing else depends on it.

**Server, in `CompleteEvent`.**

1. Switch on and the form is a template: load its rules (one query by field ids). No rules: today's path.
2. Canonicalise the bundle's values (the same helper), merge with stored answers, and evaluate. Numbers parse with
   comma or point. `BelowMin`, `AboveMax`, `OutsideLimits` use the field's limits.
3. **The server never refuses a completion, from any client** *(our call)*. A queued offline completion must not
   bounce back to a worker who has left the barn. A hit `RequirePhoto` without a photo on any Picture field of the
   case, or a hit `RequireComment` with an empty event comment, is recorded as `EvidenceMissing`. Several comment
   rules share the one event comment. The response is today's; nothing new is sent back.
4. Complete as today. Then, in a try/catch that logs to Sentry and never fails the completion, write one
   `ControlRuleHits` row per hit rule (`Source = App`) and run section 6's follow-ups and reminders.
5. A replayed request hits the unique key and adds nothing.

**App (new version, 4b).**

- Local schema 22: nullable `unit`, `minValue`, `maxValue`, `decimals`, `rulesJson` on `EventFormFields`. Queued
  outbox rows need no change.
- Number fields show the unit, limit to the decimals and mark a value outside the limits.
- On each answer the app evaluates the field's rules. A hit `RequirePhoto` marks the first Picture field as
  required; a hit `RequireComment` makes the event comment required. `missingRequiredFieldIds` is the hook, so
  "Afslut" stays blocked until the photo or comment is there, offline too.
- None: an info card (label and description). ShowPdf: a button that fetches the SOP and opens it. Signature: a
  drawing pad; the PNG goes through `UploadPhoto` with the Signature field's id.
- `ValidateClientPictureFieldIdAsync` also accepts a Signature field, only when the switch is on and the form is a
  template. Other requests are checked as today.

### 6. Follow-ups and reminders (R6, R7, p4s2)

**Follow-ups.**

- `EventsGrpcService` gets `IBackendConfigurationAdhocService` (optional ctor parameter, as the others) and calls
  `CreateFollowUp` in process. The HTTP endpoint and its owner check are not used.
- p4s2 adds optional `WorkerTagId` and `Urgent` to the model of section 4. All null: today's task.
- **Group and urgency on the rule** *(our call: no new table)*. `FieldRules.ActionValue` is free text (varchar 255)
  that holds the days today. It becomes `"7"` (as today, still valid) or `"7;g=12;u=1"` (group = SDK tag id, urgent).
  The validator parses both; `ReplaceRulesAsync` writes it as one value, so no second row can drift from its rule.
- The rule editor gets two inputs on "opret opfølgning": "Gruppe" (optional) and "Haster". Locked templates take
  urgency from an optional `"urgent"` key in their JSON; they have no group *(our call: a group is a tenant's tag)*.
- *(Our call)* a follow-up with no group goes "Til fordeling", as M6 follow-ups do today. With a group it starts as
  "Ny" with the group row and notifies as a normal Adhoc create.
- Title "<kontrol> – <felt>", description the answer and the property; photos of the round are referenced, not
  copied. Creator "Compliance (ny)". Deadline = answer date + the rule's days (office deviations: seven days).
- **One idempotency authority** *(our call)*: the `ControlRuleHits` unique insert. Only the request whose insert
  succeeds creates the Adhoc task and then writes `AdhocTaskId`; a loser does nothing. `SourceRef =
  "ctl:{complianceId}:{fieldId}:{ruleId}"` is set as a label and trace only. A hit left without its task after a crash
  is finished on the next replay of that completion.
- "Åbn i Adhoc" in Status deep-links to the Adhoc task by id.

**Reminders.**

- New kind `control_reminder` in `TaskNotificationKinds` and in the outbox's known kinds. It fits `Kind`'s 16
  characters. No new column.
- On a hit `SendReminder` the server plans one row: the worker who answered, the control's task id, `PlanDayKey` =
  answer date + days, `SendAtUtc` 07:00 and `PlannedStartUtc` 20:00 in the property's time zone *(our call: so the
  deliverer's give-up at `PlannedStartUtc` means "not after 20:00 that day")*. Title "Påmindelse: <kontrol>", body
  "<felt> · <ejendom>". The hit row keeps the date in `RemindOn`.
- The deliverer picks the message by `Kind`: a new `TaskReminderMessages.ControlReminder` with `type:
  "control_reminder"`. `task_due` rows are sent exactly as today.
- The planner already reconciles only `task_due` rows (`:605`); a test proves it never cancels a control reminder.
- Only installs opted in to task reminders get it. No withdraw *(our call: a reminder is about a past answer)*.
- `docs/task-reminders-contract.md` gets the new type. Apps that do not know a type ignore its data.
- Reports and the Status side panel show "påmindelse <dato>" from `RemindOn`.

### 7. Report per CHR (R3, R8, p4s5)

- Screen "Rapporter" as in the mock: Ejendomme (all, or one "navn – CHR"), area (folder) with its controls to untick,
  table layout, date format, content checkboxes, "Gem som PDF" and "Gem i Arkivet". A note says "Der laves en
  rapport pr. CHR. Rapporterne bruger kun initialer."
- `POST reports/render` loops over the chosen properties and calls the export pipeline once per property, with a new
  view mode `controls` that only the module sends. Existing modes are untouched.
- `controls` uses the round set of section 3 (controls only, via `PlanningIds`) and a new
  `ComplianceExportDocumentBuilder.BuildControlReport`: header "Kontrolrapport · <sæt>", "CHR <nr> · <adresse>",
  key figures, "Ikke udført", per control a matrix (sub-controls × dates, cells ✓, value, deviation, B/A/K refs,
  "Udført af" initials), deviations and follow-ups, image appendix. Orientation from the request; the Word writer's
  landscape exists already. The table header row repeats on each page.
- Rounds registered by the office show their values like app rounds, plus the deviation marker; the registrar is
  never shown.
- The report service's two language reads get an overload with an explicit language id; the public methods pass the
  request user's language as today. The monthly updater passes the saved report's language.
- File name: "Kontrolrapport <sæt> – CHR <nr> – <periode>.pdf"; a property without CHR uses its name.
- One file: a PDF per property, or a zip when several.
- **R8, only in `controls` mode.** A sub-control's label is the `FieldTranslationVersion` text valid on the round's
  done date (`Cases.DoneAt`, the editable date, see "Today"): highest `Version` with `UpdatedAt` at or before it, in
  the report's language; none found: the current text. Option texts the same way from
  `FieldOptionTranslationVersion`. A backdated round gets the label valid on its done date *(our call)*. A field
  renamed during the period becomes two rows, old name with old answers *(our call: the matrix rows are per field and
  label)*.

### 8. Monthly update in the archive (R4, p4s6)

- "Gem i Arkivet" asks for name, archive folder and "Opdater automatisk hver måned". It saves a `ControlReports` row
  with the full choice and archives one PDF per property through `FileArchiver.ArchiveAsync`, storing each returned
  `File.Id` in `ControlReportFiles`.
- **Period rule** *(our call)*: auto-update is offered, on by default, only for "År til dato" and the current calendar
  year; such a report rolls on to the next year in January and keeps updating. "Valgfri periode" and past years never
  update.
- **One report per CHR per year.** On the 1st of each month the year's file is rendered again from 1 January to the
  end of last month and replaces itself: a new `ArchiveReplacer` next to `FileArchiver` uploads the new object and
  updates the file's `UploadedData` (checksum, location) in the archive transaction. The `File` row and its id stay,
  because "Åbn i Arkivet" needs a stable file. The old object stays in storage. `UpdateCount` and `LastCutOff` on the
  file row are what the list shows.
- *(Our call)* a full re-render, not an append. Answers are history, so the older months come out the same, except a
  round registered late, which the report then shows.
- **Year end.** In January the old year's file is rendered for the whole year and marked `ClosedAt`, and a new file
  for the new year is made with `FileArchiver`.
- **Runner.** `ControlReportMonthlyUpdater`, a `BackgroundService` in the plugin, ticks hourly. It acts from the 1st
  at 02:00 Copenhagen time, only when the switch is on and a report has `AutoUpdate` with `NextRunOn` reached. Each
  report is claimed with `LockedTemplatePublisher`'s pattern (`:491-492`): a conditional `ExecuteUpdate` of
  `ClaimedAt` when null or older than one hour, so a second web pod skips it. Each property runs in its own
  try/catch; a failure goes to Sentry and is retried next tick. `NextRunOn` moves on only when all properties
  succeeded. *(Our call)* it calls `FileArchiver` and `ArchiveReplacer` as the report's `CreatedByUserId`.
- A file that was deleted from the archive, or a folder that is gone (`ArchiveFolderUnavailableException`): the report
  stops updating and the list shows "Opdateres ikke længere: filen er slettet" *(our call: never recreate a file a
  person removed)*.
- "Gemt i Arkivet (n)" lists saved reports with next update, years with update count and last cut-off, "Stop
  opdatering" / "Opdater hver måned" and "Åbn i Arkivet".

### 9. API

All under `api/backend-configuration-pn/compliance-module`, admin only, 404 while the switch is off.

| Method and path | Does |
|---|---|
| `GET control-status`, `GET control-status/sets/{id}`, `GET control-status/controls/{linkId}/rounds` | Set table, drill-down, side panel |
| `GET rounds/{complianceId}/office-registration`, `POST` the same | Dialog defaults; register a round |
| `POST reports/render` | PDF per CHR (zip when several) |
| `GET/POST reports/saved`, `PUT reports/saved/{id}/auto-update`, `DELETE reports/saved/{id}` | Saved reports; delete stops updates, keeps files |

gRPC: section 5's optional fields, `"field_rules"` and `AttachmentSource.FIELD_PDF`.

## Order and release

| Release | Step | Base | Plugin | Service | App |
|---|---|---|---|---|---|
| 4a | p4s3 Status (R1) | `AddControlRuleHits` | `PlanningIds` filter, status service, tab | | |
| 4a | p4s4 Office registers (R2) | `AddControlOfficeRegistrations` | dialog, endpoint, follow-up model fields (assignee, deadline, creator) | | |
| 4b | p4s1 Rules run (R5, T3, T8) | | validator, wire, CompleteEvent evaluation, Signature upload, `FIELD_PDF` | | fields, rules, schema 22 |
| 4b | p4s2 Follow-ups and reminders (R6, R7) | new kind | group and urgency in `ActionValue`, rule follow-ups, reminders | deliverer kind | |
| 4c | p4s5 Report per CHR (R3, R8) | `AddControlReports` | `controls` mode, builder, render | | |
| 4c | p4s6 Monthly update (R4) | | `ArchiveReplacer`, updater | | |
| — | p4s7 Roles (R9) | not built | | | |

Dependency order: p4s3 (hit table) before p4s4 (office follow-ups write hits and need the model fields), p4s4 before
p4s2 (which extends that model), p4s1 before p4s2 (rules make the hits). Each base migration is released before its
plugin step; the release cascade follows. In 4b the server ships first and advertises `"field_rules"`; the app
follows. Until then completions from old apps are accepted as section 5 says. Only the pilot tenant has the switch
on.

## Tests

### Baseline: switched-off tenants see no change

1. **Recorded outputs.** Before p4s3, record against a seeded Testcontainers database (random port, never 3306) the
   JSON of the Compliance page `Overview`, `Index` and `EformColumns`, the three export modes (CSV bytes, Word text),
   `ListEvents`/`GetEvent` form fields, `GetServerInfo` with the switch off, `GetAttachment` for calendar files, and
   `CreateFollowUp` rows for an M6 call. Every step must reproduce them with the switch off; `Overview` byte for byte
   with the switch on too.
2. **No new queries.** Part 3's EF interceptor runs the whole existing integration suite with the switch off and fails
   on any statement naming a part 4 table. Every new table ends empty.
3. **Old app.** A recorded old-app `CompleteEvent` (no field 11) on a template with rules succeeds with today's
   response, writes hit rows with `EvidenceMissing`, and makes its follow-up. On a non-template form, rows written
   equal today's.
4. **Reminders.** With no `control_reminder` rows the deliverer's sends equal today's recorded payloads; the planner
   never cancels a `control_reminder` row.
5. **Playwright, switch off:** no "Status" or "Rapporter", their URLs redirect; the Compliance page shows the
   recorded numbers.

### Counts per step

| Step | Base | Unit | Integration | Jest | Flutter | Playwright | Proves |
|---|---|---|---|---|---|---|---|
| p4s3 | 1 | 8 | 9 | 4 | 0 | 2 | Rounds placed by deadline (December round done in January counts in December); late counts as done; levels folder, area, Kontrolpunkter; done by another worker; hidden overdue; closed keeps history; own points rolled in; open follow-ups only with hits; colours; Overview unchanged |
| p4s4 | 1 | 4 | 9 | 3 | 0 | 1 | Worker and date on the case, registrar only in the new table; future date refused; required fields and Number values enforced; deviation only in `ControlRuleHits`, one follow-up due in 7 days, assigned; M6 call unchanged with the new model fields null; repeat makes none; external report without registrar |
| p4s1 | 0 | 14 | 12 | 3 | 12 | 1 | Every condition on canonical values; comma numbers; never refused, with or without evidence; `EvidenceMissing` recorded; replay; app blocks Finish offline; `FIELD_PDF` access check and refusal of other fields; limits only for templates; Signature not required without `rules_aware`; schema 21→22 keeps queued rows |
| p4s2 | 0 | 7 | 10 | 2 | 2 | 1 | `ActionValue` old and new forms; group, urgency; two parallel completes make one hit and one task; crash leaves a hit that the replay finishes; failure never fails completion; reminder row, times, payload |
| p4s5 | 1 | 8 | 8 | 3 | 0 | 2 | One file per property; CHR fallback; controls only; label and option at the editable done date (backdated round pinned); office values shown with deviation marker; rename gives two rows; other modes unchanged |
| p4s6 | 0 | 6 | 8 | 2 | 0 | 1 | Replace keeps `File.Id`; two pods, one run; January closes and opens, current-year report rolls on; fixed periods never update; runs as the saving user; deleted file stops; switch off does nothing |
| **Total** | **3** | **47** | **56** | **17** | **14** | **8** | |

## Risks to existing tenants

| Risk | Mitigation |
|---|---|
| `CompleteEvent` changes for everyone | Switch and template check first; old-app replay test; consequences in try/catch after completion |
| `BuildCandidateSet` filter changes Overview | Null filter = today; recorded Overview byte for byte |
| Old app cannot finish a form | Only template forms get new types; Signature sent as not required; completions are never refused (section 5) |
| M6 follow-ups change | New model fields optional; recorded rows for an M6 call |
| Calendar attachments change | New enum value only; recorded `GetAttachment` output |
| Reminder deliverer sends differently | Branch by `Kind`; recorded `task_due` payloads |
| Monthly job hits a file it did not make | Only `File.Id`s in `ControlReportFiles`; deleted file stops the report |
| Web pods double the monthly run | Claim on `ClaimedAt`; unique (report, property, year) |

## Gaps, rulings and open questions

### Gaps found in today's code

1. `CreateFollowUp` has no unique index on (`Source`, `SourceRef`) (`FollowUp.cs:175-176`); it relies on a named
   lock. Part 4 does not rely on it (section 6).
2. The old compliances table sends `siteId = NaN`. Part 4 does not use it and does not fix it (binding rule).

### Rulings

Each is marked *(our call)* where it is made: section 1 (switch off later); section 2 (JSON lists, no rule-options
table); section 3 (deadline window, closed controls, one view); section 4 (single dialog, app-like fields, assigned
follow-ups notify); section 5 ("Altid" Picture field, SOP via `GetAttachment`, never refuse); section 6 (`ActionValue`
format, no group on locked templates, "Til fordeling", one idempotency authority, reminder window, no withdraw);
section 7 (label at the done date, two rows on rename); section 8 (period rule, full re-render, acting user, deleted
file stops).

### Open questions

None.

## Decided by René

1. **Late rounds (Q6):** a control done late counts as done in the percentage.
2. **Roles (Q7):** part 4 is admin-only, like the rest of the module; roles per property are decided later. R9 and
   step p4s7 are not built.
3. **Which app (Q8):** rules go into the current eForm app (flutter-eform / microting_mobile), not a new app.
4. **The binding rule:** no existing tenant may see any change in what they already use. Everything is behind
   `BackendConfigurationSettings:ComplianceModuleEnabled`; new tables only; the old Compliance pages and report are
   unchanged; forms without rules behave exactly as today; old app versions keep working.
5. **Where migrations live:** only in eform-backendconfiguration-base. Everything on .NET 11.
6. **From parts 2 and 3:** Microting turns the switch on; only administrators build templates and controls; rules
   run from part 4 in the current app.
7. **After the builder check:** no questions left; details are adjusted after implementation.
