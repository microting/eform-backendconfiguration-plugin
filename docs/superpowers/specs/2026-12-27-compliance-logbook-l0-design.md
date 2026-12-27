# Logbook (phase 10, roadmap L0): design

Status: the design for roadmap step L0 (phase 10-0, docs only). It is the spec that L1-L5 are planned from.
Deps: R12 and N7 (Q-S10: the Logbook phase comes after phases 7-8 and before role rights (R17) and eBoard (EB0)).

Rulings recorded here (the answers are in the M6 questions page and the roadmap):

- **Q-S1.** A logbook is placed on chosen properties in Program, like a control with no deadlines. The app lists
  only the logbooks placed on the chosen property. A new property starts with none. Program has "Læg på alle
  ejendomme".
- **Q-S2.** The type can change until the template is in use (a set, a live control, a placement or an entry, later
  an eBoard placement). After that, only "Kopiér som anden type".
- **Q-S4.** Sets stay planned-only. A logbook has its own "logbook on property" link, shown on the Program screen.
- **Q-S5.** flutter-eform gets "Opret logbog" behind a capability. In v1 the "+" sheet holds only that one entry.
- **Q-S8.** Only gRPC; no XML, no device folder. An entry is a local SDK case with no folder and no deploy. It
  creates no Compliance, AreaRulePlanning, ItemPlanning, PlanningCase or calendar row. "00. Logbøger" is never
  used.
- **Q-S9.** A logbook is a `ControlTemplate`, so it is translated into every active language, like any template.
- **Q-S10.** The order is L0 → L1 → L2 → L3 → L4/L5. L1 is a prerequisite of EB3, and L4's entry point is reused
  by EB6.
- **M6 (deferred).** "Opret logbog" uses the ListEvents gate. Whatever M6 later decides for an "unticked" worker
  must also apply to the logbook RPCs. That rule plugs into one seam (see "The M6 hook").

Where this spec makes a choice the rulings leave open, it is marked *(my call)*. Open points for René are listed at
the end. Each gives the build this spec assumes, so planning is not blocked.

Design source: René's copy "Skallen for M6 (kopi)": `adm/kontroller_skabeloner.html` (type cards, type lock,
the phone's "+ › Opret logbog" path), `adm/kontrolpakker_rapport.html` ("Logbog · udfyldes ved behov", one row per
registration) and `adm/haendelser.html` (a separate logbook list; see open point 2).

## Hard rule

**No existing tenant may see any change in what they already use.**

- Every new path sits behind two switches. The first is the Compliance (ny) switch (`ComplianceModuleFilter`,
  `complianceModuleGuard`). The second is a new logbook switch on top of it, `LogbooksSwitch`
  (`BackendConfigurationSettings:ComplianceLogbooksEnabled`), read like `SharedAreasSwitch`: on only while the
  module is on and a live row says `true`. Nothing in the UI writes it *(my call; open point 3)*.
- With the logbook switch off, every existing endpoint answers exactly as today. That includes
  `POST templates` with `Type = Logbook`, which still answers 400 `TemplateTypeNotCreatable`, so
  `ComplianceTemplateServiceTests.Create_TypeOtherThanScheduledControl_Refused(Logbook)` stays green unedited.
  `GetServerInfo` lists no `logbooks` capability, and the `LogbookGrpc` service answers `UNIMPLEMENTED`.
- The legacy paths are not touched: Opgavestyring, "00. Logbøger", the calendar, the task tracker, the old
  Medarbejdere page, the eForm "Cases" page and the Halebid path.
- No existing test is edited. Phase 10 adds no module tab. Its new screens are blocks and dialogs on existing
  Compliance (ny) pages, and they render only while a client-side flag is on (see "Angular gating"). With the flag
  off, the existing vitest and Playwright specs see today's DOM.

## Architecture in one picture

```
Skabeloner (L1)          Program (L3)                 flutter-eform (L4)           Status / Rapporter (L5)
type dialog, lock   ──>  LogbookPlacement rows  ──>   ListLogbooks(property)  ──>  LogbookEntry rows
ControlTemplate          (template × property)        CreateLogbookEntry           + their ControlRuleHits
Type = Logbook                                        UploadEntryPhoto (stream)    + open follow-ups
                                                      SubmitLogbookEntry
                                                             │
                                                             ▼
                                         local SDK Case (CaseCreateLocalOnly, folder null)
                                         + LogbookEntry row + rule run on the entry
```

An entry reuses the SDK case machinery: the field-value writer, the photo storage, `CaseRead` and the report and
PDF readers. Q-S8 showed that the Event path is tied to a dated occurrence (an AreaRulePlanning id, a
`plan_day_key` and a Compliance row), and an entry has none of those. So the logbook gets its own proto service
rather than reusing `Events`.

## L1 (10a): type dialog, "Kopiér som …", type lock, Logbog without frequency

Size S. Plugin only (API and Angular). No base change: the type `Logbook = 2` already exists
(`ComplianceTemplateEnums.cs`).

### Server

`Services/ComplianceTemplates/ComplianceTemplateService.cs`:

- **CreateAsync.** Accepts `Logbook` only while `LogbooksSwitch` is on. Otherwise it answers 400
  `TemplateTypeNotCreatable` as today. `BoardTask` stays refused until EB3.
