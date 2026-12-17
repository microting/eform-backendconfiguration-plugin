# Compliance templates (part 2) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A per-tenant switch, off by default, opens an admin-only page "Skabeloner" where control templates are kept in folders, built and previewed field by field, translated automatically, and where Microting's locked templates arrive and are updated in place. A tenant with the switch off sees nothing new.

**Architecture:** A template is an ordinary SDK form (`CheckList` + `Field`s, `IsHidden = true`) plus a `ControlTemplate` row in the backend-configuration database that gives it a folder, a type, field keys, rules and translation markers. Everything new is gated by `ComplianceModuleSwitch` (a `PluginConfigurationValues` row): the menu list, every new controller, the Angular route and the startup publisher. The host app is not changed.

**Tech Stack:** .NET 11, EF Core on MariaDB, NUnit, NSubstitute, Testcontainers, Angular 21 with Jest, Playwright (CI only).

**Spec:** `docs/superpowers/specs/2026-12-16-compliance-templates-design.md`

## Global Constraints

- The binding rule: "At no time should any existing tenant experience any changes in what they already are using." Every new path checks the switch first.
- Switch row: `BackendConfigurationSettings:ComplianceModuleEnabled`. On only for a live row with value `true`; missing, removed or unparsable is off. Never inserted twice.
- Migrations only in eform-backendconfiguration-base, one migration `AddControlTemplates`, only `CreateTable`/`CreateIndex` (foreign keys inside `CreateTable`). No eform-sdk change, no SDK release.
- Existing tests are not edited. A recorded test that has to change is a stop: report it.
- Every task carries baseline tests that prove a tenant with the switch off sees nothing new.
- Every new controller has `[Authorize(Roles = EformRole.Admin)]` and `ComplianceModuleFilter` (404 while off). Only `GET compliance-module/status` goes without the filter; `PUT status` has `[FirstUserOnly]`.
- API root: `api/backend-configuration-pn/compliance-module`. Angular routes: `compliance-module/templates`, `compliance-module/templates/:id`.
- Menu entry: E2EId `backend-configuration-pn-compliance-module`, link `/plugins/backend-configuration-pn/compliance-module/templates`, last in the root menu; names da "Compliance (ny)", en "Compliance (new)", de "Compliance (neu)", uk "Відповідність (нова)". The existing "Compliance" entry (`backend-configuration-pn-compliance-report`, position 13) is not touched.
- Field types offered: exactly `Text`, `Number`, `CheckBox`, `SingleSelect`, `MultiSelect`, `Date`, `Comment`, `Picture`. The server refuses others.
- Frequency values ("Vis feltet"): Altid (null), Hver uge (Week 1), Hver 2./3./4. uge (Week 2/3/4), Hver måned (Month 1), Hver 3./6./12. måned (Month 3/6/12), Aldrig (Never). Nothing else is accepted.
- Template forms: parent `CheckList` with one child page, `IsHidden = true`; locked ones also `IsLocked = true`, `IsEditable = false`. Texts live only in SDK translation tables.
- `CheckListId = 0` marks a template being created; every list and lookup excludes it.
- English identifiers, Danish UI text. Before adding an i18n key, grep both `'Key':` and `Key:` forms in every language file.
- Refer to sibling repositories by name only (this repository is public).
- Stage files by name, in a separate call from the commit. Before every commit: code-reviewer and code-simplifier subagents in parallel.
- Integration tests use Testcontainers only; never a database on port 3306.
- Playwright runs in CI only and follows this repository's `CLAUDE.md` (bounded waits via `wait-helpers.ts`, `waitForApiResponse`, no retries, no sleeps, scoped locators).
- The base NuGet package is released before the plugin moves to it. A pull request is merged when all relevant checks are green.
- Part 1's plugin pull request (#1629) is merged before Task 3 starts.

## Review Focus

1. Translation fails halfway through a save (rate limit, cap of two failures reached): a language that already has a machine translation keeps it; only a language without any row gets the Danish fallback. Re-saving with one label changed sends only that label to the translator. (Task 4, `Fill_TranslatorFails_KeepsEarlierTranslation`, `Fill_OneLabelChanged_TranslatesOnlyThatLabel`)
2. A pod stops after inserting a locked `ControlTemplate` with `CheckListId = 0`: the next startup finishes it, and the half-made row never shows in a list. (Task 9, `Publish_RowLeftAtZero_IsFinishedOnNextRun`)
3. An administrator types limits and condition values the Danish way ("2,5"), or a minimum above the maximum: stored invariant ("2.5"), and min > max is refused with a Danish message. (Task 6 `Save_DanishDecimalComma_StoredInvariant`, `Save_MinAboveMax_Refused`; Task 8 Jest)
4. The switch is turned off after templates were built, then on again: template forms stay out of the plugin's own pickers while off, and on again shows the same templates and exactly one menu entry. (Task 7 `Pickers_AfterSwitchOff_StillLeaveOutTemplateForms`; Task 3 `OnOffOn_OneFlagRowOneMenuItem`)
5. A locked version 2 drops or renames an option: answers that used the old option keep their text in reads and reports. (Task 9, `Publish_V2_DroppedOption_IsKept_AnswersReadable`)

## Paths

- `BASE` = sibling repository `eform-backendconfiguration-base` (new worktree from origin/master), project `Microting.EformBackendConfigurationBase`, tests `Microting.EformBackendConfigurationBase.Tests`
- `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`
- `SVC` = `PN/Services`, `CTL` = `PN/Controllers`
- `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`
- `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`
- `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`

Run plugin tests with `dotnet test <project> --filter "FullyQualifiedName~<TestClass>"`. **The baseline run** is `--filter "FullyQualifiedName~ComplianceModuleBaseline"` on `INT` plus `--filter "FullyQualifiedName~PluginMenuSyncServiceTests|FullyQualifiedName~FieldFrequencyBaseline"` on `INT`: the new baseline classes and the existing ones that must pass unedited.

## Order and parallel work

| Task | Repo / worktree | Depends on | Can run in parallel with |
|---|---|---|---|
| 0 Reader audit | plugin, `docs/p2-retirement-audit` | — | 1 |
| 1 Base schema | base, `feat/control-templates` | — | 0 |
| 2 Base release + bump | base, then plugin `feat/compliance-templates` | 1 | — |
| 3 Switch, filter, menu, guard | plugin `feat/compliance-templates` | 2, PR #1629 merged | 4, 5 |
| 4 Translation filler | plugin, own worktree | 2 | 3, 5 |
| 5 Preview mapper | plugin, own worktree | 2 | 3, 4 |
| 6 Folders and templates API | plugin `feat/compliance-templates` | 3, 4, 5 | 8 (against the contract) |
| 7 Tag and picker exclusion | plugin, own worktree | 6 | 8, 9 |
| 8 Angular page and editor | plugin, own worktree | 3; Task 6's contract | 6, 7, 9 |
| 9 Locked publisher, "Vandsystem" | plugin, own worktree | 6 | 7, 8 |
| 10 Playwright and whole check | plugin `feat/compliance-templates` | 0–9 | — |

