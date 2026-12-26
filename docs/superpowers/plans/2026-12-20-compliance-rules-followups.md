# Compliance rules, follow-ups and reminders (part 4, release 4b) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The conditions stored since part 2 start to run. When a worker answers a control round, the server records each rule that fires and never refuses the completion. A new eForm app asks for the photo or comment on the spot, shows unit and limits, and renders Signature, SOP (ShowPdf) and info (None) fields. A fired "opret opfølgning" becomes an Adhoc follow-up with optional group and urgency, and a fired "send påmindelse" becomes a `control_reminder` push to the worker. A tenant with the switch off sees nothing new, and every app version in the field still finishes every task it could finish before.

**Architecture:** On the server, one runner (`IControlRuleRunner`) evaluates a done case's stored answers against its form's `FieldRules`. It runs after `CompleteEvent` has completed the case, on a replayed completion, and after "Udfør fra kontoret". It inserts one `ControlRuleHits` row per fired rule; that row's unique key is the idempotency authority. Then it finishes every pending consequence of the case: follow-ups through the in-process `CreateFollowUp`, reminders through the task-reminder outbox with the new kind `control_reminder`, which the service delivers with its own message. The read path adds unit, limits, decimals, rules and two markers to the `FormField`s of control-template forms only, in the two places that build fields: the end of `LoadFieldsByTaskIdAsync` (`ListEvents`, `GetEvent`, the completion echo) and the end of ListChanges' own `ReadFormsAsync`. The app stores the new fields (schema 22), evaluates the rules locally and blocks "Afslut" until the evidence is there, but never for a photo when the round has no Picture field (warn only, René's ruling on Q2).

**Tech Stack:** .NET 11 (net11.0), EF Core on MariaDB (Pomelo), gRPC (proto3 `optional`), NUnit, NSubstitute, Testcontainers. Angular 21 with Vitest specs run by `ng test` (the spec's "Jest" column). Playwright (CI only). Flutter 3.47 / Dart 3.13 with Drift and `flutter test`, and the Linux desktop target for the run against a local server.

**Spec:** `docs/superpowers/specs/2026-12-19-compliance-status-reports-design.md` (approved; its "Decided by René" section is binding). This plan covers release 4b only: p4s1 (R5, T3, T8) and p4s2 (R6, R7). It builds on 4a (`docs/superpowers/plans/2026-12-19-compliance-status-office.md`, PR #1639): `ControlRuleHits`, `ControlOfficeRegistrations`, `AdhocFollowUpCreateModel.AssigneeSiteId/DeadlineDate/CreatorName` and the Status tab already exist on this branch and are used, not re-created.

**Corrections to the spec (rulings in this plan, each my call):**

1. **`rules_aware` cannot do what section 5 says.** "A client that does not send it gets a required Signature field as not required" has to happen on the reads (`ListEvents`, `GetEvent`, `ListChanges`, the completion echo), and those requests carry no such flag. `FormField` therefore gets two more optional fields, `optional bool control = 15` and `optional bool rules_required = 16`. On a field of a control form, `required` (5) is what an older app can satisfy (false for a Signature field), and `rules_required` is the template's real "Påkrævet". `CompleteEventRequest.rules_aware = 11` stays as specified, logged only.
2. **None, ShowPdf and Signature render only on control forms.** Today the app hides None and shows "unsupported" for ShowPdf and Signature on every form. If the new app rendered them everywhere, a worker would see a change on a form without conditions, which is an anti-goal. The app renders them only when `control` is set, and the server sets it only on fields of control-template forms with the switch on.
3. **Part 2's switch is not cached** (`ComplianceModuleSwitch.IsEnabledAsync` queries every time). The new paths read it once per RPC, which is one indexed query, and never cache it across requests: a switch turned off takes effect at once.
4. **The SOP is resolved by field id, not by `value`.** `MapToFormField` handles the CaseRead `Field` wrapper in its generic branch, so a ShowPdf field's `value` is not a reliable hash. `GetAttachment(FIELD_PDF, index = field id)` resolves the PDF on the server from the field's translations.
5. **Rules are evaluated on the stored answers, after the case is completed.** Section 5 orders "evaluate, then complete, then write hits". Because the server never refuses, evaluating after completion on the stored (bundle-merged, canonical) values gives the same result. It also lets a replay evaluate again and finish what a crash left.

## Global Constraints

- The binding rule: no existing tenant may experience any change in what they already use. Every new path reads `BackendConfigurationSettings:ComplianceModuleEnabled` (`ComplianceModuleSwitch.IsEnabledAsync`) first. With it off: no part 4 table is read, no new `FormField` field is filled, `GetServerInfo` lists no new capability, and the code path is today's. The one exception keeps an old app able to finish: a `Signature` field of a control-template form is always sent with `required = false`, whatever the switch says (Task 4, rule I1). No template saved before 4b can hold a Signature field (today's `OfferedFieldTypes`), so no recorded output changes, and a form with no required Signature field reads nothing new. With it on, only forms whose `CheckListId` is in `ControlTemplates` get anything new. The old Compliance pages, Overview, Index, EformColumns, the three export modes, the M6 follow-up endpoint, `GetAttachment(CALENDAR_FILE)`, `task_due` payloads and every recorded output give byte-identical results.
- Old app versions keep working. New proto fields and enum values are optional and take new numbers only (`FormField` 10-16, `FieldRuleWire`, `CompleteEventRequest` 11, `AttachmentSource.FIELD_PDF = 4`). No `contract_version` bump (stays 2). **The server never refuses a completion from any client because of a rule.** A missing photo or comment is recorded as `EvidenceMissing`. A failed rule run, follow-up or reminder never fails a completion or an office registration: they run in try/catch, go to Sentry with identifiers only, and leave the hit for the next replay.
- Migrations only in eform-backendconfiguration-base, only `CreateTable`/`CreateIndex`. 4b has none: its only base change is the outbox kind `control_reminder`, a constant. No new column on any existing table. No SDK schema change, no SDK release.
- All .NET projects on .NET 11 (`net11.0`, SDK 11.0.x).
- Existing tests are never edited to make them pass. A recorded test that has to change is a stop: report it. **The only sanctioned edits are the ones René approved (Q1, Q3), listed exactly under "Approved edits of existing tests" at the end of this plan**; the steps that make them are marked "(Q1)" and "(Q3)". Q2 was answered "warn only", so no fixture is edited. Tests written in 4a on this branch (PR #1639, not yet on `stable`) count as existing.
- Constructor rule: no existing class gets a required new constructor parameter. A new dependency is an optional last parameter defaulting to `null`, and `null` means today's behaviour (`EventsGrpcService`, `DocumentsGrpcService`, `ComplianceOfficeRegistrationService`).
- Every new controller is `[Authorize(Roles = EformRole.Admin)]` + `[ServiceFilter(typeof(ComplianceModuleFilter))]` under `api/backend-configuration-pn/compliance-module` (404 while off). `ComplianceModuleControllersTests` must pass unedited. Admin-only; no roles (R9 not built).
- New services follow part 3's convention: an interface plus its class, registered from one `ControlRulesRegistrations.Add(services)` call next to `CompliancePlanningRegistrations.Add(services)` (`PN/EformBackendConfigurationPlugin.cs:329`) and in the test base. Error keys go in one constants class per feature, with texts in `PN/Resources/localization.json`.
- English identifiers, Danish UI text, exactly as given here. Every new UI string is an i18n key in the plugin's `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts`, `ukUA.ts`. Before adding a key, grep both the `'Key':` and the `Key:` form in every language file; an existing key is reused, never duplicated. App strings go in the app's ARB files (`ML/l10n/app_da.arb`, `app_en.arb` and the other existing ARB files), Danish first.
- SCSS lives in eform-angular-frontend (`HOST`). First search its `eform-client/src/scss/` for a style that fits; only then add the rule to `eform-client/src/scss/components/_workspace-patterns.scss`, scoped under `body.theme-eform`, as its own commit there. No per-component `.scss` in the plugin.
- **Tests and where they run.** DB-backed tests run in CI only: the plugin's `INT` (Testcontainers) and the base test project. Locally, run only `dotnet build` and `UNIT`. Service: the new pure tests live in their own namespace, `ServiceBackendConfigurationPlugin.Integration.Test.ControlReminders` (folder `SPT/ControlReminders/`), with no `[SetUpFixture]`, as `SPT/SendLog/NotificationDispatchSetTests.cs:24-25` does. They are the only service tests that may run locally, and only with exactly `dotnet test SPT --filter "FullyQualifiedName~Integration.Test.ControlReminders."`. Every other service test, `TaskReminderMessagesTests` included, sits in a namespace whose `[SetUpFixture]` runs EnsureDeleted/Migrate on localhost:3306 (`SPT/TaskReminders/TaskReminderDatabases.cs:35-44`), which locally is René's database. Those tests, and the one new DB test (in `SPT/TaskReminders/`, using that CI harness), run **in CI only**; no local command in this plan runs them (my call: no new Testcontainers infrastructure in the service for one test). App: `flutter test` in `packages/microting_mobile` locally and in CI (`unit-tests.yml`, `linux-tests.yml`). The check against a server runs **the app as the Linux desktop app** (`flutter run -d linux`) on this host, never on a phone or emulator (Task 17). Verify CI with `gh pr checks` / `gh run view`. Every plugin task's last CI check includes the baseline run and the guard run (below), green, with no existing test edited; the steps do not repeat this.
- Playwright runs in CI only and follows this repository's `CLAUDE.md`: every wait bounded by `UI_TIMEOUT`/`API_TIMEOUT`/`SLOW_API_TIMEOUT` from `PW/wait-helpers.ts`; every response awaited through `waitForApiResponse(page, description, predicate, timeout)`; no `page.waitForTimeout()`; retries forbidden; locators scoped, no bare `.first()` or `{ force: true }`; `mat-menu` items through `.cdk-overlay-container`; `test.setTimeout` sized and commented. Classify a red shard (rule 10) before touching code.
- Stage files by name in a separate call from the commit; never `git add .` or `git commit -a`, no bare `git stash`, no `git clean`. Before every commit, run the code-reviewer and code-simplifier subagents in parallel. Every commit message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never edit, build or restart in the host tree `eform-angular-frontend` or its :5000/:5001/:4200 servers from a worker; Task 17's local run is the controller's.
- Release cascade (pre-approved): base (new kind) → nuget → plugin and service bump → **service PR merged and released first** (Task 9), so a deployed plugin never meets a service that does not know `control_reminder` → plugin PR (after #1639 is merged; merge `stable` in) → the reminder gate `BackendConfigurationSettings:ControlRemindersEnabled` turned on per tenant once that tenant runs the released service (Task 8, I7) → app PR last. The server ships before the app and advertises `"field_rules"`; the app follows. A pull request merges when all relevant checks are green (CLA, FOSSA, Codacy ignored).
- **App-specific.** Work in the app worktree only. Protos are copied byte-identically from `PN/Protos/` into `packages/microting_mobile/proto/` and regenerated with `tool/gen_proto.sh`, and the generated files are committed. Drift code is regenerated with `dart run build_runner build --delete-conflicting-outputs`. Every new behaviour is gated by a field an old server never sends (`control`, `rules`, `unit`, `rules_required`) or by the `field_rules` capability. A form without them renders, counts and finishes exactly as today, and `FieldKind.isRendered`/`isStructural` are not changed. No new pub dependency (my call: the signature pad is a `CustomPainter`, and the SOP opens through the existing `document_page.dart`/`OpenFilex` path).
- **Service-specific.** The deliverer picks the message by `Kind`. `task_due` rows are built and sent exactly as today; `TaskReminderMessagesTests.TaskDue_WithoutBadge_IsByteIdenticalToTheMessageBeforeBadges` and every other existing service test pass unedited.

## Review Focus

1. **A `RequirePhoto` rule fires on a round that has no Picture field.** This happens when part 1's frequency leaves the Picture field out this round, or with a template saved before 4b. The app must not block "Afslut" forever: with no Picture field in the round's form the photo demand is dropped, and the server records `EvidenceMissing`. (Task 15, `finish_ruleDemandsPhoto_roundWithoutPictureField_notBlocked`; Task 6, `ControlFollowUpRun_RequirePhoto_NoPictureFieldInRound_EvidenceMissing`)
2. **A rule's group has no live members on this property.** A template is rolled out to many properties, and a group may be empty on one of them. The follow-up must still be made, "Til fordeling" and without the group, instead of failing on every replay. (Task 8, `ControlFollowUpRule_GroupWithoutMembersOnProperty_TilFordeling`)
3. **A backdated completion whose reminder evening has already passed** (done date + days, 20:00 property time, before now). No outbox row is planned, which the deliverer would only expire, `RemindOn` is still recorded, and the completion is unaffected. (Task 8, `ControlFollowUpReminder_DayAlreadyPast_NotPlanned_RemindOnSet`)
4. **A phone upgrading from schema 20 straight to 22.** The `from < 21` step creates the pilot tables with today's definition, which already has the new columns, so the `22` step must not add them a second time. (Task 13, `migration_v20_to_v22_doesNotAddColumnsTwice`)
5. **A Signature uploaded through `UploadPhoto` with its field id** must neither show in a Picture field's photo strip in the app nor count as photo evidence on the server: evidence counts Picture fields only. (Task 6, `ControlFollowUpRun_SignatureIsNotPhotoEvidence`; Task 14, `signature_isNotShownInPictureStrip`)
6. **Two finishers on two Galera nodes.** A named lock (`GET_LOCK`) is node-local on Galera, so `CreateFollowUp`'s lock cannot be what stops a second task. Each follow-up hit is claimed with one conditional update, and only the request that changed the row creates the follow-up; a stale claim (a crash after claiming) is taken over. (Task 8, `ControlFollowUpRule_TwoParallelCompletes_OneHitOneTask`, `ControlFollowUpRule_StaleClaim_TakenOver`)

## Paths

- Plugin: this worktree `eform-backendconfiguration-plugin-p4b`, branch `feat/compliance-rules-followups` from 4a's head `30be43704`. `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`; `SVC` = `PN/Services`, `CTL` = `PN/Controllers`, `MOD` = `PN/Infrastructure/Models`, `GRPC` = `SVC/GrpcServices`. `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`. `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`, `CM` = `NG/modules/compliance-module`. `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`. `HOST` = sibling repository eform-angular-frontend (SCSS only).
- `BASE` = new worktree `eform-backendconfiguration-base-p4b` (sibling) from `origin/master` `2ec42c2` (last release 11.0.14), branch `feat/control-reminder-kind`. `CONST` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Const`, `HELP` = `.../Infrastructure/Helpers`, tests `BASE/Microting.EformBackendConfigurationBase.Tests`.
- `SVCREPO` = new worktree `eform-service-backendconfiguration-plugin-p4b` (sibling) from `origin/stable` `abe3333`, branch `feat/control-reminders`. `SP` = `SVCREPO/ServiceBackendConfigurationPlugin`, `TR` = `SP/Infrastructure/TaskReminders`, `SPT` = `SVCREPO/ServiceBackendConfigurationPlugin.Integration.Test`. Base reference today 11.0.12 (`SP/ServiceBackendConfigurationPlugin.csproj:29`).
- `APP` = new worktree `/home/rene/AndroidStudio/flutter-eform-p4b` from `origin/master` `aa244e95`, branch `feat/compliance-field-rules`. `ML` = `APP/packages/microting_mobile/lib`, `MT` = `APP/packages/microting_mobile/test`, `MP` = `APP/packages/microting_mobile/proto`.

Anchors checked against: plugin `30be43704`, BASE `2ec42c2`, service `abe3333`, app `aa244e95`.

**Integration fixtures.** Every new plugin fixture lives in `INT/ControlSets/Rules/`, namespace `BackendConfiguration.Pn.Integration.Test.ControlSets`. That namespace is the one part 3's `NewTableGuard` exempts, and these fixtures read `ControlTaskLinks`. A fixture that writes or reads part 4 tables has a class name starting with `ControlFollowUp`, the 4a `PartFourTableGuard` prefix it exempts, so the guard file is not edited. Baseline fixtures (switch off) start with `RulesBaseline` and are therefore checked by the guard. Every fixture derives `ControlFollowUpTestBase` (Task 0).

**The baseline run** (CI): the 4a baseline filter plus `FullyQualifiedName~RulesBaseline|FullyQualifiedName~EventsGrpc|FullyQualifiedName~DocumentsGrpc|FullyQualifiedName~FieldFrequencyApp|FullyQualifiedName~TaskBadge|FullyQualifiedName~TaskReminder`, plus all of `UNIT`. **The guard run** is the whole of `INT`.

## Order and parallel work

| Task | Repo | Depends on | Parallel with |
|---|---|---|---|
| 0 Baseline recordings (gRPC, reminders), 4b test base | plugin | — | 1, 2, 7 |
| 1 `control_reminder` kind, release, bumps | base → plugin, service | — | 0, 2, 7 |
| 2 Pure rule code: `RuleActionValue`, evaluator (p4s1/p4s2) | plugin | — | 0, 1, 7 |
| 3 Templates: new field types, ActionValue options, locked urgency, SOP upload (p4s1/p4s2) | plugin | 2 | 4, 7 |
| 4 Wire: protos, `field_rules`, wire mapping, form-field enrichment (p4s1) | plugin | 0, 2 | 3, 7 |
| 5 `FIELD_PDF` and Signature upload (p4s1) | plugin | 3, 4 | 6, 7 |
| 6 Rule run on completion: hits, never refuse, replay (p4s1) | plugin | 0, 2, 4 | 5, 7 |
| 7 Follow-up model: group and urgency (p4s2) | plugin | 0 | 2-6 |
| 8 Consequences: follow-ups, reminders, office rules, `RemindOn` (p4s2) | plugin | 1, 6, 7 | 9-11 |
| 9 Service: deliver `control_reminder`; contract doc (released before the plugin goes live) | service (+ plugin doc) | 1 | 8, 10, 11 |
| 10 Angular: field types, SOP, preview (p4s1) | plugin (+ HOST SCSS) | contracts of 3 | 8, 9, 11 |
| 11 Angular: "Gruppe" and "Haster" (p4s2) | plugin | contracts of 3 | 8-10 |
| 12 Playwright | plugin | 3, 10, 11 | 13-16 |
| 13 App: protos, schema 22, codec (p4s1) | app | contract of 4 | 9-12 |
| 14 App: unit and limits, None, SOP, Signature (p4s1) | app | 13 | 15, 16 |
| 15 App: rules and "Afslut" (p4s1) | app | 13 | 14, 16 |
| 16 App: `control_reminder` push (p4s2) | app | contract of 9 | 13-15 |
| 17 Release and the Linux-desktop check | all | 0-16 | — |

Spec steps map so: p4s1 = Tasks 2 (evaluator), 3 (types, SOP), 4, 5, 6, 10, 12 (first test), 13, 14, 15; p4s2 = Tasks 1, 2 (`RuleActionValue`), 3 (options), 7, 8, 9, 11, 12 (second test), 16. Dependency order as in the spec: 4a's p4s3/p4s4 are already in place, and p4s1's hits (Task 6) come before p4s2's consequences (Task 8).

---

### Task 0: Baseline recordings and the 4b test base

The records are made before any 4b product code. Every later task reproduces them byte for byte with the switch off, and with the switch on for a non-template form.

**Files:**
- Create: `INT/ControlSets/Rules/ControlFollowUpTestBase.cs`, `INT/ControlSets/Rules/RulesBaselineRecordingTests.cs`, `INT/TestData/RulesBaseline/*`

**Interfaces:**
- Consumes: 4a's `ComplianceStatusTestBase` (`SeedRunningControlAsync`, `SeedRoundAsync`, `FollowUpSutAsync`, `UseRecordedAdhocSettingsAsync`, `NeverSwitchedOnAsync`), `ControlSetsRecording.AssertAsync`, `StableNames`, and the way `FieldFrequencyRoundTestBase` (`INT/FieldFrequencyAppTests.cs:297-326`) builds `EventsGrpcService` with a fake S3
- Produces:

```csharp
public abstract class ControlFollowUpTestBase : ComplianceStatusTestBase
{
    // EventsGrpcService / DocumentsGrpcService as DI builds them, with every optional service this plan adds once it exists.
    protected Task<EventsGrpcService> EventsSutAsync(int sdkSiteId);
    protected Task<DocumentsGrpcService> DocumentsSutAsync(int sdkSiteId);
    // A control template form whose fields are given as (type, label, required, frequency, rules), written through
    // ComplianceTemplateService so FieldRules rows are real; returns the CheckListId and the field ids in order.
    protected Task<(int CheckListId, IReadOnlyList<int> FieldIds)> SeedControlTemplateAsync(params TemplateFieldSeed[] fields);
    // An ordinary (non-template) form with the same field shapes, for the "only templates" checks.
    protected Task<int> SeedOrdinaryFormAsync(params TemplateFieldSeed[] fields);
}
public sealed record TemplateFieldSeed(string FieldType, string Label, bool Required = false,
    IReadOnlyList<string>? Options = null,   // Danish option texts of a SingleSelect / MultiSelect, in display order
    IReadOnlyList<ComplianceFieldRuleModel>? Rules = null, string? Unit = null, string? Min = null, string? Max = null, int? Decimals = null,
    FieldFrequencyUnit? FrequencyUnit = null, int? FrequencyEvery = null);
```

- [ ] **Step 1: Write the recordings** (`RulesBaselineRecordingTests`; the switch is never set). Seed one property with a control round on a template (Number with unit and limits, a SingleSelect, a CheckBox, a Picture; rules on all three) and an ordinary planning with the same field shapes. Record into `TestData/RulesBaseline/`:

```csharp
Record_ListEvents_Fields(template|ordinary)      // Event.fields of the day, proto JSON (Google.Protobuf JsonFormatter, field names preserved)
Record_GetEvent_Fields(template|ordinary)
Record_GetServerInfo                              // capabilities in order, contract_version, min versions
Record_ListChanges_Fields(template|ordinary)     // the changed events' fields from ListChanges (its own ReadFormsAsync path), proto JSON
Record_GetAttachment_CalendarFile                 // content type, file name, SHA-256 of the bytes, and the status of index -1 and of an unknown source (99; not 4, which becomes FIELD_PDF)
Record_CompleteEvent_OldApp(template|ordinary)    // a request without field 11 or request_id: the response JSON and the rows written (Cases, FieldValues, Compliances, PlanningCaseSites), StableNames tokens
```

A test writes its file when it is missing and otherwise asserts it. Run once in CI, take the written files from the run's artefacts, commit them, and run again. Expected: PASS twice.
- [ ] **Step 2: Build the test base** with only today's services (later tasks add theirs). CI: the guard run is green.
- [ ] **Step 3: Commit** `test: record app reads, completion and attachments before field rules`.

### Task 1: The `control_reminder` kind, release and bumps (p4s2)

**Files:**
- Modify: `CONST/TaskNotificationKinds.cs:30-34` (one constant), `HELP/TaskNotificationOutbox.cs:106` (`KnownKinds`)
- Create: `BASE/Microting.EformBackendConfigurationBase.Tests/TaskNotificationControlReminderUTest.cs`
- Then modify: plugin `PN/BackendConfiguration.Pn.csproj:289` (11.0.13 → the released version), service `SP/ServiceBackendConfigurationPlugin.csproj:29` (11.0.12 → the same)

**Interfaces:**
- Produces: `TaskNotificationKinds.ControlReminder = "control_reminder"` (16 characters, which fits `Kind`'s `StringLength(16)`), accepted by `TaskNotificationOutbox.PlanAsync`.

- [ ] **Step 1: Write the failing tests**

```csharp
Plan_ControlReminderKind_Accepted_KeyedLikeTaskDue   // planned Pending; a second PlanAsync with the same key inserts nothing
Plan_UnknownKind_StillRefused                        // "control_reminders" (17 chars) and "task_late" -> ArgumentException
```

- [ ] **Step 2: Build** the base solution. Expected: fails on the missing constant.
- [ ] **Step 3: Add** the constant and add it to `KnownKinds`. No migration.
- [ ] **Step 4: Push, open the base pull request.** CI (base tests) green. Commit `feat: control_reminder task notification kind`.
- [ ] **Step 5: Release and bump.** Merge when green, release through the normal workflow, and confirm the version on nuget.org from the release run's log with `gh`. Bump the plugin and the service and build both. Note in both PRs what the bump carries besides the kind: the plugin goes from 11.0.13 and gets 11.0.14's additive tables (`#908`, shared calendar); the service goes from 11.0.12 and gets both 11.0.13 and 11.0.14. Every one of those tables is created empty (my call: harmless, and no part 5 code uses them yet). Commit in each repo `chore: use the base with the control_reminder kind`.

### Task 2: Pure rule code (p4s1, p4s2)

No database: the action-value format and the evaluator. (The wire mapping needs Task 4's generated `FormField` and lives there.)

**Files:**
- Create: `SVC/ControlRules/RuleActionValue.cs`, `SVC/ControlRules/ControlRuleEvaluator.cs`, `SVC/ControlRules/ControlRuleModels.cs`
- Test: `UNIT/Services/RuleActionValueTests.cs`, `UNIT/Services/ControlRuleEvaluatorTests.cs`

**Interfaces:**
- Produces:

```csharp
// "7" (today's, still valid) or "7;g=12;u=1": days 1..365, optional ";g=<worker tag id>", optional ";u=1", in this order only.
// Digits are read as today's validator reads days (int.TryParse, NumberStyles.None, invariant): "007" is 7, "7;g=012" is group 12.
public readonly record struct RuleActionValue(int Days, int? WorkerTagId, bool Urgent)
{
    public static bool TryParse(string? value, out RuleActionValue result);
    public string Format();   // "7" when no group and not urgent, so a rule saved without options is stored as today
}
public sealed record RuleSpec(int RuleId, FieldRuleCondition Condition, string? ConditionValue, FieldRuleAction Action, string? ActionValue);
internal sealed record RuleField(int FieldId, string FieldType, decimal? Min, decimal? Max, IReadOnlyList<RuleSpec> Rules);
internal sealed record RuleEvidence(bool HasPhoto, bool HasComment);
internal sealed record FiredRule(int FieldId, int RuleId, FieldRuleAction Action, bool EvidenceMissing, string? ActionValue);
internal static class ControlRuleEvaluator
{
    // canonicalAnswers: field id -> the stored canonical value (option key(s) "|"-joined, "checked"/"unchecked", number text); absent = no value row.
    public static IReadOnlyList<FiredRule> Evaluate(IReadOnlyList<RuleField> fields,
        IReadOnlyDictionary<int, string?> canonicalAnswers, RuleEvidence evidence);
    public static bool TryParseNumber(string? text, out decimal value);   // comma or point, invariant, leading sign
}
// Public, as RuleSpec: the public IControlFormFields (Task 4) returns them.
public sealed record ControlFieldFacts(int FieldId, string FieldType, bool Mandatory, string? Unit, string? MinValue,
    string? MaxValue, int? Decimals, IReadOnlyList<RuleSpec> Rules, IReadOnlyList<string> OptionKeysInDisplayOrder);
```

Rules the tests pin:
- `Equals`/`NotEquals` on SingleSelect compares the option key, and on MultiSelect it means "contains" / "does not contain" the key (my call). CheckBox compares "checked"/"unchecked", and a missing or empty CheckBox value is "unchecked", as `CanonicalizeFieldValueAsync` stores it (`GRPC/EventsGrpcService.cs:4568-4587`). Any other field without a value fires nothing, `NotEquals` included (my call).
- `BelowMin` is `value < min`, `AboveMax` is `value > max`, and `OutsideLimits` is either, using whichever limit is set. A value that does not parse fires nothing.
- `RequirePhoto` fired with no photo, or `RequireComment` fired with no comment (whitespace counts as empty), sets `EvidenceMissing`. Several comment rules share the one comment. Follow-up and reminder rules never have `EvidenceMissing`.
- (Task 4) `ControlFieldWire.Apply`: `control = true` and `rules_required = Mandatory` on every field. `ControlFieldWire.Relax(FormField)` sets only `required = false` on a Signature field (used with the switch off, I1). Unit, `min_value`, `max_value` and `decimals` are sent only for Number, and only when set. `rules` carries every rule as `FieldRuleWire { id, condition, condition_value, action }`, where `condition_value` is what the app sees: for a select the 0-based index of the key in `OptionKeysInDisplayOrder` (the order `AppendKeyValuePairOptions` uses, `GRPC/EventsGrpcService.cs:995-1010`), "1"/"0" for CheckBox, and empty for Number conditions. A rule whose key is no longer an option is not sent. A Signature field gets `required = false`.

- [ ] **Step 1: Write the failing tests**

```csharp
// RuleActionValueTests (p4s2)
Parse_DaysOnly_AsToday("7") ; Parse_GroupAndUrgent("7;g=12;u=1" -> (7, 12, true)) ; Parse_UrgentOnly("3;u=1")
Parse_LeadingZeros_AsToday("007" -> 7, "007;g=012;u=1" -> (7, 12, true))
Parse_Refused(case)        // "", "0", "000", "366", "+7", " 7", "3,5", "7;u=1;g=12", "7;u=0", "7;g=0", "7;g=", "7;x=1", "7;g=12;u=1;", 256 chars
Format_RoundTrips_AndDaysOnlyIsBare
// ControlRuleEvaluatorTests (p4s1)
Evaluate_SingleSelect_EqualsAndNotEquals_OnOptionKey
Evaluate_MultiSelect_EqualsMeansContains
Evaluate_CheckBox_MissingValueIsUnchecked
Evaluate_Number_BelowAboveOutside_CommaOrPoint        // "2,5" and "2.5" both below min 3
Evaluate_OutsideLimits_UsesWhicheverLimitIsSet
Evaluate_Unanswered_FiresNothing_NotEqualsIncluded
Evaluate_NumberNotParsable_FiresNothing
Evaluate_RequirePhotoAndComment_EvidenceMissing        // with and without photo / comment; "  " comment is missing
```

- [ ] **Step 2: Run** `dotnet test UNIT --filter "FullyQualifiedName~RuleActionValue|FullyQualifiedName~ControlRuleEvaluator"`. Expected: build fails.
- [ ] **Step 3: Implement** as pure static code. `RuleActionValue` uses one anchored pattern `^([0-9]+)(;g=([0-9]+))?(;u=1)?$` on at most 255 characters, then `int.TryParse(…, NumberStyles.None, CultureInfo.InvariantCulture)` on each number, as `ComplianceTemplateValidator.cs:165` reads days today: days 1..365, group > 0 and fitting an `int`. A days-only value that parses today parses the same.
- [ ] **Step 4: Run** the classes and all of `UNIT`. Expected: PASS.
- [ ] **Step 5: Commit** `feat: rule action values and the field rule evaluator`.

### Task 3: Templates: new field types, follow-up options, locked urgency, SOP upload (p4s1, p4s2)

**Files:**
- Modify: `SVC/ComplianceTemplates/ComplianceTemplateValidator.cs` (`OfferedFieldTypes` :31-35; `Validate` :44-54; the days check :164-175 → `RuleActionValue`), `SVC/ComplianceTemplates/ComplianceTemplateErrors.cs`, `SVC/ComplianceTemplates/ComplianceTemplateService.cs` (`SaveAsync`, right after `Validate` at :257: the group check; `SaveAsync` is the one path of both `UpdateAsync` :210 and the draft publish `SaveFormAsync` :233, which `ComplianceTemplateDraftService.PublishAsync` :65 calls), `SVC/ComplianceTemplates/ComplianceTemplatePreviewMapper.cs` (the three types), `MOD/ComplianceTemplates/ComplianceTemplateModel.cs` (`ComplianceFieldModel.Sop`, `ComplianceFieldRuleModel.Urgent`), `SVC/ComplianceTemplates/LockedTemplates/EmbeddedLockedTemplateSource.cs:43-51` (`Normalize`), `PN/Resources/localization.json`
- Create: `SVC/ComplianceTemplates/ComplianceTemplateSopService.cs`, `IComplianceTemplateSopService.cs`, `CTL/ComplianceTemplateSopController.cs`, `MOD/ComplianceTemplates/ComplianceSopModels.cs`
- Test: `UNIT/Services/ComplianceTemplateValidatorPartFourTests.cs`, `INT/ControlSets/Rules/ControlFollowUpTemplateTests.cs`
- (Q1, approved) Modify existing tests: `UNIT/Services/ComplianceTemplateValidatorTests.cs:56-58` (drop the Signature, ShowPdf and None cases; FieldGroup stays) and `:64-80` (eight → eleven); `INT/ComplianceTemplateServiceTests.cs:332-335` (the refused type becomes `FieldGroup`)

**Interfaces:**
- Consumes: `RuleActionValue` (Task 2); `IWorkerTagMembershipService` for group liveness; `core.PdfUpload(localPath)`, `core.PutFileToStorageSystem(localPath, fileName)`, `core.GetFileFromS3Storage(fileName)` (eform-sdk `Core.cs:3478`, `:6832`, `:6675`)
- Produces:
  - `OfferedFieldTypes` = today's eight + `Signature`, `ShowPdf`, `None` (`ComplianceFormWriter`'s type lookup at `:68-70` follows automatically). `ComplianceFieldModel.Sop : ComplianceSopModel? { FileName, UploadedAt }` (read-only; null = none). `ComplianceFieldRuleModel.Urgent : bool?` with `[JsonIgnore(Condition = WhenWritingNull)]`: read only from locked JSON, folded into `ActionValue` by `Normalize` and null afterwards.
  - Routes (new controller): `POST templates/{id}/fields/{fieldId}/sop` (multipart `file`) → `OperationDataResult<ComplianceSopModel>`; `GET templates/{id}/fields/{fieldId}/sop` → the PDF; `DELETE templates/{id}/fields/{fieldId}/sop` → `OperationResult`. `IComplianceTemplateSopService.UploadAsync(int templateId, int fieldId, Stream pdf, string fileName, CancellationToken)`, `DownloadAsync(...)`, `DeleteAsync(...)`.

Rules the tests pin:
- None and ShowPdf take no options, limits or rules, and are never required (`RuleConditionNotForFieldType` / a new `FieldNotAnswerable` when Required is set). A Signature field may be required and takes no rules.
- ActionValue: `CreateFollowUp` accepts `RuleActionValue`. `SendReminder` accepts days only; a group or urgency there is a new `RuleOptionsOnlyForFollowUp`. The days range error stays `RuleDaysOutOfRange`. In `SaveAsync`, a `g=` that is not a live worker tag is a new `RuleGroupUnknown` (400, nothing written). Because `SaveAsync` is shared, the check covers a direct save and a draft publish alike; a refused publish keeps the draft (`PublishAsync`'s existing behaviour). `SaveDraftAsync` (:27-48) stores the draft JSON unvalidated as today and is not changed (my call: a draft is validated, group included, when it is published, as every other rule of a draft is). Membership on a property is checked at follow-up time, not here (Review Focus 2).
- No server rule ties `RequirePhoto` to a Picture field (René's Q2 ruling: warn only). The editor warns (Task 10), the app never blocks "Afslut" for a photo when the round has no Picture field (Task 15), and the server records `EvidenceMissing` (Task 6). No fixture is edited.
- Locked templates: `"urgent": true` on a `CreateFollowUp` rule becomes `"<days>;u=1"`, and on any other action it fails the definition load (as a bad field type does today). Locked templates have no group and no SOP in part 4.
- SOP: the template must be live and not locked, and the field must be a live ShowPdf field of its form; anything else is 404. The upload takes a PDF of at most 20 MB whose first bytes are `%PDF-`, else 400 "Kun PDF-filer på højst 20 MB". It stores the file as the host's visual editor does (temp file, `PdfUpload` → MD5 hash, `PutFileToStorageSystem(path, "<hash>.pdf")`, an `UploadedData { Checksum = hash, FileName = "<hash>.pdf", Extension = ".pdf", OriginalFileName }`). It writes the hash to `DefaultValue` of every live `FieldTranslation` of the field. Replacing a SOP writes the new hash; a delete clears `DefaultValue`. The old object stays in storage. One PDF for all languages (my call). A copied template gets no SOP (my call: the copy is a new field).

- [ ] **Step 1: (no gate)** Q1 is approved and Q2 is ruled (warn only); nothing blocks this task.
- [ ] **Step 2: Write the failing tests**

```csharp
// UNIT ComplianceTemplateValidatorPartFourTests
Validate_AcceptsSignatureShowPdfNone ; Validate_SignatureMayBeRequired_NoneAndShowPdfMayNot
Validate_FollowUpOptions(case)                 // "7;g=12;u=1" ok on CreateFollowUp; "7;g=12" on SendReminder -> RuleOptionsOnlyForFollowUp
LockedUrgent_FoldedIntoActionValue             // EmbeddedLockedTemplateSource.Parse + Normalize on an inline JSON
// INT ControlFollowUpTemplateTests (switch on)
Update_SavesSignatureShowPdfNone_AndRuleOptions_UnknownGroupRefused
Publish_DraftWithUnknownGroup_Refused_DraftKept   // the draft path through SaveFormAsync meets the same group check
Sop_UploadReplaceDelete_HashOnEveryTranslation_NonPdfRefused_LockedTemplate404
```

- [ ] **Step 3: Build; run `UNIT`.** Expected: fails.
- [ ] **Step 4: Implement**, then the (Q1) edits of the two existing test files, exactly as listed under "Approved edits of existing tests" and nothing more.
- [ ] **Step 5: Run `UNIT`; push.** CI: the classes, `ComplianceTemplate*`, `LockedTemplate*`, `ComplianceModuleControllersTests`, `ComplianceModuleBaseline*`.
- [ ] **Step 6: Commit** `feat: signature, SOP and info fields, and follow-up group and urgency on rules`.

### Task 4: Wire: protos, `field_rules` and form-field enrichment (p4s1)

**Files:**
- Modify: `PN/Protos/events.proto` (`FormField` :455-477; `CompleteEventRequest` :227-254; new `FieldRuleWire`), `PN/Protos/documents.proto:16-21`, `GRPC/EventsGrpcService.Contract.cs:134-146` (`GetServerInfo`), `GRPC/EventsGrpcService.cs:113-131` (two optional last parameters) and `:515-575` (`LoadFieldsByTaskIdAsync`: one enrichment call before `return result`), `GRPC/EventsGrpcService.ListChanges.cs:764-800` (`ReadFormsAsync` builds its fields itself through `ReadCaseFormAsync` + `CollectFieldsFromElement` and never calls `LoadFieldsByTaskIdAsync`: one enrichment call over every `FormRead.Fields` before it returns), `GRPC/EventsGrpcService.cs:1490-1496` (entry log gains `rulesAware`)
- Create: `SVC/ControlRules/ControlFieldWire.cs`, `SVC/ControlRules/IControlFormFields.cs`, `ControlFormFields.cs`, `ControlRulesRegistrations.cs`; `GRPC/EventsGrpcService.ControlRules.cs` (partial: `EnrichControlFieldsAsync`, and later Task 6's hook)
- Modify: `PN/EformBackendConfigurationPlugin.cs:329` (one `ControlRulesRegistrations.Add(services)`), `INT/ControlSets/Rules/ControlFollowUpTestBase.cs`
- Test: `UNIT/Services/ControlFieldWireTests.cs`, `INT/ControlSets/Rules/ControlFollowUpWireTests.cs`, `INT/ControlSets/Rules/RulesBaselineWireTests.cs`

**Interfaces:**
- Consumes: `ControlFieldFacts`, `RuleSpec` (Task 2); `ControlTemplateCheckLists` pattern (`SVC/ComplianceTemplates/ControlTemplateCheckLists.cs`)
- Produces:

```proto
message FormField {                       // 1-9 as today (8-9: entity_group_id, value_readable from stable)
  optional string unit = 10;
  optional string min_value = 11;          // invariant "2.5"
  optional string max_value = 12;
  optional int32 decimals = 13;
  repeated FieldRuleWire rules = 14;
  optional bool control = 15;             // a field of a control-template form (switch on)
  optional bool rules_required = 16;      // the template's "Påkrævet"; `required` (5) is what an older app can fill
}
message FieldRuleWire {
  int32 id = 1;                           // FieldRules row id
  int32 condition = 2;                    // FieldRuleCondition: 1 Equals, 2 NotEquals, 3 BelowMin, 4 AboveMax, 5 OutsideLimits
  string condition_value = 3;             // select: 0-based option index; CheckBox: "1"/"0"; Number conditions: ""
  int32 action = 4;                       // FieldRuleAction: 1 RequirePhoto, 2 RequireComment, 3 CreateFollowUp, 4 SendReminder
}                                         // an unknown value of 2 or 4 (a later server) is ignored by the app
message CompleteEventRequest { /* 1-10 as today */ optional bool rules_aware = 11; }
enum AttachmentSource { /* 0-3 as today */ FIELD_PDF = 4; }   // index = SDK field id of a ShowPdf field
```

```csharp
internal static class ControlFieldWire
{
    // Fills FormField 10-16 of one field of a control form; never touches 1-7 except `required` of a Signature field
    // (rules in Task 2's "(Task 4)" bullet).
    public static void Apply(FormField field, ControlFieldFacts facts);
    // Switch off: only `required = false` on a Signature field of a control form (I1). Nothing else.
    public static void Relax(FormField field);
}
public interface IControlFormFields
{
    // Facts for the given SDK field ids that belong to a control-template form (field -> page -> root CheckListId in
    // ControlTemplates, any state); other ids are absent. Three queries at most (fields+types+options, ControlTemplates, FieldRules).
    Task<IReadOnlyDictionary<int, ControlFieldFacts>> ReadAsync(IReadOnlyCollection<int> fieldIds, CancellationToken ct = default);
    // Whether a form root is a control template (one query).
    Task<bool> IsControlFormAsync(int checkListId, CancellationToken ct = default);
}
// EventsGrpcService ctor gains, last and optional: IControlFormFields? controlFormFields = null (Task 6 adds IControlRuleRunner after it)
```

Rules the tests pin:
- `GetServerInfo` appends `"field_rules"` after `"app_version_policy"` only when the switch is on. It checks `controlFormFields != null` first, so a service built without it (as `EventsGrpcServiceServerInfoTests.MakeService` builds it, with `null` for three of its dependencies, `EventsGrpcServiceServerInfoTests.cs:57-67`) reads nothing and answers as today; that test class stays unedited. Then it reads the switch inside a try/catch: a failed read logs a warning and answers without the capability. With it off the answer equals `Record_GetServerInfo`. `ContractCapabilities` (`:49-73`) is not changed; the append is in `GetServerInfo`.
- `EnrichControlFieldsAsync(IEnumerable<IList<FormField>>)` is the one enrichment, called once per RPC with every field list the RPC built: from `LoadFieldsByTaskIdAsync`, the lists of `ByTaskId`, `ByCaseId` and `ByPlannedRound` (the planned-round clones included); from ListChanges' `ReadFormsAsync`, every non-null `FormRead.Fields`. It returns at once when `controlFormFields` is null. With the switch on it reads the facts for the distinct field ids of all lists in one `ReadAsync` and applies `ControlFieldWire.Apply` to each control field. With the switch off (I1) it collects only the ids of `Signature` fields sent `required = true`; when there are none, which is every form saved before 4b, it returns with no read, and otherwise one `ReadAsync` on those ids and `ControlFieldWire.Relax` on each that belongs to a control form. A required Signature field therefore never blocks "Afslut" in any app, and the server enforces it through the rules. A failed read logs a warning and leaves the fields as today: the list must not fail because of rules.
- The field facts are not cached by `CheckListId`, within or across requests (my call): within one RPC the distinct field ids are read once, which a per-form cache would not improve, and across requests ruling 3 holds, so a template saved or a switch turned off shows on the next read.
- The proto files stay identical to the copies the app will take (Task 13); add a comment on fields 15 and 16 as above.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ControlFieldWireTests
Apply_SelectConditionAsOptionIndex_CheckBoxAsOneZero_StaleKeyDropped
Apply_SignatureRequired_SentNotRequired_RulesRequiredTrue
Apply_NumberOnlyLimits_UnsetLimitsAbsent
// INT ControlFollowUpWireTests (switch on)
ListEvents_ControlForm_UnitLimitsDecimalsRulesControlRulesRequired   // also GetEvent and the CompleteEvent echo: the same fields
ListEvents_PlannedRoundWithFrequency_AlsoEnriched                    // part 1's planned-round clone path
ListEvents_SwitchOn_OrdinaryForm_EqualsRecording                     // Record_ListEvents_Fields(ordinary) byte for byte
ListChanges_ControlForm_SameEnrichedFieldsAsListEvents_OrdinaryEqualsRecording   // C1: ListChanges' own ReadFormsAsync path
GetServerInfo_SwitchOn_ListsFieldRulesLast
GetServerInfo_SwitchReadThrows_AnswersWithoutFieldRules
// INT RulesBaselineWireTests (switch off; guard-checked)
SwitchOff_ListEventsGetEventListChangesGetServerInfo_EqualRecordings
SwitchOff_ControlFormRequiredSignature_SentNotRequired_NothingElseAdded   // I1: in ListEvents and ListChanges
```

- [ ] **Step 2: Build** (regenerates the C# from the protos). Expected: the tests fail.
- [ ] **Step 3: Implement** the protos, `ControlFieldWire`, the reader, the registration, the enrichment and the capability.
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the classes, `EventsGrpc*` (`EventsGrpcServiceServerInfoTests` and `EventsGrpcListChangesTests` unedited), `FieldFrequencyApp*`, `RulesBaseline*`.
- [ ] **Step 5: Commit** `feat: unit, limits and rules on control form fields, and the field_rules capability`.

### Task 5: `FIELD_PDF` and Signature upload (p4s1)

**Files:**
- Modify: `GRPC/DocumentsGrpcService.cs:17-34` (`IEFormCoreService? coreHelper = null, IControlFormFields? controlFormFields = null` last; one switch arm), `GRPC/EventsGrpcService.cs:3620-3631` (pass `acceptSignature`) and `:4876-4930` (`ValidateClientPictureFieldIdAsync` gains `Func<Task<bool>>? acceptSignature = null`, last)
- Test: `INT/ControlSets/Rules/ControlFollowUpAttachmentTests.cs`, `INT/ControlSets/Rules/RulesBaselineAttachmentTests.cs`

**Interfaces:**
- Consumes: `IControlFormFields.IsControlFormAsync` (Task 4); the SOP storage of Task 3
- Produces: `GetAttachment { event_id = AreaRulePlanning id, source = FIELD_PDF, index = SDK field id }` → `{ content_type "application/pdf", filename = UploadedData.OriginalFileName ?? "SOP.pdf", data }`.

Rules the tests pin:
- `FIELD_PDF`: switch off → `InvalidArgument` "Unsupported attachment source" (today's answer for an unknown source). Switch on: the planning is not found → `NotFound`; no `PropertyWorker` access → `PermissionDenied` (the same checks and texts as `GetAttachmentCalendarFile`). The field must be a live ShowPdf field whose root form is the form of a live `ControlTaskLink` with this `AreaRulePlanningId` (`WrittenCheckListId`), and that form must be a control template; otherwise `NotFound` "attachment not found". The hash comes from the worker's site language translation, then any translation with a `DefaultValue`. No hash → `NotFound`. `CALENDAR_FILE` is untouched.
- Upload: `acceptSignature` is read lazily: `ValidateClientPictureFieldIdAsync` takes a `Func<Task<bool>>` and calls it only when the field id is not a Picture field of the case, the branch that refuses today, so an accepted Picture upload does no new query. It is true only when `controlFormFields` is set, the switch is on, and `IsControlFormAsync(foundCase.CheckListId)`. Then a Signature-typed field in the case's tree is accepted like a Picture field. Every other request is checked as today, with the same `InvalidArgument` text.

- [ ] **Step 1: Write the failing tests**

```csharp
// ControlFollowUpAttachmentTests (switch on)
GetAttachment_FieldPdf_ServesBytesInWorkerLanguage
GetAttachment_FieldPdf_Refused(case)      // no access; a Text field; a ShowPdf field of another form; an ordinary form's ShowPdf; no SOP
UploadPhoto_SignatureFieldId_AcceptedOnControlForm_RefusedOnOrdinaryForm
// RulesBaselineAttachmentTests (switch off)
GetAttachment_CalendarFile_EqualsRecording_FieldPdfUnsupported ; UploadPhoto_SignatureFieldId_RefusedAsToday
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Push.** CI: the classes, `DocumentsGrpc*`, `EventsGrpc*`.
- [ ] **Step 5: Commit** `feat: SOP files and signatures for control forms in the app`.

### Task 6: The rule run on completion: hits, never refuse, replay (p4s1)

**Files:**
- Create: `SVC/ControlRules/IControlRuleRunner.cs`, `ControlRuleRunner.cs`
- Modify: `GRPC/EventsGrpcService.cs:113-131` (`IControlRuleRunner? controlRuleRunner = null`, last), `GRPC/EventsGrpcService.ControlRules.cs` (`RunControlRulesAsync`), `GRPC/EventsGrpcService.cs` after `:2265` (the end of the re-affirm try/catch, still inside `if (foundCase != null)`): one call; `GRPC/EventsGrpcService.Contract.cs:745-767` (`BuildCompletionReplayAsync`: one call before its return); `SVC/ControlRules/ControlRulesRegistrations.cs`
- Test: `INT/ControlSets/Rules/ControlFollowUpRunTests.cs`, `INT/ControlSets/Rules/RulesBaselineCompletionTests.cs`

**Interfaces:**
- Consumes: `ControlRuleEvaluator` (Task 2), `IControlFormFields` (Task 4), 4a's `ControlRuleHit`, `ControlHitSource`, `EventCustomEnvelope` (`TryParseEnvelope`)
- Produces:

```csharp
public sealed record ControlRuleRun(int CaseId, int ComplianceId, ControlHitSource Source, string? OfficeNote = null);
public interface IControlRuleRunner
{
    // Never throws: every failure is logged (ids only) and sent to Sentry. Idempotent: a repeat adds nothing.
    Task RunAsync(ControlRuleRun run, CancellationToken ct = default);
}
```

Rules the tests pin (`RunAsync`, in this order):
1. Switch off → return, with no other statement. Read the `Compliance` in any state (`Update` soft-deletes it). Read the SDK `Case` and its root `CheckList` in any `WorkflowState` (I8: a case is retracted or a form version retired after an offline round was done). The case's root form must be a control template. The link is the `ControlTaskLink` with `ItemPlanningId == Compliance.PlanningId` and the same property **in any state**, live first, then the highest `Generation`: an offline completion can arrive after its link was regenerated or removed, and its rules still run. No link or no rules on the form's fields → return.
2. Answers: the case's live `FieldValues` (`Value` per field; the newest row per field). Photo evidence: a live `FieldValue` of a **Picture** field of the case with an `UploadedDataId` whose `UploadedData` is live (Review Focus 5). Comment: the envelope's `EventComment.Text` (app), or `OfficeNote` (office, my call).
3. Each fired rule is one `ControlRuleHit { ControlTaskLinkId, PropertyId, ComplianceId, MicrotingSdkCaseId, FieldId, FieldRuleId = rule id, Action, Source, EvidenceMissing, Text }`. `Text` is the answer as a person reads it, at most 1000 characters (my call): for a select, the stored option key(s) looked up in the SDK's `FieldOptions` of the field and their `FieldOptionTranslations` with `LanguageId = ControlNaming.DanishLanguageIdAsync(sdk, ct)` (`SVC/ComplianceStatus/ControlNaming.cs:21`), joined ", " (a key without a Danish text falls back to the key); "Ja"/"Nej" for a CheckBox; the number with `ControlFieldFacts.Unit` for a Number. The hits are inserted one by one. A duplicate-key `DbUpdateException` means another request won and is skipped, and the failed hit's entry is set to `Detached` in the same catch (I5), so the request's shared context holds no Added entity that would make the completion's or the office registration's later `SaveChanges` fail (my call: detaching, not a second context, since the plugin has no context factory).
4. Task 8 adds `consequences.FinishAsync(caseId)` here. In this task, follow-up and reminder hits stay with `AdhocTaskId`/`RemindOn` null.
- `CompleteEvent`: `RunControlRulesAsync(foundCase.Id, compliance.Id)` returns at once when `controlRuleRunner` is null, else awaits `RunAsync(new(caseId, complianceId, App), CancellationToken.None)` inside a try/catch. `CancellationToken.None` on every runner call: the completion is already written, and a client that disconnects must not cut the hits and consequences in half. The response is today's. A replay (`BuildCompletionReplayAsync`) runs it for `candidate.MicrotingSdkCaseId`/`candidate.Id` too: it adds nothing new, and Task 8 makes it finish what a crash left. Old apps send no `request_id` and have no replay; that crash window is not recovered for them (my call: accepted, the hit is still written on the first delivery). `rules_aware` is logged in the entry trace only.

- [ ] **Step 1: Write the failing tests**

```csharp
// ControlFollowUpRunTests (switch on)
ControlFollowUpRun_FiredRules_OneHitEach_NeverRefused          // a bundle firing all four actions completes; four hits, Source App
ControlFollowUpRun_RequirePhotoAndComment_EvidenceMissingWithout_FalseWith
ControlFollowUpRun_RequirePhoto_NoPictureFieldInRound_EvidenceMissing     // Review Focus 1 (Picture left out by frequency)
ControlFollowUpRun_SignatureIsNotPhotoEvidence                            // Review Focus 5
ControlFollowUpRun_OldApp_NoField11_SucceedsWithTodaysResponse_HitsWritten // the recorded old-app request: response equals Record_CompleteEvent_OldApp(template) once FormField 10-16 are stripped from the echo
ControlFollowUpRun_Replay_AddsNothing
ControlFollowUpRun_DuplicateHit_Detached_LaterSaveChangesSucceeds              // I5: a pre-inserted hit with the same key; the same context saves afterwards
ControlFollowUpRun_OfflineCompletion_LinkRegeneratedAndCaseRetracted_HitsWritten // any-state link, I8
ControlFollowUpRun_RunnerThrows_CompletionSucceeds_ErrorLoggedWithIdsOnly
// RulesBaselineCompletionTests
SwitchOff_TemplateForm_RowsAndResponseEqualRecording ; SwitchOn_OrdinaryForm_RowsAndResponseEqualRecording
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Push.** CI: the classes, `EventsGrpcCompleteEvent*`, `ComplianceReportAppCompletion*`, `FieldFrequencyApp*`.
- [ ] **Step 5: Commit** `feat: run a control form's rules when a worker completes it`.

### Task 7: Follow-up model: group and urgency (p4s2)

**Files:**
- Modify: `MOD/Adhoc/AdhocFollowUpModels.cs:12-36` (two optional properties), `SVC/BackendConfigurationAdhocService/BackendConfigurationAdhocService.FollowUp.cs:134-147` (`ValidateFollowUpOptionalsAsync`) and `:169-227` (`InsertFollowUpAsync`)
- Test: `INT/ControlSets/Rules/ControlFollowUpModelPartTwoTests.cs`

**Interfaces:**
- Consumes: `ValidateRecipientsAsync(propertyId, siteIds, groupIds, requireAny)` (`...Recipients.cs:51`), `AppendCreatedAsync`, `AdhocTaskGroupAssignment`
- Produces: `AdhocFollowUpCreateModel` gains `int? WorkerTagId` and `bool? Urgent`.

Rules the tests pin:
- Both null (and 4a's three null): exactly 4a's `Record_CreateFollowUp_M6`.
- `Urgent == true` sets `AdhocTaskEntity.Urgent`; false or null leaves today's default.
- `WorkerTagId` must have live members on the property (`ValidateRecipientsAsync(..., [], [tag], false)`), else `ArgumentException` and nothing written. With it, the task is New (`CreateWebWithRecipients`), gets one `AdhocTaskGroupAssignment`, and gets `AppendCreatedAsync(system, task, transition, assignee?, [tag])`, which queues the group's Assigned pushes as a web create with a group does. With an assignee as well, both are written.
- A repeat with the same `SourceRef` answers with the first task, whatever the new fields say.

- [ ] **Step 1: Write the failing tests**

```csharp
FollowUp_AllOptionalNull_EqualsM6Recording
FollowUp_WorkerTagAndUrgent_NewWithGroupRow_PushesQueuedForMembers
FollowUp_WorkerTagWithoutMembersOnProperty_Refused_NothingWritten
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Push.** CI: the class, every `Adhoc*` class, `ControlFollowUpModelTests` (4a).
- [ ] **Step 5: Commit** `feat: optional group and urgency on follow-ups`.

### Task 8: Consequences: follow-ups, reminders, office rules and `RemindOn` (p4s2)

**Files:**
- Create: `SVC/ControlRules/IControlRuleConsequences.cs`, `ControlRuleConsequences.cs`, `ControlReminderTimes.cs`, `ControlRemindersSwitch.cs`
- Modify: `SVC/ControlRules/ControlRuleRunner.cs` (step 4), `SVC/ControlRules/ControlRulesRegistrations.cs`; `SVC/ComplianceOfficeRegistration/ComplianceOfficeRegistrationService.cs:38-46` (`IControlRuleRunner? controlRuleRunner = null` last), `:214` (run the rules with `Source = Office` and the note, after `FinishAsync`, in its try/catch) and `:109` (the repeat POST of a registered round, which 4a's approved retry button also sends: after its `FinishAsync(caseId, alreadyRegistered: true, [])`, the same runner call, so a retry finishes the rule consequences a crash left; the response is 4a's unchanged); `SVC/ComplianceOfficeRegistration/ComplianceOfficeRegistrationService.SideEffects.cs:174-176` (the pending query also requires `FieldRuleId == 0`, so office rule hits are not made as assigned deviations); `SVC/ComplianceStatus/ComplianceStatusService.cs:205-218` (deviations = `CreateFollowUp` hits; `RemindOn` = the earliest `RemindOn` of the round's `SendReminder` hits)
- Test: `UNIT/Services/ControlReminderTimesTests.cs`, `UNIT/Services/ControlFollowUpTextTests.cs`, `INT/ControlSets/Rules/ControlFollowUpConsequenceTests.cs`

**Interfaces:**
- Consumes: `RuleActionValue` (Task 2), Task 7's model, 4a's `ComplianceOfficeRegistrationService.FollowUpTitle`, `FollowUpCreator = "Compliance (ny)"`, `ControlNaming`, `ComplianceFutureTaskGuard.DateInCopenhagen`, `TaskNotificationOutbox.PlanAsync`, `TaskNotificationKinds.ControlReminder` (Task 1), `TaskReminderTime.ToUtc` (`SVC/TaskReminders/TaskReminderPlanner.cs:160`), `PropertyTimeZones.Resolve`, `IWorkerTagMembershipService`
- Produces:

```csharp
public interface IControlRuleConsequences
{
    // Every pending consequence of the case's rule hits (FieldRuleId > 0): a follow-up for each CreateFollowUp hit
    // without AdhocTaskId, a reminder for each SendReminder hit without RemindOn (only while ControlRemindersSwitch
    // is on). Never throws. Called with CancellationToken.None.
    Task FinishAsync(int caseId, CancellationToken ct = default);
}
// "BackendConfigurationSettings:ControlRemindersEnabled", a PluginConfigurationValues row read as ComplianceModuleSwitch
// reads its row: a missing, removed or unparsable row is off. No seed, no migration.
public static class ControlRemindersSwitch { public const string SettingName = "BackendConfigurationSettings:ControlRemindersEnabled"; public static Task<bool> IsEnabledAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default); }
internal static class ControlReminderTimes
{
    // 07:00 and 20:00 on `day` in `zone`, as UTC (DST-safe through TaskReminderTime.ToUtc).
    public static (DateTime SendAtUtc, DateTime PlannedStartUtc) For(DateOnly day, TimeZoneInfo zone);
}
```

Rules the tests pin:
- Answer date = `DateInCopenhagen(DoneAtUserModifiable ?? DoneAt)` of the SDK case, as 4a's `FollowUpFactsAsync`.
- Follow-up: title "<kontrol> – <felt>" (`FollowUpTitle`). Description "<felt>: <hit Text> · <ejendom> · runde <dd.MM.yyyy>". The round's photos are referenced through the hit and the Status panel, not copied: `Photos = []` (my call). Deadline = answer date + days, creator "Compliance (ny)", `SourceRef` `ctl:{complianceId}:{fieldId}:{ruleId}`, `Urgent` from the value. `WorkerTagId` from the value only when the tag has live members on the property; otherwise no group, "Til fordeling", and an information log (Review Focus 2). No assignee: only office deviations are assigned (4a). Then `AdhocTaskId` is written on the hit.
- Reminder gate (I7): a deployed plugin can meet a service that does not know `control_reminder` and would deliver the row with `task_due`'s message. So the consequences plan a reminder only while `ControlRemindersSwitch` is on; it is turned on per tenant, by the controller, once that tenant runs the service release of Task 9 (Task 17), my call. While it is off a `SendReminder` hit stays pending (`RemindOn` null, no row), and a later finish (a replay, an office repeat POST) plans it if its day has not passed.
- Reminder: `TaskNotificationPlan { SdkSiteId = the case's SiteId, PropertyId, AreaRulePlanningId = link.AreaRulePlanningId, PlanDayKey = answer date + days, ComplianceId = null, Kind = control_reminder, times from ControlReminderTimes in the property's zone, Title "Påmindelse: <kontrol>" (≤ 200), Body "<felt> · <ejendom>" (≤ 400) }`. `PlannedStartUtc <= now` plans nothing (Review Focus 3). Either way, `RemindOn` = the day. Two reminder rules on the same task and day for the same worker meet the outbox's unique key and become one push (my call).
- Idempotency: the hit insert (Task 6) decides whether a consequence exists. `CreateFollowUp`'s named lock (`GET_LOCK`, `BackendConfigurationAdhocService.FollowUp.cs:229`) is node-local on Galera, so it is **not** relied on (I4). Each pending `CreateFollowUp` hit is claimed first with one conditional update, `ExecuteUpdateAsync` on `Id == hit.Id && AdhocTaskId == null && Version == <the version read> && (Version == 1 || UpdatedAt < now − 2 min)`, setting `Version = <read> + 1, UpdatedAt = now`. No new column: `Version` is the compare-and-swap value and `UpdatedAt` the claim time; a hit is never updated otherwise until it is linked. Only the finisher whose update changed one row creates the follow-up; the others skip it. A certification failure or deadlock on the claim (Galera) counts as a lost claim. A claim older than 2 minutes is stale (the claimer crashed) and may be taken over (my call); `CreateFollowUp`'s `SourceRef` lookup still answers with the first task if the crashed claimer had made it. The winner then links the task with `ExecuteUpdateAsync(... AdhocTaskId == null, set AdhocTaskId)`. The claim and the link write no version row (my call: a hit's history is its insert). Reminders need no claim: the outbox's `INSERT IGNORE` on its unique key makes a repeat insert nothing, and `RemindOn` is then written the same way. A failure leaves the hit pending for the next replay, or the next office POST.
- Office: after 4a's registration, the runner runs the rules on the stored office answers with `Source = Office` and the note as comment. A `RequirePhoto` hit is always `EvidenceMissing` there. The rule follow-ups are made as above (not assigned), and the reminder goes to the chosen worker.
- Status: the side panel shows `CreateFollowUp` hits as deviations and "påmindelse <dato>" from `RemindOn`. 4a's Angular already renders `remindOn`.
- Planner: `TaskReminderPlanner` reconciles only `task_due` (`:605`); a test proves a `control_reminder` row is never cancelled or withdrawn.
- Notification log: a sent control reminder is a `TaskReminder` dispatch (Task 9), so it shows in the plugin's existing notification log as a task reminder line with its own title "Påmindelse: <kontrol>"; the log's code and filters are not changed.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT
ControlReminderTimes_0700And2000_CopenhagenWinterAndSummer_OtherZone
ControlFollowUpText_TitleShortened_DescriptionAndDeadline
// INT ControlFollowUpConsequenceTests (switch on)
ControlFollowUpRule_NoGroup_TilFordeling_DeadlinePlusDays_LinkedOnHit
ControlFollowUpRule_GroupAndUrgent_NewWithGroup
ControlFollowUpRule_GroupWithoutMembersOnProperty_TilFordeling      // Review Focus 2
ControlFollowUpRule_TwoParallelCompletes_OneHitOneTask              // two EventsGrpcService instances, Task.WhenAll; GET_LOCK not relied on
ControlFollowUpRule_StaleClaim_TakenOver                            // a hit claimed 3 minutes ago, no task: the next finisher makes exactly one
ControlFollowUpRule_OldAppCompletion_NoField11_FollowUpCreated      // the recorded old-app request still yields the follow-up and the reminder
ControlFollowUpRule_CrashAfterHit_ReplayFinishes                    // a hit with AdhocTaskId null; a request-id replay makes exactly one task
ControlFollowUpRule_FollowUpFails_CompletionSucceeds_HitWaits
ControlFollowUpReminder_RowPlanned_Times_Texts_RemindOn
ControlFollowUpReminder_DayAlreadyPast_NotPlanned_RemindOnSet       // Review Focus 3
ControlFollowUpReminder_PlannerNeverCancelsIt                       // TaskReminderPlanner pass over the property
ControlFollowUpReminder_GateOff_NotPlanned_HitPending_PlannedOnNextFinishAfterGateOn   // I7
ControlFollowUpOffice_RulesRunWithSourceOffice_NotAssigned_DeviationsUnchanged
ControlFollowUpOffice_RepeatPost_FinishesPendingRuleConsequences   // I6: the :109 path (4a's retry button); response unchanged
```

- [ ] **Step 2: Run `UNIT`; build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run `UNIT`; push.** CI: the classes, `EventsGrpc*`, `OfficeRegistrationServiceTests` and `ComplianceStatusServiceTests` (4a, unedited), `Adhoc*`, `TaskReminder*`, `TaskBadge*`.
- [ ] **Step 5: Commit** `feat: follow-ups and reminders from control rules`.

### Task 9: Service: deliver `control_reminder`; the contract (p4s2)

**Files:**
- Modify: `TR/TaskReminderMessages.cs:38-45` (constants) and a new `ControlReminder(...)`, plus `For(...)`; `TR/TaskReminderDeliverer.cs:239-242` (messages through `For`), and `:213-215` (no badge read for a control reminder)
- Create: `SPT/ControlReminders/ControlReminderMessagesTests.cs` (namespace `ServiceBackendConfigurationPlugin.Integration.Test.ControlReminders`, no `[SetUpFixture]`, with the comment `SendLog/NotificationDispatchSetTests.cs:24` has), `SPT/TaskReminders/ControlReminderDeliveryTests.cs` (namespace `…TaskReminders`, under `TaskReminderDatabases`: CI only)
- Modify (plugin repo, own commit): `docs/task-reminders-contract.md` (a section "Control reminders")

**Interfaces:**
- Consumes: `TaskNotificationKinds.ControlReminder` (Task 1)
- Produces:

```csharp
public const string ControlReminderType = "control_reminder";
// data: type, v "1", event_id, plan_day_key, property_id, tag; notification Title/Body from the row; channel "tasks";
// tag "control:<event_id>:<plan_day_key>:<planned start UTC yyyyMMddTHHmmZ>" (≤ 64 bytes); TTL / apns-expiration until PlannedStartUtc; no badge.
public static Message ControlReminder(TaskNotification row, string fcmToken, DateTime nowUtc);
// Picks by Kind: control_reminder -> ControlReminder; every other Kind, task_due included, -> TaskDue (the default arm,
// so any row the deliverer sends today gets today's message).
public static Message For(TaskNotification row, string fcmToken, DateTime nowUtc, int? badge);
```

Rules the tests pin: the send-log subject stays `NotificationDispatchKind.TaskReminder` (my call: no new dispatch kind, so the plugin's send-log filters are unchanged), and the row's own title shows what it is; control reminders therefore show in the notification log as task reminders. The give-up at `PlannedStartUtc` (`:198-199`) means "not after 20:00 that day". Control reminders are never withdrawn. The contract doc gets the type, its fields, the tag, the window 07:00-20:00 property time, "only installs opted in to task reminders", "no withdraw", and "apps that do not know a type ignore its data" (an older app shows the visible notification only when it is in the background).

- [ ] **Step 1: Write the failing tests**

```csharp
// ControlReminderMessagesTests (pure; the only service tests run locally)
ControlReminder_Payload_Tag_Ttl_NoBadge ; For_TaskDueAndUnknownKind_AreTheSameMessageAsTaskDue
// ControlReminderDeliveryTests (existing CI DB harness; never locally)
Deliverer_ControlReminder_SentAsControlType_TaskDueRowsUnchanged_GivesUpAtPlannedStart
```

- [ ] **Step 2: Run** `dotnet test SPT --filter "FullyQualifiedName~Integration.Test.ControlReminders."` (this namespace only: no fixture reaches 3306). Expected: build fails.
- [ ] **Step 3: Implement.** Write the contract section.
- [ ] **Step 4: Run** the same namespace-filtered command locally, and nothing wider; push. CI (service): every test project green, `TaskReminderMessagesTests` and `TaskReminderDelivererTests` unedited. Bump note in the PR: the base goes from 11.0.12 to the release of Task 1, so it also carries 11.0.13 and 11.0.14. This PR merges and its release is live **before** the plugin PR merges (I7).
- [ ] **Step 5: Commit** in the service `feat: deliver control reminders`, and in the plugin `docs: control_reminder in the task reminders contract`.

### Angular notes (Tasks 10 and 11)

As in 4a: the specs run in CI's `test-angular-client` job inside the host checkout. Locally they run only in your own scratch host copy (Global Constraints of the worker brief). Services are `providedIn: 'root'` and use `COMPLIANCE_API_ROOT`. SCSS and i18n as in Global Constraints. A HOST style is its own commit there: `style: compliance signature, SOP and info fields`.

### Task 10: Angular: Signature, SOP and info fields in the template editor and preview (p4s1)

**Files:**
- Modify: `CM/components/field-editor/field-editor.component.ts:18-39` (`COMPLIANCE_FIELD_TYPES` + Signature, ShowPdf, None; `FIELD_TYPE_LABELS`), `.html` (no options, limits or rules for the three; no "Påkrævet" for ShowPdf and None; the SOP block for ShowPdf), `CM/components/template-preview/*` (the three types), `CM/services/compliance-templates.service.ts` (`uploadSop`, `downloadSop`, `deleteSop`), `CM/models/compliance-templates.models.ts` (`sop`), `CM/components/field-rules/field-rules.component.ts` (a warning under a "kræv foto" rule when the template has no Picture field shown "Altid"; it never blocks saving: Q2, warn only), i18n files
- (Q1, approved) Modify existing test: `CM/components/field-editor/field-editor.component.spec.ts:50-55` (eight → eleven types and labels)
- Create: `CM/components/field-editor/field-editor.part-four.spec.ts`, `CM/components/template-preview/template-preview.part-four.spec.ts`

**Interfaces:**
- Consumes: Task 3's routes and models.

UI copy (Danish): "Underskrift", "SOP (PDF)", "Infotekst", "Vælg PDF", "Fjern PDF", "Gem skabelonen, før du vedhæfter en PDF", "Kun PDF-filer på højst 20 MB", "Ingen PDF vedhæftet", "Infoteksten vises som et kort i appen". The warning (Q2): "Kræv foto virker kun, når skabelonen har et billedfelt, der vises Altid".

- [ ] **Step 1: Write the failing tests**

```ts
it('offers Underskrift, SOP (PDF) and Infotekst after the eight, with Påkrævet only for Underskrift and no rules for the three')
it('uploads a PDF for a saved SOP field, refuses a non-PDF or a file over 20 MB before posting, and shows Gem skabelonen first for an unsaved one')
it('previews a signature box, an SOP button and an info card')
// the Q2 warning is asserted in the first spec of field-editor.part-four.spec.ts: shown for kræv foto without an Altid Picture field, Gem stays enabled
```

- [ ] **Step 2: Push.** Expected: FAIL in `test-angular-client`.
- [ ] **Step 3: Implement**, plus the (Q1) one-entry edit.
- [ ] **Step 4: Push.** CI green.
- [ ] **Step 5: Commit** `feat: signature, SOP and info fields in the template editor`.

### Task 11: Angular: "Gruppe" and "Haster" on "opret opfølgning" (p4s2)

**Files:**
- Modify: `CM/components/field-rules/field-rules.component.ts` (`ruleError` :76-99 parses the days through `parseActionValue`; `onDaysChange` :188-190 composes; two inputs), `.html`, `CM/components/field-editor/*` (passes the worker tags in), i18n files
- Create: `CM/components/field-rules/rule-action-value.ts` (`parseActionValue(value): {days, workerTagId, urgent} | null`, `formatActionValue(...)`, mirroring Task 2's grammar), `CM/components/field-rules/field-rules.follow-up-options.spec.ts`

**Interfaces:**
- Consumes: `BackendConfigurationPnWorkerTagsService.getWorkerTags()` (`NG/services/backend-configuration-pn-worker-tags.service.ts:40`, called without a property)

UI copy (Danish): "Gruppe", "Ingen gruppe (til fordeling)", "Haster". Both inputs are shown only for "opret opfølgning". A locked template shows "Haster" read-only and no "Gruppe".

- [ ] **Step 1: Write the failing tests**

```ts
it('shows Gruppe and Haster only for opret opfølgning, and stores "7", "7;g=12", "7;u=1" and "7;g=12;u=1" as chosen')
it('reads "7;g=12;u=1" back into the inputs, accepts it in ruleError, and refuses "7;u=0" and a group on send påmindelse')
```

- [ ] **Step 2: Push.** Expected: FAIL.
- [ ] **Step 3: Implement.** The existing `field-rules.component.spec.ts` must pass unedited (a rule without options is still stored as bare days).
- [ ] **Step 4: Push.** CI green.
- [ ] **Step 5: Commit** `feat: group and urgency for rule follow-ups in the editor`.

### Task 12: Playwright

**Files:**
- Create: `PW/zn/compliance-rules-editor.spec.ts`, `PW/zn/compliance-rules-editor.helpers.ts`, `PW/zn/fixtures/sop.pdf` (a one-page PDF, under 10 KB). The `zn` shard exists, so no workflow change is needed.

- [ ] **Step 1: Write the specs** (setup: `PUT compliance-module/status` true; teardown: false)

```ts
test('a template gets a required Underskrift, an SOP (PDF) with the uploaded file and an Infotekst, and keeps them after reload')   // p4s1
test('an opret opfølgning rule with Gruppe and Haster is saved, shown after reload, and GET templates/{id} has actionValue "7;g=<id>;u=1"') // p4s2
```

- [ ] **Step 2: Push and let CI run.** Shard `zn` and every existing shard green; classify any red shard per `CLAUDE.md` rule 10 first.
- [ ] **Step 3: Commit** `test: field types, SOP and rule options end to end`.

### App notes (Tasks 13-16)

Run `flutter test` from `APP/packages/microting_mobile`; CI runs `unit-tests.yml` and `linux-tests.yml`. A new test file per behaviour, and no existing test is edited except the approved (Q3) lines. Reads are gated so that an event without `control` fields behaves exactly as today. Evaluate rules on the app's own wire values: select values are indices, CheckBox values are "1"/"0" ("" = "0"), and numbers use comma or point.

### Task 13: App: protos, schema 22 and the form-rows codec (p4s1)

**Files:**
- Modify: `MP/events.proto`, `MP/documents.proto` (byte-identical copies of `PN/Protos/` after Task 4), `ML/generated/grpc/*` (via `tool/gen_proto.sh`), `ML/core/db/tables/event_form_tables.dart` (`EventFormFields` + nullable `unit`, `minValue`, `maxValue`, `decimals`, `rulesJson`, `isControl`, `rulesRequired`), `ML/core/db/app_database.dart:143` (22) and `:234-246` (a new step), `ML/core/db/app_database.g.dart` (build_runner), `ML/core/local_model/form_rows_codec.dart:30-95`
- (Q3, approved) Modify existing tests: `MT/core/db/app_database_test.dart:9` (21 → 22); `MT/core/db/migration_v20_v21_test.dart:145-146` (the title "the schema version is 21" and `expect(AppDatabase.currentSchemaVersion, 21)` → 22), `:162`, `:203` and `:244` (`expect(await _userVersion(…), 21)` → 22: opening now migrates to 22). Nothing else in that file.
- Create: `MT/core/db/migration_v21_v22_test.dart`, `MT/core/local_model/form_rows_codec_rules_test.dart`

**Interfaces:**
- Produces: the regenerated `FormField` with `unit`, `minValue`, `maxValue`, `decimals`, `rules` (`FieldRuleWire`), `control`, `rulesRequired` and their `has*`; `AttachmentSource.FIELD_PDF`; `CompleteEventRequest.rulesAware`.

Rules the tests pin: the migration step is `if (from < 22)`, and each of its seven columns is added only when `PRAGMA table_info(event_form_fields)` does not list it (one helper, `_addColumnIfMissing`). That covers both files that already have them: a v20 file, whose `from < 21` step has just created the tables with today's definition (Review Focus 4), and a v22 file that a v21 build opened (a v21 build matches no step on a v22 file, stamps it 21 and leaves the columns), which would otherwise fail on "duplicate column" when a v22 build opens it again. Queued outbox rows are untouched. `form_fields_json` carries the new fields through `toProto3Json`, and the rows round-trip them, so the JSON-vs-rows comparison stays equal. `rulesJson` is the proto3 JSON list of the rules, and null when there are none.

- [ ] **Step 1: Write the failing tests**

```dart
test('migration_v21_v22_keepsQueuedOutboxRowsAndFormRows')
test('migration_v20_to_v22_doesNotAddColumnsTwice')        // Review Focus 4
test('migration_v22_to_v21_to_v22_opens')                   // the file opens, keeps its rows, and has every column once
test('codec_roundTripsUnitLimitsDecimalsRulesControlRulesRequired_andLeavesOldFieldsAsToday')
```

- [ ] **Step 2: Run** `flutter test test/core/db/migration_v21_v22_test.dart test/core/local_model/form_rows_codec_rules_test.dart`. Expected: FAIL.
- [ ] **Step 3: Implement**; regenerate protos and Drift; make the (Q3) edit.
- [ ] **Step 4: Run** `flutter test` (all). Expected: PASS.
- [ ] **Step 5: Commit** `feat: store unit, limits and rules of control form fields (schema 22)`.

### Task 14: App: unit and limits, info card, SOP button, signature pad (p4s1)

**Files:**
- Modify: `ML/features/events/presentation/widgets/form_fields_block.dart` (`_isStructural` :181: None is structural unless `control`; `_FieldRow` :220-268: `Signature`, `ShowPdf`, `None` arms only when `field.control`, else today's `_UnsupportedField`; `_NumberField`: unit suffix, decimal limit, an outside-limits mark), `ML/features/events/domain/attachment.dart:3` (`fieldPdf`), `ML/features/documents/data/documents_grpc_client.dart:48-60` (`FIELD_PDF`), `ML/features/events/data/server_capabilities.dart` (`supportsFieldRules`), `ML/features/events/data/events_grpc_client.dart:239` (send `rulesAware: true`), the ARB files
- Create: `ML/features/events/presentation/widgets/signature_pad.dart`, `ML/features/events/presentation/widgets/control_fields.dart` (info card, SOP button, signature field), and tests `MT/features/events/control_fields_test.dart`, `MT/features/events/number_field_limits_test.dart`

**Interfaces:**
- Consumes: Task 13's generated types; the existing photo path (`EventPhotos` row with `fieldId`, `UploadPhotoOp`, the next free slot of the event and day); `document_page.dart` for opening bytes
- Produces: `SignaturePad` (strokes → PNG through `PictureRecorder`, "Ryd" and "Gem"). A saved signature is an `EventPhotos` row with `fieldId` = the Signature field, so the existing upload sends `meta.field_id`.

UI copy (Danish): "Underskrift", "Skriv under her", "Ryd", "Gem underskrift", "Åbn SOP", "SOP kunne ikke hentes", "Værdien ligger uden for grænserne ({min}–{max} {unit})".

- [ ] **Step 1: Write the failing tests**

```dart
testWidgets('number_showsUnit_limitsDecimals_marksValueOutsideLimits_onlyWhenSent')
testWidgets('none_isInfoCard_onlyOnControlForm_hiddenOtherwise')
testWidgets('showPdf_buttonOnlyWithFieldRulesCapability_fetchesFieldPdfByFieldId')
testWidgets('signature_padSavesPhotoRowWithSignatureFieldId_andIsNotShownInPictureStrip')   // Review Focus 5
```

- [ ] **Step 2: Run** the two files. Expected: FAIL.
- [ ] **Step 3: Implement.** `MT/core/local_model/field_kind_test.dart` passes unedited: none of its fields carries `control`.
- [ ] **Step 4: Run** `flutter test`. Expected: PASS.
- [ ] **Step 5: Commit** `feat: unit, limits, info text, SOP and signature on control forms`.

### Task 15: App: rules on each answer and "Afslut" (p4s1)

**Files:**
- Create: `ML/features/events/domain/field_rules.dart`, `MT/features/events/field_rules_test.dart`, `MT/features/events/task_page_rules_test.dart`
- Modify: `ML/features/events/domain/event_form_summary.dart` (`summarizeForm` :111-133 and `missingRequiredFieldIds` :137-145 use `effectiveRequired` and gain an optional `extraRequired` set; `isFieldFilled` counts a control Signature by its photo count, as a Picture; ShowPdf and None of a control form count as structural), `ML/features/events/presentation/pages/task_page.dart:255-275` (`_checkBeforeFinish` adds the rule demands; the comment box shows "Kommentar påkrævet") and `:295-310` (photo counts also for the demanded Picture field), the ARB files

**Interfaces:**
- Produces:

```dart
/// What the fired rules of [event] demand now: the first Picture field of this round's form (null when the form has
/// none: Review Focus 1), and whether the event comment must be filled.
class RuleDemands { final int? photoFieldId; final bool commentRequired; }
RuleDemands ruleDemands(Event event);
bool effectiveRequired(pb.FormField f);   // f.hasRulesRequired() ? f.rulesRequired : f.required
```

Rules the tests pin: the result is evaluated on every value change and on Finish, offline too, because it reads only the local row. A demanded photo blocks Finish through `missingRequiredFieldIds` (the card is marked as for a required Picture). A demanded comment blocks with the toast "Skriv en kommentar, før du afslutter". `CreateFollowUp` and `SendReminder` rules have no effect in the app.

- [ ] **Step 1: Write the failing tests**

```dart
test('ruleDemands_selectIndex_checkBoxOneZero_numberCommaOrPoint')
test('ruleDemands_noRules_orNoControl_isEmpty_andSummaryAsToday')
test('signatureRequired_byRulesRequired_notByRequired')
testWidgets('finish_blockedOffline_untilDemandedPhotoAndComment')
testWidgets('finish_ruleDemandsPhoto_roundWithoutPictureField_notBlocked')     // Review Focus 1
```

- [ ] **Step 2: Run** the two files. Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `flutter test`. Expected: PASS (every existing `event_form_summary` and `task_page` test unedited).
- [ ] **Step 5: Commit** `feat: ask for the photo or comment a control rule demands before Afslut`.

### Task 16: App: the `control_reminder` push (p4s2)

**Files:**
- Modify: `ML/core/push/task_push_payload.dart:5-15` (`controlReminder('control_reminder')`, usable with event id and plan day), `ML/core/push/push_router.dart` (shown in the foreground like `task_due`, a tap opens the task through `onOpenTask`, never withdrawn)
- Create: `MT/core/push/control_reminder_push_test.dart`

- [ ] **Step 1: Write the failing tests**

```dart
test('controlReminder_parsed_withTag_unknownFieldsIgnored_missingEventIdIsNotAPush')
test('controlReminder_shownInForeground_tapOpensTask_taskDueBehaviourUnchanged')
```

- [ ] **Step 2: Run.** Expected: FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** `flutter test`. Expected: PASS.
- [ ] **Step 5: Commit** `feat: control reminders open their task`.

### Task 17: Release, and the check against a local server as the Linux desktop app

- [ ] **Step 1: Server first, service before plugin.** The service PR (Task 9) merges after the base release and is released, and its image is deployed, before the plugin PR merges. Then, after #1639 is merged, merge `stable` into this branch, push, and get the plugin PR (Tasks 0, 2-12) green and merged. Release per the cascade. Turn `BackendConfigurationSettings:ControlRemindersEnabled` on for a tenant only once that tenant runs the released service (I7); until then its reminder hits wait, and nothing else changes.
- [ ] **Step 2: Linux-desktop check (controller only, not a worker).** On this host, start the local backend with the merged plugin per this workspace's dev-server rules, and turn the module switch and `ControlRemindersEnabled` on for the local tenant only. Run the app branch as the Linux desktop app: `cd APP && flutter run -d linux` against that server. Check, with screenshots kept for the report:
  - a control round with a RequirePhoto rule blocks "Afslut" until the photo is taken;
  - a RequireComment rule blocks "Afslut" until a comment is written;
  - the Number field shows its unit and marks a value outside the limits;
  - the info card, the SOP opening the uploaded PDF, and a signature are visible;
  - after "Afslut", the Status side panel shows the follow-up's Adhoc id and "påmindelse <dato>", and the Adhoc task exists "Til fordeling" (or New with its group).

  - a round whose RequirePhoto rule fires while the round has no Picture field finishes with no block (warn only), and the hit has `EvidenceMissing`.

  Then run the released store build (origin/master) as a Linux desktop app against the same round and check that it finishes with no signature asked, that the server wrote the hits with `EvidenceMissing`, and that the follow-up was still made. Never use a phone or an emulator for this.
- [ ] **Step 3: App PR.** Push the app branch, get CI green, merge. The store release follows the app's normal release, which is outside this plan.
- [ ] **Step 4: Report to the maintainer** what was run, with counts against the spec's table for p4s1 + p4s2, and the PRs (base, plugin, service, app, and eform-angular-frontend if a style was added).

---

## Test counts against the spec

| Step | Unit | Integration | Jest | Flutter | Playwright |
|---|---|---|---|---|---|
| p4s1 (spec: 14 / 12 / 3 / 12 / 1) | 13 (Tasks 2, 3, 4; the Q2 server rule is gone) | 20 (Tasks 3-6) + 6 baseline | 3 (Task 10) | 13 (Tasks 13-15) | 1 |
| p4s2 (spec: 7 / 10 / 2 / 2 / 1) | 10 (Tasks 2, 3, 8) + 2 base + 2 service | 18 (Tasks 3, 7, 8) + 1 service | 2 (Task 11) | 2 (Task 16) | 1 |

The Task 0 recordings are not counted. p4s1 unit is one under the spec because Q2 was ruled warn-only.

## Gaps found in the spec, ruled here

- `rules_aware` cannot change a read, so `FormField` gets `control = 15` and `rules_required = 16` (correction 1). None, ShowPdf and Signature are rendered only on control forms (correction 2).
- Part 2's switch is not cached; it is read once per RPC and never cached across requests (correction 3).
- The SOP is found by field id on the server; `value` is not used (correction 4). One PDF per field for all languages, and a copied template gets no SOP.
- Rules run on the stored answers after completion, and again on a replay (correction 5). For old apps without `request_id` there is no replay, so a crash between completion and the hit is not recovered for them.
- An unanswered field fires no rule, `NotEquals` included; an unanswered CheckBox is "unchecked"; MultiSelect `Equals` means "contains".
- A rule group without live members on the property gives a follow-up without a group, "Til fordeling" (Review Focus 2). Rule follow-ups are never assigned to a worker; only office deviations are (4a).
- A reminder whose 20:00 has passed is not planned; `RemindOn` is still set. Two reminder rules on one task and day for one worker give one push. Control reminders carry no badge and are logged as `TaskReminder` dispatches.
- `EventsGrpcService` reaches `CreateFollowUp` through `IControlRuleRunner` → `IControlRuleConsequences` (which take `IBackendConfigurationAdhocService`), not by holding the Adhoc service itself (my call: one place for the app path and the office path).
- Office rule hits are kept out of 4a's assigned-deviation path (`FieldRuleId == 0` filter), and their comment evidence is the registration note.
- The new allow-list and the schema bump contradict existing tests; René approved the edits listed below (Q1, Q3). The spec's "RequirePhoto needs a Picture field shown Altid" is a warning only (Q2): no server rule, no fixture edit.
- ListChanges builds its fields in its own `ReadFormsAsync`, not through `LoadFieldsByTaskIdAsync`, so the enrichment is called from both (C1).
- A Signature field of a control form is sent `required = false` with the switch off too, so an app never stalls on it (I1).
- `GET_LOCK` is node-local on Galera, so follow-ups are claimed per hit with a conditional update on `Version`/`UpdatedAt`, without a new column (I4). A failed duplicate hit is detached so the request's later save cannot fail (I5).
- Control reminders wait behind `ControlRemindersEnabled` until the tenant runs the service that knows them; the service is released before the plugin (I7).
- Service DB tests use the project's existing CI MariaDB harness, not Testcontainers, and never run locally; the new pure tests sit in their own fixture-free namespace (C2).
- The plugin bump also carries 11.0.14's additive tables; the service bump carries 11.0.13 and 11.0.14.

## Approved edits of existing tests (René, via the coordinator)

These and only these are edited, exactly as described; any other existing test that would have to change is a stop.

- **Q1 (approved): the three types join the eight.**
  - `UNIT/Services/ComplianceTemplateValidatorTests.cs:56-58`: drop the Signature, ShowPdf and None cases of `Validate_RefusesFieldType` (FieldGroup stays).
  - `UNIT/Services/ComplianceTemplateValidatorTests.cs:64-80`: `Validate_AcceptsEveryOneOfTheEightTypes`, eight → eleven.
  - `INT/ComplianceTemplateServiceTests.cs:332-335`: the refused type in `Update_RefusesInvalidInput_WithNothingWritten` becomes FieldGroup.
  - `CM/components/field-editor/field-editor.component.spec.ts:50-55`: eight → eleven types and labels.
- **Q2 (ruled): warn only.** No test or fixture is edited. The editor warns, the app never blocks "Afslut" when the round has no Picture field, and the server records `EvidenceMissing`.
- **Q3 (approved): schema 21 → 22.**
  - `MT/core/db/app_database_test.dart:9`: 21 → 22.
  - `MT/core/db/migration_v20_v21_test.dart:145-146`: the title "the schema version is 21" and `expect(AppDatabase.currentSchemaVersion, 21)` → 22.
  - `MT/core/db/migration_v20_v21_test.dart:162`, `:203`, `:244`: `expect(await _userVersion(…), 21)` → 22.

No questions remain open.