- **SaveAsync** (the shared path of `UpdateAsync` and the draft publish `SaveFormAsync`, so the draft-publish path
  at `ComplianceTemplateDraftService.cs:65` is covered too). On a type change (`model.Type != row.Type`) it runs,
  in this order:
  0. A target type other than ScheduledControl answers 400 `TemplateTypeNotCreatable`, as today (`:261-264`),
     when it is `BoardTask` or the logbook switch is off. With the switch off, every type change therefore
     answers exactly as today.
  1. The type lock: 409 `ComplianceTemplateTypeLocked` while `ControlTemplateTypeLock.IsLockedAsync` is true, in
     both directions. This replaces today's "any type may go back to ScheduledControl".
  2. For a Logbook target: clear every field's frequency in the incoming model (`FrequencyUnit`/`FrequencyEvery`
     = null, design bug D2).
  3. The field-fit check (below).
  4. The validator, then the save.

  `UpdateAsync` answers 409 `TemplateHasLiveLink` before `SaveAsync` (`:229-232`). So a type change on a
  template with a live link answers `TemplateHasLiveLink` there, and `ComplianceTemplateTypeLocked` only on the
  draft-publish path and for a template in a set.
- **New `ComplianceControlSets/ControlTemplateTypeLock.cs`.** In use = `ControlTemplateUsage.IsInSetAsync` or
  `HasLiveLinkAsync`. From L3 it is also `IsPlacedAsync` (a live `LogbookPlacement`) or `HasEntriesAsync` (any
  `LogbookEntry`, removed or not). From EB3 it is also an eBoard placement. L1 ships the first two checks. The
  last two land in L3, because they read the L2 tables, so the lock is complete with L3 (roadmap note).
- **CopyAsync.** `ComplianceTemplateCopyModel` gains `TargetType` (optional, default = the source type, so today's
  callers are unchanged). A target type that differs from the source's and is `Logbook` needs the switch on; a
  plain copy of a Logbook (no `TargetType`) copies as today, switch or not. Copying into Logbook runs steps 2-3.
- **Field-fit check** (`ComplianceTemplateValidator.FitsType`). Logbook accepts every field type that
  ScheduledControl accepts. A Logbook has no `SendReminder` rule *(my call: a reminder re-notifies a planned
  task, and an entry has none)*, so a field with one answers 400 `ComplianceTemplateFieldsDoNotFit`, naming the
  fields. The validator refuses a `SendReminder` rule on a Logbook save.
- **Second guard.** `ComplianceRollouts/ControlDesiredStateBuilder.BuildAsync` adds
  `template.Type == ControlTemplateType.ScheduledControl` to its join (`:34-45`), so a set member that is somehow
  not a scheduled control is never rolled out.
- **Errors** (`ComplianceTemplateErrors`, Resources/localization.json): `ComplianceTemplateTypeLocked`
  ("Typen kan ikke skiftes, når skabelonen er taget i brug. Brug Kopiér som anden type.") and
  `ComplianceTemplateFieldsDoNotFit`.

### Angular

- **New `ComplianceFeatureFlagsStore`** (`compliance-module/services/compliance-feature-flags.store.ts`):
  `providedIn: 'root'`, no dependencies, and `logbooks = signal(false)`. The C# `ComplianceModuleStatusModel`
  gains `LogbooksEnabled` (the module switch and `LogbooksSwitch`), and the inline TypeScript type of
  `ComplianceModuleService.getStatus()` (`compliance-module.service.ts:16`, today `{enabled: boolean}`) gains an
  optional `logbooksEnabled?: boolean`. `complianceModuleGuard` writes it into the store after its status call. Because the
  store has no dependencies, existing specs inject it without any new provider and see `false`.
- **Skabeloner › "+ Ny tjekliste".** With the flag off it opens today's inline name bar, unchanged. With the flag
  on it opens the new `ComplianceTemplateTypeDialogComponent` ("Hvilken type tjekliste?") with two cards. The
  "Planlagt kontrol" card reads "Udføres med faste frister. Planlægges pr. ejendom …"; the "Logbog" card reads
  "Udfyldes ved behov via + i appen, når noget sker. Ingen frekvens." The eBoard-opgave card is not shown until
  EB3. The chosen type then goes into today's create bar.
- **Row menu "Kopiér som …"** (flag on): the same dialog in copy mode, titled `Kopiér "X" som …`, with the text
  "Kopien er en ny skabelon. Originalen røres ikke.". A card whose fields do not fit is disabled, with the reason.
  The existing "Kopiér til egen" stays as it is.
- **Editor (`template-editor`).** With the flag on, the `#complianceEditorType` select is replaced by a type chip
  and the type's text. A Logbog adds "Medarbejderen finder den under + › Opret logbog.". While the type can
  change, "Skift type" opens the dialog in switch mode. Once the template is in use, a lock icon shows the
  `ComplianceTemplateTypeLocked` text (`GET templates/{id}` gains an optional `typeLocked`). A Logbog hides "Vis
  feltet" (frequency) and the SendReminder action. With the flag off, the select and `typeSelectable`
  (`template-editor.component.ts:307`) stay exactly as today, so `template-editor.component.spec.ts:255-257`
  passes unedited.