Tasks 4, 5, 7, 8 and 9 branch from `feat/compliance-templates` at their dependency and merge back into it. The spec's release steps map so: step 2 = Task 3 (one pull request, with its baseline tests), step 3 = Tasks 4–8, step 4 = Task 9. The switch is turned on for the pilot tenant only after Task 10 and after every host that opens forms runs the SDK with frequencies.

---

### Task 0: Reader audit for retiring a field

Retirement with frequency "never" is allowed only after every reader that ignores frequency is checked. This task decides nothing in code: Task 9 keeps a retired field on new rounds with its old frequency either way. Its result goes to René, who decides whether a later part may use "never".

**Files:**
- Create: `docs/superpowers/specs/2026-12-16-compliance-templates-retirement-audit.md`

- [ ] **Step 1: Audit each reader** and record per reader: repository, file and line, SDK version it runs, and whether a field with `FrequencyUnit = Never` (or left out of a case) would lose, hide or misplace an answer:
  1. Hosts and services on an SDK without frequencies: eform-angular-frontend, eform-debian-service, the other plugins' hosts (list each host's `Microting.eForm` version from its csproj on its default branch).
  2. eform-sdk `SqlController.CheckRead` for cases without `CaseExcludedField` rows (part 1 writes them only for tasks with compliance on and without cloud deploy).
  3. App versions before part 4 (flutter-eform tags in the stores).
  4. Exporters: `ComplianceReportEformProjector`, `BackendConfigurationReportService`, eform-angular-frontend's case PDF and Docx exports, eform-sdk `FieldValueReadList` and `CaseUpdateFieldValues`.
- [ ] **Step 2: Write the verdict** as one table and one line: "passes" or "fails, because …" per reader, and the overall result.
- [ ] **Step 3: Baseline.** `git diff --stat origin/stable` lists only the audit file: no product code changed, so no tenant can see anything.
- [ ] **Step 4: Commit** `docs: reader audit for retiring a compliance template field`.

### Task 1: Base stores folders, templates, field keys, rules and translation markers

**Files:**
- Create in `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities/`: `ControlFolder.cs`, `ControlFolderVersion.cs`, `ControlTemplate.cs`, `ControlTemplateVersion.cs`, `ControlTemplateField.cs`, `ControlTemplateFieldVersion.cs`, `FieldRule.cs`, `FieldRuleVersion.cs`, `ControlTranslationEdit.cs`, `ControlTranslationEditVersion.cs`
- Create: `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Const/ComplianceTemplateEnums.cs`, migration `AddControlTemplates`
- Modify: `BASE/.../Infrastructure/Data/BackendConfigurationPnDbContext.cs` (sets, indexes, self FK without cascade)
- Test: new `BASE/Microting.EformBackendConfigurationBase.Tests/ControlTemplateEntitiesUTest.cs`, `ControlTemplatesMigrationUTest.cs` (modelled on `FieldCycleMigrationUTest`, deriving `MigrationTestBase`)

**Interfaces:**
- Produces (all derive `PnBase`; each `*Version` has the same columns plus `<Entity>Id`):
  - `ControlFolder { string Name /*250*/; int? ParentId; ControlFolder Parent; ICollection<ControlFolder> Children; int SortOrder; bool IsLocked; string? SourceKey /*100, unique*/ }`, shaped like `AdhocFolder`
  - `ControlTemplate { int CheckListId /*index*/; int? ControlFolderId /*FK*/; ControlTemplateType Type; bool IsLocked; string? SourceKey /*100, unique*/; int? SourceVersion; int? SourceTemplateId; DateTime? PublishClaimedAt; ICollection<ControlTemplateField> Fields }`
  - `ControlTemplateField { int ControlTemplateId /*FK*/; int FieldId; string FieldKey /*100*/; string? SourceFieldKey /*100*/; int? RetiredInVersion }`, unique (`ControlTemplateId`, `FieldKey`)
  - `FieldRule { int FieldId /*index*/; FieldRuleCondition Condition; string? ConditionValue /*255*/; FieldRuleAction Action; string? ActionValue /*255*/; int DisplayIndex }`
  - `ControlTranslationEdit { int ControlTemplateId /*FK*/; int LanguageId; ControlTextKind TextKind; int SubjectId }`, unique on all four
  - In namespace `Microting.EformBackendConfigurationBase.Infrastructure.Const`, never `...Data.Entities` (`PnBase.MapVersion` skips property types from there, so versions would miss them): `enum ControlTemplateType { ScheduledControl = 1, Logbook = 2, BoardTask = 3 }`, `enum FieldRuleCondition { Equals = 1, NotEquals = 2, BelowMin = 3, AboveMax = 4, OutsideLimits = 5 }`, `enum FieldRuleAction { RequirePhoto = 1, RequireComment = 2, CreateFollowUp = 3, SendReminder = 4 }`, `enum ControlTextKind { TemplateName = 1, TemplateDescription = 2, FieldLabel = 3, FieldDescription = 4, OptionText = 5 }`

- [ ] **Step 1: Write the failing tests**

```csharp
// ControlTemplateEntitiesUTest
Create_ThenUpdate_CopiesEveryColumnToVersion("ControlFolder" | "ControlTemplate" | "ControlTemplateField" | "FieldRule" | "ControlTranslationEdit")
    // reflection: every non-navigation property of the entity equals the same-named property of the latest version row;
    // FieldRule.Condition == AboveMax and Action == CreateFollowUp in the version row
SecondSourceKey_IsRefused("ControlFolder" | "ControlTemplate")      // DbUpdateException on the unique index
TwoNullSourceKeys_AreAllowed                                         // tenant folders and templates have none
SecondFieldKey_InSameTemplate_IsRefused
SameFieldKey_InAnotherTemplate_IsAllowed
SecondTranslationMarker_IsRefused                                    // same template, language, kind, subject
// ControlTemplatesMigrationUTest (baseline)
Migration_OnDatabaseWithExistingRows_KeepsThem                       // rows in AreaRulePlannings, Compliances, AdhocFolders, PluginConfigurationValues: same count and values after
Migration_LeavesExistingTablesUnchanged                              // information_schema.COLUMNS and STATISTICS of every pre-existing table identical before/after
Migration_Up_HasOnlyCreateTableAndCreateIndex                         // new MigrationBuilder; migration.Up(builder); builder.Operations all CreateTableOperation or CreateIndexOperation
```

- [ ] **Step 2: Run.** `dotnet test Microting.EformBackendConfigurationBase.Tests --filter "FullyQualifiedName~ControlTemplate"`. Expected: build fails on the missing types.
- [ ] **Step 3: Add the entities, enums, context configuration and the migration** (`dotnet ef migrations add AddControlTemplates`). Read the generated `Up` and remove nothing: if it contains any operation other than `CreateTable`/`CreateIndex`, the model touched an existing table; fix the model, not the migration.
- [ ] **Step 4: Run** the new classes, then the whole test project. Expected: PASS, no existing test edited.
- [ ] **Step 5: Commit** `feat: tables for compliance templates, field keys, rules and translation markers`.

