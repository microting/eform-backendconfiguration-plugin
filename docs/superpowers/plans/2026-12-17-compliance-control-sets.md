# Compliance control sets and rollout (part 3) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Administrators gather part 2's templates in control sets (the locked set "Miljøtilsyn" included), roll a set out to many properties at once as ordinary tasks, run the rollout again without making twins, keep one shared list of areas per property, add a property's own points, and plan each control's start date, group and state on the tab "Planlægning". A tenant with the switch off sees nothing new.

**Architecture:** A control is an ordinary `AreaRule` + `AreaRulePlanning` + `Planning`, made by the task wizard's create body moved one level down into `CreateTaskCoreAsync`, which returns the new `AreaRulePlanning.Id`. One `ControlTaskLinks` row per task says which control it is (property, template, place, part, generation) and what the rollout last wrote; its unique key makes twins impossible. Every change to a control's task goes through today's task-list rail (`SetStatus`, `ChangeStartDate`, `ChangeRepeat`, `Rename`, `UpdateTask`, `DeleteTaskDeferredRetraction`). Everything new sits behind part 2's `ComplianceModuleSwitch` and `ComplianceModuleFilter`, except the property clean-up and the email lookup, which run only where link rows exist.

**Tech Stack:** .NET 11, EF Core on MariaDB, NUnit, NSubstitute, Testcontainers, Angular 21 with Jest, Playwright (CI only).

**Spec:** `docs/superpowers/specs/2026-12-17-compliance-control-sets-design.md` (its "Decided by René" section is binding). Part 2's plan: `docs/superpowers/plans/2026-12-16-compliance-templates.md`.

## Global Constraints