- **Texts** in da, en-US, de-DE and uk-UA. Check both the `'Key':` and the `Key:` forms before adding a key.

### Tests (L1)

- **Unit** (new `ControlTemplateTypeLockTests`, `ComplianceTemplateValidatorLogbookTests`): a Logbook save clears the
  frequency; `FitsType` refuses SendReminder and accepts every other field type; with the switch off, a type
  change answers `TemplateTypeNotCreatable` before the lock.
- **Integration** (new `ComplianceTemplateTypeTests`, switch seeded on in that fixture only): create a Logbook;
  switch Scheduled → Logbook while unused (frequencies cleared); refuse a switch while in a set
  (`ComplianceTemplateTypeLocked`), while a link is live (`TemplateHasLiveLink` through `UpdateAsync`,
  `ComplianceTemplateTypeLocked` through draft publish); copy as Logbook (fields copied, no frequency), and a refused copy with a
  SendReminder rule; a Logbook in a set never reaches `ControlDesiredStateBuilder`'s output. With the switch off,
  each new path answers as today.
- **Vitest** (new spec files only): the type dialog (both modes, disabled card), and the editor lock line and Skift
  type.
- **Playwright** (CI, new `compliance-logbook-type.spec.ts`, seeds the switch row): Ny tjekliste → Logbog → editor
  with no "Vis feltet"; Kopiér som Logbog; a template in a set shows the lock line. Screenshots:
  `logbog-type-dialog`, `logbog-editor`, `logbog-kopier-som`.

## L2 (10b): base release C

Size S. Repo `/home/rene/Documents/workspace/microting/eform-backendconfiguration-base`, branch `master`. One
migration, `AddLogbooks`: new tables and nullable columns only. Scaffold it with `dotnet ef migrations add`, then
strip the datetime noise, keep only the new snapshot blocks and rename the class. Then the cascade: tag `vX.Y.Z`
(highest tag + 1 patch), bump `Microting.EformBackendConfigurationBase` in eform-backendconfiguration-plugin and
eform-service-backendconfiguration-plugin, then in eform-angular-frontend (eFormAPI) and eform-debian-service, as
base release B (N4) did. There is no SDK
release. F1 already rode N2.

Every table has the base's usual `PnBase` columns (`CreatedAt`, `UpdatedAt`, `WorkflowState`, `CreatedByUserId`,
`UpdatedByUserId`, `Version`) and a `*Versions` table. Every id is a loose key unless it says FK, as on
`ControlTaskLink`.

**`LogbookPlacement`** ("this logbook is on this property"):

| Column | Type | Note |
|---|---|---|
| `ControlTemplateId` | int | the Logbook template |
| `PropertyId` | int | |

Unique index `UX_LogbookPlacements_Template_Property` on (`ControlTemplateId`, `PropertyId`). Removing a
placement soft-deletes the row, and placing it again revives it, so the unique index holds over all rows. Only
the new L3 service writes this table. Index on `PropertyId`.

**`LogbookEntry`** (one registration):

| Column | Type | Note |
|---|---|---|
| `ClientKey` | string(64), required | the app's entry UUID: the idempotency key of every entry RPC |
| `ControlTemplateId` | int | copied from the placement, for the Status and report indexes |
| `LogbookPlacementId` | int | the placement it was made under |
| `PropertyId` | int | copied from the placement, for the Status and report indexes |
| `SdkSiteId` | int | the worker (SDK site id) |
| `MicrotingSdkCaseId` | int | the local SDK case (0 until made) |
| `CheckListId` | int | the SDK form, copied from the case so Status can group without the SDK database |
| `State` | `LogbookEntryState` (int) | `Open = 1`, `Submitted = 2` |
| `ClientCreatedAt` | datetime, null | when the worker saved it on the phone |
| `SubmittedAt` | datetime, null | |

Indexes: unique `UX_LogbookEntries_ClientKey`, (`PropertyId`, `SubmittedAt`), (`ControlTemplateId`,
`SubmittedAt`) and `MicrotingSdkCaseId`.

**`ControlRuleHit.LogbookEntryId`** (int, null), plus the same column on `ControlRuleHitVersions`, with an index. A
logbook hit has `LogbookEntryId` set, `ControlTaskLinkId = 0` and `ComplianceId = 0`. The existing unique key
(`MicrotingSdkCaseId`, `FieldId`, `FieldRuleId`) keeps working, because every entry has its own case.

**Enums** (in `Infrastructure/Const`, so they reach the Versions rows). These are code only: the columns are
already int.

- New `LogbookEnums.cs` with `LogbookEntryState { Open = 1, Submitted = 2 }`.
- The rules-4c change for C1 (Skallen's limit operators `<`, `<=`, `>`, `>=`): `FieldRuleCondition` gains
  `LessThan = 6`, `LessOrEqual = 7`, `GreaterThan = 8`, `GreaterOrEqual = 9`. `ConditionValue` holds the invariant
  number. Members 1-5 keep their numbers. Old apps ignore unknown conditions (`FieldRuleWire` contract), and C1
  sends the new ones only to apps that announce a newer rules capability. Until C1 ships, nothing may store
  conditions 6-9. The first plugin step on base C adds that refusal to `ComplianceTemplateValidator.ValidateRule`
  (`:134`, today only `Enum.IsDefined`) as `RuleInvalid`; that is L3, or L1 if L1 lands after L2. C1 lifts it.
  Without the refusal, saved conditions would evaluate to nothing and reach old apps (`ControlFieldWire.cs:59`).
  If C1's own spec needs columns (its own
  task text, a group), they ride this release only if that spec is merged before L2. Otherwise they come in a
  later release.