### Task 2: Release the base and use it in the plugin

**Files:**
- Modify: `PN/BackendConfiguration.Pn.csproj` (`Microting.EformBackendConfigurationBase`, from 11.0.10 to the released version)

- [ ] **Step 1: Merge Task 1's pull request** when green, and release the base package through its normal release workflow (pre-approved). Confirm the version on nuget.org with `gh` / the release run's log.
- [ ] **Step 2: Create the plugin branch** `feat/compliance-templates` from origin/stable (after #1629 is merged) and bump the package.
- [ ] **Step 3: Baseline.** Build the solution and run all of `UNIT` and the baseline run on `INT`. Expected: PASS, none edited. The new tables exist but are empty; nothing reads them yet.
- [ ] **Step 4: Commit** `chore: use the base with compliance template tables`.

### Task 3: The switch, the filter, the menu entry and the guard

**Files:**
- Create: `SVC/ComplianceModule/ComplianceModuleSwitch.cs`, `SVC/ComplianceModule/IComplianceModuleSwitchService.cs`, `SVC/ComplianceModule/ComplianceModuleSwitchService.cs`, `SVC/ComplianceModule/IComplianceModuleActivationStep.cs`, `CTL/ComplianceModuleFilter.cs`, `CTL/ComplianceModuleStatusController.cs`, `PN/Infrastructure/Models/ComplianceModule/ComplianceModuleStatusModel.cs`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (`GetNavigationMenu` at 1088, new `BuildNavigationMenu`, `SeedDatabase` at 2544, registration in `ConfigureServices`), `SVC/PluginMenuSyncService/PluginMenuSyncService.cs` (two new methods; nothing existing changes)
- Create (Angular): `NG/modules/compliance-module/compliance-module.guard.ts`, `NG/modules/compliance-module/compliance-module.service.ts`, `NG/modules/compliance-module/compliance-module.routing.ts` (placeholder page component for now), `NG/modules/compliance-module/index.ts`
- Modify (Angular): `NG/backend-configuration-pn.routing.ts` (one lazy route `compliance-module` with `[AuthGuard, IsAdminGuard, complianceModuleGuard]`)
- Test: `UNIT/Services/ComplianceModuleSwitchTests.cs`, `UNIT/ComplianceModuleMenuTests.cs`, `UNIT/TestData/NavigationMenu_Stable.json`, `UNIT/Controllers/ComplianceModuleControllersTests.cs`, `INT/ComplianceModuleTestBase.cs`, `INT/ComplianceModuleBaselineTests.cs`, `INT/ComplianceModuleSwitchOnTests.cs`, `NG/modules/compliance-module/compliance-module.guard.spec.ts`

**Interfaces:**
- Produces:

```csharp
public static class ComplianceModuleSwitch
{
    public const string SettingName = "BackendConfigurationSettings:ComplianceModuleEnabled";
    public static Task<bool> IsEnabledAsync(BackendConfigurationPnDbContext db, CancellationToken ct = default);
}
public interface IComplianceModuleSwitchService
{
    Task<OperationDataResult<ComplianceModuleStatusModel>> GetStatusAsync(CancellationToken ct = default);
    // On: menu entry (one transaction with its admin group), then flag, then every IComplianceModuleActivationStep in Order.
    // A step failure is logged to Sentry and reported, the flag stays on; startup re-runs what is idempotent.
    Task<OperationResult> SetAsync(bool enabled, CancellationToken ct = default);
}
public interface IComplianceModuleActivationStep { int Order { get; } Task RunAsync(CancellationToken ct); }  // Task 7 adds the tag (Order 10), Task 9 the publisher (Order 20)
public sealed class ComplianceModuleStatusModel { public bool Enabled { get; set; } }
public sealed class ComplianceModuleFilter : IAsyncActionFilter;   // 404 while off; applied as [ServiceFilter(typeof(ComplianceModuleFilter))]
// PluginMenuSyncService
public Task EnsureAdminOnlyLink(int pluginId, PluginMenuItemModel entry, string securityGroupName = "eForm admins");  // reuses an existing MenuTemplate; creates MenuItem + MenuItemSecurityGroup when the item is missing; throws when the group is missing
public Task RemoveLink(string e2eId);                                // deletes the MenuItem and MenuTemplate (with their translations and security-group rows), one transaction
// EformBackendConfigurationPlugin
internal List<PluginMenuItemModel> BuildNavigationMenu(bool complianceModuleOn);
public List<PluginMenuItemModel> GetNavigationMenu(IServiceProvider serviceProvider);   // reads the switch through the provider; any exception = off
internal const string ComplianceModuleMenuE2EId = "backend-configuration-pn-compliance-module";
```
- Routes: `GET`/`PUT api/backend-configuration-pn/compliance-module/status` (`PUT` body `{ enabled: bool }`, `[FirstUserOnly]`).
- Angular: `export const complianceModuleGuard: CanActivateFn` (calls `GET status`; false or error → `router.createUrlTree(['/'])`); `ComplianceModuleService.getStatus(): Observable<OperationDataResult<{ enabled: boolean }>>`.

- [ ] **Step 1: Record today's menu.** On the branch before any change, add `UNIT/TestData/NavigationMenu_Stable.json` with `JsonSerializer.Serialize(new EformBackendConfigurationPlugin().GetNavigationMenu(null))` (indented, stable property order). Commit it alone: `test: record the navigation menu as it is today`.
- [ ] **Step 2: Write the failing tests**

```csharp
// UNIT ComplianceModuleSwitchTests (in-memory provider for the pn context)
IsEnabled_IsFalseFor("no row" | "removed row with true" | "\"false\"" | "garbage" | "empty")
IsEnabled_IsTrueFor("true" | "True")
// UNIT ComplianceModuleMenuTests
BuildNavigationMenu_False_EqualsRecordedMenu                         // serialised == NavigationMenu_Stable.json
GetNavigationMenu_Null_EqualsRecordedMenu
BuildNavigationMenu_True_AddsExactlyOneEntry                         // last root entry; E2EId, link, the four names; every other entry equal to the recording
GetNavigationMenu_ProviderThrows_EqualsRecordedMenu
SeedDatabaseFlagRead_Throws_CountsAsOff
// UNIT ComplianceModuleControllersTests (reflection over CTL)
EveryComplianceModuleController_HasAdminRoleAndFilter                // every controller whose route starts with ".../compliance-module", except the status GET action
StatusPut_HasFirstUserOnly
// INT ComplianceModuleBaselineTests (switch off; never touches the flag)
EveryNewAction_Answers404                                            // through the filter with a real DbContext; enumerated by reflection so Tasks 6+ are covered too
GetStatus_ReturnsFalse
SeedDatabase_ThenHostTemplatePass_WritesNoRowWithNewE2EId             // HostMenuTemplatePass test helper copies the host's "add missing MenuTemplate per listed entry" from eform-angular-frontend PluginsManagementService
SeedDatabase_WritesNoFlagRow
NoControlFoldersOrControlTemplatesOrNewCheckLists                     // counts after SeedDatabase equal counts before
// INT ComplianceModuleSwitchOnTests
On_CreatesItemWithAdminGroup_InOneTransaction_BeforeRestart          // MenuItem + MenuItemSecurityGroup("eForm admins") exist right after SetAsync(true)
On_WithoutAdminGroup_Fails_AndStaysOff                               // no flag row, no MenuItem
Off_DeletesItemAndTemplate_AndStartupSyncAddsNeither                 // SetAsync(false), then SeedDatabase + HostMenuTemplatePass
OnAgain_WithLeftoverTemplate_ReusesIt_AndCreatesItemWithGroup
OnOffOn_OneFlagRowOneMenuItem
Off_WhenMenuDeleteFails_FlagStaysOn_AndCallErrors                     // DbCommandInterceptor throws on DELETE FROM MenuItems
Off_WhenFlagWriteFailsAfterDelete_RepeatedOffCompletesIt              // interceptor throws once on UPDATE PluginConfigurationValues
Off_OnMissingRow_InsertsNothing
On_RunsActivationStepsInOrder_AfterFlag
On_StepThrows_FlagStaysOn_AndCallReportsError
// existing PluginMenuSyncServiceTests: unedited, part of the baseline run
```
```ts
// compliance-module.guard.spec.ts
it('lets the route through when enabled is true')
it('redirects to the start page when enabled is false')
it('redirects to the start page when the status call fails')
```

- [ ] **Step 3: Run.** `dotnet test UNIT --filter "FullyQualifiedName~ComplianceModule"`, `dotnet test INT --filter "FullyQualifiedName~ComplianceModule"`, `npx jest compliance-module.guard`. Expected: build fails / FAIL.
- [ ] **Step 4: Implement.**
  - On: one `INSERT … SELECT … WHERE NOT EXISTS` for the row with `true` (as `WriteMarker`, `PluginMenuSyncService.cs:257`), then one `UPDATE … SET Value = 'true'` for an existing row. Off: one `UPDATE … SET Value = 'false'`, never an insert. The menu delete runs before the off write, the menu create before the on write.
  - `SeedDatabase` calls `menuSync.Run(PluginId, BuildNavigationMenu(flag))` with the flag read from its own context inside a try/catch (exception = off). The rest of `SeedDatabase` is unchanged.
  - The Angular placeholder page renders only a heading; Task 8 replaces it.
- [ ] **Step 5: Run** the new classes and the baseline run. Expected: PASS, none edited.
- [ ] **Step 6: Commit** `feat: per-tenant switch and admin-only menu entry for the compliance module`. Open the pull request for spec step 2.

### Task 4: Translate template texts

**Files:**
- Create: `SVC/ComplianceTemplates/ITemplateTranslationFiller.cs`, `SVC/ComplianceTemplates/TemplateTranslationFiller.cs`
- Test: `UNIT/Services/TemplateTranslationFillerTests.cs`, `INT/TemplateTranslationFillerTests.cs`

**Interfaces:**
- Consumes: `ControlTranslationEdit`, `ControlTextKind` (Task 1); `ITranslationService` from eFormApi.BasePn, resolved per call and optional, as `TaskTranslationFiller` does (`TaskTranslationFiller.cs:372`)
- Produces:

```csharp
public interface ITemplateTranslationFiller
{
    // For the template's form: name and description (parent CheckListTranslation), field labels and descriptions
    // (FieldTranslation), option texts (FieldOptionTranslation). Danish is the source.
    // changedDanishSubjects: (kind, subjectId) whose Danish text changed in this save; null = all (publisher, first save).
    Task<TemplateTranslationResult> FillAsync(MicrotingDbContext sdkDb, BackendConfigurationPnDbContext pnDb,
        int controlTemplateId, IReadOnlySet<(ControlTextKind Kind, int SubjectId)>? changedDanishSubjects,
        CancellationToken ct = default);
}
public sealed record TemplateTranslationResult(int Translated, int FellBackToDanish, bool StoppedAfterFailures);
```

Rules the tests pin, for each active SDK language other than Danish:
- A text with a live marker is never written. A removed marker counts as none.
- No row yet: write the translation, or the Danish text when translation is unavailable or failed. Every language always ends with a row.
- A row exists and the Danish changed: overwrite only with a successful translation; on failure keep the row.
- A row exists and the Danish did not change: no translator call.
- Same cache per text and target, stop calling after two failures (as `TaskTranslationFiller`). `TaskTranslationFiller` is not changed.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT (translator as a Func substitute)
Fill_NoTranslator_WritesDanishForEveryLanguage
Fill_StopsAfterTwoFailures                                           // third text: no call; Result.StoppedAfterFailures
Fill_SameTextTwice_CallsTranslatorOnce
// INT
Fill_MarkedText_IsNeverOverwritten                                   // also after a later Danish change
Fill_RemovedMarker_TextIsTranslatedAgain
Fill_TranslatorFails_KeepsEarlierTranslation                         // Review Focus 1
Fill_OneLabelChanged_TranslatesOnlyThatLabel                         // Review Focus 1: translator called once
Fill_EveryActiveLanguageGetsARow_ForNameFieldsAndOptions             // SDK read of the form succeeds in every language (Core.TemplateRead per language)
Fill_InactiveLanguage_GetsNoRow
// baseline
Fill_IsNotRegisteredInAnyExistingPath                                // TaskTranslationFiller tests (TaskServerSideTranslationTests) pass unedited
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~TemplateTranslationFiller"` on both projects. Expected: build fails.
- [ ] **Step 3: Implement** `TemplateTranslationFiller` and register it as scoped. Language codes from SDK `Languages.LanguageCode`, Danish `da`.
- [ ] **Step 4: Run** the class and the baseline run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: translate compliance template texts without overwriting edited ones`.

### Task 5: Map a saved form to the app's fields

**Files:**
- Modify: `SVC/GrpcServices/EventsGrpcService.cs:641` (`private static` → `internal static`, body unchanged)
- Create: `SVC/ComplianceTemplates/ComplianceTemplatePreviewMapper.cs`, `PN/Infrastructure/Models/ComplianceTemplates/CompliancePreviewFieldModel.cs`
- Test: `UNIT/Services/ComplianceTemplatePreviewMapperTests.cs`

**Interfaces:**
- Produces:

```csharp
public sealed class CompliancePreviewFieldModel
{
    public int Id; public string Label; public string Description; public string FieldType; public bool Required;
    public List<string> Options;                       // the six fields copied from FormField as MapToFormField returns it
    public string? UnitName; public string? MinValue; public string? MaxValue; public int? DecimalCount;
    public string DisplayLabel;                        // "Vandmåler aflæst (m³)" when UnitName is set, else Label
}
internal static class ComplianceTemplatePreviewMapper
{
    // Walks the read form's elements as EventsGrpcService does and calls EventsGrpcService.MapToFormField per item.
    internal static List<CompliancePreviewFieldModel> Map(ReplyElement templateRead, IReadOnlyDictionary<int, Field> sdkFieldsById);
}
```

- [ ] **Step 1: Write the failing tests**

```csharp
Map_EachOfTheEightTypes_EqualsMapToFormField                         // Id, Label, Description, FieldType, Required, Options equal EventsGrpcService.MapToFormField(di)
Map_Number_AddsUnitLimitsAndDisplayLabel                             // "Vandmåler aflæst", "m³", "0", "300" -> "Vandmåler aflæst (m³)"
Map_NoUnit_DisplayLabelIsLabel
Map_KeepsFieldOrder
// baseline: EventsGrpc* classes pass unedited
```

- [ ] **Step 2: Run.** `dotnet test UNIT --filter "FullyQualifiedName~ComplianceTemplatePreviewMapper"`. Expected: build fails.
- [ ] **Step 3: Implement.** Only the visibility of `MapToFormField` changes in `EventsGrpcService`.
- [ ] **Step 4: Run** the class, then `INT --filter "FullyQualifiedName~EventsGrpc"`. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: map a template form to the fields the app shows`.

### Task 6: Folders, templates and the editor API

**Files:**
- Create: `SVC/ComplianceTemplates/IComplianceFolderService.cs`, `ComplianceFolderService.cs`, `IComplianceTemplateService.cs`, `ComplianceTemplateService.cs`, `IComplianceFormWriter.cs`, `ComplianceFormWriter.cs`, `ComplianceTemplateValidator.cs`, `ComplianceFrequencyOptions.cs`; `CTL/ComplianceFoldersController.cs`, `CTL/ComplianceTemplatesController.cs`; models in `PN/Infrastructure/Models/ComplianceTemplates/`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (registrations), `PN/Resources/localization.json` (Danish error texts)
- Test: `UNIT/Services/ComplianceTemplateValidatorTests.cs`, `INT/ComplianceFolderServiceTests.cs`, `INT/ComplianceTemplateServiceTests.cs`, `INT/ComplianceModuleBaselineTemplatesTests.cs`

**Interfaces:**
- Consumes: `ComplianceModuleSwitch`, `ComplianceModuleFilter` (Task 3); `ITemplateTranslationFiller` (Task 4); `ComplianceTemplatePreviewMapper` (Task 5)
- Produces, routes under `api/backend-configuration-pn/compliance-module`:

| Route | Service method |
|---|---|
| `GET folders` | `IComplianceFolderService.GetTreeAsync() : OperationDataResult<List<ComplianceFolderModel>>` (`Id, Name, ParentId, SortOrder, IsLocked, TemplateCount, Children`) |
| `POST folders` | `CreateAsync(ComplianceFolderCreateModel { Name, ParentId })` |
| `PUT folders/{id}` | `UpdateAsync(int id, ComplianceFolderUpdateModel { Name, ParentId, SortOrder })` — locked: 409 |
| `DELETE folders/{id}` | `DeleteAsync(int id)` — locked: 409; not empty (live child folder or template): 409 |
| `GET templates?folderId&type&search` | `IComplianceTemplateService.ListAsync(ComplianceTemplateListRequest) : OperationDataResult<List<ComplianceTemplateListItemModel>>` (`Id, Type, Name, FirstFieldLabels (first 2), FolderId, FolderName, FieldCount, IsLocked`) |
| `GET templates/{id}` | `GetAsync(int id) : OperationDataResult<ComplianceTemplateModel>` |
| `POST templates` | `CreateAsync(ComplianceTemplateCreateModel { Name, Type, FolderId }) : OperationDataResult<int>` — only `ScheduledControl` |
| `PUT templates/{id}` | `UpdateAsync(int id, ComplianceTemplateModel)` — locked or moving a locked: 409 |
| `POST templates/{id}/copy` | `CopyAsync(int id, ComplianceTemplateCopyModel { FolderId }) : OperationDataResult<int>` |
| `DELETE templates/{id}` | `DeleteAsync(int id)` — locked: 409 |
| `GET templates/{id}/preview?languageId` | `PreviewAsync(int id, int languageId) : OperationDataResult<List<CompliancePreviewFieldModel>>` |
| `GET field-types` | `GetFieldTypes() : List<string>` (the eight) |

```csharp
public sealed class ComplianceTemplateModel {
    int Id; ControlTemplateType Type; int? FolderId; bool IsLocked; int? SourceVersion;
    List<ComplianceTextModel> Texts;                 // LanguageId, Name, Description
    List<ComplianceFieldModel> Fields; }
public sealed class ComplianceFieldModel {
    int? FieldId; string? FieldKey; string FieldType; bool Required; int DisplayIndex;
    List<ComplianceFieldTextModel> Texts;            // LanguageId, Label, Description
    List<ComplianceOptionModel> Options;             // FieldOptionId?, Key, Texts (LanguageId, Text)
    string? UnitName; string? MinValue; string? MaxValue; int? DecimalCount;
    FieldFrequencyUnit? FrequencyUnit; int? FrequencyEvery; bool Retired;
    List<ComplianceFieldRuleModel> Rules; }          // Condition, ConditionValue, Action, ActionValue (days)
public interface IComplianceFormWriter {
    // Writes through SDK entities' Create/Update so versions are written. Used by the service and by Task 9.
    Task<int> CreateFormAsync(MicrotingDbContext sdkDb, ComplianceFormSpec spec, bool locked, CancellationToken ct);  // parent + one child page, IsHidden
    Task<IReadOnlyDictionary<string, int>> UpsertFieldsAsync(MicrotingDbContext sdkDb, int checkListId,
        IReadOnlyList<ComplianceFieldSpec> fields, CancellationToken ct);                                             // FieldKey -> FieldId
    Task ReplaceRulesAsync(BackendConfigurationPnDbContext pnDb, int fieldId, IReadOnlyList<ComplianceFieldRuleModel> rules, CancellationToken ct);
}
public static class ComplianceFrequencyOptions { public static bool IsAllowed(FieldFrequencyUnit? unit, int? every); }  // the Global Constraints list
```

Rules the tests pin:
- Every list and lookup leaves out `CheckListId = 0` and removed rows. `ListAsync` reads names from the SDK in one batched query per page.
- Validation (`ComplianceTemplateValidator`, Danish messages in `localization.json`): type in the eight; frequency in `ComplianceFrequencyOptions`; `Equals`/`NotEquals` only on CheckBox, SingleSelect, MultiSelect, with an existing option key (`checked`/`unchecked` for CheckBox); `BelowMin`/`AboveMax`/`OutsideLimits` only on Number and only when the needed limit is set; `CreateFollowUp`/`SendReminder` days 1–365, other actions no value; limits invariant numbers (a comma is accepted and stored as a point), min ≤ max; Danish name required, at most 250 characters.
- A new tenant field gets `FieldKey = Guid.NewGuid().ToString("N")`. A field removed in the editor of a tenant template is soft-deleted (as the host editor does) with its `ControlTemplateField` row.
- Saving a text in a non-Danish language that differs from the stored one writes a live `ControlTranslationEdit`. Then `ITemplateTranslationFiller.FillAsync` with the Danish subjects that changed.
- Copy: new form, `SourceTemplateId` = the source, fresh field keys, `SourceFieldKey` = the source key; rules and texts copied; the copy is not locked; its folder must be unlocked (or null).
- Create: insert `ControlTemplate` with `CheckListId = 0`, create the form, set `CheckListId`.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ComplianceTemplateValidatorTests
Validate_RefusesFieldType("Signature" | "ShowPdf" | "None" | "FieldGroup")
Validate_AcceptsEveryOneOfTheEightTypes
Validate_Frequency_AcceptsOnlyTheListedValues                        // Week 5, Month 2, Never with every 3: refused
Validate_EqualsOnNumber_Refused; Validate_AboveMaxOnText_Refused; Validate_AboveMaxWithoutMax_Refused
Validate_EqualsWithUnknownOptionKey_Refused
Validate_FollowUpDays(0 refused | 1 ok | 365 ok | 366 refused)
Save_DanishDecimalComma_StoredInvariant                              // "2,5" -> "2.5" (Review Focus 3)
Save_MinAboveMax_Refused                                             // Danish message (Review Focus 3)
// INT ComplianceFolderServiceTests
Tree_CountsLiveTemplatesPerFolder_IncludingSubfolders
LockedFolder_RenameMoveDelete_Answer409
DeleteFolder_WithTemplateOrChild_Answers409_EmptyIsSoftDeleted
// INT ComplianceTemplateServiceTests
Create_MakesHiddenParentAndOneChild_AndOneControlTemplateRow
Create_TypeOtherThanScheduledControl_Refused
Get_ReturnsTextsPerLanguage_FieldsWithFrequencyUnitLimitsOptionsAndRules
Update_WritesFieldVersions_AndRules                                  // FieldVersions row carries FrequencyUnit/Every
Update_NonDanishText_WritesMarker_AndFillerSkipsIt
Update_RemovedField_IsSoftDeleted
Update_Locked_Answers409_NothingWritten; Update_MovingLocked_Answers409
Copy_HasFreshKeys_SourceFieldKey_SourceTemplateId_AndIsEditable
Copy_IntoLockedFolder_Refused
Delete_IsSoft_ForRowAndForm; Delete_Locked_Answers409
List_FiltersByFolderTypeAndSearch_AndLeavesOutCheckListIdZero
Preview_EqualsEventsGrpcFields_ForACaseOfTheSameSavedForm            // case created from the form; EventsGrpcService fields vs preview, field by field
Preview_ShowsOnlySavedState
// INT ComplianceModuleBaselineTemplatesTests (switch off)
EveryFolderAndTemplateRoute_Answers404                               // also covered by Task 3's reflection test
NoSdkQuery_WhenOff                                                   // SDK DbCommandInterceptor counts 0 during a 404 request
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~ComplianceTemplate|FullyQualifiedName~ComplianceFolder|FullyQualifiedName~ComplianceModuleBaseline"`. Expected: build fails.
- [ ] **Step 3: Implement** the services, the form writer and the controllers. Field-type names come from the SDK's field type table; frequencies go into part 1's `Field.FrequencyUnit`/`FrequencyEvery`; unit and limits into `UnitName`, `MinValue`, `MaxValue`, `DecimalCount`.
- [ ] **Step 4: Run** the new classes, `ComplianceModuleControllersTests` and the baseline run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: folders, templates and editor API for compliance templates`.

### Task 7: The "Compliance (ny)" tag and leaving template forms out of the plugin's pickers

**Files:**
- Create: `SVC/ComplianceTemplates/ComplianceTemplateTag.cs`, `SVC/ComplianceTemplates/ComplianceTagActivationStep.cs`, `SVC/ComplianceTemplates/ControlTemplateCheckLists.cs`
- Modify: `ComplianceFormWriter.CreateFormAsync` (tags the form), every plugin-side form list found in Step 1 (at least `SVC/BackendConfigurationReportService/BackendConfigurationReportService.cs:122` and the `eform-columns` action of `CTL/ComplianceReportController.cs:73`)
- Test: `INT/ComplianceTemplatePickerTests.cs`, `INT/ComplianceModuleBaselinePickerTests.cs`

**Interfaces:**
- Consumes: `IComplianceModuleActivationStep` (Task 3), `IComplianceFormWriter` (Task 6)
- Produces:

```csharp
internal static class ComplianceTemplateTag { const string Name = "Compliance (ny)"; static Task<int> EnsureAsync(MicrotingDbContext sdkDb, CancellationToken ct); }  // one live Tag, revived if removed
internal sealed class ComplianceTagActivationStep : IComplianceModuleActivationStep;  // Order 10
// Every CheckListId in ControlTemplates (any state, including removed rows), whatever the switch says. Empty set when the table is empty.
internal static class ControlTemplateCheckLists { static Task<HashSet<int>> ReadAsync(BackendConfigurationPnDbContext pnDb, CancellationToken ct); }
```

- [ ] **Step 1: Inventory the pickers.** `git grep -n "CheckLists" -- 'PN/**/*.cs'` and `git grep -n "eFormService.getAll\|eformService.getAll" -- NG`. Write the list into the pull request body. Angular pickers that call the host's `templates/index` (task wizard, area rules, calendar, task list) already leave out `IsHidden` forms (eform-angular-frontend `EFormService.cs:98`); they need no change and are pinned in Task 10's Playwright. Every C# list in this plugin that offers forms to pick filters with `ControlTemplateCheckLists`.
- [ ] **Step 2: Write the failing tests**

```csharp
// INT ComplianceTemplatePickerTests (switch on, two templates and two ordinary forms)
TemplateForms_CarryTheComplianceNyTag
TurningOn_CreatesTheTagOnce                                          // on, off, on: one Tag row
Pickers_LeaveOutTemplateForms("report eforms" | "compliance report eform-columns" | <each list from Step 1>)
Pickers_AfterSwitchOff_StillLeaveOutTemplateForms                    // Review Focus 4
// INT ComplianceModuleBaselinePickerTests (switch off, no template rows)
Pickers_ReturnTheSameListAsBefore(<each list from Step 1>)            // serialised result equals a recording made on stable in Step 1
Pickers_OneExtraQueryAtMost                                          // interceptor: the exclusion costs one indexed query
```

- [ ] **Step 3: Run.** `--filter "FullyQualifiedName~ComplianceTemplatePicker|FullyQualifiedName~ComplianceModuleBaselinePicker"`. Expected: FAIL.
- [ ] **Step 4: Implement**, register the activation step.
- [ ] **Step 5: Run** the classes, all classes matching `Report`, and the baseline run. Expected: PASS, none edited.
- [ ] **Step 6: Commit** `feat: tag template forms and keep them out of the plugin's form pickers`.

### Task 8: The page "Skabeloner", the editor and the preview

**Files:**
- Create under `NG/modules/compliance-module/`: `components/templates-page/`, `components/folder-tree/`, `components/template-editor/`, `components/field-editor/`, `components/field-rules/`, `components/template-preview/` (standalone components, each `*.component.ts/html` + spec), `services/compliance-templates.service.ts`, `models/compliance-templates.models.ts`, `consts/frequency-options.ts`
- Modify: `NG/modules/compliance-module/compliance-module.routing.ts` (replace the placeholder), i18n files `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts`, `ukUA.ts` (the rest fall back to English as usual)
- SCSS: reuse styles in eform-angular-frontend `eform-client/src/` first; new styles only in the component when none fits. The host app is not changed.

**Interfaces:**
- Consumes: Task 6's routes and models (TypeScript mirrors in `compliance-templates.models.ts`, same property names in camelCase); `complianceModuleGuard` (Task 3); the host's field type enum and translation pipe only.
- Produces: `FREQUENCY_OPTIONS: { label: string; unit: FieldFrequencyUnit | null; every: number | null }[]` — the ten values of the Global Constraints in that order; `CompliancePreviewComponent` input `fields: CompliancePreviewFieldModel[]`.

UI copy (Danish): "Skabeloner", "+ Ny tjekliste", "Alle", "Planlagt kontrol", "Logbog", "eBoard-opgave", "Søg", "Mapper", "Alle skabeloner", "+ Ny mappe", "Redigér", "Kopiér til egen", "Slet", "Sprog", "Annuller", "Gem", "Sådan ser den ud i appen", "Vis feltet", "Betingelser", "+ Betingelse", "+ Felt", "Enhed", "Min", "Maks", "udgået", "Microting-skabelon, kan ikke redigeres". Layout as the spec's two sketches.

- [ ] **Step 1: Write the failing tests**

```ts
// template-editor / field-editor specs
it('offers exactly the eight field types')
it('offers the ten frequency values of part 1 in order, Altid first')
it('shows unit, min, max and decimals only for Number')
it('accepts "2,5" and sends "2.5"')                                  // Review Focus 3
it('refuses min above max before sending')
it('marks a retired field "udgået" and keeps it read-only')
// field-rules spec
it('offers "er"/"er ikke" only for CheckBox and select fields, and limit conditions only for Number')
it('asks for days 1 to 365 for follow-up and reminder')
// locked mode
it('opens a locked template read-only with the notice and "Kopiér til egen"')
// template-preview spec
it('draws a card for each of the eight types')
it('shows "Vandmåler aflæst (m³)" for a number with a unit')
it('reloads the preview after Gem, not on unsaved edits')
// templates-page spec
it('filters by type chip, folder and search')
it('row menu offers Redigér, Kopiér til egen and Slet; Slet is absent for locked rows')
```

- [ ] **Step 2: Run.** `npx jest compliance-module`. Expected: FAIL.
- [ ] **Step 3: Implement** the components against the contract, with mocked services in the specs.
- [ ] **Step 4: Run** `npx jest compliance-module` and the plugin's whole Jest suite. Expected: PASS, no existing spec edited.
- [ ] **Step 5: Commit** `feat: Skabeloner page, template editor and app preview`.

### Task 9: Microting's locked templates, starting with "Vandsystem"

**Files:**
- Create: `SVC/ComplianceTemplates/LockedTemplates/ILockedTemplateSource.cs`, `EmbeddedLockedTemplateSource.cs`, `LockedTemplateDefinition.cs`, `LockedTemplatePublisher.cs`, `LockedTemplateActivationStep.cs`; `PN/Resources/ComplianceTemplates/vandsystem.json` (embedded resource)
- Modify: `PN/BackendConfiguration.Pn.csproj` (embed `Resources/ComplianceTemplates/*.json`), `PN/EformBackendConfigurationPlugin.cs` (`Configure` at 973: one wrapped startup step, as at 1018-1026; registrations)
- Test: `UNIT/Services/LockedTemplateDefinitionTests.cs`, `UNIT/TestData/LockedTemplateFieldTypes.json`, `INT/LockedTemplatePublisherTests.cs`, `INT/ComplianceModuleBaselinePublisherTests.cs`

**Interfaces:**
- Consumes: `IComplianceFormWriter` (Task 6), `ITemplateTranslationFiller` (Task 4), `ComplianceTemplateTag` (Task 7, via `CreateFormAsync`), `IComplianceModuleActivationStep` (Task 3)
- Produces:

```csharp
public sealed record LockedTemplateDefinition(string Key, int Version, IReadOnlyList<LockedFolderRef> FolderPath,
    ControlTemplateType Type, LockedTexts Da, LockedTexts? En, IReadOnlyList<LockedFieldDefinition> Fields);
public sealed record LockedFolderRef(string Key, string Name);
public sealed record LockedFieldDefinition(string Key, string FieldType, bool Required, LockedFieldTexts Da, LockedFieldTexts? En,
    IReadOnlyList<LockedOption> Options, string? UnitName, string? MinValue, string? MaxValue, int? DecimalCount,
    FieldFrequencyUnit? FrequencyUnit, int? FrequencyEvery, IReadOnlyList<ComplianceFieldRuleModel> Rules);
public interface ILockedTemplateSource { IReadOnlyList<LockedTemplateDefinition> Load(); }
public sealed class LockedTemplatePublisher
{
    // Off: one flag read, return (no SDK access, Core not requested). On: one version query; nothing more when current.
    public Task<LockedPublishResult> PublishAsync(CancellationToken ct = default);
}
public sealed record LockedPublishResult(int Created, int Updated, int Revived, int Skipped);
```

`vandsystem.json`: key `vandsystem`, version 1, folder path `miljoetilsyn` "Miljøtilsyn" › `kontrolplan` "Kontrolplan", type `ScheduledControl`; fields `drikkenipler` CheckBox "Drikkenipler virker" (Altid), `vandmaaler` Number "Vandmåler aflæst", unit "m³", min 0, max 300, Hver måned, rule AboveMax → RequireComment and AboveMax → CreateFollowUp 3; `utaetheder` CheckBox "Ingen utætheder" (Altid).

Rules the tests pin:
- New: insert `ControlTemplate` with `SourceKey` and `CheckListId = 0` (the unique index stops a second pod), create the locked form, set `CheckListId`, then `SourceVersion`. Folders matched by `SourceKey` the same way.
- A row with `CheckListId = 0` or `SourceVersion` below the shipped one is claimed with `UPDATE … SET PublishClaimedAt = now WHERE Id = @id AND (PublishClaimedAt IS NULL OR PublishClaimedAt < now - 10 min)`; only the pod with one affected row goes on.
- Update by `FieldKey`: texts, required, options (by option key), unit, limits, frequency via `Field.Update` (writes `FieldVersions`); new keys created; dropped keys get `RetiredInVersion` and the field itself is left unchanged (still on new rounds, old frequency — the audit in Task 0 does not change this); an option dropped from a version is kept unchanged; rules replaced. `SourceVersion` written last, claim cleared. Each step idempotent.
- A soft-deleted locked row is revived with its form, never inserted twice.
- Never touched: `FieldValues`, `Cases`, the form's id, tasks, any copy (`SourceTemplateId` set).
- Translation: `FillAsync(…, null)` after create; after an update, with the subjects whose Danish changed. English texts from the file are written as the English row and marked, so the filler leaves them.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT LockedTemplateDefinitionTests (over every embedded file)
EveryShippedTemplate_UsesOnlyTheEightTypes
EveryShippedTemplate_HasUniqueTemplateFieldAndOptionKeys
EveryShippedField_KeepsItsTypeAgainstRecordedList                    // LockedTemplateFieldTypes.json: key -> type; a changed type fails the build
EveryShippedField_FrequencyAndRulesPassTheValidator                  // ComplianceTemplateValidator from Task 6
// INT ComplianceModuleBaselinePublisherTests (switch off)
Publish_Off_ReadsOnlyTheFlag_AndRequestsNoCore                       // substitute IEFormCoreService: GetCore never called; pn interceptor: one query
Startup_Off_CreatesNothing                                           // no ControlFolders, ControlTemplates, CheckLists, Tags
// INT LockedTemplatePublisherTests (switch on; in-memory ILockedTemplateSource for versions 1 and 2)
Publish_CreatesFolderPathTemplateAndLockedHiddenForm
Publish_Twice_IsANoOp                                                // second run: one version query, Result all Skipped
Publish_TwoConcurrentRuns_CreateOnce                                 // Task.WhenAll of two publishers with their own contexts
Publish_MatchesLockedFoldersBySourceKey                              // renamed folder name in v2 -> same row, new name
Publish_RevivesSoftDeletedLockedTemplate                             // same row and form id
Publish_RowLeftAtZero_IsFinishedOnNextRun                            // Review Focus 2; not listed by ListAsync in between
Publish_V2_NewChangedDroppedField_KeepsFieldValuesFormIdAndFieldIds  // a completed case's FieldValues unchanged
Publish_V2_WritesFieldVersions
Publish_V2_DroppedField_StaysOnNewRoundsWithOldFrequency_MarkedRetired
Publish_V2_DroppedOption_IsKept_AnswersReadable                      // Review Focus 5: CheckRead of the old case shows the option text
Publish_V2_DoesNotTouchACopy
Publish_ClaimHeldByAnotherPod_Skips; Publish_StaleClaim_IsTakenOver  // 11 minutes old
Publish_TranslatesNewTexts_AndKeepsMarkedOnes
TurningOn_RunsThePublisher_InTheSameRequest
```

- [ ] **Step 2: Run.** `--filter "FullyQualifiedName~LockedTemplate|FullyQualifiedName~ComplianceModuleBaselinePublisher"`. Expected: build fails.
- [ ] **Step 3: Implement** the source, the publisher, the activation step (Order 20) and the startup step in `Configure`, wrapped and logged to Sentry like its neighbours.
- [ ] **Step 4: Run** the classes and the baseline run. Expected: PASS.
- [ ] **Step 5: Commit** `feat: publish and update Microting's locked compliance templates`.

### Task 10: Playwright, and the whole before the switch is turned on

**Files:**
- Create: `PW/zn/compliance-module-off.spec.ts`, `PW/zn/compliance-module-templates.spec.ts`, `PW/zn/compliance-module.helpers.ts`
- Modify: `.github/workflows/dotnet-core-pr.yml:123` and `.github/workflows/dotnet-core-master.yml:124` (add `zn` to the matrix)

- [ ] **Step 1: Write the specs** (bounded waits from `wait-helpers.ts`, `waitForApiResponse` for every call, menus through `openRowActionMenu`, `test.setTimeout` sized and commented):

```ts
// compliance-module-off.spec.ts (runs first in the shard; never sets the switch)
test('the menu has no "Compliance (ny)"')
test('"Compliance" keeps its name, link and place')                  // position after the entry before it, link /compliance-report
test('the new URL redirects to the start page')
test('"Mine eForms" shows the same rows')                            // row count and names equal the list read via API before the spec
// compliance-module-templates.spec.ts (setup: PUT status true via API as the first user; teardown: PUT false)
test('an admin sees "Compliance (ny)" without a restart; a non-admin does not, and the URL redirects them')
test('build a template with a folder, a frequency, a unit, limits and a condition, and save it')
test('a text is translated through the CI sentinel key')           // English label reads "[en] …"
test('the preview shows the saved fields, with "(m³)" on the number')
test('the template is not in the task wizard\'s eForm picker or "Mine eForms"')
test('"Vandsystem" is read-only and can be copied to an own folder')
test('a frequency set in the new editor survives a save in the host\'s editor opened by URL')  // reopen in the new editor: still "Hver måned"
```

- [ ] **Step 2: Push and let CI run.** Verify with `gh run view` / `gh pr checks`: shard `zn` and every existing shard green. Classify any red shard per `CLAUDE.md` rule 10 before touching code.
- [ ] **Step 3: Run all unit, integration and Jest tests in the plugin.** Expected: PASS. Compare the number of existing tests with stable: none removed or edited.
- [ ] **Step 4: App run.** With the current flutter-eform build on a test device against a local server: a case of a template form shows all eight types and no "unsupported".
- [ ] **Step 5: Report to René** what was run, with counts, Task 0's verdict, and the list of hosts and their SDK versions. The switch is turned on for the pilot tenant only after that, and only once every host that opens forms runs the SDK with frequencies.

---

## Self-review notes

- Spec coverage: S1–S2 Task 3; S3 Task 3; data Task 1; T1–T4, T8 Task 6 + 8; tag and pickers Task 7; T5 Task 9; retirement audit Task 0; T6 Task 4; T7 Tasks 5, 6, 8; every test line of the spec's "Tests" section is owned by a task above (SDK: Task 10 step 3 runs the recorded `CheckRead` tests through the unchanged package).
- Rulings on points the spec leaves open or states twice:
  - The spec puts the tag and the publisher in switch-on (section 1) but in later release steps (3 and 4). Ruled: Task 3 runs `IComplianceModuleActivationStep`s after the flag; Tasks 7 and 9 add theirs. A step failure leaves the flag on and is retried at startup.
  - "The plugin's own pickers leave out every `CheckListId`": most of them call the host's `templates/index`, which already hides `IsHidden` forms. Ruled: no host change; C# lists in the plugin filter explicitly, Angular pickers are pinned by Playwright.
  - The exclusion reads rows whatever the switch says, so a tenant switched off after building templates does not get them back in the plugin's pickers. The host's pickers still show them for that tenant, as accepted for pilot tenants.
  - Task 0 runs first but does not change part 2's behaviour: a dropped field always stays on new rounds with its old frequency in part 2.
  - Options dropped by a locked version are kept, like fields (the spec is silent).
  - The filler overwrites an existing translation only with a successful one, and translates only changed Danish texts.