- The binding rule: "At no time should any existing tenant experience any change in what they already use." Every new path checks the switch first, except clean-up (section 9) and the email lookup (section 10), which are driven by rows that exist only where controls were made.
- Migrations only in eform-backendconfiguration-base, additive only: `CreateTable`/`CreateIndex` (foreign keys inside `CreateTable`). No new column on an existing table, no SDK schema change, no eform-sdk release. Four migrations, in this order: `AddControlSets`, `AddPropertyLocations`, `AddControlRollouts` (with `ControlTemplateDrafts`), `AddControlOwnPoints`. Every table has its `...Versions` table and the `PnBase` columns. New enums live in `Microting.EformBackendConfigurationBase.Infrastructure.Const`, never in `...Data.Entities` (`PnBase.MapVersion` skips types from there).
- Existing tests are never edited. That includes part 2's tests once they are merged. A recorded test that has to change is a stop: report it.
- Every task carries baseline tests that prove a tenant with the switch off sees no change.
- Every new controller has `[Authorize(Roles = EformRole.Admin)]` and `[ServiceFilter(typeof(ComplianceModuleFilter))]` (404 while off). API root: `api/backend-configuration-pn/compliance-module`. Angular routes: `compliance-module/program`, `compliance-module/planning` under part 2's lazy `compliance-module` route (`AuthGuard`, `IsAdminGuard`, `complianceModuleGuard`). The navigation menu does not change: part 2's single entry links to the module, and the module's own tabs link "Skabeloner", "Program", "Planlægning".
- Every control task is created with `ComplianceEnabled = true`, `Status = NotActive`, `HasWorkerTags = true`, one worker group and no explicit sites (part 1: field frequencies work only on tasks with compliance on and without cloud deploy).
- Today's `CreateTask` paths (calendar `BackendConfigurationCalendarService.CreateTask`, wizard `CreateTask`), the task list's batch actions, the Monday email of a tenant without controls, and every existing task are unchanged. No existing task or slurry-tank area rule becomes a control.
- Constructor rule: no existing class gets a required new constructor parameter (existing tests construct them with `new`). A new dependency on an existing class is an optional last parameter defaulting to `null`.
- `RepeatType` values (`Infrastructure/Enums/RepeatType.cs`): Day 1, Week 2, Month 3, Year 4. `AreaRulePlanning.Status` is the active flag.
- Rhythm (C9): "Aldrig" fields ignored; "Altid" fields do not set the rhythm; any weekly field → Week with the fewest weeks (weeks beat months); else fewest months: 1/3/6 → Month with that every, 12 → Year every 1; all "Altid" → the set template's fallback, default "Hver måned" (Month 1); all "Aldrig" or no fields → skipped, "Ingen felter vises".
- A worker group may be chosen only if it has live members on the property (`IWorkerTagMembershipService.GetLiveMemberSiteIdsOnPropertyAsync`), checked by the server on run, start, resume and group change (Q5, "Nej").
- A changed rhythm or group on a Running or Paused control waits for "Anvend" per control (decision 8). A rollout never stops or closes a running check (decision 9). Own points: administrators only (decision 10).
- English identifiers, Danish UI text. Before adding an i18n key, grep both `'Key':` and `Key:` forms in every language file. Refer to sibling repositories by name only (this repository is public).
- Stage files by name, in a separate call from the commit. Before every commit: code-reviewer and code-simplifier subagents in parallel.
- Integration tests use Testcontainers only (`TestBaseSetup`'s `MariaDbBuilder`, random port); never a database on port 3306.
- Playwright runs in CI only, with no retries, and follows this repository's `CLAUDE.md` (bounded waits via `wait-helpers.ts`, `waitForApiResponse`, no sleeps, scoped locators, `openRowActionMenu` for row menus).
- The base NuGet package is released before the plugin and the service move to it. A pull request is merged when all relevant checks are green.

## Review Focus

1. Two browser tabs (or "Kør igen" while the first run is still going) post the same property at the same moment: exactly one task per control key; the loser reads the winner's link and reports it Unchanged, never Failed. (Task 8, `RunProperty_TwoConcurrentRequests_OneTaskPerKey`)
2. The chosen group loses its last member on a property between the dialog and the run: that property is refused with "Gruppen har ingen medarbejdere på ejendommen", nothing is created there, and the next properties still run. (Task 8, `RunProperty_GroupLostMembersSinceDialog_RefusedAndNextPropertyRuns`)
3. A long place name: "<template> – <place>" never exceeds 250 characters in any language; the template part is shortened, the place part is kept. (Task 8, `Names_LongPlaceName_FitIn250_PlaceKept`)
4. A start date before today is typed into the rollout dialog or "Start valgte": refused with "Startdatoen må ikke ligge før i dag", so starting never floods a worker with overdue rounds by accident. (Task 8 `CreateRollout_PastStartDate_Refused`; Task 10 `Start_PastStartDate_Refused`; Task 14 Jest)
5. A template in a set has no live fields at all (every field removed): skipped with "Ingen felter vises", not crashed and not given the fallback rhythm. (Task 7, `Compute_NoFields_Skipped`)

## Paths

- `BASE` = sibling repository `eform-backendconfiguration-base` (new worktree from origin/master, which has part 2's `AddControlTemplates` as 11.0.11), project `Microting.EformBackendConfigurationBase`, tests `Microting.EformBackendConfigurationBase.Tests`. `ENT` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities`
- `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`
- `SVC` = `PN/Services`, `CTL` = `PN/Controllers`, `MOD` = `PN/Infrastructure/Models`
- `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`
- `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`, `CM` = `NG/modules/compliance-module`
- `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`
- `SRV` = sibling repository `eform-service-backendconfiguration-plugin` (new worktree from origin/master), project `ServiceBackendConfigurationPlugin`, tests `ServiceBackendConfigurationPlugin.Integration.Test`

Anchors checked against: this worktree at `3de58aca7`, origin/feat/compliance-templates at `161ce8843` (part 2 Tasks 3–5 merged: `ComplianceModuleSwitch`, `ComplianceModuleFilter`, `IComplianceModuleActivationStep`, `INT/ComplianceModuleTestBase.cs`), BASE origin/master `88bc6b4`, SRV origin/master `3c1ace9`.

Run plugin tests with `dotnet test <project> --filter "FullyQualifiedName~<TestClass>"`. **The baseline run** is, on `INT`: `--filter "FullyQualifiedName~ControlSetsBaseline|FullyQualifiedName~ComplianceModuleBaseline|FullyQualifiedName~FieldFrequencyBaseline|FullyQualifiedName~TaskList|FullyQualifiedName~TaskWizard"`, plus all of `UNIT`. **The guard run** is the whole of `INT` (Task 0's new-table guard fails it on any statement naming a part 3 table outside part 3's own fixtures).

All new integration fixtures live in namespace `BackendConfiguration.Pn.Integration.Test.ControlSets` (folder `INT/ControlSets/`) and derive `ControlSetsTestBase` (Task 0), which derives `FieldFrequencyTestBase` and adds the part 3 services in its `AddServices` override.

## Order and parallel work

| Task | Repo / worktree | Depends on | Can run in parallel with |
|---|---|---|---|
| 0 Baseline recordings, wizard characterisation, new-table guard | plugin `feat/compliance-control-sets` | — | 1, 7, 13 (step 1 only) |
| 1 Base schema, four migrations | base, own worktree `feat/control-sets` | — | 0, 3, 7 |
| 2 Base release + bump in plugin and service | base, then plugin and SRV | 1 | 3, 7 |
| 3 Id-returning wizard core and internal hooks | plugin, own worktree | 0 | 1, 2, 7 |
| 4 Control sets API, in-use checks, draft and publish | plugin `feat/compliance-control-sets` | 2; part 2 Tasks 6–9 merged in | 6, 7, 13, 14 |
| 5 Locked set publisher, "Miljøtilsyn" | plugin, own worktree | 4 | 6, 7, 13, 14, 15 |
| 6 Shared areas | plugin, own worktree | 2; part 2 Task 3 | 4, 5, 7, 13, 14, 15 |
| 7 Rhythm from the most frequent field | plugin, own worktree | — (SDK enum only) | 0–6, 13 |
| 8 Rollout: create, preview, runs | plugin `feat/compliance-control-sets` | 3, 4, 6, 7 | 13, 14, 15 |
| 9 Run again: diff, adoption, left out | plugin, own worktree | 8 | 10, 12, 13, 14, 15 |
| 10 Planning backend: states, groups, "Anvend" | plugin, own worktree | 8 | 9, 12, 13, 14, 15 |
| 11 Own points | plugin, own worktree | 9, 10 | 12, 13, 14, 15 |
| 12 Clean-up and report pickers | plugin, own worktree | 8 | 9, 10, 11, 13, 14, 15 |
| 13 Monday email "Ansvarlig" | SRV, own worktree `feat/control-responsible` | 2 | 3–12, 14, 15 |
| 14 Angular "Program", rollout dialog, draft | plugin, own worktree | contracts of 4, 8, 9 | 5–13, 15 |
| 15 Angular "Planlægning", "Områder", own points | plugin, own worktree | contracts of 6, 10, 11 | 5–14 |
| 16 Playwright and the whole check | plugin `feat/compliance-control-sets` | 0–15 | — |

"Own worktree" tasks branch from `feat/compliance-control-sets` at their dependency and merge back into it. Before Task 4, merge origin/feat/compliance-templates (part 2 through its Task 10) into `feat/compliance-control-sets`; from then on part 2's tests count as existing tests. Spec steps map so: p3s1 = Tasks 4, 5, 14 (Program part); p3s2 = 6, 15 (Områder); p3s3 = 3, 7, 8, 14 (dialog); p3s4 = 9; p3s5 = 11; p3s6 = 10, 15; p3s7 = 12, 13. The base is released once with all four migrations before Task 4 (each migration is then released before its plugin step, as the spec asks). Part 2 is merged and on the pilot before Task 8 is merged. Only the pilot tenant has the switch on until part 4.

---

### Task 0: Baseline recordings, wizard characterisation and the new-table guard

Recorded before any part 3 product code exists; every later task must reproduce them byte for byte with the switch off.

**Files:**
- Create: `INT/ControlSets/ControlSetsTestBase.cs`, `INT/ControlSets/ControlSetsBaselineRecordingTests.cs`, `INT/ControlSets/TaskWizardCreateCharacterisationTests.cs`, `INT/ControlSets/WizardRowSnapshot.cs`, `INT/NewTableGuard.cs` (no namespace: an assembly-wide `[SetUpFixture]`), `INT/TestData/ControlSetsBaseline/*.json`, `INT/TestData/WizardCreate/*.json`
- Modify: `INT/BackendConfiguration.Pn.Integration.Test.csproj` (copy `TestData/ControlSetsBaseline/*.json` and `TestData/WizardCreate/*.json` to output) only if the existing `TestData` glob does not cover them

**Interfaces:**
- Consumes: `FieldFrequencyTestBase` (`AddServices`, `RequestAsync`, `PropertyId`, `SiteId`, `FormId`), `StableNames`/`Recorder`/`AssertMatchesAsync` from `INT/FieldFrequencyRecording.cs`
- Produces:

```csharp
public abstract class ControlSetsTestBase : FieldFrequencyTestBase
{
    protected override void AddServices(IServiceCollection services);   // registers every part 3 service as later tasks add them; never replaces a part 1 one
    protected Task SwitchOnAsync();                                      // live PluginConfigurationValues row "true" (ComplianceModuleSwitch.SettingName)
    protected Task SwitchOffAsync();
    protected Task<int> SeedPropertyAsync(string name);                  // property + "00. Logbøger" area link, like FieldFrequencyTestBase's
    protected Task<int> SeedWorkerTagAsync(string name, int propertyId, params int[] memberSiteIds);  // SDK tag + live PropertyWorker members
    protected Task<int> SeedTemplateAsync(string key, params (string Label, FieldFrequencyUnit? Unit, int? Every)[] fields); // through part 2's IComplianceFormWriter once merged; until then direct SDK rows
    protected Task<int> CountRowsAsync(string table);                    // SELECT COUNT(*) over a part 3 table
}
// Every row the wizard writes for one create, ids and timestamps replaced by StableNames tokens.
internal static class WizardRowSnapshot { static Task<string> TakeAsync(BackendConfigurationPnDbContext pn, ItemsPlanningPnDbContext ip, MicrotingDbContext sdk, int propertyId); }
```

`NewTableGuard`: a `[SetUpFixture]` in no namespace that subscribes to `DiagnosticListener.AllListeners` for `Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting`. It records every command naming one of `ControlSets`, `ControlSetTemplates`, `PropertyLocations`, `PropertyLocationModules`, `ControlRollouts`, `ControlRolloutProperties`, `ControlRolloutRuns`, `ControlTaskLinks`, `ControlTemplateDrafts`, `ControlOwnPointForms` (or their `...Versions`) unless the current test's class is in namespace `BackendConfiguration.Pn.Integration.Test.ControlSets`, or its name starts with one of part 2's switch-on prefixes (`ComplianceModuleSwitchOn`, `ComplianceTemplate`, `ComplianceFolder`, `LockedTemplate`, `TemplateTranslation`), or the command carries the tag `control-cleanup-probe` (Task 12). `OneTimeTearDown` fails with the list of offending tests and statements. It does not touch `TestBaseSetup` or any existing test.

- [ ] **Step 1: Write the recordings** (`ControlSetsBaselineRecordingTests`, switch never set): for three seeded properties (one with a site-assigned weekly task, one with a team-only monthly task, one with an inactive yearly task and a slurry-tank area rule) serialise to `TestData/ControlSetsBaseline/`:

```csharp
Record_NavigationMenu                 // new EformBackendConfigurationPlugin().GetNavigationMenu(null)
Record_CalendarGetTasksForWeek(p1|p2|p3)   // IBackendConfigurationCalendarService.GetTasksForWeek, weeks 1-4
Record_CalendarIndex(p1|p2|p3)
Record_TaskWizardIndex(p1|p2|p3)      // IBackendConfigurationTaskWizardService.Index
Record_CompliancesIndex(p1|p2|p3)     // IBackendConfigurationCompliancesService.Index
Record_WorkerTags(null|p1)            // IBackendConfigurationWorkerTagsService.GetWorkerTags
Record_ReportPickers                  // BackendConfigurationReportService form list (line 122-126) and ComplianceReportController "eform-columns"
Record_PropertyDeleteRowDiff          // every row of every pn/items-planning table before and after IBackendConfigurationPropertiesService.Delete(p3)
```

Each test writes the file when it is missing and otherwise calls `AssertMatchesAsync`. Run once on this branch to write the files, then run again. Expected: PASS twice.
- [ ] **Step 2: Write the wizard characterisation** (`TaskWizardCreateCharacterisationTests`): `CreateTask_WritesTheRecordedRows(input)` for the five inputs `sites` (two sites, weekly), `teamOnly` (`HasWorkerTags = true`, no sites, active), `inactive`, `monthly` (every 3, start on the 31st), `yearly`, plus the two failure paths `folderMissing` (no Logbøger folder for the property) and `throws` (the SDK call fails); each calls `IBackendConfigurationTaskWizardService.CreateTask` and compares `WizardRowSnapshot.TakeAsync` with `TestData/WizardCreate/<input>.json`. Write the files, run again. Expected: PASS twice.
- [ ] **Step 3: Add `NewTableGuard`** and run the guard run. Expected: PASS (the tables do not exist yet; the guard has nothing to report). Add `NewTableGuard_ReportsAStatementOnANewTable` in `INT/ControlSets/` that sends a raw `SELECT 1 FROM ControlSets` from a fixture outside the namespace through a helper and asserts the guard's in-memory list holds it (then clears it).
- [ ] **Step 4: Baseline.** `git diff --stat origin/stable -- PN` is empty: no product code changed.
- [ ] **Step 5: Commit** `test: record calendar, task list, pickers, menu and wizard rows before control sets`.

### Task 1: Base tables for sets, places, rollouts, links, drafts and own points

**Files:**
- Create in `ENT/`: `ControlSet.cs`, `ControlSetVersion.cs`, `ControlSetTemplate.cs`, `ControlSetTemplateVersion.cs`, `PropertyLocation.cs`, `PropertyLocationVersion.cs`, `PropertyLocationModule.cs`, `PropertyLocationModuleVersion.cs`, `ControlRollout.cs`, `ControlRolloutVersion.cs`, `ControlRolloutProperty.cs`, `ControlRolloutPropertyVersion.cs`, `ControlRolloutRun.cs`, `ControlRolloutRunVersion.cs`, `ControlTaskLink.cs`, `ControlTaskLinkVersion.cs`, `ControlTemplateDraft.cs`, `ControlTemplateDraftVersion.cs`, `ControlOwnPointForm.cs`, `ControlOwnPointFormVersion.cs`
- Create: `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Const/ComplianceControlEnums.cs`; migrations `AddControlSets`, `AddPropertyLocations`, `AddControlRollouts`, `AddControlOwnPoints` (generated in that order, one `dotnet ef migrations add` each after its entities are in)
- Modify: `BASE/.../Infrastructure/Data/BackendConfigurationPnDbContext.cs` (sets, unique indexes, self FK of `PropertyLocation` without cascade)
- Test: `BASE/Microting.EformBackendConfigurationBase.Tests/ControlSetEntitiesUTest.cs`, `ControlSetsMigrationUTest.cs` (derives `MigrationTestBase`, modelled on `ControlTemplatesMigrationUTest`)

**Interfaces:**
- Produces (all derive `PnBase`; each `*Version` has the same columns plus `<Entity>Id`; SDK and items-planning ids are loose keys):
  - `enum ControlAppliesTo { Property = 0, EachStable = 1, EachRoom = 2, EachOutdoor = 3 }`, `enum PropertyLocationKind { Stable = 1, Room = 2, Outdoor = 3 }`, `enum LocationModule { Compliance = 1, TailBite = 2, Chemicals = 3, Board = 4 }`, `enum ControlTaskPart { Main = 1, OwnPoints = 2 }`, `enum ControlState { NotStarted = 1, Running = 2, Paused = 3, Closed = 4 }`, `enum ControlChange { New = 1, Changed = 2, Unchanged = 3, LeftOut = 4 }` — namespace `...Infrastructure.Const`
  - `ControlSet { string Name /*250*/; string? Description /*1000*/; bool IsLocked; string? SourceKey /*100, unique*/; int? SourceVersion; int? SourceSetId; DateTime? PublishClaimedAt; ICollection<ControlSetTemplate> Templates }`
  - `ControlSetTemplate { int ControlSetId /*FK*/; int ControlTemplateId /*FK to ControlTemplates*/; int SortOrder; ControlAppliesTo AppliesTo; int? FallbackRepeatType; int? FallbackRepeatEvery }`, unique (`ControlSetId`, `ControlTemplateId`, `AppliesTo`)
  - `PropertyLocation { int PropertyId; int? ParentId /*self FK*/; PropertyLocation? Parent; PropertyLocationKind Kind; string Name /*250*/; int SortOrder; string? QrCode /*32*/; ICollection<PropertyLocationModule> Modules }`, index (`PropertyId`, `ParentId`)
  - `PropertyLocationModule { int PropertyLocationId /*FK*/; LocationModule Module }`, unique (`PropertyLocationId`, `Module`)
  - `ControlRollout { int ControlSetId /*FK*/; string Name /*250*/; DateTime DefaultStartDate; int DefaultWorkerTagId; double StartHour; double Duration; int? LastRunId; ICollection<ControlRolloutProperty> Properties }`
  - `ControlRolloutProperty { int ControlRolloutId /*FK*/; int PropertyId; int? WorkerTagId }`, unique (`ControlRolloutId`, `PropertyId`), index `PropertyId`
  - `ControlRolloutRun { int ControlRolloutId /*FK*/; int RunNumber; DateTime StartedAt; DateTime? FinishedAt; int New; int Changed; int Unchanged; int LeftOut; int Failed; string? ErrorText /*longtext*/ }`, unique (`ControlRolloutId`, `RunNumber`)
  - `ControlTaskLink { int ControlRolloutId /*FK*/; int PropertyId; int ControlTemplateId; int? PropertyLocationId; int LocationKey; ControlTaskPart Part; int Generation; int AreaRulePlanningId; int ItemPlanningId; ControlState State; DateTime? ClosedAt; int WrittenCheckListId; string WrittenName /*250*/; int WrittenRepeatType; int WrittenRepeatEvery; int WrittenWorkerTagId; int? LastRunId; ControlChange LastChange; string? PendingChange /*1000*/ }`, **unique (`PropertyId`, `ControlTemplateId`, `LocationKey`, `Part`, `Generation`)**, indexes `AreaRulePlanningId`, `ItemPlanningId`, `ControlRolloutId`, `PropertyLocationId`
  - `ControlTemplateDraft { int ControlTemplateId /*FK, unique*/; string ModelJson /*longtext*/ }`
  - `ControlOwnPointForm { int ControlTemplateId; int ForControlTemplateId; int PropertyId; int LocationKey }`, unique (`PropertyId`, `ForControlTemplateId`, `LocationKey`)

- [ ] **Step 1: Write the failing tests**

```csharp
// ControlSetEntitiesUTest
Create_ThenUpdate_CopiesEveryColumnToVersion("ControlSet" | "ControlSetTemplate" | "PropertyLocation" | "PropertyLocationModule"
    | "ControlRollout" | "ControlRolloutProperty" | "ControlRolloutRun" | "ControlTaskLink" | "ControlTemplateDraft" | "ControlOwnPointForm")
    // reflection, as ControlTemplateEntitiesUTest; ControlTaskLink.State == Paused and LastChange == LeftOut in the version row
SecondLinkWithSameKey_IsRefused                 // same PropertyId, ControlTemplateId, LocationKey 0, Part Main, Generation 1 under another ControlRolloutId -> DbUpdateException
SameKeyNextGeneration_IsAllowed
SecondSetSourceKey_IsRefused; TwoNullSetSourceKeys_AreAllowed
SecondSetTemplateWithSameAppliesTo_IsRefused; SameTemplateOtherAppliesTo_IsAllowed
SecondModuleRowForPlace_IsRefused; SecondRunNumber_IsRefused; SecondDraftForTemplate_IsRefused; SecondOwnPointForm_IsRefused
// ControlSetsMigrationUTest (baseline)
Migrations_OnDatabaseWithExistingRows_KeepThem          // AreaRulePlannings, Compliances, ControlTemplates, TailBiteLocations: same count and values after all four
Migrations_LeaveExistingTablesUnchanged                 // information_schema COLUMNS, STATISTICS, KEY_COLUMN_USAGE of every pre-existing table identical before/after
Migrations_Up_HaveOnlyCreateTableAndCreateIndex(name)   // for each of the four: MigrationBuilder operations all CreateTableOperation or CreateIndexOperation
```

- [ ] **Step 2: Run.** `dotnet test Microting.EformBackendConfigurationBase.Tests --filter "FullyQualifiedName~ControlSet"`. Expected: build fails on the missing types.
- [ ] **Step 3: Add the entities, enums, context configuration and the four migrations.** Read each generated `Up`: anything other than `CreateTable`/`CreateIndex` means the model touched an existing table; fix the model, not the migration.
- [ ] **Step 4: Run** the new classes, then the whole test project. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: tables for control sets, shared places, rollouts, task links, drafts and own points`.

### Task 2: Release the base and use it in the plugin and the service

**Files:**
- Modify: `PN/BackendConfiguration.Pn.csproj:289` (`Microting.EformBackendConfigurationBase` 11.0.11 → the released version), `SRV/ServiceBackendConfigurationPlugin/ServiceBackendConfigurationPlugin.csproj:29` (11.0.10 → the same version)

- [ ] **Step 1: Merge Task 1's pull request** when green and release the base through its normal release workflow. Confirm the version on nuget.org via the release run's log with `gh`.
- [ ] **Step 2: Bump the plugin** on `feat/compliance-control-sets` and **the service** on a new SRV branch `feat/control-responsible` from origin/master.
- [ ] **Step 3: Baseline.** Build both solutions. Plugin: all of `UNIT`, the baseline run and the guard run on `INT`. Service: the whole `ServiceBackendConfigurationPlugin.Integration.Test`. Expected: PASS, none edited; the new tables exist, empty, and nothing reads them.
- [ ] **Step 4: Commit** (one per repo) `chore: use the base with control set tables`.

### Task 3: The wizard core returns the new task's id; the writer's hooks become internal

**Files:**
- Modify: `SVC/BackendConfigurationTaskWizardService/BackendConfigurationTaskWizardService.cs:391-640` (body of `CreateTask` moves into `CreateTaskCoreAsync`; the class also implements `ITaskWizardCoreCreator`)
- Modify: `SVC/BackendConfigurationCalendarService/BackendConfigurationCalendarService.cs:5696` (`SnapWeeklyNextExecutionToRule` private → internal), `:5765` (`ApplyRuleWeekday` private static → internal static), `:6870` (`ResolveOrCreateLogbøgerFolderAsync` private → internal); bodies unchanged
- Modify: `SVC/BackendConfigurationTaskListService/BackendConfigurationTaskListService.cs:993` (class also implements `IControlTaskUpdateModelSource`, an explicit one-line forward to the unchanged private `BuildUpdateModel`)
- Create: `SVC/ComplianceRollouts/ITaskWizardCoreCreator.cs`, `SVC/ComplianceRollouts/IControlTaskUpdateModelSource.cs`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (`ConfigureServices` at 127, next to line 237: register both interfaces as factories that cast the existing registrations)
- Test: `INT/ControlSets/TaskWizardCoreCreatorTests.cs`

**Interfaces:**
- Produces:

```csharp
internal interface ITaskWizardCoreCreator
{
    // The unchanged body of CreateTask. AreaRulePlanningId is read from areRule.AreaRulesPlannings[0].Id right after
    // areRule.Create (wizard :625); 0 whenever Result.Success is false.
    Task<(OperationResult Result, int AreaRulePlanningId)> CreateTaskCoreAsync(TaskWizardCreateModel createModel);
}
// BackendConfigurationTaskWizardService.CreateTask becomes: => (await CreateTaskCoreAsync(createModel)).Result;
internal interface IControlTaskUpdateModelSource
{
    Task<CalendarTaskUpdateRequestModel?> BuildUpdateModelAsync(int areaRulePlanningId);   // = BuildUpdateModel(id)
}
// registrations:
// services.AddTransient<ITaskWizardCoreCreator>(sp => (BackendConfigurationTaskWizardService)sp.GetRequiredService<IBackendConfigurationTaskWizardService>());
// services.AddTransient<IControlTaskUpdateModelSource>(sp => (BackendConfigurationTaskListService)sp.GetRequiredService<IBackendConfigurationTaskListService>());
```

- [ ] **Step 1: Write the failing tests**

```csharp
CreateTaskCore_ReturnsTheIdOfTheRowItCreated            // id == the only new AreaRulePlanning's Id
CreateTaskCore_FolderMissing_ReturnsFalseAndZero
CreateTaskCore_Throws_ReturnsFalseAndZero_LikeCreateTask // SDK context disposed mid-call: same message as CreateTask's catch
CreateTaskCore_FiftyParallelOnOneFormAndProperty_FiftyDistinctIds   // Task.WhenAll over 50 scopes; ids distinct and each points at its own AreaRule
UpdateModelSource_EqualsTaskListBuildUpdateModel        // serialised result equals what SetStatus would send (captured via a substitute calendar service)
```

- [ ] **Step 2: Run.** `dotnet test INT --filter "FullyQualifiedName~TaskWizardCoreCreator"`. Expected: build fails.
- [ ] **Step 3: Move the body.** Cut lines 393–640 into `CreateTaskCoreAsync` without editing a line; replace each `return new OperationResult(...)` with `return (new OperationResult(...), id)` where `id` is 0 except after `areRule.Create`. No caller is edited.
- [ ] **Step 4: Run** the class, `TaskWizardCreateCharacterisationTests` (Task 0), the baseline run and the whole `INT` (calendar create tests reach the wizard). Expected: PASS, none edited; the five recordings unchanged.
- [ ] **Step 5: Commit** `refactor: let the task wizard's create body return the new task's id`.

### Task 4: Control sets, "in use" checks, draft and publish (p3s1)

**Files:**
- Create: `SVC/ComplianceControlSets/IComplianceControlSetService.cs`, `ComplianceControlSetService.cs`, `ControlTemplateUsage.cs`, `IComplianceTemplateDraftService.cs`, `ComplianceTemplateDraftService.cs`; `CTL/ComplianceControlSetsController.cs`, `CTL/ComplianceTemplateDraftsController.cs`; models in `MOD/ComplianceControlSets/`
- Modify: part 2's `SVC/ComplianceTemplates/ComplianceTemplateService.cs` (`UpdateAsync`: a template with a live link writes the draft instead; `DeleteAsync`: in use → 409), `PN/EformBackendConfigurationPlugin.cs` (registrations), `PN/Resources/localization.json` (Danish texts)
- Test: `INT/ControlSets/ComplianceControlSetServiceTests.cs`, `INT/ControlSets/ComplianceTemplateDraftTests.cs`, `INT/ControlSets/ControlSetsBaselineSetsTests.cs`, `UNIT/Services/ControlSetValidatorTests.cs`

**Interfaces:**
- Consumes: `ComplianceModuleSwitch`, `ComplianceModuleFilter` (part 2 Task 3); part 2's `ComplianceTemplateModel` and `IComplianceTemplateService.UpdateAsync` save path (part 2 Task 6); Task 1's entities
- Produces, routes under `api/backend-configuration-pn/compliance-module`:

| Route | Service method |
|---|---|
| `GET sets` | `IComplianceControlSetService.ListAsync() : OperationDataResult<List<ControlSetListItemModel>>` (`Id, Name, IsLocked, TemplateCount, UpdatedSinceLastRun` — true when the set has a rollout and the set's or one of its `ControlSetTemplates`' `UpdatedAt` is later than the latest `ControlRolloutRun.StartedAt` of its rollouts) |
| `GET sets/{id}` | `GetAsync(int id) : OperationDataResult<ControlSetModel>` (`Id, Name, Description, IsLocked, Templates: List<ControlSetTemplateModel>`) |
| `POST sets` | `CreateAsync(ControlSetCreateModel { Name, Description }) : OperationDataResult<int>` |
| `PUT sets/{id}` | `UpdateAsync(int id, ControlSetCreateModel)` — locked: 409 |
| `DELETE sets/{id}` | `DeleteAsync(int id)` — locked or has a live rollout: 409 |
| `POST sets/{id}/copy` | `CopyAsync(int id) : OperationDataResult<int>` — name "<name> (kopi)", `SourceSetId` = id, not locked, same templates and order |
| `PUT sets/{id}/templates` | `ReplaceTemplatesAsync(int id, List<ControlSetTemplateModel>)` — locked: 409 |
| `PUT templates/{id}/draft` | `IComplianceTemplateDraftService.SaveDraftAsync(int templateId, ComplianceTemplateModel)` |
| `GET templates/{id}/draft` | `GetDraftAsync(int templateId) : OperationDataResult<ComplianceTemplateModel?>` |
| `POST templates/{id}/publish` | `PublishAsync(int templateId)` — runs part 2's save path with the draft, then removes the draft |

```csharp
public sealed class ControlSetTemplateModel {
    int ControlTemplateId; string TemplateName; int SortOrder; ControlAppliesTo AppliesTo;
    int? FallbackRepeatType; int? FallbackRepeatEvery;
    string RhythmText;   // from Task 7's ControlRhythmCalculator + ControlRhythmText, e.g. "Hver måned (Vandmåler aflæst)"
    int FieldCount; }
internal static class ControlTemplateUsage {
    static Task<bool> IsInSetAsync(BackendConfigurationPnDbContext db, int controlTemplateId, CancellationToken ct);
    static Task<bool> HasLiveLinkAsync(BackendConfigurationPnDbContext db, int controlTemplateId, CancellationToken ct); // State != Closed, not removed
}
```

Rules the tests pin:
- `ReplaceTemplatesAsync` takes only live, unlocked-or-locked templates of type `ScheduledControl` with `CheckListId > 0`; `AppliesTo` in the enum; a template whose fields are all "Altid" gets `FallbackRepeatType = 3`, `FallbackRepeatEvery = 1` when none is sent (decision 11); fallback, when sent, is one of Week 1–4, Month 1/3/6, Year 1.
- In use: a template in a live set or with a live link cannot be deleted (409 "Skabelonen bruges i et kontrolsæt"); a set with a live rollout cannot be deleted (409 "Sættet bruges i en udrulning").
- Draft: `UpdateAsync` on a tenant template with a live link returns 409 "Skabelonen er i brug: gem som kladde" and writes nothing; the editor calls `PUT draft` instead. A template without a live link saves as in part 2. `PublishAsync` with no draft: 404. Locked templates: `SaveDraftAsync` 409.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ControlSetValidatorTests
Validate_AppliesToOutsideEnum_Refused; Validate_FallbackNotInList_Refused("Week 5" | "Month 2" | "Year 2")
Validate_DuplicateTemplateAndAppliesTo_Refused; Validate_NameRequiredMax250
// INT ComplianceControlSetServiceTests (switch on)
Create_List_Get_RoundTrip_KeepsOrderAndAppliesTo
ReplaceTemplates_AllAltidTemplate_GetsFallbackMonth1
LockedSet_UpdateReplaceDelete_Answer409_NothingWritten
Copy_IsUnlocked_HasSourceSetId_SameTemplatesInOrder
DeleteSet_WithRollout_Answers409; DeleteTemplate_InSet_Answers409; DeleteTemplate_WithLiveLink_Answers409; DeleteTemplate_OnlyClosedLinks_IsAllowed
// INT ComplianceTemplateDraftTests (switch on)
Update_WithoutLiveLink_SavesStraightToTheForm            // as part 2
Update_WithLiveLink_Answers409_FormUnchanged
SaveDraft_ThenGet_ReturnsDraft_FormUnchanged_WorkersSeeOldFields   // SDK TemplateRead equals before
Publish_RunsPart2SavePath_WritesFieldVersions_RemovesDraft
Publish_WithoutDraft_Answers404; SaveDraft_Locked_Answers409
// INT ControlSetsBaselineSetsTests (switch off)
EverySetAndDraftRoute_Answers404                          // reflection, as part 2's EveryNewAction_Answers404
Recordings_StillMatch                                     // re-runs every Task 0 recording with the switch off
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ControlSet|FullyQualifiedName~ComplianceTemplateDraft"` on both projects. Expected: build fails.
- [ ] **Step 3: Implement** the services, the two controllers and the two changes in part 2's template service.
- [ ] **Step 4: Run** the new classes, part 2's `ComplianceTemplateServiceTests` and `ComplianceModuleControllersTests` (unedited), the baseline run and the guard run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: control sets with in-use checks, and draft and publish for templates in use`.

### Task 5: The locked set "Miljøtilsyn" (p3s1)

**Files:**
- Create: `SVC/ComplianceControlSets/LockedSets/ILockedSetSource.cs`, `EmbeddedLockedSetSource.cs`, `LockedSetDefinition.cs`, `LockedSetPublisher.cs`, `LockedSetActivationStep.cs`; `PN/Resources/ComplianceSets/miljoetilsyn.json` (embedded)
- Modify: `PN/BackendConfiguration.Pn.csproj` (embed `Resources/ComplianceSets/*.json`), `PN/EformBackendConfigurationPlugin.cs` (`Configure`: one wrapped startup step right after part 2's locked-template step; registrations)
- Test: `UNIT/Services/LockedSetDefinitionTests.cs`, `INT/ControlSets/LockedSetPublisherTests.cs`, `INT/ControlSets/ControlSetsBaselinePublisherTests.cs`

**Interfaces:**
- Consumes: `IComplianceModuleActivationStep` (part 2 Task 3), `ControlTemplates.SourceKey` written by part 2's `LockedTemplatePublisher` (part 2 Task 9)
- Produces:

```csharp
public sealed record LockedSetDefinition(string Key, int Version, string NameDa, string? DescriptionDa, IReadOnlyList<LockedSetEntry> Templates);
public sealed record LockedSetEntry(string TemplateKey, ControlAppliesTo AppliesTo, int SortOrder, int? FallbackRepeatType, int? FallbackRepeatEvery);
public interface ILockedSetSource { IReadOnlyList<LockedSetDefinition> Load(); }
public sealed class LockedSetPublisher
{
    // Off: one flag read, return. On: one version query; nothing more when every set is current.
    public Task<LockedSetPublishResult> PublishAsync(CancellationToken ct = default);
}
public sealed record LockedSetPublishResult(int Created, int Updated, int Skipped, IReadOnlyList<string> MissingTemplateKeys);
internal sealed class LockedSetActivationStep : IComplianceModuleActivationStep;   // Order 30, after part 2's publisher (Order 20)
```

`miljoetilsyn.json`: key `miljoetilsyn`, version 1, name "Miljøtilsyn", description "Microtings kontrolprogram til miljøtilsyn", templates: `vandsystem` (`Property`, order 1). Further template keys are added to this file, with a version bump, in the same pull request that ships their template in `Resources/ComplianceTemplates/`.

Rules the tests pin:
- A separate publisher from part 2's `LockedTemplatePublisher`, which is not changed (its "second run makes one version query" test stays true).
- New set: insert with `SourceKey`, `IsLocked = true` (the unique index stops a second pod); claim with `UPDATE … SET PublishClaimedAt = now WHERE Id = @id AND (PublishClaimedAt IS NULL OR PublishClaimedAt < now - 10 min)` as part 2; `SourceVersion` written last, claim cleared.
- Templates matched by live `ControlTemplates.SourceKey` with `CheckListId > 0`; a key not found is skipped, logged and returned in `MissingTemplateKeys`, and picked up by a later version run once it exists (the version is written only when no key is missing; otherwise the next startup tries again).
- A newer version updates name, description, entries and order in place; it never touches `ControlRollouts`, `ControlRolloutProperties` or `ControlTaskLinks`.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT LockedSetDefinitionTests (every embedded file)
EveryShippedSet_HasUniqueTemplateKeyAndAppliesTo
EveryShippedSetEntry_NamesATemplateKeyShippedInResources   // ComplianceTemplates/*.json keys
// INT ControlSetsBaselinePublisherTests (switch off)
Publish_Off_ReadsOnlyTheFlag                               // pn interceptor: one query
Startup_Off_CreatesNoSet
// INT LockedSetPublisherTests (switch on, in-memory sources)
Publish_CreatesLockedSetWithVandsystem
Publish_Twice_IsANoOp
Publish_TwoConcurrentRuns_CreateOnce
Publish_MissingTemplateKey_SkippedLogged_VersionNotWritten_ThenCompletedWhenTemplateArrives
Publish_V2_UpdatesInPlace_RolloutsAndLinksUntouched        // row counts and values of the three tables equal before/after
Publish_StaleClaim_IsTakenOver; Publish_ClaimHeldByAnotherPod_Skips
TurningOn_RunsSetsAfterTemplates                           // part 2's SetAsync(true): set exists and points at vandsystem
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~LockedSet|FullyQualifiedName~ControlSetsBaselinePublisher"`. Expected: build fails.
- [ ] **Step 3: Implement** the source, publisher, activation step and startup step (wrapped and logged to Sentry like its neighbours in `Configure`).
- [ ] **Step 4: Run** the classes, part 2's `LockedTemplatePublisherTests` and `ComplianceModuleSwitchOnTests` (unedited), the baseline run and the guard run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: publish Microting's locked control set Miljøtilsyn`.

### Task 6: Shared areas per property (p3s2)

**Files:**
- Create: `SVC/ComplianceLocations/IComplianceLocationService.cs`, `ComplianceLocationService.cs`; `CTL/ComplianceLocationsController.cs`; models in `MOD/ComplianceLocations/`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (registration), `PN/Resources/localization.json`
- Test: `INT/ControlSets/ComplianceLocationServiceTests.cs`, `INT/ControlSets/ControlSetsBaselineLocationsTests.cs`

**Interfaces:**
- Consumes: Task 1's `PropertyLocation`, `PropertyLocationModule`
- Produces:

| Route | Service method |
|---|---|
| `GET properties/{propertyId}/locations` | `GetTreeAsync(int propertyId) : OperationDataResult<List<PropertyLocationModel>>` (`Id, ParentId, Kind, Name, SortOrder, Modules: List<LocationModule>, LiveControlCount, Children`) — only places with a live `Compliance` module row |
| `POST properties/{propertyId}/locations` | `CreateAsync(int propertyId, PropertyLocationCreateModel { ParentId, Kind, Name }) : OperationDataResult<int>` — also writes the `Compliance` module row |
| `PUT locations/{id}` | `UpdateAsync(int id, PropertyLocationUpdateModel { ParentId, Name, SortOrder })` |
| `DELETE locations/{id}?closeControls` | `DeleteAsync(int id, bool closeControls)` |
| `GET properties/{propertyId}/locations/import-tanks` | `GetTankNamesAsync(int propertyId) : OperationDataResult<List<string>>` — names of live Type2 `AreaRule`s on the property ("03. Flydelag", `AreaTypesEnum.Type2`), minus names of live outdoor places |
| `POST properties/{propertyId}/locations/import-tanks` | `ImportTanksAsync(int propertyId, List<string> names) : OperationDataResult<int>` — creates `Outdoor` places, returns the count |

```csharp
// Used by Task 8 to expand AppliesTo:
internal Task<IReadOnlyList<PropertyLocation>> GetComplianceLocationsAsync(int propertyId, PropertyLocationKind kind, CancellationToken ct);
// Used by Task 10 to close a place's controls; returns the link ids it closed.
public delegate Task<IReadOnlyList<int>> CloseLinksAtLocation(int propertyLocationId);
```

Rules the tests pin:
- Kinds Stable/Room/Outdoor nest freely; a parent must be on the same property and not a descendant (no cycles). Name required, at most 250 characters, unique among live siblings.
- Places without a live `Compliance` row (made by another module later) are never listed and never expanded.
- Delete is soft and removes the place's Compliance module row only; another module's rows on the place stay. A place with live control links (State not Closed): `closeControls = false` → 409 "Luk kontrollerne på stedet?"; `true` → each link is closed through Task 10's close action (until Task 10 merges, this branch closes through a `CloseLinksAtLocation` delegate registered by Task 10; this task's tests use a substitute and assert the call), never deleted. Children of a deleted place are deleted with it under the same rule.
- The tank import only reads `AreaRules`; it writes no row there (row diff of `AreaRules`, `AreaRuleTranslations`, `AreaRulePlannings` equal before/after).

- [ ] **Step 1: Write the failing tests**

```csharp
Create_NestedKinds_Tree_ShowsCompliancePlacesOnly          // a place with only a TailBite module row is not listed
Create_SetsComplianceModuleRow
Update_ParentOnOtherPropertyOrDescendant_Refused
Create_DuplicateSiblingName_Refused; Create_Name251_Refused
Delete_WithoutControls_IsSoft_AndRemovesModuleRows
Delete_WithLiveControls_NotConfirmed_Answers409
Delete_WithLiveControls_Confirmed_ClosesEachLink_DeletesNoTask   // substitute delegate receives the place id; AreaRulePlannings unchanged
ImportTanks_ListsLiveType2Names_WritesNoAreaRuleRow
// ControlSetsBaselineLocationsTests (switch off)
EveryLocationRoute_Answers404
TailBiteLocations_Unchanged                                 // TailBiteSetupService tree for a property equals the Task 0-era read
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ComplianceLocation|FullyQualifiedName~ControlSetsBaselineLocations"`. Expected: build fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the classes, `TailBite` classes, the baseline run and the guard run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: one shared list of places per property for Compliance (ny)`.

### Task 7: A control's rhythm from its most frequent field (C9)

**Files:**
- Create: `SVC/ComplianceRollouts/ControlRhythmCalculator.cs`, `SVC/ComplianceRollouts/ControlRhythmText.cs`
- Test: `UNIT/Services/ControlRhythmCalculatorTests.cs`

**Interfaces:**
- Produces:

```csharp
public readonly record struct ControlRhythm(int RepeatType, int RepeatEvery);
public sealed record ControlRhythmResult(ControlRhythm? Rhythm, int? DrivingFieldId, string? SkipReason, bool FromFallback);
public sealed record ControlRhythmField(int FieldId, FieldFrequencyUnit? Unit, int? Every);   // live fields only
internal static class ControlRhythmCalculator
{
    internal static ControlRhythmResult Compute(IReadOnlyList<ControlRhythmField> fields, int? fallbackRepeatType, int? fallbackRepeatEvery);
}
internal static class ControlRhythmText
{
    // "Hver uge", "Hver 2. uge", "Hver måned", "Hver 3. måned", "Hvert år"; with the driving field's label: "Hver måned (Vandmåler aflæst)"
    internal static string Danish(ControlRhythm rhythm, string? drivingFieldLabel = null);
}
```

`SkipReason` is exactly "Ingen felter vises". `DrivingFieldId` is the first field (by display order) with the winning frequency; null for fallback.

- [ ] **Step 1: Write the failing tests**

```csharp
Compute_OneWeeklyField_Week1                     // (Week,1) + (Month,1) -> Week 1, driving = the weekly field
Compute_FewestWeeksWins                          // (Week,3) + (Week,2) -> Week 2
Compute_WeeksBeatMonths                          // (Week,4) + (Month,1) -> Week 4
Compute_FewestMonths(1 -> Month 1 | 3 -> Month 3 | 6 -> Month 6)
Compute_Month12_IsYear1
Compute_AltidFieldsDoNotSetRhythm                // Altid + (Month,3) -> Month 3
Compute_NeverFieldsIgnored                       // Never + (Month,6) -> Month 6
Compute_AllAltid_UsesFallback                    // fallback (2,1) -> Week 1, FromFallback
Compute_AllAltid_NoFallback_IsMonth1             // decision 11
Compute_AllNever_Skipped                         // "Ingen felter vises"
Compute_NoFields_Skipped                         // Review Focus 5
Compute_AltidAndNeverOnly_UsesFallback
Text_Danish(Week1 "Hver uge" | Week2 "Hver 2. uge" | Month1 "Hver måned" | Month3 "Hver 3. måned" | Year1 "Hvert år")
Text_WithDrivingField_AddsLabelInBrackets
```

- [ ] **Step 2: Run.** `dotnet test UNIT --filter "FullyQualifiedName~ControlRhythm"`. Expected: build fails.
- [ ] **Step 3: Implement** as pure static code; no database.
- [ ] **Step 4: Run** the class and all of `UNIT`. Expected: PASS.
- [ ] **Step 5: Commit** `feat: work out a control's repeat rule from its most frequent field`.

### Task 8: Rollout: create tasks safely, preview, runs per property (p3s3)

**Files:**
- Create: `SVC/ComplianceRollouts/IComplianceRolloutService.cs`, `ComplianceRolloutService.cs`, `ControlDesiredStateBuilder.cs`, `DesiredControl.cs`, `ControlTaskCreator.cs`, `ControlTaskWriter.cs`, `ControlNames.cs`; `CTL/ComplianceRolloutsController.cs`; models in `MOD/ComplianceRollouts/`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (registrations), `PN/Resources/localization.json`
- Test: `UNIT/Services/ControlNamesTests.cs`, `INT/ControlSets/ComplianceRolloutCreateTests.cs`, `INT/ControlSets/ComplianceRolloutConcurrencyTests.cs`, `INT/ControlSets/ControlSetsBaselineRolloutTests.cs`

**Interfaces:**
- Consumes: `ITaskWizardCoreCreator`, `BackendConfigurationCalendarService.ApplyRuleWeekday`, `.SnapWeeklyNextExecutionToRule`, `.ResolveOrCreateLogbøgerFolderAsync` (Task 3); `ControlRhythmCalculator`, `ControlRhythmText` (Task 7); `GetComplianceLocationsAsync` (Task 6); `IWorkerTagMembershipService.GetLiveMemberSiteIdsOnPropertyAsync` (`SVC/WorkerTagMembership/IWorkerTagMembershipService.cs:86`); `ComplianceModuleSwitch`
- Produces, routes:

| Route | Service method |
|---|---|
| `GET rollouts` | `ListAsync() : OperationDataResult<List<ControlRolloutListItemModel>>` (`Id, Name, SetName, PropertyCount, LastRun: ControlRolloutRunModel?`) |
| `GET rollouts/{id}` | `GetAsync(int id) : OperationDataResult<ControlRolloutModel>` (`Id, ControlSetId, Name, DefaultStartDate, DefaultWorkerTagId, StartHour, Duration, Properties: List<ControlRolloutPropertyModel { PropertyId, PropertyName, WorkerTagId, GroupHasMembers }>`) |
| `POST rollouts` | `CreateAsync(ControlRolloutModel) : OperationDataResult<int>` |
| `PUT rollouts/{id}` | `UpdateAsync(int id, ControlRolloutModel)` |
| `GET rollouts/group-check?workerTagId&propertyIds` | `CheckGroupAsync(int workerTagId, List<int> propertyIds) : OperationDataResult<List<int>>` — property ids where the group has no live member |
| `POST rollouts/{id}/preview` | `PreviewAsync(int id) : OperationDataResult<List<ControlPreviewRowModel>>` — writes nothing |
| `POST rollouts/{id}/runs` | `StartRunAsync(int id) : OperationDataResult<ControlRolloutRunModel>` (`RunId, RunNumber, PropertyIds` in run order) |
| `POST rollouts/{id}/runs/{runId}/properties/{propertyId}` | `RunPropertyAsync(int id, int runId, int propertyId) : OperationDataResult<ControlPropertyRunResultModel>` (`New, Changed, Unchanged, LeftOut, Skipped, Failed, Messages`) |

```csharp
public sealed record DesiredControl(int PropertyId, int ControlTemplateId, int? PropertyLocationId, int LocationKey,
    ControlTaskPart Part, int CheckListId, IReadOnlyList<CommonTranslationsModel> Names, string DanishName,
    ControlRhythm? Rhythm, string? SkipReason, int WorkerTagId);
internal sealed class ControlDesiredStateBuilder { Task<IReadOnlyList<DesiredControl>> BuildAsync(ControlRollout rollout, int propertyId, CancellationToken ct); }
public sealed class ControlPreviewRowModel { int PropertyId; string PropertyName; int ControlTemplateId; string Name; int? PropertyLocationId;
    ControlChange? Change; string? SkippedReason /* "findes allerede via <rollout>" | "Ingen felter vises" */; List<string> Details; bool OverwritesLocalEdit; }
internal sealed class ControlTaskCreator
{
    // Steps 1-5 of spec section 5. Returns the link in its final state; a lost unique-key race returns the winner's link with Created = false.
    Task<(ControlTaskLink Link, bool Created)> CreateAsync(ControlRollout rollout, DesiredControl desired, int runId, int generation, CancellationToken ct);
}
internal sealed class ControlTaskWriter
{
    // By id, never by guessing: weekday (ApplyRuleWeekday + planning.DayOfWeek + SnapWeeklyNextExecutionToRule, as calendar CreateTask :1883-1907),
    // CalendarConfiguration { BoardId = null, StartHour, Duration, Color = null }, one AreaRulePlanningWorkerTag. No reconcile (the task is inactive).
    Task WriteAsync(int areaRulePlanningId, DateTime startDate, int repeatType, double startHour, double duration, int workerTagId, CancellationToken ct);
}
internal static class ControlNames
{
    // "<template> – <place>" per language from the template's CheckListTranslations; at most 250 chars, template part shortened with "…".
    internal static IReadOnlyList<CommonTranslationsModel> Build(IReadOnlyList<(int LanguageId, string Name)> templateNames, string? placeName, string? suffix = null);
}
```

Rules the tests pin:
- Desired controls: for the property, for each live set template in `SortOrder`, for each place it applies to (`Property` → the property itself, `LocationKey = 0`; `EachStable`/`EachRoom`/`EachOutdoor` → each live Compliance place of that kind, `LocationKey` = place id), rhythm from Task 7 over the template's live fields, group = `ControlRolloutProperty.WorkerTagId ?? DefaultWorkerTagId`.
- A key already linked by another rollout (live link, any state but Closed): `Skipped`, "findes allerede via <rollout name>" — one control per property, template and place. A skip-reason rhythm: `Skipped`, "Ingen felter vises".
- `CreateAsync`/`UpdateAsync`: start date today or later ("Startdatoen må ikke ligge før i dag"; default next Monday is the dialog's job); a group per property; `StartHour` 0–23.5, `Duration` > 0.
- `StartRunAsync`: switch on; `RunNumber` = max + 1 (retry once on the unique index); `ControlRollout.LastRunId` = the run.
- `RunPropertyAsync`: switch checked first (off → 404 via the filter, and the service also re-reads it so turning off between properties stops at the next one); property must be in the rollout; group check (Q5) → refused with "Gruppen har ingen medarbejdere på ejendommen", the run's `Failed` incremented, nothing created on that property; then each desired control without a link is created by `ControlTaskCreator`; counts added to the run with `UPDATE … SET New = New + @n …`; the request for the last property in `PropertyIds` order sets `FinishedAt`. Idempotent: a second call makes nothing new (Task 9 adds Changed/LeftOut).
- `ControlTaskCreator`: (1) insert the link with `AreaRulePlanningId = 0`, `State = NotStarted`, `LastChange = New`; a `DbUpdateException` on the unique key → read the winner and return it; (2) `TaskWizardCreateModel { PropertyId, FolderId = ResolveOrCreateLogbøgerFolderAsync(propertyId), EformId = CheckListId, Translates = Names (every active language, so the translation filler makes no calls), StartDate, RepeatType, RepeatEvery, Status = NotActive, Sites = [], HasWorkerTags = true, ComplianceEnabled = true, TagIds = [] }`; (3) `CreateTaskCoreAsync`; failure → the link's `PendingChange` = the message, `LastChange` stays `New`, counted Failed, the link is kept for Task 9's adoption; (4) `ControlTaskWriter.WriteAsync`; (5) write `AreaRulePlanningId`, `ItemPlanningId`, `Written*`, `LastRunId`.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ControlNamesTests
Names_PropertyLevel_IsTemplateName; Names_Place_AddsEnDashAndPlace
Names_LongPlaceName_FitIn250_PlaceKept                   // Review Focus 3, every language
Names_Suffix_AddsEgnePunkter                             // used by Task 11: "<control> – egne punkter"
// INT ComplianceRolloutCreateTests (switch on)
CreateRollout_PastStartDate_Refused                      // Review Focus 4
Preview_WritesNothing_ListsNewPerPropertyTemplateAndPlace   // EachOutdoor over two tanks -> two rows "Gyllebeholder – Tank 1/2"
Preview_SecondRolloutSameTemplate_Skipped_FindesAlleredeVia
Preview_TemplateAllNever_Skipped_IngenFelterVises
RunProperty_CreatesInactiveComplianceTask_WithGroupCalendarConfigAndWeekday   // Status false, ComplianceEnabled, one AreaRulePlanningWorkerTag, CalendarConfiguration BoardId null with rollout hour/length, DayOfWeek of start
RunProperty_RepeatFromMostFrequentField                  // template (Month,1)+(Week,2) -> Planning RepeatType Week, RepeatEvery 2
RunProperty_NoTranslationCalls                           // substitute ITranslationService receives no call
RunProperty_PropertyWithoutLogbookFolder_CreatesIt
RunProperty_Twice_CreatesNothingNew                      // second call: New 0, Unchanged n
RunProperty_GroupWithoutMembers_Refused_NothingCreated   // Q5 server-side
RunProperty_GroupLostMembersSinceDialog_RefusedAndNextPropertyRuns   // Review Focus 2
RunProperty_SwitchTurnedOffMidRun_StopsAtNextProperty
RunProperty_WizardFails_LinkKeptWithMessage_CountedFailed
StartRun_NumbersRunsAndSetsLastRunId; LastPropertySetsFinishedAt
// INT ComplianceRolloutConcurrencyTests (switch on)
FiftyParallelCreates_OnePropertyOneForm_EachGetOwnTask   // EachOutdoor over 50 places, 50 parallel RunProperty-equivalent creates; 50 links, 50 distinct ARPs, each ARP's AreaRule.EformId = the form and name matches its place
ParallelCalendarCreate_IsNotMixedUp                      // calendar CreateTask with an ordinary form on the same property during a rollout: its returned id is its own task, every link points at a control task
RunProperty_TwoConcurrentRequests_OneTaskPerKey          // Review Focus 1: loser reports Unchanged
// INT ControlSetsBaselineRolloutTests (switch off)
EveryRolloutRoute_Answers404
CalendarCreateTask_WritesTheRecordedRows                 // Task 0 wizard recordings through the calendar path, unchanged
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ControlNames|FullyQualifiedName~ComplianceRollout|FullyQualifiedName~ControlSetsBaselineRollout"`. Expected: build fails.
- [ ] **Step 3: Implement** the builder, creator, writer, names and the service and controller.
- [ ] **Step 4: Run** the classes, the baseline run and the guard run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: roll a control set out to properties, one request per property`.

### Task 9: Run again: changes by state, crash adoption, left out (p3s4)

**Files:**
- Create: `SVC/ComplianceRollouts/ControlDiff.cs`, `ControlChangeApplier.cs`, `ControlOrphanAdopter.cs`
- Modify: `SVC/ComplianceRollouts/ComplianceRolloutService.cs` (`PreviewAsync` and `RunPropertyAsync` use the diff)
- Test: `UNIT/Services/ControlDiffTests.cs`, `INT/ControlSets/ComplianceRolloutRerunTests.cs`, `INT/ControlSets/ControlOrphanAdopterTests.cs`

**Interfaces:**
- Consumes: Task 8's `DesiredControl`, `ControlTaskCreator`; `IBackendConfigurationTaskListService.Rename` (`TaskListRenameModel { TaskIds, Title }`), `.ChangeRepeat` (`TaskListBatchRepeatModel`); `IBackendConfigurationTaskWizardService.ApplyEformChangeToSeries(int areaRulePlanningId, int eformId)` (wizard `:1486`), `.DeleteTaskDeferredRetraction(int id, bool retractDeviceCases = true)` (`:1785`); `IControlTaskUpdateModelSource` + `IBackendConfigurationCalendarService.UpdateTask` (Task 3)
- Produces:

```csharp
[Flags] public enum ControlDifference { None = 0, Name = 1, Form = 2, Rhythm = 4, Group = 8 }
internal static class ControlDiff
{
    // Compares with what the rollout last WROTE (link.Written*), never with the task.
    internal static ControlDifference Compare(ControlTaskLink link, DesiredControl desired);
    internal static IReadOnlyList<string> Describe(ControlDifference d, ControlTaskLink link, DesiredControl desired); // "Hver uge → Hver måned", "Navn: A → B"
}
internal sealed class ControlChangeApplier { Task<ControlChange> ApplyAsync(ControlTaskLink link, DesiredControl desired, int runId, CancellationToken ct); }
internal sealed class ControlOrphanAdopter { Task<ControlTaskLink> ResolveAsync(ControlTaskLink zeroLink, DesiredControl desired, int runId, CancellationToken ct); }
```

Rules the tests pin (spec section 5's table):
- No difference → `Unchanged`. Name or form differs and not Closed → `Rename` (Danish name; other languages through the rename's own path) and, for a new form, `ApplyEformChangeToSeries`; `Written*` updated; `Changed`.
- Rhythm or group differs: NotStarted → `ChangeRepeat` (start date = the task's start date) or `UpdateTask` with `WorkerTagIds = [new]` built by `IControlTaskUpdateModelSource`; `Changed`. Running or Paused → `PendingChange` = the described change (JSON `{ "repeatType", "repeatEvery", "workerTagId", "text" }`), task untouched, `Changed`; Task 10 applies it. Closed → untouched, not counted.
- Preview `OverwritesLocalEdit`: the task's current name (`AreaRuleTranslation` in Danish) or worker tag differs from `Written*` and the desired value differs too.
- Live link no longer desired → `LeftOut`. NotStarted: task deleted with `DeleteTaskDeferredRetraction`, link soft-deleted. Running or Paused: never stopped; `LastChange = LeftOut`, listed under "Udeladt" (decision 9).
- Link with `AreaRulePlanningId = 0` older than ten minutes: live `CreatedInGuide` tasks on the property with `EformId` = the template's form, created after the link, that no link points at. One → adopted (writer runs if no `CalendarConfiguration` yet). None → created through `ControlTaskCreator` steps 2–5 on the same link. More → link `LastChange` stays, `PendingChange` = "Flere mulige opgaver: <ids>", counted Failed; nothing guessed. Younger than ten minutes → left alone, counted Unchanged.
- A task deleted outside Compliance (link live, ARP removed): not recreated by a re-run (Task 10's "Opret igen" does).

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ControlDiffTests
Compare_AllEqual_None; Compare_Each(Name|Form|Rhythm|Group); Describe_RhythmChange_HverUgeToHverMaaned
// INT ComplianceRolloutRerunTests (switch on)
SecondRun_CreatesNothing_AllUnchanged
TemplateRenamed_NotStarted_TaskRenamed; TemplateRenamed_Running_TaskRenamed
FormReplaced_AppliesEformChangeToSeries
RhythmChanged_NotStarted_ChangeRepeatApplied
RhythmChanged_Running_PendingChangeSet_TaskUntouched
GroupChanged_Paused_PendingChangeSet
Closed_IsUntouched_EvenWhenTemplateChanged
LocalRenameInTaskList_NotReset_WhenTemplateUnchanged
Preview_WarnsWhenChangeOverwritesLocalEdit
TemplateRemovedFromSet_NotStarted_TaskDeleted_LinkRemoved
TemplateRemovedFromSet_Running_KeepsRunning_ListedLeftOut
PlaceDeleted_And_PropertyRemovedFromRollout_GiveLeftOut
DeletedOutsideCompliance_NotRecreatedByRerun
// INT ControlOrphanAdopterTests
ZeroLink_OneOrphan_Adopted; ZeroLink_NoOrphan_Created; ZeroLink_TwoOrphans_FailedWithIds_NothingGuessed; ZeroLink_YoungerThanTenMinutes_LeftAlone
// baseline (switch off): ControlSetsBaselineRolloutTests and the Task 0 recordings still pass, unedited
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ControlDiff|FullyQualifiedName~ComplianceRolloutRerun|FullyQualifiedName~ControlOrphanAdopter"`. Expected: build fails / FAIL.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the classes, Task 8's classes, `TaskList` classes, the baseline run and the guard run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: run a rollout again without twins, and report what changed or was left out`.

### Task 10: "Planlægning" backend: states, groups, pending changes (p3s6)

**Files:**
- Create: `SVC/CompliancePlanning/ICompliancePlanningService.cs`, `CompliancePlanningService.cs`, `ControlEffectiveStateReader.cs`; `CTL/CompliancePlanningController.cs`; models in `MOD/CompliancePlanning/`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (registrations, incl. the `CloseLinksAtLocation` delegate Task 6 consumes), `PN/Resources/localization.json`
- Test: `UNIT/Services/ControlEffectiveStateTests.cs`, `INT/ControlSets/CompliancePlanningServiceTests.cs`, `INT/ControlSets/ControlSetsBaselinePlanningTests.cs`

**Interfaces:**
- Consumes: `IBackendConfigurationTaskListService.SetStatus` (`TaskListBatchStatusModel { TaskIds, Active }`), `.ChangeStartDate` (`TaskListBatchStartDateModel { TaskIds, StartDate }`), `.ChangeRepeat`; `IControlTaskUpdateModelSource` + `UpdateTask` (group); `ControlTaskCreator` (Task 8, for "Opret igen"); `GetLiveMemberSiteIdsOnPropertyAsync`
- Produces:

| Route | Service method |
|---|---|
| `GET planning?propertyId` | `GetAsync(int propertyId) : OperationDataResult<CompliancePlanningModel>` (`Controls: List<ControlPlanningRowModel>`, `LeftOut: List<ControlPlanningRowModel>`) |
| `POST planning/actions` | `ApplyAsync(ControlPlanningActionModel) : OperationDataResult<List<ControlActionResultModel>>` (`LinkId, Success, Message`) |

```csharp
public enum ControlPlanningAction { Start = 1, Pause = 2, Resume = 3, Close = 4, ApplyPending = 5, ChangeGroup = 6, ChangeStartDate = 7, Recreate = 8 }
public sealed class ControlPlanningActionModel { ControlPlanningAction Action; List<int> LinkIds; DateTime? StartDate; int? WorkerTagId; }
public enum ControlEffectiveState { NotStarted = 1, Running = 2, Paused = 3, Closed = 4, PausedOutside = 5, RunningOutside = 6, DeletedOutside = 7 }
public sealed class ControlPlanningRowModel { int LinkId; string Name; string? PlaceName; string RhythmText; DateTime? StartDate;
    int WorkerTagId; string WorkerTagName; ControlEffectiveState State; string StateText; ControlChange LastChange; string? PendingChangeText;
    List<string> Warnings /* "Gruppen har ingen medarbejdere på ejendommen", "Gruppen findes ikke længere" */; int OwnPointsCount; int? OwnPointsLinkId; }
internal static class ControlEffectiveStateReader { static ControlEffectiveState Read(ControlState link, bool? taskActive /* null = task removed */); }
```

Rules the tests pin (spec section 7):
- Start (NotStarted): start date today or later; `ChangeStartDate` if it differs from the task's, then `SetStatus(active)`; group must have live members (Q5); link Running.
- Pause (Running): `SetStatus(inactive)`; link Paused. Resume (Paused): Q5 again, `SetStatus(active)`; link Running.
- Close (any but Closed): `SetStatus(inactive)` if active; never deleted; `ClosedAt` set; link Closed. Closed is final; actions on it are refused except Recreate.
- Recreate (Closed or DeletedOutside): a new link with `Generation + 1` through `ControlTaskCreator` from the rollout's current desired state; NotStarted.
- ApplyPending: `ChangeRepeat` with the pending rhythm and `StartDate` = the task's next round date (from `Planning.NextExecutionTime`), or `UpdateTask` with the pending group (Q5 checked); `Written*` updated; `PendingChange` cleared.
- ChangeGroup: offered and accepted only for groups with live members on the property; `Written*` is not changed (a local edit).
- Effective state: link Running + task inactive → PausedOutside "Sat på pause uden for Compliance"; link NotStarted or Paused + task active → RunningOutside "Kører (startet uden for Compliance)"; task removed → DeletedOutside "Slettet uden for Compliance". The next action sets the link from the task first.
- Every action runs per link through today's task-list rail with one id; one link's failure does not stop the others. Own points (Task 11) follow their main control, main first.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ControlEffectiveStateTests: every (ControlState, taskActive) pair -> its state and Danish text
// INT CompliancePlanningServiceTests (switch on)
Start_SetsStartDateAndActivates; Start_PastStartDate_Refused; Start_GroupWithoutMembers_Refused
Pause_RetractsOpenRounds_KeepsCompleted; Resume_ChecksGroupAgain
Close_KeepsTaskInactive_RoundsCasesAndComplianceRowsSurvive   // the closed control's completed Compliance rows and cases are still there
Close_ThenStart_Refused; Recreate_AfterClose_NewGenerationNotStarted
ApplyPending_ChangeRepeatFromNextRound_ClearsPending
ChangeGroup_ToGroupWithMembers_UpdatesTaskTag_KeepsWritten; ChangeGroup_ToEmptyGroup_Refused
EffectiveStates_FromTaskListEdits                              // pause/activate/delete in today's task list -> the three "uden for Compliance" states
Warnings_GroupLostLastMember_And_GroupDeleted
OneLinkFails_OthersStillApplied
Planning_NonAdmin_Refused                                      // controller attribute, via ComplianceModuleControllersTests' reflection rule
// ControlSetsBaselinePlanningTests (switch off)
EveryPlanningRoute_Answers404; TaskListBatchActions_Unchanged    // existing TaskListBatch* classes pass, unedited
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ControlEffectiveState|FullyQualifiedName~CompliancePlanning|FullyQualifiedName~ControlSetsBaselinePlanning"`. Expected: build fails.
- [ ] **Step 3: Implement**, and register the `CloseLinksAtLocation` delegate as the Close action.
- [ ] **Step 4: Run** the classes, Task 6's location tests, `TaskList` classes, the baseline run and the guard run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: start, pause, resume and close controls on the Planlægning tab`.

### Task 11: The property's own points (p3s5)

**Files:**
- Create: `SVC/ComplianceOwnPoints/IComplianceOwnPointsService.cs`, `ComplianceOwnPointsService.cs`; `CTL/ComplianceOwnPointsController.cs`
- Modify: part 2's `SVC/ComplianceTemplates/ComplianceTemplateService.cs` (`ListAsync` leaves out templates with a `ControlOwnPointForms` row; `UpdateAsync` refuses an own field more frequent than the control's rhythm), part 2's `LockedTemplatePublisher` is not changed (it never touches a template with `SourceTemplateId` set, already pinned by part 2), `SVC/CompliancePlanning/CompliancePlanningService.cs` (actions apply to the own-points link after the main one), `SVC/ComplianceRollouts/ControlChangeApplier.cs` (an own-points link follows its main link's rhythm, group and LeftOut; on a Running main a rhythm change is pending for both and is applied by the same "Anvend")
- Test: `INT/ControlSets/ComplianceOwnPointsTests.cs`, `INT/ControlSets/ControlSetsBaselineOwnPointsTests.cs`

**Interfaces:**
- Consumes: part 2's `IComplianceFormWriter.CreateFormAsync`, `IComplianceTemplateService`; `ControlTaskCreator`, `ControlNames.Build(..., suffix: "egne punkter")` (Task 8); `ControlRhythmCalculator` (Task 7)
- Produces:

| Route | Service method |
|---|---|
| `POST controls/{linkId}/own-points` | `CreateAsync(int linkId) : OperationDataResult<int>` — returns the own-points template id; idempotent (an existing form row returns its template) |

Rules the tests pin:
- The own-points template: a new hidden template, type `ScheduledControl`, `SourceTemplateId` = the main template, no folder, a `ControlOwnPointForms` row (`PropertyId`, `ForControlTemplateId`, `LocationKey` from the main link). Not in "Skabeloner" lists, not in any set, not in pickers.
- Its task: a link with `Part = OwnPoints`, same `Generation`, created when the first own field is saved (`UpdateAsync` on the own-points template), with the main control's start date, rhythm, group and state (a Running main → the own-points task is started too), named "<control> – egne punkter".
- An own field with a frequency more frequent than the main control's rhythm: refused "Feltet kan ikke vises oftere end kontrollen".
- Locked template updates (part 2's publisher) never touch own points.

- [ ] **Step 1: Write the failing tests**

```csharp
CreateOwnPoints_HiddenFromSkabelonerAndPickers
FirstOwnField_CreatesOwnPointsTask_FollowingMainStartRhythmGroupAndState
OwnField_MoreFrequentThanControl_Refused
StateActions_ApplyToBoth_MainFirst                    // pause main -> both paused; one failing own-points link reported, main still paused
Rerun_RhythmChangeOnMain_OwnPointsFollows; Rerun_MainLeftOut_OwnPointsLeftOut
LockedUpdate_DoesNotTouchOwnPoints
// ControlSetsBaselineOwnPointsTests (switch off): EveryOwnPointsRoute_Answers404
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ComplianceOwnPoints|FullyQualifiedName~ControlSetsBaselineOwnPoints"`. Expected: build fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run** the classes, part 2's template and publisher classes (unedited), Tasks 9–10's classes, the baseline run and the guard run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: a property's own points as a second form on the same control`.

### Task 12: Clean-up when a property is deleted, and report pickers (p3s7, plugin)

**Files:**
- Create: `SVC/ComplianceCleanup/IControlCleanupService.cs`, `ControlCleanupService.cs`
- Modify: `SVC/BackendConfigurationPropertiesService/BackendConfigurationPropertiesService.cs:53-61` (optional last constructor parameter `IControlCleanupService? controlCleanup = null`) and `:526` (one line before `return new OperationResult(true, … "SuccessfullyDeleteProperties")`: `if (controlCleanup != null) await controlCleanup.PropertyDeletedAsync(id);`); the report pickers changed by part 2 Task 7 (`SVC/BackendConfigurationReportService/BackendConfigurationReportService.cs:122-126`, `CTL/ComplianceReportController.cs:73`); `PN/EformBackendConfigurationPlugin.cs` (registration)
- Test: `INT/ControlSets/ControlCleanupTests.cs`, `INT/ControlSets/ControlReportPickerTests.cs`, `INT/ControlSets/ControlSetsBaselineCleanupTests.cs`

**Interfaces:**
- Consumes: `IBackendConfigurationTaskWizardService.DeleteTaskDeferredRetraction`; part 2's `ControlTemplateCheckLists.ReadAsync`
- Produces:

```csharp
public interface IControlCleanupService
{
    // Not gated by the switch. Never throws: errors go to Sentry and the log; a later call finishes the work.
    Task PropertyDeletedAsync(int propertyId, CancellationToken ct = default);
}
// Report pickers: the form ids to leave out become ControlTemplateCheckLists minus the CheckListIds of templates with a live
// control link (ControlTaskLinks.WrittenCheckListId, AreaRulePlanningId > 0, ARP live). The link query runs only when the
// ControlTemplateCheckLists set is non-empty.
internal static class ControlReportForms { static Task<HashSet<int>> InUseByLiveControlsAsync(BackendConfigurationPnDbContext db, CancellationToken ct); }
```

Rules the tests pin:
- First one existence query, tagged `TagWith("control-cleanup-probe")`, over `ControlTaskLinks`, `ControlRolloutProperties`, `PropertyLocations` and `ControlOwnPointForms` for the property. None: return, no other statement.
- Otherwise: every linked task still live → `DeleteTaskDeferredRetraction` (log-book tasks of an unlinked area included); then links, rollout properties, own-point templates (soft, through part 2's delete) and their form rows, and places with their module rows, all soft-deleted.
- The wizard and calendar pickers (host `templates/index`) still leave template forms out; the edit modal keeps the task's own form, as today.

- [ ] **Step 1: Write the failing tests**

```csharp
// INT ControlCleanupTests (switch on, then off for the last two)
Delete_PropertyWithControls_DeletesLiveTasks_Links_RolloutRows_OwnPoints_Places
Delete_PropertyWithControlInUnlinkedLogbookArea_DeletesThatTaskToo
Cleanup_Throws_LoggedToSentry_PropertyStillDeleted_SecondCallFinishes
Cleanup_RunsWithSwitchOff_WhenRowsExist
// INT ControlReportPickerTests
ReportPickers_IncludeTemplateFormOfLiveControl; ReportPickers_LeaveOutTemplateFormWithoutControl; ReportPickers_ClosedControlStillIncluded
// INT ControlSetsBaselineCleanupTests (switch off, no control rows)
Delete_WithoutControls_OneProbeQuery_ThenReturns          // pn interceptor: exactly one statement with the tag, none other on part 3 tables
Delete_WithoutControls_RowDiffEqualsRecording             // Task 0's Record_PropertyDeleteRowDiff, unedited
ReportPickers_EqualRecording_NoLinkQuery                  // Task 0's Record_ReportPickers; no statement on ControlTaskLinks
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ControlCleanup|FullyQualifiedName~ControlReportPicker|FullyQualifiedName~ControlSetsBaselineCleanup"`. Expected: build fails.
- [ ] **Step 3: Implement.** The properties service's existing tests construct it without the new parameter and keep compiling.
- [ ] **Step 4: Run** the classes, `BackendConfigurationPropertiesService*`, `PropertiesServiceTailBiteToggleTests`, part 2's picker classes, the baseline run and the guard run. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: clean up controls when a property is deleted, and offer control forms in reports`.

### Task 13: The Monday email names the group on control rows (p3s7, service)

**Files:**
- Modify: `SRV/ServiceBackendConfigurationPlugin/Scheduler/Jobs/SearchListJob.cs` (`BuildStatusEmailListsAsync` at 740; the responsible list at 801-844)
- Test: `SRV/ServiceBackendConfigurationPlugin.Integration.Test/StatusEmailBaselineTests.cs`, `SRV/ServiceBackendConfigurationPlugin.Integration.Test/StatusEmailControlTests.cs`, `SRV/ServiceBackendConfigurationPlugin.Integration.Test/TestData/StatusEmailBaseline/*.json`

**Interfaces:**
- Consumes: `ControlTaskLinks` (Task 1), SDK `Tags`
- Produces: in `BuildStatusEmailListsAsync`, before the compliance loop, one query per property: `ControlTaskLinks.Where(PropertyId == property.Id && WorkflowState != Removed && ItemPlanningId > 0)` → `(ItemPlanningId, AreaRulePlanningId)`. Only when that is non-empty: one query on live `AreaRulePlanningWorkerTags` for those `AreaRulePlanningId`s (the task's current group, so a group changed in "Planlægning" shows), and one SDK query for those tags' names, giving `Dictionary<int ItemPlanningId, string GroupName>`. A row whose `PlanningId` is in the dictionary and whose `planningSites` is empty gets `Responsible = [ new KeyValuePair<int,string>(0, groupName) ]`. Every other row is built exactly as today.

- [ ] **Step 1: Record today's lists.** On origin/master before any change (the code is unchanged since Task 0's date): `StatusEmailBaselineTests.Record_Lists(p1|p2|p3)` serialises `BuildStatusEmailListsAsync` for three seeded properties (site task, team-only task — blank "Ansvarlig" — and overdue rounds) at a fixed `now`. Write the files, run again. Expected: PASS twice. Commit alone: `test: record the Monday status email lists`.
- [ ] **Step 2: Write the failing tests**

```csharp
// StatusEmailControlTests
ControlRow_NamesTheGroup                         // team-only control task -> Responsible = [(0, "Staldfolk")]
ControlRows_CountedUnderTodaysHeadings_ByState   // NotStarted/Paused/Closed have no open rounds; Running rounds land as any task's
GroupChangedInPlanning_ShowsNewGroup
// StatusEmailBaselineTests (no link rows)
Lists_EqualRecording(p1|p2|p3)                   // TeamOnly row's blank column unchanged
NoLinks_NoSdkTagQuery                            // interceptor: no Tags statement
```

- [ ] **Step 3: Run.** `dotnet test ServiceBackendConfigurationPlugin.Integration.Test --filter "FullyQualifiedName~StatusEmail"`. Expected: FAIL.
- [ ] **Step 4: Implement**, then run the class, `ComplianceBaselineTests`, `FieldFrequencyServiceTests` and the whole test project. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: show the worker group as responsible on control rows in the Monday email`. Open the service pull request; it is merged after the plugin's Task 12 and follows the release cascade.

### Task 14: Angular "Program", the rollout dialog and draft and publish

**Files:**
- Create under `CM/`: `components/module-tabs/` (links "Skabeloner", "Program", "Planlægning"), `components/program-page/`, `components/set-editor/`, `components/rollout-dialog/`, `components/rollout-preview/`, `components/rollout-run-progress/` (standalone, each `*.component.ts/html` + spec), `services/compliance-control-sets.service.ts`, `services/compliance-rollouts.service.ts`, `models/compliance-control-sets.models.ts`, `models/compliance-rollouts.models.ts`
- Modify: `CM/compliance-module.routing.ts` (route `program`), part 2's `CM/components/templates-page/` (render `module-tabs`) and `CM/components/template-editor/` ("Kladde" badge, "Gem" → `PUT draft` when the template has a live link, "Udgiv"), i18n `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts`, `ukUA.ts`
- SCSS: reuse styles in eform-angular-frontend `eform-client/src/` first; new styles only in the component when none fits.

**Interfaces:**
- Consumes: Tasks 4, 8, 9 routes and models (TypeScript mirrors, camelCase).
- Produces: `RolloutRunProgressComponent` posts `runs/{runId}/properties/{propertyId}` one at a time in `PropertyIds` order, shows "Ejendom 3 af 30", stops on the first 404 (switch off) with "Compliance (ny) er slået fra", and offers "Kør igen", which starts a new run over all properties.

UI copy (Danish): "Program", "Sæt", "+ Nyt sæt", "Skabelon", "Gælder for", "Ejendommen", "Hver stald", "Hvert rum", "Hver udendørs", "Rytme", "Felter", "Kopiér til egen", "Udrul til ejendomme", "Sættet er opdateret, kør udrulningen igen", "Reserverytme", "Ejendomme", "Startdato", "Arbejdsgruppe", "Klokkeslæt", "Varighed", "Gruppen har ingen medarbejdere på ejendommen", "Vælg en anden gruppe eller fjern ejendommen", "Startdatoen må ikke ligge før i dag", "Forhåndsvisning", "Ny", "Ændret", "Uændret", "Udeladt", "Springes over", "Overskriver en lokal ændring", "Kør", "Ejendom {{n}} af {{total}}", "Kør igen", "Kladde", "Udgiv". Layout as the spec's "Program" sketch.

- [ ] **Step 1: Write the failing tests**

```ts
// program-page / set-editor
it('lists sets with a lock on locked ones and hides edit actions for them, offering "Kopiér til egen"')
it('shows rhythm text with the driving field, e.g. "Hver måned (Vandmåler aflæst)"')
it('asks for a fallback rhythm, default "Hver måned", when every field is "Altid"')
it('shows "Sættet er opdateret, kør udrulningen igen" when updatedSinceLastRun')
// rollout-dialog
it('defaults the start date to next Monday and refuses a date before today')          // Review Focus 4
it('marks every property where the group has no members and blocks Kør until each gets another group or is removed')
// rollout-preview
it('groups rows as Ny, Ændret, Uændret, Udeladt and Springes over with their reasons, and flags local edits')
// rollout-run-progress
it('posts one property at a time and shows "Ejendom 3 af 30"')
it('stops with a message on a 404 and offers Kør igen')
// template-editor (draft)
it('saves a template in use as Kladde and publishes with Udgiv')
```

- [ ] **Step 2: Run.** `npx jest compliance-module`. Expected: FAIL.
- [ ] **Step 3: Implement** against the contracts, with mocked services in the specs.
- [ ] **Step 4: Run** `npx jest compliance-module` and the plugin's whole Jest suite. Expected: PASS, no existing spec edited (part 2's specs included).
- [ ] **Step 5: Commit** `feat: Program tab, rollout dialog and draft and publish in the editor`.

### Task 15: Angular "Planlægning", "Områder" and own points

**Files:**
- Create under `CM/`: `components/planning-page/`, `components/locations-dialog/`, `components/start-dialog/`, `components/own-points-row/` (standalone, each + spec), `services/compliance-planning.service.ts`, `services/compliance-locations.service.ts`, `models/compliance-planning.models.ts`, `models/compliance-locations.models.ts`
- Modify: `CM/compliance-module.routing.ts` (route `planning`), i18n files as Task 14

**Interfaces:**
- Consumes: Tasks 6, 10, 11 routes and models; part 2's template editor, opened on the own-points template id from `POST controls/{linkId}/own-points`.

UI copy (Danish): "Planlægning", "Ejendom", "Områder", "Stald", "Rum", "Udendørs", "+ Nyt sted", "Hent gyllebeholdere", "Luk kontrollerne på stedet?", "Start valgte", "Sæt på pause", "Genoptag", "Luk", "Opret igen", "Kontrol", "Sted", "Start", "Gruppe", "Status", "Ændring", "Ikke startet", "Kører", "Sat på pause", "Lukket", "Sat på pause uden for Compliance", "Kører (startet uden for Compliance)", "Slettet uden for Compliance", "Ændret i skabelonen: {{from}} → {{to}}", "Anvend", "Anvend starter feltrytmen forfra fra næste runde", "Datoer i pausen kommer tilbage som overskredne", "+ Egne punkter ({{n}})", "Gruppen har ingen medarbejdere på ejendommen", "Gruppen findes ikke længere", "Feltet kan ikke vises oftere end kontrollen". Layout as the spec's "Planlægning" sketch.

- [ ] **Step 1: Write the failing tests**

```ts
// planning-page
it('shows each control with place, rhythm, start, group, effective state and change, and the Udeladt list with Luk')
it('offers Start valgte, Sæt på pause and Luk for the selection, and Opret igen only for closed or deleted controls')
it('shows the three "uden for Compliance" states and the two group warnings')
it('shows a pending change with Anvend and its notice')
// start-dialog
it('refuses a start date before today and says overdue dates come back after a pause on Genoptag')
it('offers only groups with members on the property')
// locations-dialog
it('builds a nested tree of Stald, Rum and Udendørs and asks "Luk kontrollerne på stedet?" before deleting a place with controls')
it('offers the tank names from Hent gyllebeholdere and imports the chosen ones')
// own-points-row
it('opens the editor on the own-points template and shows "+ Egne punkter (2)"')
```

- [ ] **Step 2: Run.** `npx jest compliance-module`. Expected: FAIL.
- [ ] **Step 3: Implement** against the contracts.
- [ ] **Step 4: Run** `npx jest compliance-module` and the whole Jest suite. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: Planlægning tab with places, states and own points`.

### Task 16: Playwright, and the whole before the switch is used for controls

**Files:**
- Create: `PW/zn/compliance-control-sets-off.spec.ts`, `PW/zn/compliance-control-sets.spec.ts`, `PW/zn/compliance-control-sets.helpers.ts`
- The `zn` shard exists from part 2 Task 10; no workflow change.

- [ ] **Step 1: Write the specs** (bounded waits from `wait-helpers.ts`, `waitForApiResponse` for every call, row menus through `openRowActionMenu`, `test.setTimeout` sized and commented, no retries):

```ts
// compliance-control-sets-off.spec.ts (never sets the switch)
test('no "Program" or "Planlægning" anywhere, and both URLs redirect to the start page')
test('a seeded property\'s calendar and task list show the same tasks as read via API before the spec')
// compliance-control-sets.spec.ts (setup: PUT status true as the first user; teardown: PUT false)
test('"Miljøtilsyn" is locked; copy it to an own set and add a template with "Hver udendørs"')
test('a non-admin cannot reach "Program" or "Planlægning"; the URLs redirect')
test('roll out to two properties: the property whose group has no members is marked and must get another group')
test('the run shows "Ejendom 2 af 2"; the calendar shows the new controls dimmed')
test('run again: preview shows Uændret, nothing new is created')
test('start a control on "Planlægning", then pause and close it; the task list shows it inactive')
test('add a place under "Områder" and an own point; "+ Egne punkter (1)" appears')
test('a template in use saves as "Kladde" and goes out on "Udgiv"')
```

- [ ] **Step 2: Push and let CI run.** Verify with `gh run view` / `gh pr checks`: shard `zn` and every existing shard green. Classify any red shard per `CLAUDE.md` rule 10 before touching code.
- [ ] **Step 3: Run all unit, integration (the guard run included) and Jest tests in the plugin, and the service's tests.** Expected: PASS. Compare the number of existing tests with stable and with part 2's branch: none removed or edited.
- [ ] **Step 4: Report to René** what was run, with counts per step against the spec's table (base 8, unit 44, integration 64, Jest 22, Playwright 10), and the pull requests (base, plugin, service). The service pull request is merged after the plugin's and follows the release cascade.

---

## Self-review notes

- Spec coverage: Goals 1 → Tasks 4, 5, 14; 2 → 6, 15; 3 → 3, 8, 14; 4 → 7; 5 → 9; 6 → 11; 7 → 10, 15; 8 → 12, 13. Data section → Task 1. Tests section: baseline 1 and 4 → Task 0 (recordings) re-run in every task; baseline 2 → Task 0 + Task 3; baseline 3 → Task 0's `NewTableGuard` (the guard run in every task); baseline 5 → Task 16. "It has failed if": switch-off tenant → baseline in every task; two creates mixed up → Task 3 + Task 8 concurrency; twins → Task 1 unique key + Task 8 + Task 9; closing loses history → Task 10 `Close_KeepsTaskInactive_…`; non-admin → Task 4/10 controller rule + Task 16.
- Rulings on points the spec leaves open or that the code forces:
  - The wizard core and the task-list update model reach the new services through two internal interfaces implemented by the existing classes and registered as casts of the existing registrations, so no constructor and no caller changes.
  - `ResolveOrCreateLogbøgerFolderAsync` becomes internal too (the spec's step 2 needs the property's "00. Logbøger" folder and the calendar already finds or makes it).
  - The property service gets the clean-up as an optional last constructor parameter, because existing tests construct it with `new`.
  - The locked set is published by its own `LockedSetPublisher` (activation step Order 30, startup step after part 2's), not inside part 2's `LockedTemplatePublisher`, so part 2's "second run makes one version query" test stays true. "Miljøtilsyn" ships with `vandsystem` only; further keys join with their templates.
  - The new-table guard is a `DiagnosticListener` in an assembly-wide `[SetUpFixture]`, so the whole existing suite is checked without editing `TestBaseSetup`. Part 2's switch-on fixtures are exempt by name.
  - Report pickers read `ControlTaskLinks` only when template forms exist, so a switched-off tenant without templates runs no new query.
  - The base is released once with all four migrations before Task 4, which still puts each migration before its plugin step.
  - The Monday email recording is made in the service repo at Task 13 step 1 on origin/master, before that repo changes. That is the same as recording it before p3s1, because nothing in the service changes earlier.
  - The menu does not change in part 3; "Program" and "Planlægning" are tabs inside the module's route.
  - A rollout run finishes when the request for its last property in run order returns; "Kør igen" starts a new run over every property (idempotent).
  - A start date before today is refused in the dialog, on the server and on "Start" (Review Focus 4). The spec is silent on this.