**PropertyWorkers unique (`PropertyId`, `WorkerId`) index.** The roadmap puts it here (code review, after R13).
**Pending René (open point 1).** The old page's assign `Update` inserts a new row when a worker gets back a
property they had before (`BackendConfigurationAssignmentWorkerServiceHelper.cs:845-855`), and existing tenants
already have duplicate rows that R13 does not clean. So a full unique index would break an everyday old-page flow
and force a data change. Assumed build (the recommendation): **no index in release C.** The new pages stay
guarded by R13's shared assign service. If René picks option B, L2 adds a generated column `LiveWorkerKey`
(NULL when `WorkflowState = removed`, else `PropertyId:WorkerId`) with a unique index, and the migration first
merges live duplicates and reports what it merged.

Tests (L2): base integration tests in CI (they hard-code :3306, so they are never run locally as they are):
create, revive and the unique key on `LogbookPlacements`; the `ClientKey` uniqueness; versions written; a
`ControlRuleHit` with `LogbookEntryId`. Service: the plugin and service-plugin builds on the new version.

## L3 (10c): server

Size L. Plugin only, on base release C.

### Program: placements

- **New `ComplianceLogbooksController`**, with `[Authorize(Roles = EformRole.Admin)]` and
  `[ServiceFilter(typeof(ComplianceModuleFilter))]`, under `api/backend-configuration-pn/compliance-module`, plus a
  `LogbooksFilter` that answers 404 while the logbook switch is off. The reflection test
  `ComplianceModuleControllersTests` covers it unedited.

| Call | Body | Answer |
|---|---|---|
| `GET logbooks` | | `[{ templateId, name, propertyCount, entryCount }]`: live Logbook templates |
| `GET logbooks/{templateId}/placements` | | `[{ propertyId, propertyName, placed, entryCount }]`: every live property |
| `PUT logbooks/{templateId}/placements` | `{ propertyIds: int[] }` | the new list. All or nothing: unknown or removed properties answer 400 and nothing is written |

- Both `logbooks/{templateId}/placements` calls answer 404 unless the template is live and `Type == Logbook`, so a
  plain control can never get a placement (and with it a type lock or a refused delete).
- **New `Services/ComplianceLogbooks/LogbookPlacementService.cs`.** PUT revives or creates the ticked rows and
  soft-deletes the others. It runs in a transaction. Removing a placement that has entries is allowed: the
  entries stay in Status, and the app no longer lists the logbook there *(my call)*. "Læg på alle ejendomme"
  ticks every property in the dialog, and Gem then sends one PUT.
- **`ControlTemplateUsage`** gains `IsPlacedAsync` and `HasEntriesAsync`. `ControlTemplateTypeLock` uses them (this
  completes L1's lock). `DeleteAsync` refuses while a template is placed or has entries (SK16, 409
  `TemplateInUse`). S2's "Bruges på N ejendomme" counts placements for a Logbook (SK6).
- Editing a placed Logbook saves at once. There is no draft, because a logbook has no live control link. The next
  `ListLogbooks` carries the new etag, and existing entries keep their answers.

### logbook.proto

New `Protos/logbook.proto`, registered in the csproj like `adhoc.proto` and mapped with
`endpoints.MapGrpcService<LogbookGrpcService>()`. It reuses `FormField` and `FieldValueWrite` from `events.proto`.
The app keeps a copy at `packages/microting_mobile/proto/logbook.proto`.

```proto
syntax = "proto3";
package backend_configuration;
option csharp_namespace = "BackendConfiguration.Pn.Grpc.Logbook";
import "events.proto";

service LogbookGrpc {
  rpc ListLogbooks(ListLogbooksRequest) returns (ListLogbooksResponse);
  rpc CreateLogbookEntry(CreateLogbookEntryRequest) returns (LogbookEntryResponse);
  rpc UploadEntryPhoto(stream UploadEntryPhotoChunk) returns (UploadEntryPhotoResponse);
  rpc SubmitLogbookEntry(SubmitLogbookEntryRequest) returns (LogbookEntryResponse);
}

message ListLogbooksRequest { string property_id = 1; }
message ListLogbooksResponse { repeated Logbook logbooks = 1; }
message Logbook {
  string id = 1;                    // ControlTemplate id, decimal string
  string name = 2;                  // in the worker's language
  string description = 3;
  string etag = 4;                  // changes when the form or its rules change
  repeated FormField fields = 5;    // with the field_rules extensions (10-16)
}

message CreateLogbookEntryRequest {
  string entry_key = 1;             // client UUID, at most 64 chars; idempotency key
  string property_id = 2;
  string logbook_id = 3;
  string logbook_etag = 4;          // the etag the form was filled against; logged only, not compared
  repeated FieldValueWrite field_values = 5;
  string comment = 6;
  int64 client_ts_unix = 7;
}
message LogbookEntryResponse {
  string entry_id = 1;
  LogbookEntryState state = 2;
  bool replayed = 3;                // the entry_key was already applied
}
enum LogbookEntryState {
  LOGBOOK_ENTRY_STATE_UNSPECIFIED = 0;
  LOGBOOK_ENTRY_STATE_OPEN = 1;
  LOGBOOK_ENTRY_STATE_SUBMITTED = 2;
}

message UploadEntryPhotoChunk { oneof kind { UploadEntryPhotoMeta meta = 1; bytes chunk = 2; } }
message UploadEntryPhotoMeta {
  string entry_key = 1;
  int32 field_id = 2;               // a Picture (or Signature) field of the form
  string content_type = 3;
  int64 client_ts_unix = 4;
  string request_id = 5;            // per upload; a repeat returns the same storage_id
}
message UploadEntryPhotoResponse { string storage_id = 1; bool replayed = 2; }

message SubmitLogbookEntryRequest { string entry_key = 1; int64 client_ts_unix = 2; }
```

Why there is a Submit step *(my call)*: the rules check photo evidence (RequirePhoto), and photos arrive after the
create. The app queues create → photos → submit in one outbox task, and the server runs the rules once, on
submit. An entry is final once submitted. In v1 nobody edits an entry, neither the worker nor the office.

### LogbookGrpcService

New `Services/GrpcServices/LogbookGrpcService.cs`. Its work goes in `Services/ComplianceLogbooks/LogbookEntryService.cs`,
so L5 and the tests can reach it without gRPC.

- **Gate on every RPC.** The service answers `UNIMPLEMENTED` while `LogbooksSwitch` is off. It resolves the caller
  with `GrpcSiteResolver.GetSdkSiteIdAsync()`, then calls `ILogbookWorkerAccess.CanUseAsync(siteId, propertyId)`,
  which answers `PERMISSION_DENIED` when false (see "The M6 hook").
- **Ownership on every entry RPC.** The entry is loaded by `ClientKey`, and it belongs to the caller only when
  `entry.SdkSiteId == caller`. Upload and Submit answer `NOT_FOUND` for a missing key or another worker's entry,
  and run `CanUseAsync` on `entry.PropertyId`. Submit answers `FAILED_PRECONDITION` while
  `MicrotingSdkCaseId == 0` (the create has not finished).
- **ListLogbooks.** It lists the live placements of the property whose template is live and of type Logbook,
  ordered by name. The fields are built by the `MapToFormField` path `ListEvents` uses: the worker's language,
  read from the form, not from a case, and the field_rules extensions. Every field is always shown, since a
  Logbook has no frequency, so `FieldCycleCalculator` is not used. The etag is a hash of the form's
  `UpdatedAt`/version and the rule stamp (`IControlFormFields.ReadRuleStampsAsync`).
- **CreateLogbookEntry.** For a known `entry_key`:
  - another site's key, or the same site's key with another `property_id` or `logbook_id`: `ALREADY_EXISTS`;
  - the same site, all steps 2-5 done: the stored entry, `replayed = true`, no write;
  - the same site, a step missing (an earlier call failed half-way): resume at that step, `replayed = false`.

  A new key runs every step:
  1. It checks that the placement is live, the template is a live Logbook, and every `field_id` is a field of
     the current form. Anything else is `FAILED_PRECONDITION` "logbook changed", and the app refetches and keeps
     its draft. The field check alone decides; `logbook_etag` is only logged.
  2. It writes a `LogbookEntry` (State Open).
  3. It reads the form (`core.ReadeForm`) and creates the case with
     `core.CaseCreateLocalOnly(mainElement, "", siteMicrotingUid, null)`, the same call and EndDate handling as
     `EventDeployService.cs:975-988`. Then it sets `MicrotingSdkCaseId` and `CheckListId`.
  4. It writes the values through the new `Services/SdkCases/SdkCaseFieldWriter.cs`, which is **extracted** from
     `EventsGrpcService.SetFieldValue` (`:4111`-`:4300`: `CanonicalizeFieldValueAsync` + `core.CaseUpdate`).
     `SetFieldValue` then calls the extract, so its behaviour is byte-for-byte the same and the Events tests
     stay green unedited.
  5. It stores the comment in the case's `Custom` envelope, where `EventsGrpcService.CommentTextOf` reads it, so
     the rule runner's evidence check is reused. The envelope type (`EventCustomEnvelope`, private today at
     `EventsGrpcService.cs:4025`) is extracted to `Services/SdkCases/SdkCaseEnvelope.cs` with the writer, and
     Events keeps using it unchanged.
  If a step after 2 fails, the entry stays Open with what was written, and a retry resumes as above.
- **UploadEntryPhoto.** The same chunking, size limit, content-type check and storage as `Events.UploadPhoto`. The
  shared part is extracted the same way, if it is inline. It stores a FieldValue on the entry's case for
  `field_id`. The `request_id` is recorded in the case envelope (`applied_requests`), as the Events contract
  does. Refused on a Submitted entry.
- **SubmitLogbookEntry.** If the entry is already Submitted, it answers `replayed = true`. Otherwise it marks the
  case done the way `CompleteEvent` does for the SDK case (Status 100, done-at, done-by site; the shared write is
  extracted), sets `State = Submitted` and `SubmittedAt`, then runs the rules (below) and their consequences.
- **No Compliance, AreaRulePlanning, ItemPlanning, PlanningCase, PlanningCaseSite, calendar row or folder** is ever
  created. A test asserts this.

### Capability

`EventsGrpcService.GetServerInfo` adds `logbooks` after `field_rules`, only while `LogbooksSwitch` is on (a failed
read answers without it, as `AdvertisesFieldRulesAsync` does). `contract_version` stays 2: it is a new service,
and the Events messages do not change.

### Rules on entries

- **New `ILogbookEntryRules`** with one method, `ProcessSubmittedAsync(int logbookEntryId, CancellationToken ct)`,
  which Submit calls. It never throws (failures are logged, ids only), and a repeat adds nothing (the same unique
  key). It is implemented by a thin `LogbookEntryRules` that calls two new internal methods. `IControlRuleRunner`
  and `IControlRuleConsequences` are not changed, because the test fake `RecordingRuleRunner`
  (`ControlFollowUpRunTests.cs:554`) implements the first.
  - `ControlRuleRunner.RunEntryAsync` reuses the evaluator, `AnswersAsync`, `HasPhotoAsync` and
    `OptionTextsAsync`. It writes hits with `LogbookEntryId = entry.Id`, `ControlTaskLinkId = 0`,
    `ComplianceId = 0`, `PropertyId` and `Source = ControlHitSource.App`.
  - `ControlRuleConsequences.FinishEntryAsync` makes an Adhoc follow-up for each CreateFollowUp hit, on the
    entry's property, through the same Adhoc create the control follow-ups use. Its title is
    `ControlFollowUpText.Title(<logbook name>, <field label>)` (the signature is `Title(control, field)`). Its
    description is `Description(<field>, <answer>, <property>, <entry date>)`. It has no area, because a logbook
    is placed per property. Its reference is the new `ControlFollowUpText.EntrySourceRef(hit)` =
    `lbk:{LogbookEntryId}:{FieldId}:{FieldRuleId}`. The control `SourceRef` would be `ctl:0:…` for every entry,
    and the Adhoc create returns the first task for a repeated reference.
  - A SendReminder hit is never written for a Logbook (L1's validator), and the runner skips one if found.
- **Hit readers.** Every existing reader of `ControlRuleHits` gets `LogbookEntryId == null` added to its query,
  so logbook hits never mix into the control views: `ControlScopeReader.cs:172`, `ComplianceStatusService.cs:166`,
  `ControlReportReader.cs:67`, `ControlRuleConsequences.cs` (its control path, `:81`, `:156`, `:200`, `:232`,
  `:317`) and every query site in `ComplianceOfficeRegistrationService.cs` (`:285`, `:325`, `:356`) and
  `ComplianceOfficeRegistrationService.SideEffects.cs` (`:175`, `:181`, `:205`, `:247`). Today they select by link id or round case id, so they already
  exclude logbook hits. The filter is a guard, and their results do not change for any existing data.

### The M6 hook

New `Services/ComplianceLogbooks/ILogbookWorkerAccess.cs` with
`Task<bool> CanUseAsync(int sdkSiteId, int propertyId, CancellationToken ct)`. In v1 it is exactly
`IUserPropertyAccess.HasAccessAsync`, the ListEvents gate at `EventsGrpcService.cs:219-226`. All four RPCs call
it, and nothing else in the logbook code checks access. When M6 is decided (with role rights, R17), its rule for
an "unticked" worker goes into this one class, and a test in L3 pins that every RPC goes through it.

### Angular (L3): Program

- **Program rail.** With the flag on, `program-page` renders a new child, `ComplianceLogbookRailComponent`, below
  "Sæt", inside `@if (flags.logbooks())`. The child injects the new `ComplianceLogbooksService` and reads
  `GET logbooks` (name and `propertyCount`, "på N ejendomme"), with the empty text "Ingen logbøger endnu. Opret
  en i Skabeloner.". With the flag off, the child is never created, so nothing new is injected or fetched and the
  existing program-page spec is unchanged.
- **New `ComplianceLogbookPlacementsDialogComponent`**, opened through `MatDialog`, with its own
  `ComplianceLogbooksService`. It holds the property list with tick boxes, the entry count per property, "Læg på
  alle ejendomme" and Gem/Annullér. Unticking a property that has entries shows "Logbogen fjernes fra appen på
  ejendommen. De N registreringer bliver i Status."
- Ids: `#complianceLogbookRail`, `#complianceLogbook-{id}`, `#complianceLogbookPlaceAll`,
  `#complianceLogbookPlacementsSave`.

### Tests (L3)

- **Unit**: the etag; the entry state machine; `LogbookWorkerAccess` equals the property gate.
- **Integration** (new `ComplianceLogbooks/*`, switch seeded on): placements PUT (revive, remove, all or nothing,
  unknown property); `ListLogbooks` lists only placed, live Logbook templates, with rules; create, upload and
  submit makes one local case with no folder and Status 100, and writes no Compliance, planning or calendar row;
  a replay of each RPC answers `replayed` and writes nothing; a changed form answers `FAILED_PRECONDITION`;
  another worker's entry_key answers `ALREADY_EXISTS` on create and `NOT_FOUND` on upload and submit; a
  same-site key with another property or logbook answers `ALREADY_EXISTS`; submit before the case exists answers
  `FAILED_PRECONDITION`; placements of a ScheduledControl or removed template answer 404; no PropertyWorker answers `PERMISSION_DENIED`; switch off
  answers `UNIMPLEMENTED` and no capability; rule hits on submit (RequirePhoto with and without the photo,
  CreateFollowUp makes one Adhoc task); the control status, report and office readers ignore a logbook hit;
  Delete and the type switch are refused while placed or with entries.
- **Vitest**: the rail (flag on and off) and the placements dialog.
- **Playwright** (CI, new `compliance-logbook-placements.spec.ts`): place on two properties, then "Læg på alle
  ejendomme", then remove one. Screenshots: `logbog-program-rail`, `logbog-placering-dialog`.

## L4 (10d): flutter-eform

Size L. Repo `/home/rene/AndroidStudio/flutter-eform`, package `microting_mobile`. Deps: L3 and A1. René does the
store release (no version bumps from agents). The app release goes out with the server release, and an older app
sees nothing.

- **Gate.** `server_capabilities.dart` gets `logbooks`. Without it, there is no "+" and no logbook code path.
- **Entry point.** A FloatingActionButton "+" on the home screen opens the "Registrér" sheet. In v1 the sheet
  holds only "Opret logbog" (menu_book), per Q-S5; Stempl ind, Ny adhoc opgave, Scan udstyr and Foto til arkivet
  are not built.
- **Flow.** First "Hvilken ejendom?", shown only when the app is on "Alle ejendomme"; it uses `ListProperties`.
  Then "<ejendom> · Hvilken logbog?", the property's placed logbooks from `ListLogbooks`, with an empty text when
  there are none. Then the checklist with the same field widgets and rules (field_rules) as a task, the comment
  field ("Kommentar") and "Gem". Photos go only into the form's Picture fields, which is also all
  `HasPhotoAsync` counts (`ControlRuleRunner.cs:248-254`). The free "Tilføj kommentar eller billede" row with a
  photo not tied to a field is C1's (rules 4c), not L4's. On Gem the app checks the rules, as on a task,
  then queues the entry.
- **Decoupling.** `FormFieldsBlock` (`form_fields_block.dart:44-72`) and the field widgets take an `Event` today,
  and nine existing test files build it with `FormFieldsBlock(event: …)`. That constructor stays as it is. L4
  adds a second constructor, `FormFieldsBlock.source(…)`, over a small `FormFieldsSource` (the fields, the
  answers, an on-change callback and the evidence state). The photo path is behind a `FormPhotoPort` interface
  (`watchPhotosForField`, `nextPhotoSlot`, `capturePhoto`). Its Event implementation wraps today's
  `EventsActionsCubit` calls (`form_fields_block.dart:1370-1410`, and the same coupling in `control_fields.dart`
  and `entity_field.dart`). Its logbook implementation writes `LogbookEntryPhotos`. The `event:` constructor
  builds the Event implementations, so `TaskPage` and the existing task tests are unchanged.
- **Offline.** New Drift tables:
  - `LogbookDefinitions`: `propertyId`, `logbookId`, `name`, `etag`, `fieldsJson`, `fetchedAtUnix`. It is the
    cache for an offline pick.
  - `LogbookEntryDrafts`: `entryKey` (UUID), `propertyId`, `logbookId`, `etag`, `valuesJson`, `comment`,
    `state` (draft/queued/sent/failed) and `createdAtUnix`.
  - `LogbookEntryPhotos`: `entryKey`, `fieldId`, `localPath`, `requestId`, `uploaded`.

  These come with a schema version bump and a migration test that keeps the outbox. New outbox ops:
  `CreateLogbookEntryOp`, `UploadEntryPhotoOp` and `SubmitLogbookEntryOp`. Their payloads carry `entryKey` and
  no `eventId`. `outbox_task_key.dart`'s `_taskKeyOf` gets one new branch: no `eventId` but an `entryKey` gives
  `logbook:<entryKey>`, so the three ops drain in order. Payloads with an `eventId` get the same key as today. `FAILED_PRECONDITION` keeps the draft, refetches the logbook and
  asks the worker to check the form. `PERMISSION_DENIED` and `UNIMPLEMENTED` mark the draft failed and show it
  in the outbox screen.
- **Tests** (App): unit tests for the op encode/decode, the DAO, ordering and the migration; widget tests for the
  sheet (capability on and off), the two pickers and the entry page with rules; an end-to-end run as the Linux
  desktop app against a local test server (never :5000/:5001).

## L5 (10e): Status and Rapporter

Size M (L if open point 2 is B). Plugin only, on Compliance (ny) pages only, behind both switches.

- **Status.**
  - New endpoints on `ComplianceStatusController`'s route, in a new `ComplianceLogbookStatusController` so the
    existing controller's contract is unchanged:
    - `GET control-status/logbooks?from&to`: one row per logbook template with a placement. It answers `{
      templateId, name, propertyCount, entryCount, deviationCount, openFollowUps }`.
    - `GET control-status/logbooks/{templateId}/entries?from&to&propertyId`: one row per Submitted entry. It
      answers `{ entryId, submittedAt, propertyName, workerInitials, followUpTaskIds, status, answers[] }`.
      `status` is "Registreret" or "Opfølgning åben" (an open follow-up, through
      `ControlScopeReader.OpenAdhocTasks`).
  - Service: `Services/ComplianceLogbooks/LogbookStatusReader.cs`. It reads the answers with `CaseRead` on the
    entry's case.
  - Angular: with the flag on, `status-page` renders a new child, `ComplianceLogbookStatusPanelComponent` (inside
    `@if (flags.logbooks())`), with the packs "Logbog · <name> · udfyldes ved behov" below the sets. The reports
    page's logbook choice is a new child of the same kind.
    Their key figures are entries, with a deviation, and open follow-ups, not "udført %". Expanding a pack lists
    one row per entry (Nr., Dato kl., Ejendom, Oprettet af, Opfølgning, Status), and a row expands to its answers.
    A follow-up links to Adhoc.
- **Rapporter.**
  - `GET reports/form` gains an optional `logbooks` list. `POST reports/render`'s spec gains an optional
    `logbookTemplateId`. When it is set, the renderer builds "Logbog · <name>": one report per CHR, as the
    control reports are. It has the key figures, one row per entry with its answers, the deviations and
    follow-ups, and a photo appendix. It uses initials only.
  - Both fields are additive, so the existing callers and specs are unchanged.
  - Saving a logbook report to the Arkiv with the monthly update is not in v1 *(open point 4)*.
- **Tests.**
  - Integration: a pack row's counts; the entry rows and their status with an open and a closed follow-up; Open
    entries are not shown; the control packs are unchanged by a logbook entry on the same property; a rendered
    report holds the rows.
  - Playwright (CI, new `compliance-logbook-status.spec.ts`). Entries are seeded with `runMariadbSql`
    (`eform-client/playwright/e2e/plugins/backend-configuration-pn/db-helpers.ts:50`): a done SDK case (status 100)
    with its field values in the SDK database, then the `LogbookPlacements`/`LogbookEntries` rows in the plugin
    database. There is no test-only endpoint. Status pack expanded to a row; the report preview. Screenshots:
    `logbog-status-pakke`, `logbog-status-raekker` and `logbog-rapport`.

## Angular gating

One rule for every phase-10 screen: render new UI only while `ComplianceFeatureFlagsStore.logbooks()` is true.
Fetch nothing new while it is false. Put new calls in new services, and inject them only in new child components
and dialogs, which an existing page creates inside `@if (flags.logbooks())` or opens through `MatDialog`. An
existing page component never injects a new service itself. Then an existing spec, which provides none of them,
never resolves one. As a result, the existing specs (templates-page, template-editor, program-page, status-page,
reports-page, module-tabs, areas-page, planning-page) need no new providers and no edits. The Playwright specs
that do not seed the switch row see today's pages.

## What existing tenants see

Nothing (see "Hard rule"). Release C adds empty tables and one nullable column. The one known side effect is for
tenants that turn logbooks on: their logbook cases also show in the generic eForm "Cases" page for that checklist
(admin only).

## Order and releases

L1 (plugin PR) → L2 (base release C, its tag and the cascade) → L3 (plugin PR) → L4 (app PR to master; René
releases) and L5 (plugin PR). L4 and L5 can run in parallel after L3.

## Open points for René

Each one lists the options, the impact of each and the recommendation, which is what this spec assumes. All four are
**pending René** on his decision page (ids L2-index, L5-logpage, L3-switch, L5-archive); a different pick changes
only the step named.

1. **PropertyWorkers unique index (L2) (L2-index).**
   - A. A full unique index, as the roadmap says. The old page's re-assign then fails unless the old pages use
     R13's revive service, and existing duplicates must be merged. Both are changes for existing tenants.
   - B. Unique among live rows only, through a generated `LiveWorkerKey`. The old re-assign keeps working, but
     existing live duplicates must be merged and an old double assign answers an error.
   - C. No index in release C. Nothing changes for tenants, and the index is decided with R13's open question 1.
   - **Recommended: C.**
2. **The separate "Logbøger" page (L5-logpage)** (Skallen `adm/haendelser.html`: Liste, Resultater, Rapporter).
   - A. Not in v1; Status and Rapporter cover it.
   - B. A new tab after Rapporter in L5 (the three tab-list specs are extended); L5 becomes L.
   - C. A later step, L6.
   - **Recommended: A.**
3. **Turning the logbook switch on (L3-switch).**
   - A. A config row set by Microting, with no UI, as with shared areas.
   - B. A toggle next to the module switch.
   - **Recommended: A.**
4. **Saving a logbook report to the Arkiv (L5-archive)** with the monthly update.
   - A. Not in v1.
   - B. In L5.
   - **Recommended: A.**

## Not built in phase 10

- The other "+" entries (Q-S5).
- Logbooks inside control sets (Q-S4).
- Placement per area.
- Editing or deleting a submitted entry.
- Reminders on logbooks.
- A per-worker Compliance filter (M6, deferred; the hook is ready).
- The eBoard-opgave card (EB3).
