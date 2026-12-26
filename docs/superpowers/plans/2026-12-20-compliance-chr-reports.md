# Compliance report per CHR and monthly archive update (part 4, release 4c) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** On a new tab "Rapporter", administrators get one control report per CHR number for a control set. The report covers controls only, and old answers keep the field and option texts they were given under. A report saved to the archive with "Opdater automatisk hver måned" re-renders itself on the 1st of each month into the same archive file. A tenant with the switch off sees nothing new.

**Architecture:** A new reader collects a property's control rounds through 4a's `ReadControlRoundsAsync`, using the set's controls from a method extracted out of `ComplianceStatusService` and 4a's `ControlStatusAggregator` for the key figures. It then reads the raw answers, resolves each label and option text from the SDK's translation versions at the round's done date, and hands one pure `ControlReportData` per property to a new `ComplianceExportDocumentBuilder.BuildControlReport`. Today's Word writer renders it, extended with three opt-in document settings whose defaults reproduce today's output, and today's `soffice` converter turns it into a PDF. Saved reports are rows in two new base tables. Their PDFs go into the archive through today's `FileArchiver`. A new `ArchiveReplacer` updates the same `File`'s `UploadedData` in place, and a plugin `BackgroundService` runs it each month under a `ClaimedAt` claim. Everything new is behind part 2's `ComplianceModuleSwitch` and `ComplianceModuleFilter`.

**Tech Stack:** .NET 11 (net11.0), EF Core on MariaDB (Pomelo), NUnit, NSubstitute, Testcontainers, `Microsoft.Extensions.TimeProvider.Testing`, DocumentFormat.OpenXml + HtmlToOpenXml (today's Word writer), LibreOffice `soffice` (today's PDF converter), poppler `pdftotext`/`pdftoppm` (CI only), Angular 21 with Vitest specs run by `ng test` (the spec's "Jest" column), Playwright (CI only).

**Spec:** `docs/superpowers/specs/2026-12-19-compliance-status-reports-design.md` (approved; its "Decided by René" section is binding). This plan covers release 4c only: p4s5 (R3, R8, spec section 7) and p4s6 (R4, spec section 8). The 4a plan, `docs/superpowers/plans/2026-12-19-compliance-status-office.md`, is the base this one builds on: its aggregator, round read, test base and guards are on this branch.

**Corrections to the spec, ruled here (my call):**
1. **No public `controls` view mode.** The spec says the module sends a new view mode `controls` to "the export pipeline". Today's only entry, `Export` (`SVC/BackendConfigurationComplianceExportService/BackendConfigurationComplianceExportService.cs:87`), sits behind `POST compliance-report/export` (`CTL/ComplianceReportController.cs:123`), which is `[Authorize]` only and not behind the switch. Accepting `controls` there would open it to every tenant and every user. `Export` therefore keeps refusing every mode but its three (`:102`). The control report uses the same document model, the same Word writer and the same `ComplianceExportPdfConverter`, through a new module-only renderer (Task 5).
2. **No language overload on `Index`/`EformColumns`.** The control report reads neither: `EformColumns` (`BackendConfigurationComplianceReportService.cs:1635`) drops template forms that no live control uses (`ControlReportForms.ExcludedAsync`) and renders option texts from today's labels. The new reader takes the SDK `Language` as an explicit argument, so the updater can pass the saved report's language. `GetCurrentUserLanguage` (`:107`, `:1642`) is not touched.
3. **The new year's file is made at the February run, not in January.** The reason: on 1 January the new year has no finished month, so its first render, "1 January to the end of last month", would be an empty interval (1 January to 31 December of the year before). The January run closes the old year's file (whole year, `ClosedAt`). The February run makes the new year's file with `FileArchiver`, covering January. The report keeps updating without a break, as the spec intends.

**Rulings from the pre-flight review (binding for this plan):**
- R-6. **Folder access in the background.** The monthly run calls `FileArchiver.ArchiveAsync` with `folderAllowed: null`, so the only check is that the folder is live (the archiver's own re-check, `FileArchiver.cs:102-107`). Access was checked when the report was saved.
- R-7. **Culture of the monthly run.** For each report the run sets `CultureInfo.CurrentCulture` and `CultureInfo.CurrentUICulture` to the saved language's `LanguageCode` (SDK `Languages`; Danish when it is missing), and restores both afterwards. The Word writer's localized texts (the appendix captions it reads through `IBackendConfigurationLocalizationService`) then match what the user saved. No fourth writer setting is added.
- R-8. **The archive deep link.** `?file=<id>` may select the file's folder, and only when the parameter is present. Without it, the archive page behaves exactly as today, and a test pins that. The file is opened by id, without relying on the first list page.
- R-9. **The 50-property cap** applies only to an interactive render (`POST reports/render`). It is refused in the spec's error style (400 with a Danish message). Saving with "Alle ejendomme" is allowed whatever the count. The monthly run has no cap, because it handles one property at a time.
- R-10. **The monthly run reads its scope without throwing.** A property that left the set and came back in the same year reopens its closed row: the closed state is cleared and the same file is kept.

## Global Constraints

- The binding rule: no existing tenant may experience any change in what they already use. Every new path reads `BackendConfigurationSettings:ComplianceModuleEnabled` (`ComplianceModuleSwitch.IsEnabledAsync`, `SVC/ComplianceModule/ComplianceModuleSwitch.cs:20`) first. The old Compliance pages, Overview, Index, EformColumns, the three export modes (CSV bytes, Word text *and* Word layout), the M6 follow-up endpoint and the archive (upload, list, download, `FileArchiver` rows) give byte-identical output. Overview is byte for byte identical with the switch on too.
- Migrations only in eform-backendconfiguration-base, only `CreateTable`/`CreateIndex`, one migration: `AddControlReports`. No new column on any existing table (part 2, 3 and 4a tables included). No SDK schema change, no SDK release. Every new table has its `...Versions` table and the `PnBase` columns. New enums live in `Microting.EformBackendConfigurationBase.Infrastructure.Const`, never in `...Data.Entities`. SDK, archive `File` and folder ids are loose keys.
- All projects on .NET 11 (`net11.0`, SDK 11.0.x).
- Existing tests are never edited to make them pass. A recorded test that has to change is a stop: report it. The only sanctioned edits are one "reports" entry each in `module-tabs.component.spec.ts` and `compliance-module.routing.spec.ts`, the same kind 4a made for "status". 4a's test files (`PartFourTableGuard`, `ComplianceStatusTestBase`, the 4a fixtures and recordings) are not edited either. New fixtures are named so the guards already exempt them (see "Integration fixtures").
- Constructor rule: no existing class gets a required new constructor parameter. A new dependency on an existing class is an optional last parameter defaulting to `null`.
- Every new controller is `[Authorize(Roles = EformRole.Admin)]` + `[ServiceFilter(typeof(ComplianceModuleFilter))]` under `api/backend-configuration-pn/compliance-module` (404 while off). `ComplianceModuleControllersTests` enumerates them by reflection and must pass unedited. Angular routes sit under part 2's lazy `compliance-module` route (`AuthGuard`, `IsAdminGuard`, `complianceModuleGuard`). The module is admin-only, as the rest of it is; there are no roles (R9 is not built).
- New services follow part 3's convention: an interface plus its class, registered with one `AddTransient` line after the p4s4 registration in `PN/EformBackendConfigurationPlugin.cs:334-335` (and in the test base). No new service depends on a concrete class: what 4c needs from `ComplianceStatusService` moves to `IControlScopeReader` (Task 4), and `ReadControlRoundsAsync` is reached through the new internal interface `IControlRoundReader`. The complete list of 4c registrations is in "DI registrations" below. The hosted service is registered as `TaskReminderRegistration` does it (`SVC/TaskReminders/TaskReminderPlanner.cs:1092-1097`): one `AddBackendConfigurationControlReports()` extension, called next to `AddBackendConfigurationTaskReminders()` (`PN/EformBackendConfigurationPlugin.cs:141`). Error keys go in one constants class per feature, with their texts in `PN/Resources/localization.json`.
- **External reports show initials only.** No type the report builder takes has a field for the registrar, and `ControlOfficeRegistrations` is never read on the report path (a test pins both). The PDF's section texts are Danish constants in `ControlReportTexts`, not localization lookups: the monthly updater runs with no request culture.
- **The archive is only ever written through `FileArchiver.ArchiveAsync` (new files) and `ArchiveReplacer.ReplaceAsync` (in place), and only for a `File.Id` stored in `ControlReportFiles`.** `FileArchiver` itself is not changed. A file or folder a person removed is never recreated.
- Time comes from `TimeProvider` (hosted service) or an `internal Func<DateTime> UtcNow` seam (services), and days are Copenhagen days: `ComplianceFutureTaskGuard.TodayInCopenhagen`/`CopenhagenTimeOf`/`UtcFromCopenhagen` (`PN/Infrastructure/Helpers/ComplianceFutureTaskGuard.cs:54-81`).
- English identifiers, Danish UI text. Every new UI string is an i18n key in the plugin's `NG/i18n/da.ts`, `enUS.ts`, `deDE.ts`, `ukUA.ts`. Before adding a key, grep both the `'Key':` and the `Key:` form in every language file; an existing key is reused, never duplicated.
- SCSS lives in eform-angular-frontend. First search its `eform-client/src/scss/` (and the theme files) for a style that fits and reuse it. Only when none fits, add the rule to `eform-client/src/scss/components/_workspace-patterns.scss` there, scoped under `body.theme-eform`, and select inputs inside their `.field` wrapper. No per-component `.scss` files in the plugin. Such a rule is its own commit in eform-angular-frontend.
- DB-backed tests run in CI only: the base test project and the plugin's `BackendConfiguration.Pn.Integration.Test` (Testcontainers, never 3306). Locally, run only `dotnet build` and the unit project `BackendConfiguration.Pn.Test`. Verify CI with `gh pr checks` / `gh run view`. Every task's last CI check includes **the baseline run and the guard run, green, with no existing test edited**; the task steps do not repeat this.
- **PDF proof is in CI, from real `soffice` output.** The integration shards and the Playwright app container have no `soffice` (the plugin `Dockerfile:30` is `aspnet:11.0-resolute`, and `ComplianceExportServiceTests.cs:47` says so). Task 8 adds a CI job that installs LibreOffice and poppler. It runs the `ControlReportPdf` test category, asserts on `pdftotext` output, and uploads every PDF with its page PNGs (`pdftoppm`) and text as the `control-report-pdfs` artifact. Task 10 gives the Playwright shard `zo` the same `soffice` inside the app container and uploads the downloaded PDFs as `compliance-report-pdfs`. A visual check compares those PNGs with the spec's report section before merge.
- Playwright runs in CI only and follows this repository's `CLAUDE.md`. Every wait is bounded by `UI_TIMEOUT`/`API_TIMEOUT`/`SLOW_API_TIMEOUT` from `PW/wait-helpers.ts`, and every response is awaited through `waitForApiResponse(page, description, predicate, timeout)`. No `page.waitForTimeout()`. Retries are forbidden (`retries: 0`, no `test.retry()`, no soft assertions). Locators are scoped to their container: no bare `.first()`, no `{ force: true }`. `mat-menu` items are reached through `.cdk-overlay-container` (`openRowActionMenu`). `test.setTimeout` is sized and commented. Classify a red shard (rule 10) before touching code.
- Stage files by name in a separate call from the commit; never `git add .` or `git commit -a`. Before every commit, run the code-reviewer and code-simplifier subagents in parallel. Every commit message ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
- The base NuGet is released before the plugin moves to it (base → plugin; the service plugin is not touched in 4c). A pull request is merged when all relevant checks are green (CLA, FOSSA, Codacy ignored). The release cascade is pre-approved.

## Review Focus

1. **A weekly control over a whole year (52+ dates).** The matrix must stay readable on the page. Dates are split into tables of 8 (portrait) or 14 (landscape) date columns. In "dates in rows", sub-control columns are split into groups of 5 or 9. Each continuation carries "<kontrol> (fortsat)" and the repeated header row. (Task 3, `Matrix_ManyDates_SplitIntoChunks`)
2. **A monthly run where one property fails** (`soffice` times out). The other properties are replaced and `NextRunOn` does not move. The next tick re-runs only the failed property: a file whose `LastCutOff` already equals this cut-off is skipped, so `UpdateCount` is not doubled. (Task 7, `Run_OnePropertyFails_OthersReplaced_RetrySkipsDone`)
3. **A property leaves the set's rollout, or is removed, after the report was saved.** Its open file is closed (`ClosedAt`), never rendered with no controls and never deleted. The other properties keep updating. (Task 7, `Run_PropertyLeftTheSet_FileClosedNotRendered`)
4. **Someone deletes the archive file while the monthly run replaces it.** Today's `Delete` (`BackendConfigurationFilesService.cs:392`) takes no lock and runs no transaction, so the replace cannot serialise against it. The plan therefore pins the two orders that can be set up. First, a delete committed after the replace's upload and before its transaction: the replace re-reads the file under its locks, writes nothing and throws. Second, a delete that lands while the replace's transaction is open: the replace writes `UploadedData` with a conditional `ExecuteUpdate` (`WorkflowState != Removed`, only the four columns), so it can never bring a deleted row back to life. Either way the next run finds the file removed, the report stops, and the list shows "Opdateres ikke længere: filen er slettet". (Task 6, `Replace_FileDeletedAfterUpload_Throws_NothingWritten`, `Replace_NeverRevivesARemovedUploadedData`; Task 7, `Run_DeletedFileStops_ListShowsStopped`)
5. **A chosen property with no rounds in the period** (a new rollout, or every control paused). It still gets its PDF, with zero key figures and "Ingen runder i perioden" under each control, never an empty document or a failure for the whole zip. (Task 3, `Build_PropertyWithoutRounds_SaysIngenRunder`)

## Paths

- `BASE` = new base worktree `eform-backendconfiguration-base-p4c` (sibling of this repository), branch `feat/control-reports` from master `2ec42c2`, last release v11.0.14 (the plugin is on 11.0.13, `PN/BackendConfiguration.Pn.csproj:289`); project `Microting.EformBackendConfigurationBase`, tests `Microting.EformBackendConfigurationBase.Tests`. `ENT` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities`, `CONST` = `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Const`.
- Plugin: this repository's worktree `eform-backendconfiguration-plugin-p4c`, branch `feat/compliance-chr-reports` from 4a's head `30be43704`.
- `PN` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn`; `SVC` = `PN/Services`, `CTL` = `PN/Controllers`, `MOD` = `PN/Infrastructure/Models`, `EXP` = `SVC/BackendConfigurationComplianceExportService`, `REP` = `SVC/ComplianceReports` (new)
- `INT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Test`
- `NG` = `eform-client/src/app/plugins/modules/backend-configuration-pn`, `CM` = `NG/modules/compliance-module`
- `PW` = `eform-client/playwright/e2e/plugins/backend-configuration-pn`
- `HOST` = sibling repository eform-angular-frontend (SCSS only)

The anchors were checked against the plugin at `30be43704` and BASE at `2ec42c2`.

**What exists and is reused (mapped):**

| Piece | Where | Used by |
|---|---|---|
| Round read for controls, deadline window | `SVC/BackendConfigurationComplianceReportService/BackendConfigurationComplianceReportService.cs:2680` `ReadControlRoundsAsync` (filter `PlanningIds` at `:434`, `CandidateFilter` at `:2067`) | Task 4, unchanged |
| A set's controls (key, current Main, planning ids, top folder, names, state) | `SVC/ComplianceStatus/ComplianceStatusService.cs:230-345` (`LoadAsync`), `:368` `OpenAdhocTasks` (private), `:381` `ControlFactsAsync`, `:415` `SubControlsAsync`, `:438` `FieldLabelsAsync`, `:458-466` `CurrentMain`/`PlanningIdsOf`, `:468` `Counted`, `:480` `Initials` | Task 4 moves them into `ControlScopeReader` |
| Counting rule and key figures | `SVC/ComplianceStatus/ControlStatusAggregator.cs:44` (`IsDue`, `Count`) | Task 4 |
| Raw answers and images per form | `SVC/BackendConfigurationComplianceReportService/ComplianceReportEformProjector.cs:324` `ProjectAsync` (images), `:628` `Render` (value text from raw value and option labels) | Task 4 |
| Event comment | SDK `Cases.Custom` envelope, parsed by the private `EventsGrpcService.TryParseEnvelope` (`SVC/GrpcServices/EventsGrpcService.cs:1038`, `:3977`, `:4012`) | Task 4 adds one internal static accessor |
| Label history | eform-sdk `eFormCore/Infrastructure/Data/Entities/FieldTranslationVersion.cs` (`FieldId`, `LanguageId`, `Text`, `Version`, `UpdatedAt`), `FieldOptionTranslationVersion.cs` (`FieldOptionId`, …) | Task 4 |
| Document model | `MOD/ComplianceReport/ComplianceExportDocument.cs:56` (document), `:138` (table), `:333` (cell, `CheckMarkGlyph` `:388`), `:462` (image block) | Tasks 2, 3 |
| Word writer: always landscape and today's filter header | `EXP/ComplianceExportWordWriter.cs:209` `WriteAsync`, table emission `:338-373`, `:400` post-pass call, `:439` `KeepCaptionsWithTheirGrid`, `:494` `ApplyPageShell` (A4 landscape `:518-520`), `:578` `BuildHeader`, `:612` `BuildFooter`, footer tab `:107` | Task 2 extends it |
| PDF | `EXP/ComplianceExportPdfConverter.cs:84` `ConvertAsync(docx, logger, ct)` (null on failure) | Task 5 |
| File name parts, download header | `EXP/ComplianceExportFileNaming.cs:38` `SanitiseFileNamePart`, `:93` `BuildContentDisposition` | Task 5 |
| Archive: new file | `SVC/FileArchive/FileArchiver.cs:50` `ArchiveAsync` (stage `:59`, put `:61`, transaction `:63`, folder re-check `:102-107`) | Tasks 6, 7, unchanged |
| Archive: locks, transaction, folders | `SVC/ArchiveAccess/ArchiveTransaction.cs:30`, `ArchiveFolderLock.cs:37` `SharedAsync`, `:41` `DocumentsExclusiveAsync`, `ArchiveFolderSnapshot.cs:32`, `ArchiveExceptions.cs:22` `ArchiveFolderUnavailableException` | Task 6 |
| Archive download (reads `UploadedData` by `FileId`) | `CTL/FilesController.cs:141-158`, `SVC/BackendConfigurationFilesService/BackendConfigurationFilesService.cs:617` | Unchanged; it is why replacing `UploadedData` keeps "Åbn i Arkivet" working |
| Claim pattern | `SVC/ComplianceTemplates/LockedTemplates/LockedTemplatePublisher.cs:491-492` | Task 7 |
| Hosted services in the plugin | `TaskReminderPlanner` (`SVC/TaskReminders/TaskReminderPlanner.cs:289`, registration `:1092-1097`), `LiveFeedReader` (`SVC/LiveFeed/LiveFeedReader.cs:74`, `:345-349`), both added at `PN/EformBackendConfigurationPlugin.cs:139-141` | Task 7 |
| Monthly or hourly jobs elsewhere | eform-service-backendconfiguration-plugin `Core.cs:531` (hourly `Timer`), `:562` `TailBiteDailyJob`. The service references only the base, not the renderer or the archive, so it is not used (spec, "Where the monthly update runs", choice A) | Not touched |
| Angular archive folder picker and options | `NG/modules/files/components/archive-folder-picker/`, `folderOptions` in `NG/helpers`, `BackendConfigurationPnArchiveFoldersService` (as `file-create.component.ts:8-49`) | Task 9 |
| Archive page | `NG/modules/files/components/files-container/files-container.component.ts:131` `ngOnInit`, `:291` `selectFolder`, `:313` `openFile(row)` | Task 9 adds a `?file=` deep link |

**Integration fixtures.** Every new fixture lives in folder `INT/ControlSets/Reports/`, in namespace `BackendConfiguration.Pn.Integration.Test.ControlSets` (part 3's `INT/NewTableGuard.cs` exempts only that namespace). Every class name starts with `ComplianceStatusReport`: 4a's `PartFourTableGuard` exempts the prefix `ComplianceStatus` (`INT/PartFourTableGuard.cs:24`), and these fixtures read `ControlRuleHits`. The one exception is the baseline class, `ControlReportsBaselineRecordingTests`, which is deliberately exempt from no guard.

**DI registrations (all of 4c).** In `PN/EformBackendConfigurationPlugin.cs`, after the p4s4 lines (`:334-335`), and the same lines in `ComplianceStatusTestBase`'s chain through `ComplianceStatusReportTestBase.AddServices`:

```csharp
services.AddTransient<IControlRoundReader>(sp =>                       // Task 4: the report service behind an internal interface
    (BackendConfigurationComplianceReportService)sp.GetRequiredService<IBackendConfigurationComplianceReportService>());
services.AddTransient<IControlScopeReader, ControlScopeReader>();     // Task 4
services.AddTransient<IControlReportReader, ControlReportReader>();   // Task 4
services.TryAddSingleton<IControlReportPdfConverter, ControlReportPdfConverter>();   // Task 5: the soffice seam
services.AddTransient<IControlReportRenderer, ControlReportRenderer>();               // Task 5
services.AddTransient<IControlReportService, ControlReportService>();                 // Task 5
services.AddTransient<IArchiveReplacer, ArchiveReplacer>();           // Task 6, next to IFileArchiver (:263)
services.AddTransient<ISavedControlReportService, SavedControlReportService>();       // Task 6
services.AddBackendConfigurationControlReports();                     // Task 7, next to :141: IControlReportMonthlyRun (transient)
                                                                      // and the ControlReportMonthlyUpdater hosted service
```

`ComplianceStatusService.Create` (`ComplianceStatusService.cs:53`) keeps its factory. It now also receives `IControlScopeReader` through `ActivatorUtilities`. The test base swaps the PDF seam by registering its fake `IControlReportPdfConverter` *before* the plugin's registrations: `TryAddSingleton` then keeps the fake.

**CI shards.** The new fixtures run in the existing `ControlSets.` integration shard (`.github/scripts/integration-test-filter.sh:36`). If that shard grows past the slowest other shard, give `ComplianceStatusReport` its own shard group (a new filter entry with the prefix), and update the matrix's `shard: [...]` (`dotnet-core-pr.yml:375`) and `--count` together.

**The baseline run** (CI): the `INT` filter `FullyQualifiedName~StatusBaseline|FullyQualifiedName~ControlSetsBaseline|FullyQualifiedName~ComplianceModuleBaseline|FullyQualifiedName~ControlReportsBaseline|FullyQualifiedName~ComplianceReport|FullyQualifiedName~ComplianceExport|FullyQualifiedName~FileArchiver|FullyQualifiedName~Archive|FullyQualifiedName~Adhoc`, plus all of `UNIT`. **The guard run** is the whole of `INT`, with all three table guards.

## Order and parallel work

| Task | Repo | Depends on | Parallel with |
|---|---|---|---|
| 0 Baseline recordings, report table guard, test base | plugin | — | 1 |
| 1 Base tables `AddControlReports`: base worktree, PR, **release (Step 5) and plugin bump** | base, then plugin | — | 0 |
| 2 Word writer: orientation, header lines, repeated header row | plugin | 0 | 1 |
| 3 Pure control report builder (p4s5) | plugin | **1 Step 5** (the enums come from the released base), 2 (document properties) | — |
| 4 Report reader: scope, rounds, labels at the done date (p4s5) | plugin | 0, 1 Step 5, 3 (data types) | — |
| 5 Renderer, PDF seam, `reports/form` and `reports/render` API (p4s5) | plugin | 2, 3, 4 | — |
| 6 `ArchiveReplacer`, saved reports and their API (p4s6) | plugin | 1 Step 5, 5 | 8 |
| 7 Monthly updater (p4s6) | plugin | 6 | 8, 9 |
| 8 CI job: real PDFs, text extraction, artifacts | plugin (workflow) | 5 | 6, 7, 9 |
| 9 Angular "Rapporter" tab, save dialog, saved list, archive deep link | plugin (+ HOST SCSS) | contracts of 5, 6 | 7, 8 |
| 10 Playwright (shard `zo`) | plugin | 0–9 | — |

The spec steps map like this: p4s5 = Tasks 1 (`AddControlReports`), 2, 3, 4, 5, 8 and the render half of 9; p4s6 = Tasks 6, 7 and the saved half of 9. **The base goes first:** nothing that uses a base type (Tasks 3-7) starts before Task 1's Step 5 has released the base and moved the plugin to it. Only Tasks 0 and 2 (plugin-only types) run while the base pull request is in review. Task 1 creates the base worktree; it does not exist yet.

---

### Task 0: Baseline recordings, the report table guard and the test base

These are recorded before any 4c product code. Every later task reproduces them byte for byte.

**Files:**
- Create: `INT/ControlSets/Reports/ComplianceStatusReportTestBase.cs`, `INT/ControlSets/Reports/ControlReportsBaselineRecordingTests.cs`, `INT/ControlReportsTableGuard.cs` (no namespace: an assembly-wide `[SetUpFixture]`), `INT/TestData/ControlReportsBaseline/*`

**Interfaces:**
- Consumes: 4a's `ComplianceStatusTestBase` (`SeedRunningControlAsync`, `SeedRoundAsync`, `NeverSwitchedOnAsync`), `ControlSetsRecording.AssertAsync`/`AssertTextAsync`, `StableNames`, the docx reading in `INT/ComplianceExportWriterTests.cs`, and the archive seeding in `INT/ArchiveTestData.cs`
- Produces:

```csharp
public abstract class ComplianceStatusReportTestBase : ComplianceStatusTestBase
{
    // A done round with answers: values by field id, as the app stores them (option key, "checked", "2.5"); comment
    // goes into the case's Custom envelope as CompleteEvent writes it.
    protected Task<(int ComplianceId, int CaseId)> SeedAnsweredRoundAsync(int itemPlanningId, int propertyId,
        DateTime deadline, DateTime doneAt, int siteId, IReadOnlyDictionary<int, string> values, string? comment = null);
    // A FieldTranslationVersion / FieldOptionTranslationVersion row with an explicit UpdatedAt and Version.
    protected Task SeedLabelVersionAsync(int fieldId, int languageId, string text, int version, DateTime updatedAtUtc);
    protected Task SeedOptionLabelVersionAsync(int fieldOptionId, int languageId, string text, int version, DateTime updatedAtUtc);
    protected Task<int> SeedArchiveFolderAsync(string name);          // a live, open archive folder
    protected IArchiveStorage Storage { get; }                         // LocalArchiveStorage in a temp dir, as ArchiveTestData
}
```

`ControlReportsTableGuard` follows `PartFourTableGuard`'s mechanism exactly (`DiagnosticListener` on `CommandExecuting`, schema DDL and `__EFMigrationsHistory` exempt, failure in `OneTimeTearDown`). It watches `ControlReports`, `ControlReportVersions`, `ControlReportFiles` and `ControlReportFileVersions`, and exempts only test classes whose name starts with `ComplianceStatusReport`.

- [ ] **Step 1: Write the recordings** (`ControlReportsBaselineRecordingTests`, switch never set), on 4a's three seeded properties from `StatusBaselineRecordingTests.ThreePropertiesWithRounds`. They go into `TestData/ControlReportsBaseline/`:

```csharp
Record_ExportDocx(overview|details|report)   // document.xml, header*.xml, footer*.xml and sectPr of the Word writer's docx,
                                             // with r:id values and the template's rsids normalised; landscape and the filter header pinned
Record_ArchiveUpload                          // Files, UploadedDatas, PropertyFiles rows of one FileArchiver.ArchiveAsync, StableNames tokens
Record_ArchiveDownload                        // FilesController get-file/{id} status, content type and bytes
Export_ControlsViewMode_StillRefused          // Export(viewMode "controls") answers the InvalidExportRequest result, as today
```

A test writes its file when it is missing and asserts otherwise. Run once in CI, take the written files from the run, commit them, and run again. Expected: PASS twice.
- [ ] **Step 2: Add `ControlReportsTableGuard` and the test base.** Build. CI: the guard run is green, and `git diff --stat 30be43704 -- eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn` is empty.
- [ ] **Step 3: Commit** `test: record export layout and archive rows before control reports`.

### Task 1: Base tables for control reports, release and bump

**Files:**
- Create in `ENT/`: `ControlReport.cs`, `ControlReportVersion.cs`, `ControlReportFile.cs`, `ControlReportFileVersion.cs`. Create `CONST/ControlReportEnums.cs` and the migration `AddControlReports`.
- Modify: `BASE/.../Infrastructure/Data/BackendConfigurationPnDbContext.cs` (`DbSet`s after `SharedCalendarSetVersions` at :329, indexes after the `SharedCalendarSet` block at :800-803). Then the plugin's `PN/BackendConfiguration.Pn.csproj:289` (`Microting.EformBackendConfigurationBase` 11.0.13 → the released version, which also brings master's shared calendar tables, all new tables).
- Test: `BASE/Microting.EformBackendConfigurationBase.Tests/ControlReportEntitiesUTest.cs`, `ControlReportsMigrationUTest.cs` (derives `MigrationTestBase`, as `ControlStatusMigrationUTest`)

- [ ] **Step 0: Create the base worktree** (it does not exist yet): `git -C ../eform-backendconfiguration-base fetch origin && git -C ../eform-backendconfiguration-base worktree add ../eform-backendconfiguration-base-p4c -b feat/control-reports origin/master`. Expected: `git -C ../eform-backendconfiguration-base-p4c log -1 --format=%h` prints `2ec42c2` or a newer master head; if newer, re-check the anchors below.

**Interfaces:**
- Produces (enums in `...Infrastructure.Const`; entities derive `PnBase`; each `*Version` has the same columns plus `<Entity>Id`):

```csharp
public enum ControlReportPeriodKind { YearToDate = 1, CalendarYear = 2, Free = 3 }
public enum ControlReportDateFormat { DayMonthName = 1, WeekdayDate = 2, Date = 3 }
public enum ControlReportTableLayout { DatesInColumns = 1, DatesInRows = 2 }
public enum ControlReportOrientation { Portrait = 1, Landscape = 2 }
[Flags] public enum ControlReportContent { None = 0, KeyFigures = 1, SubControls = 2, CommentsAndReminders = 4, Deviations = 8, ImageAppendix = 16 }
public class ControlReport : PnBase {
    int ControlSetId; string Name /*varchar 250*/; int ArchiveFolderId; string? PropertyIdsJson /*text, null = all*/;
    string? ExcludedTemplateIdsJson /*text, null = none*/; int? ControlFolderId; ControlReportPeriodKind PeriodKind;
    int? PeriodYear; DateTime? PeriodFrom /*date*/; DateTime? PeriodTo /*date*/; ControlReportDateFormat DateFormat;
    ControlReportTableLayout TableLayout; ControlReportOrientation Orientation; ControlReportContent Content;
    bool AutoUpdate; DateTime? NextRunOn /*date*/; DateTime? ClaimedAt; int LanguageId; int CreatedByUserId }
// index IX_ControlReports_AutoUpdate_NextRunOn (AutoUpdate, NextRunOn)
public class ControlReportFile : PnBase {
    int ControlReportId; int PropertyId; int Year; int FileId; int UpdateCount; DateTime LastCutOff /*date*/; DateTime? ClosedAt }
// unique UX_ControlReportFiles_Report_Property_Year (ControlReportId, PropertyId, Year); index FileId
// DbSets: ControlReports, ControlReportVersions, ControlReportFiles, ControlReportFileVersions
```

`CreatedByUserId` is `PnBase`'s own column: the report stores the saving user there, and the updater reads it.

- [ ] **Step 1: Write the failing tests**

```csharp
// ControlReportEntitiesUTest
Create_ThenUpdate_CopiesEveryColumnToVersion("ControlReport" | "ControlReportFile")   // reflection, as ControlStatusEntitiesUTest
SecondFileSameReportPropertyYear_IsRefused                                         // DbUpdateException
Content_FlagsRoundTrip(KeyFigures | Deviations | ImageAppendix)
// ControlReportsMigrationUTest
Migrations_AreAdditiveOnly   // after the newest migration on master when the branch is cut (today AddSharedCalendarSets);
                             // Up has only CreateTable/CreateIndex; existing rows kept; information_schema of every
                             // pre-existing table identical; model has no change missing from the snapshot
```

- [ ] **Step 2: Build** the base solution. Expected: fails on the missing types.
- [ ] **Step 3: Add the enums, entities, context configuration and the migration.** Anything other than `CreateTable`/`CreateIndex` in the generated `Up` means the model touched an existing table: fix the model, not the migration.
- [ ] **Step 4: Push and open the base pull request.** CI (base test project) green. Commit `feat: tables for saved control reports and their archive files`.
- [ ] **Step 5: Release and bump.** Merge when green, release through the normal workflow, and confirm the version on nuget.org from the release run's log with `gh`. Bump the plugin, build, run `UNIT` and push; CI green. Commit `chore: use the base with control report tables`. Tasks 3-7 start only after this step.

### Task 2: Word writer: orientation, header lines and a repeated header row

All three settings are opt-in, and their defaults are today's values. Task 0's `Record_ExportDocx` proves today's three modes are unchanged.

**Files:**
- Modify: `MOD/ComplianceReport/ComplianceExportDocument.cs` (two document properties, one table property), `EXP/ComplianceExportWordWriter.cs` (`ApplyPageShell` :494, `BuildHeader` :578, `BuildFooter` :612, the table emission at :338-373, one post-pass after the `KeepCaptionsWithTheirGrid` call at :400)
- Test: `INT/ControlSets/Reports/ComplianceStatusReportWordWriterTests.cs` (no database, as `ComplianceExportWriterTests`)

**Interfaces:**
- Produces:

```csharp
public enum ComplianceExportOrientation { Landscape = 0, Portrait = 1 }          // plugin model, next to the document
// ComplianceExportDocument
public ComplianceExportOrientation Orientation { get; set; }        // default Landscape = today
public List<string>? HeaderLines { get; set; }                      // null = today's Ejendom/Kalender/Periode + Medarbejdere header
// ComplianceExportTable
public bool RepeatHeaderRow { get; set; }                           // default false = today
```

Rules the tests pin:
- Portrait: `pgSz` width 11909, height 16834, no `Orient`, and the footer's right tab at portrait text width. Landscape keeps today's `PageWidthTwips`/`PageHeightTwips` and `FooterRightTabTwips` (`:89-107`) exactly.
- `HeaderLines` set: one header paragraph per line, the first bold, nothing else. Null: today's `BuildHeader` output.
- `RepeatHeaderRow`: the table's first row gets `w:trPr/w:tblHeader`. Emit the header row inside `<thead>` if HtmlToOpenXml 3.5 maps it to `tblHeader` (the test decides). Otherwise use a post-pass that finds the table by its header row's exact text, as `KeepCaptionsWithTheirGrid` (`:439`) finds paragraphs. **Both the `<thead>` and the post-pass happen only when `RepeatHeaderRow` is true**: a document without such a table emits today's `<tr>` markup and runs no extra pass, which is what `Writer_Defaults_EqualRecordedDocx` pins. No other table gets the property.

- [ ] **Step 1: Write the failing tests**

```csharp
Writer_Portrait_PageSizeSwapped_FooterTabFits
Writer_HeaderLines_ReplaceFilterHeader_FirstBold
Writer_RepeatHeaderRow_SetsTblHeaderOnThatTableOnly
Writer_Defaults_EqualRecordedDocx(overview|details|report)       // the Task 0 files
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the class, `ComplianceExportWriterTests`, `ComplianceExportImageEmbeddingTests`, `ControlReportsBaseline*`.
- [ ] **Step 5: Commit** `feat: portrait pages, custom header lines and repeated table headers in the export writer`.

### Task 3: The control report builder (p4s5)

Pure code: one `ControlReportData` and one layout in, one `ComplianceExportDocument` out. No database, no clock.

**Files:**
- Create: `MOD/ComplianceReports/ControlReportData.cs`, `EXP/ComplianceExportDocumentBuilder.Controls.cs`, `REP/ControlReportTexts.cs`, `REP/ControlReportDates.cs`, `REP/ControlReportFileNames.cs`
- Modify: `EXP/ComplianceExportDocumentBuilder.cs:33` (`public static class` → `public static partial class`, nothing else)
- Test: `UNIT/Services/ControlReportBuilderTests.cs`

**Interfaces:**
- Consumes: `ControlStatusNumbers` (4a, `MOD/ComplianceStatus/ControlStatusModels.cs:8`, `Percent` is `int?`), `ComplianceReportImageModel`, `ComplianceExportImageBlock`, `ComplianceExportCell.CheckMarkGlyph`, `ComplianceExportFileNaming.SanitiseFileNamePart`, Task 1's enums, Task 2's document properties
- Produces:

```csharp
public sealed record ControlReportData(string SetName, string PropertyName, string? Chr, string? Address,
    DateTime From, DateTime To, ControlStatusNumbers KeyFigures, IReadOnlyList<ControlReportNotDone> NotDone,
    IReadOnlyList<ControlReportControl> Controls, IReadOnlyList<ControlReportDeviation> Deviations,
    IReadOnlyList<ControlReportNote> Notes);
public sealed record ControlReportRowKey(int FieldId, string Label);          // a renamed field is two keys
public sealed record ControlReportControl(int LinkId, string GroupName, string? AreaName, string Name,
    IReadOnlyList<ControlReportRowKey> Rows, IReadOnlyList<ControlReportRound> Rounds);
public sealed record ControlReportRound(int ComplianceId, DateTime Date, DateTime? DoneDate, bool Done, string? Initials,
    IReadOnlyDictionary<ControlReportRowKey, string> Cells, IReadOnlySet<int> DeviationFieldIds,
    IReadOnlyDictionary<int, int> AdhocTaskIdByFieldId, int? NoteNo, int? ImageNo, IReadOnlyList<ComplianceReportImageModel> Images);
public sealed record ControlReportNotDone(string ControlName, string? AreaName, DateTime Date);
public sealed record ControlReportDeviation(DateTime Date, string ControlName, string FieldLabel, string? Text, int? AdhocTaskId, bool Open);
public sealed record ControlReportNote(int No, DateTime Date, string ControlName, string? Comment, DateTime? RemindOn);
public sealed record ControlReportLayout(ControlReportDateFormat DateFormat, ControlReportTableLayout TableLayout,
    ControlReportOrientation Orientation, ControlReportContent Content);
// ComplianceExportDocumentBuilder
public static ComplianceExportDocument BuildControlReport(ControlReportData data, ControlReportLayout layout);
// ControlReportDates
internal static string Format(DateTime date, ControlReportDateFormat format);
// ControlReportFileNames
internal static string PdfName(string setName, string propertyName, string? chr, string periodText);   // "Kontrolrapport <sæt> – CHR <nr> – <periode>.pdf"
internal static string ZipName(string setName, string periodText);                                     // "Kontrolrapporter <sæt> – <periode>.zip"
internal static string ArchiveName(string setName, string propertyName, string? chr, int year);         // no extension
internal static string PeriodText(ControlReportPeriodKind kind, DateTime from, DateTime to);           // "2026" for YearToDate/CalendarYear, "01.03.2026-31.05.2026" for Free
```

Rules the tests pin (all copy is Danish, from `ControlReportTexts`):
- Document: `Title` "Kontrolrapport · <sæt>"; `HeaderLines` = ["Kontrolrapport · <sæt>", "CHR <nr> · <adresse>" (without a CHR: "<navn> · <adresse>"; without an address, no " · …"), "Periode: dd.MM.yyyy – dd.MM.yyyy"]; every matrix table `RepeatHeaderRow = true`.
- Orientation is mapped explicitly, never by number (the base enum is `Portrait = 1, Landscape = 2`, the writer's is `Landscape = 0, Portrait = 1`): `ControlReportOrientation.Portrait → ComplianceExportOrientation.Portrait`, `Landscape → Landscape`, anything else → `ArgumentOutOfRangeException`.
- Sections in this order, each only with its `Content` flag: "Nøgletal" (KeyFigures: Udført n/N, Udført %, Ikke udført, Åbne opfølgninger, Kontrolpunkter). "Udført %" prints "<n> %", and the empty glyph "–" when nothing is due (`Percent` null), never "0 %", as the Status tab shows it. Then "Ikke udført" (the spec's heading; always, when any round is due and not done); one matrix per control, grouped by group and area; "Afvigelser og opfølgninger" (Deviations: date, control, field, text, "A<id>", "Åben"/"Lukket"); "Kommentarer og påmindelser" (CommentsAndReminders: "K<n>", date, control, comment, "påmindelse dd.MM.yyyy"); image blocks (ImageAppendix, captions "B<n> · <kontrol> · <dato>").
- Matrix, DatesInColumns: header "Delkontrol" + one column per round date. One row per `ControlReportRowKey` in `Rows` order (only with SubControls; without it, one row "Udført"), and the "Udført af" row last. DatesInRows is the transpose, with the header "Dato" + row keys + "Udført af". Rounds are ascending by date. Chunks: 8 (portrait) / 14 (landscape) dates per table in DatesInColumns, and 5 / 9 row keys per table in DatesInRows; a continuation's subtitle is "<kontrol> (fortsat)" (Review Focus 1).
- Cells: the value as the reader gives it, with these markers appended in this order: " (!)" when the field is in `DeviationFieldIds`, " A<id>" for its follow-up, " B<n>" when the round has images (only on the "Udført af" cell), " K<n>" for a note (the same cell). A row key the round does not have, or a round not done, gives `EmptyGlyph`. The "Udført af" cell holds the initials, plus " dd.MM" when the done date differs from the round date, or "Ikke udført". No other person text exists in the model (my call: the type has no registrar field, so the report cannot show one).
- Dates (my call, culture-free, fixed Danish): DayMonthName "3. jan", WeekdayDate "fr 03.01", Date "03.01.2026"; month abbreviations "jan feb mar apr maj jun jul aug sep okt nov dec", weekday abbreviations "ma ti on to fr lø sø".
- A control with no rounds gets one line "Ingen runder i perioden" in place of its matrix (Review Focus 5).

- [ ] **Step 1: Write the failing tests**

```csharp
Header_TitleChrAddress_AndNameWhenNoChr
Matrix_DatesInColumns_SubControlRows_UdfoertAfLast
Matrix_DatesInRows_IsTheTranspose
Matrix_ManyDates_SplitIntoChunks                 // 53 weekly rounds, landscape: 4 tables of 14/14/14/11, "(fortsat)" on 2-4; portrait: 8s
Dates_DayMonthName_WeekdayDate_Date              // 2027-01-01 -> "1. jan", "fr 01.01", "01.01.2027"
Cells_ValueDeviationFollowUpImageAndNoteRefs     // "2,5 °C (!) A812", "AH B3 K1", late "AH 05.01", "Ikke udført"
Content_FlagsOff_SectionsOmitted                 // None: header, "Ikke udført" and matrices with only "Udført" + "Udført af"
KeyFigures_NothingDue_PercentIsDash              // Due 0 -> "Udført %" cell "–"; 1/8 -> "13 %"
Orientation_MappedExplicitly                     // Portrait -> Portrait, Landscape -> Landscape, (ControlReportOrientation)0 -> throws
Build_PropertyWithoutRounds_SaysIngenRunder      // Review Focus 5
FileNames_ChrOrName_Sanitised                    // "Kontrolrapport Miljøtilsyn – CHR 12345 – 2026.pdf"; no CHR -> property name; "/" removed
Model_HasNoRegistrarField                        // reflection over every ControlReport* record: no property named Registered* or *ByName
```

- [ ] **Step 2: Run** `dotnet test UNIT --filter "FullyQualifiedName~ControlReportBuilder"`. Expected: build fails.
- [ ] **Step 3: Implement** as pure static code.
- [ ] **Step 4: Run** the class and all of `UNIT`. Expected: PASS.
- [ ] **Step 5: Commit** `feat: build the control report document per CHR`.

### Task 4: The scope reader and the report reader: controls, rounds and labels at the done date (p4s5, R8)

**Files:**
- Create: `SVC/ComplianceStatus/IControlScopeReader.cs`, `SVC/ComplianceStatus/ControlScopeReader.cs`, `SVC/BackendConfigurationComplianceReportService/IControlRoundReader.cs`, `REP/IControlReportReader.cs`, `REP/ControlReportReader.cs`, `REP/ControlLabelHistory.cs`, `REP/ControlReportScope.cs`
- Modify:
  - `SVC/ComplianceStatus/ComplianceStatusService.cs`: move the key building and `TopFolder` of `LoadAsync` (:230-300), `OpenAdhocTasks` (:368, private today), `ControlFactsAsync` (:381), `SubControlsAsync` (:415), `FieldLabelsAsync` (:438), `CurrentMain`/`PlanningIdsOf` (:458-466) and `Counted` (:468) into `ControlScopeReader`, with no behaviour change. `ComplianceStatusService` calls the reader through `IControlScopeReader` (a new constructor parameter of a 4a class; the factory `Create` at :53 resolves it). Move `Initials` (:480) to `SVC/ComplianceStatus/ControlNaming.cs` as `internal static`.
  - `SVC/BackendConfigurationComplianceReportService/BackendConfigurationComplianceReportService.cs`: the class also implements `IControlRoundReader`: one interface in its declaration, plus an explicit implementation that forwards to the existing `internal` `ReadControlRoundsAsync` at :2680, which stays unchanged (an internal method cannot implement an interface member implicitly).
  - `SVC/GrpcServices/EventsGrpcService.cs`: add one `internal static string? ReadEventComment(string? customJson) => TryParseEnvelope(customJson ?? "")?.EventComment?.Text;` next to `TryParseEnvelope` (:1038).
  - `PN/EformBackendConfigurationPlugin.cs` and the test base: the Task 4 lines of "DI registrations".
- Test: `INT/ControlSets/Reports/ComplianceStatusReportReaderTests.cs`, `UNIT/Services/ControlLabelHistoryTests.cs`

**Interfaces:**
- Consumes: `ControlStatusAggregator.Count`/`IsDue`, `ComplianceReportEformProjector` (constructed with the **report's** `Language`; `ProjectAsync` for images, `Render` for value text), Task 3's records
- Produces:

```csharp
internal interface IControlRoundReader   // implemented by BackendConfigurationComplianceReportService
{
    Task<IReadOnlyList<ControlRound>> ReadControlRoundsAsync(IReadOnlyCollection<int> planningIds,
        IReadOnlyCollection<int> propertyIds, DateTime from, DateTime to, DateTime today, CancellationToken ct = default);
}
internal sealed record ControlReportScope(int SetId, IReadOnlyCollection<int>? PropertyIds, int? ControlFolderId,
    IReadOnlySet<int> ExcludedTemplateIds);
internal sealed record ReportControl(int LinkId, int PropertyId, int TemplateId, int CheckListId, int FolderId,
    string GroupName, int LocationKey, string? AreaName, string Name, ControlEffectiveState State,
    IReadOnlyCollection<int> PlanningIds);
internal interface IControlScopeReader   // the switch is not read here; its callers read it
{
    // What ComplianceStatusService needs today (same shapes as its private helpers had):
    Task<IReadOnlyList<ControlKey>> KeysAsync(IReadOnlyCollection<int> setIds, IReadOnlyCollection<int>? propertyIds, CancellationToken ct);
    Task<ControlFacts> FactsAsync(IReadOnlyList<ControlTaskLink> mains, MicrotingDbContext sdk, CancellationToken ct);
    IQueryable<AdhocTaskEntity> OpenAdhocTasks();
    Task<List<ControlSubControlModel>> SubControlsAsync(MicrotingDbContext sdk, int templateId, int languageId, CancellationToken ct);
    // For the report:
    Task<IReadOnlyList<int>> LivePropertiesAsync(int setId, CancellationToken ct);          // live rollout properties, by name; never throws on an empty set
    Task<IReadOnlyList<ReportControl>> ReportControlsAsync(ControlReportScope scope, int propertyId, CancellationToken ct);
}
// ControlLabelHistory: pure
internal static string LabelAt(IReadOnlyList<(int Version, DateTime UpdatedAt, string Text)> versions, DateTime doneDate, string current);
internal interface IControlReportReader
{
    Task<ControlReportData> ReadAsync(ControlReportScope scope, int propertyId, Language language, DateTime from,
        DateTime to, DateTime today, CancellationToken ct);
}
// ControlReportReader(BackendConfigurationPnDbContext, IEFormCoreService, IControlScopeReader, IControlRoundReader)
```

`ControlKey` and `ControlFacts` become `internal` records in `ControlScopeReader.cs` (they are private nested types of `ComplianceStatusService` today).

Rules the tests pin:
- Controls: `ReportControlsAsync` (the set's live rollouts on the property, the current Main per key, every generation's planning ids, own points rolled in, as 4a). Only templates whose folder is `ControlFolderId` or below it (all, when null), minus `ExcludedTemplateIds`. Ordinary tasks on the property never appear.
- Rounds: `IControlRoundReader.ReadControlRoundsAsync(planningIds, [propertyId], from, to, today)`, then `Counted`. Key figures come from `ControlStatusAggregator.Count` over those rounds. `ControlPoints` = the number of controls. Open follow-ups are counted now, as in Status, through `OpenAdhocTasks()`.
- Answers: the SDK `FieldValues` of the rounds' cases, `FieldId` leading (as the projector's `LoadAnswers`), excluding removed values. Each is rendered with `ComplianceReportEformProjector.Render`, using option labels at the round's done date. Numbers get a Danish decimal comma, plus " " + the field's `UnitName` when set. Images come from `new ComplianceReportEformProjector(core, sdk, language, logger).ProjectAsync(checkListId, caseIds).ImagesByCaseId`, with the report's language and not the request user's.
- **R8.** Take a round's done date `d` (`CompletedLogPlacement.DoneDate(DoneAtUserModifiable, DoneAt)`, the editable date). Read the field's `FieldTranslationVersion` rows in the report's language, and **leave out rows whose `Version` or `UpdatedAt` is null** (both are nullable on the SDK's `BaseEntity`). The label is the text of the highest `Version` among them whose `UpdatedAt` is before `d.Date.AddDays(1)`. My call: this is the text in force at the end of the done day. With none, use the current `FieldTranslation` text in that language, then the Danish one. Option texts are resolved the same way from `FieldOptionTranslationVersion`, joined to `FieldOptions` by (`FieldId`, `Key`). A round not done uses the current texts. The rows are the distinct (`FieldId`, label) pairs, in field display order and then by first appearance, so a renamed field gives two rows and its old name keeps the old answers.
- Sub-controls are the template's fields minus retired ones (`SubControlsAsync`, in the report's language), plus any answered field id not among them.
- Deviations: the `ControlRuleHits` of the rounds' cases (app and office alike), with the field label at the round's done date, and `Open` taken from `OpenAdhocTasks()`. Office rounds are read exactly like app rounds. `ControlOfficeRegistrations` is never queried; a guard-style interceptor in the test asserts that no statement names it.
- Notes are numbered `K1…` in round order. A round gets one for an event comment (`EventsGrpcService.ReadEventComment(case.Custom)`) or for a hit with `RemindOn`. Images are numbered `B1…` in round order.
- Initials: `ControlNaming.Initials` of the SDK site that did the round.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ControlLabelHistoryTests
LabelAt_HighestVersionByEndOfDoneDay; LabelAt_NoneBefore_FallsBackToCurrent
// INT ComplianceStatusReportReaderTests (switch on)
Reader_ControlsOnly_OrdinaryTaskOnSamePropertyAbsent
Reader_FolderAndExcludedTemplates_Respected
Reader_LabelAtDoneDate_BackdatedRoundPinned       // renamed 1 March; a round done 10 March but DoneAt edited to 20 Feb shows the old label
Reader_OptionTextAtDoneDate                       // option "OK" renamed "I orden": February round "OK", April round "I orden"
Reader_VersionRowsWithNullVersionOrUpdatedAt_Ignored
Reader_RenamedField_TwoRows_OldAnswersUnderOldName
Reader_ReportLanguage_UsedForLabelsAndProjector   // English report: English labels and English appendix captions
Reader_OfficeRound_ValuesAndDeviation_NoRegistrarAnywhere   // JSON of the data has no registrar name; no statement on ControlOfficeRegistrations
Reader_KeyFigures_EqualStatusForTheSameProperty   // Done/Due/NotDone/OpenFollowUps equal GetSetAsync's property row
```

4a's `ComplianceStatusServiceTests`, `OfficeRegistrationServiceTests` and `StatusBaseline*` run unedited in the same CI shard, and they are the guard for the extraction.

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement** the extraction, the interfaces, the label history and the reader.
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the classes, `ComplianceStatus*`, `OfficeRegistration*`, `ComplianceReport*`.
- [ ] **Step 5: Commit** `feat: read a property's control rounds with the labels they were answered under`.

### Task 5: The renderer, the PDF seam and the `reports/form` and `reports/render` API (p4s5)

**Files:**
- Create: `REP/IControlReportPdfConverter.cs` + `REP/ControlReportPdfConverter.cs`, `REP/IControlReportRenderer.cs` + `REP/ControlReportRenderer.cs`, `REP/IControlReportService.cs` + `REP/ControlReportService.cs`, `REP/ControlReportPeriods.cs`, `REP/ControlReportErrors.cs`, `CTL/ComplianceReportsController.cs`, models in `MOD/ComplianceReports/ControlReportRequestModels.cs`
- Modify: `PN/EformBackendConfigurationPlugin.cs` (the Task 5 lines of "DI registrations"), `PN/Resources/localization.json`; `INT/ControlSets/Reports/ComplianceStatusReportTestBase.cs` (the fake converter, below)
- Test: `INT/ControlSets/Reports/ComplianceStatusReportRenderTests.cs`, `INT/ControlSets/Reports/ComplianceStatusReportRoutesTests.cs`, `UNIT/Services/ControlReportPeriodsTests.cs`

**Interfaces:**
- Consumes: Tasks 2-4 (`IControlReportReader`, `IControlScopeReader`); `ComplianceExportWordWriter`, `ComplianceExportPdfConverter.ConvertAsync` (its own 5-minute `ConversionTimeout`, `ComplianceExportPdfConverter.cs:68`, which kills a wedged `soffice`), `ComplianceExportFileNaming.BuildContentDisposition`; `IUserService.GetCurrentUserLanguage`; `ComplianceModuleResponses.RunAsync`
- Produces:

```csharp
public sealed class ControlReportSpecModel {   // what a render or a save chooses
    int SetId; List<int>? PropertyIds /*null = all*/; int? ControlFolderId; List<int> ExcludedTemplateIds;
    ControlReportPeriodKind PeriodKind; int? PeriodYear; DateTime? PeriodFrom; DateTime? PeriodTo;
    ControlReportDateFormat DateFormat; ControlReportTableLayout TableLayout; ControlReportOrientation Orientation;
    ControlReportContent Content; }
// ControlReportPeriods: pure
internal static (DateTime From, DateTime To) Resolve(ControlReportPeriodKind kind, int? year, DateTime? from, DateTime? to, DateTime today);
internal static bool MayAutoUpdate(ControlReportPeriodKind kind, int? year, DateTime today);
internal static DateTime CutOff(DateTime today);            // last day of the previous month
internal static DateTime NextRunOn(DateTime today);         // the 1st of the next month
internal static bool IsDue(DateTime nextRunOn, DateTime copenhagenNow);   // copenhagenNow >= nextRunOn + 02:00
// The soffice seam. Singleton; the test base registers a fake first (TryAddSingleton keeps it).
internal interface IControlReportPdfConverter { Task<byte[]?> ConvertAsync(Stream docx, CancellationToken ct); }
// ControlReportPdfConverter(ILogger<ControlReportPdfConverter>) => ComplianceExportPdfConverter.ConvertAsync(docx, logger, ct)
internal sealed record RenderedControlReport(int PropertyId, string FileName, string ArchiveName, byte[] Pdf);
internal interface IControlReportRenderer
{
    // Validated: throws ComplianceRequestException (404/400) as listed below.
    Task<IReadOnlyList<int>> ResolvePropertiesAsync(ControlReportSpecModel spec, CancellationToken ct);
    // Throws ControlReportRenderException when the converter returns null or times out.
    Task<RenderedControlReport> RenderPropertyAsync(ControlReportSpecModel spec, int propertyId, DateTime from,
        DateTime to, Language language, CancellationToken ct);
}
// ControlReportRenderer(IControlReportReader, IControlScopeReader, IControlReportPdfConverter,
//     IBackendConfigurationLocalizationService, ITailBitePhotoStorage, IEFormCoreService, BackendConfigurationPnDbContext,
//     ILogger<ControlReportRenderer>)
```

The test base gains:

```csharp
// Registered in AddServices before the plugin's lines: "%PDF-FAKE\n" + the docx's document text, so tests read the
// content without soffice. FailFor(propertyName) makes it return null for that property's document.
protected FakeControlReportPdfConverter FakePdf { get; }
```

| Route (under `api/backend-configuration-pn/compliance-module`) | `IControlReportService` method |
|---|---|
| `GET reports/form?setId` | `GetFormAsync(int? setId, CancellationToken ct) : OperationDataResult<ControlReportFormModel>` |
| `POST reports/render` | `RenderAsync(ControlReportSpecModel spec, CancellationToken ct) : OperationDataResult<ComplianceExportFileModel>` |

`GET reports/form` is my call: the spec's API table has no read for the screen's choices. `ControlReportFormModel` carries the live sets (id, name, locked first). For a `setId` it also carries the set's live rollout properties (id, "navn – CHR") and its control folders as a tree with their templates (id, name). The controller returns the file as `ComplianceReportController.Export` does (`:128-139`): `Content-Disposition` from `BuildContentDisposition`, and 400 with the message on failure.

Rules the tests pin:
- Validation, before rendering (texts in `localization.json`):
  - the set is not live → 404 "Kontrolsættet findes ikke";
  - a property is not a live rollout property of the set → 400 "Ejendommen er ikke med i kontrolsættet";
  - no control is left after the folder and the unticks → 400 "Vælg mindst én kontrol";
  - an invalid period → 400 "Vælg en gyldig periode" (reuses `ComplianceStatusInvalidPeriod`);
  - only in `RenderAsync` (ruling R-9): more than 50 properties → 400 "Vælg højst 50 ejendomme ad gangen", because the PDFs render one after another inside the request. `ResolvePropertiesAsync` has no cap; saving (Task 6) and the monthly run (Task 7) never apply one.
- Period: YearToDate = [1 Jan this year, today]; CalendarYear = [1 Jan, 31 Dec] of `PeriodYear` (2000 to this year); Free = [From, To], with From ≤ To and From ≥ 2000-01-01. The reader gets `to = min(To, today)`, so a round not yet due never appears. All in Copenhagen days.
- Output: one property gives `application/pdf` named by `PdfName`. Several give `application/zip` named by `ZipName`, with one `PdfName` entry per property; names that coincide get " (2)", " (3)". The language is the request user's.
- A property whose render fails fails the whole request with 400 `ErrorWhileGeneratingReportFile`, never a partial zip. With the switch off, every new route answers 404, and today's `compliance-report/export` answers exactly as recorded.

- [ ] **Step 1: Write the failing tests**

```csharp
// UNIT ControlReportPeriodsTests (the p4s6 rules live here too, used by Tasks 6-7)
Resolve_YearToDate_CalendarYear_Free; Resolve_FreeFromAfterTo_Refused
MayAutoUpdate_OnlyYearToDateAndCurrentCalendarYear
CutOff_IsEndOfLastMonth_JanuaryGivesDecember
NextRunOn_IsFirstOfNextMonth
IsDue_From0200CopenhagenOnTheFirst                // 01:59 false, 02:00 true; 00:30 UTC on the 1st in winter is 01:30 local -> false
// INT ComplianceStatusReportRenderTests (switch on, FakePdf)
Render_OneProperty_Pdf_NameWithChr
Render_TwoProperties_Zip_OneEntryEach_NameFallbackWithoutChr
Render_PropertyNotInSet_Refused; Render_MoreThan50_Refused; Render_AllControlsUnticked_Refused
Render_OnePropertyFails_WholeRequestFails_NoPartialZip
// INT ComplianceStatusReportRoutesTests (switch off)
EveryNewRoute_Answers404(route)
ExistingExportAndBaselines_StillMatch            // every 4a and Task 0 recording
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement** the periods, the converter seam, the renderer, the service and the controller.
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the classes, `ComplianceExport*`, `ControlReportsBaseline*`.
- [ ] **Step 5: Commit** `feat: render a control report per CHR as PDF or zip`.

### Task 6: `ArchiveReplacer`, saved reports and their API (p4s6)

**Files:**
- Create: `SVC/FileArchive/ArchiveReplacer.cs` (interface, class and `ArchiveFileUnavailableException`), `REP/ISavedControlReportService.cs`, `REP/SavedControlReportService.cs`, models in `MOD/ComplianceReports/SavedControlReportModels.cs`
- Modify: `CTL/ComplianceReportsController.cs` (four routes), `PN/EformBackendConfigurationPlugin.cs` (the Task 6 lines of "DI registrations"), `PN/Resources/localization.json`
- Test: `INT/ControlSets/Reports/ComplianceStatusReportArchiveReplacerTests.cs`, `INT/ControlSets/Reports/ComplianceStatusReportSavedTests.cs`

**Interfaces:**
- Consumes: `IFileArchiver.ArchiveAsync` (unchanged), `IArchiveStorage.PutAsync`, `StagedUpload.StageAsync`, `ArchiveTransaction.RunAsync`, `ArchiveFolderLock.SharedAsync`/`DocumentsExclusiveAsync`, `ArchiveFolderSnapshot.LoadAsync`, `ArchiveAccessRules.IsWritableFolder` with `IArchiveAccessService.GetEnabledContextAsync`, `IControlReportRenderer` and `ControlReportPeriods` (Task 5), Task 1's entities
- Produces:

```csharp
public sealed class ArchiveFileUnavailableException() : Exception("archive file removed");
public interface IArchiveReplacer
{
    /// Returns false, with nothing committed, when inTransaction returns false (a second runner already did this cut-off).
    Task<bool> ReplaceAsync(int fileId, Stream content, string extension, DateTime documentDate, int userId,
        Func<Task<bool>>? inTransaction = null, CancellationToken ct = default);
}
```

`ReplaceAsync` follows `ArchiveFolderLock`'s protocol (`ArchiveFolderLock.cs` summary: folder locks first, then document locks, then re-validation reads, then writes):
1. Outside the transaction: read the file's `FolderId` and its `UploadedData.Extension` (a removed file → `ArchiveFileUnavailableException`; a different extension → `ArgumentException`). Stage and upload the new object (`StagedUpload.StageAsync`, `PutAsync`), as `FileArchiver` does (`:59-61`).
2. In `ArchiveTransaction.RunAsync`: `SharedAsync([folderId])`, then `DocumentsExclusiveAsync([fileId])`. Re-read the file, its `UploadedData` and `ArchiveFolderSnapshot`. A removed file or `UploadedData` → `ArchiveFileUnavailableException`. A folder that is not live → `ArchiveFolderUnavailableException`. A file now in another folder (moved since step 1) → restart the transaction once with the new folder id, then `ArchiveFileUnavailableException`.
3. Run `inTransaction`; false → clear the change tracker and return false (rolled back).
4. Write `UploadedData` with a conditional `ExecuteUpdate` of exactly `Checksum`, `FileName`, `FileLocation`, `UpdatedAt`, `UpdatedByUserId` and `Version + 1` where `Id` matches and `WorkflowState != Removed`. 0 rows → `ArchiveFileUnavailableException`. Then insert the `UploadedDataVersions` row from the re-read row, as `PnBase.Update` would. `File` gets `DocumentDate` and `UpdatedByUserId` the same way. No full-entity `Update()`, so a concurrent delete can never be undone (Review Focus 4). `File.Id`, `FolderId`, `PropertyFiles`, tags and access rows are never touched, and the old object stays in storage.

| Route | `ISavedControlReportService` method |
|---|---|
| `GET reports/saved` | `ListAsync(CancellationToken ct) : OperationDataResult<List<SavedControlReportModel>>` |
| `POST reports/saved` | `SaveAsync(SaveControlReportModel model, CancellationToken ct) : OperationDataResult<SavedControlReportModel>` |
| `PUT reports/saved/{id}/auto-update` | `SetAutoUpdateAsync(int id, bool on, CancellationToken ct) : OperationResult` |
| `DELETE reports/saved/{id}` | `DeleteAsync(int id, CancellationToken ct) : OperationResult` |

`SaveControlReportModel` = `ControlReportSpecModel` + `Name` (1..250 after trim), `ArchiveFolderId` and `AutoUpdate`. `SavedControlReportModel`: id, name, set name, folder id and name, period text, auto-update, next run, `Stopped` plus its Danish text, and per file: property name, CHR, year, file id, update count, last cut-off, closed, deleted.

Rules the tests pin:
- Save runs Task 5's validation without the 50 cap (ruling R-9; "Alle ejendomme" may be any number), plus:
  - the folder must be writable for the caller (`IsWritableFolder`, as `BackendConfigurationFilesService.Create` does at `:354`) → 400 `ArchiveFolderNotFound`;
  - `AutoUpdate` only when `MayAutoUpdate` → 400 "Kun År til dato og indeværende kalenderår kan opdateres automatisk".

  Then one `ControlReports` row: `LanguageId` = the user's, `CreatedByUserId` = the user, `NextRunOn` = `NextRunOn(today)` when `AutoUpdate`, else null. Then, per property:
  - render `[From, end]`, where `end = min(To, today)`;
  - `FileArchiver.ArchiveAsync(pdf, ArchiveName, "pdf", [propertyId], [], folderId, documentDate: end, Approved, userId, folderAllowed: IsWritableFolder)`;
  - its `inTransaction` callback writes the `ControlReportFiles` row: `Year` = `From.Year`, `UpdateCount` 0, and `LastCutOff = min(end, CutOff(today))`. So a save made on the last day of a month still leaves that month for the next run to update.

  A render or archive failure after some properties are archived keeps those files and rows and answers 400 with the message. The list shows what exists; my call, because an archive file is never withdrawn silently.
- `Stopped` (derived, no column; my call): auto-update is off, and an open file's `File`/`UploadedData` is removed or the report's folder is not live. Its text is "Opdateres ikke længere: filen er slettet". `SetAutoUpdateAsync(true)` on a stopped or non-qualifying report → 409 with that text. On → `NextRunOn` = the 1st of next month. Off → `NextRunOn` null.
- Delete soft-deletes the report only. Its files and `ControlReportFiles` rows stay, and the archive is not touched.
- List: live reports, newest first, with files ordered by property name and year.

- [ ] **Step 1: Write the failing tests**

```csharp
// ComplianceStatusReportArchiveReplacerTests
Replace_KeepsFileId_UpdatesUploadedData_WritesVersion_OldObjectKept_DownloadServesNew
Replace_FileDeletedAfterUpload_Throws_NothingWritten  // Review Focus 4: the test storage's PutAsync runs today's FilesService.Delete
                                                      // (no lock, no transaction) before returning, so the delete commits
                                                      // between the upload and the replace's transaction
Replace_NeverRevivesARemovedUploadedData              // UploadedData removed directly between the re-read and the write (a hook
                                                      // in inTransaction): ExecuteUpdate hits 0 rows, throws, row stays removed
Replace_FolderRemoved_Throws_NothingWritten
Replace_InTransactionFalse_RollsBack_ReturnsFalse
// ComplianceStatusReportSavedTests (switch on, FakePdf)
Save_ArchivesOnePdfPerProperty_RowsWithFileIds_NextRunOnFirstOfNextMonth
Save_OnLastDayOfMonth_LastCutOffIsPreviousMonthEnd
Save_AllPropertiesOver50_Allowed
Save_AutoUpdateOnFreePeriod_Refused; Save_FolderNotWritable_Refused
SetAutoUpdate_StoppedReport_Refused_ListShowsStopped
Delete_KeepsArchiveFiles
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement** the replacer, the service and the routes.
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the classes, `FileArchiver*`, `Archive*`, `ControlReportsBaseline*`.
- [ ] **Step 5: Commit** `feat: save control reports to the archive and replace their files in place`.

### Task 7: The monthly updater (p4s6)

**Files:**
- Create: `REP/IControlReportMonthlyRun.cs` + `REP/ControlReportMonthlyRun.cs` (transient: the work), `REP/ControlReportMonthlyUpdater.cs` (`BackgroundService`: the tick), `REP/ControlReportRegistration.cs` (`AddBackendConfigurationControlReports`)
- Modify: `PN/EformBackendConfigurationPlugin.cs:141` (one call next to `AddBackendConfigurationTaskReminders()`)
- Test: `INT/ControlSets/Reports/ComplianceStatusReportMonthlyRunTests.cs`, `UNIT/Services/ControlReportRegistrationTests.cs`

**Interfaces:**
- Consumes: `IControlScopeReader.LivePropertiesAsync`, `IControlReportRenderer.RenderPropertyAsync`, `IFileArchiver`, `IArchiveReplacer` (Tasks 4-6); `ComplianceModuleSwitch.IsEnabledAsync`; `FakeTimeProvider` in tests
- Produces:

```csharp
internal interface IControlReportMonthlyRun
{
    Task<int> RunDueAsync(DateTime utcNow, CancellationToken ct);   // returns the number of reports it ran
}
// ControlReportMonthlyRun(BackendConfigurationPnDbContext, IEFormCoreService, IControlScopeReader, IControlReportRenderer,
//     IFileArchiver, IArchiveReplacer, ILogger<ControlReportMonthlyRun>)
public sealed class ControlReportMonthlyUpdater(IServiceScopeFactory scopeFactory, TimeProvider timeProvider,
    ILogger<ControlReportMonthlyUpdater> logger) : BackgroundService;        // first tick 1 minute after start, then hourly
public static IServiceCollection AddBackendConfigurationControlReports(this IServiceCollection services);
    // TryAddSingleton(TimeProvider.System); AddTransient<IControlReportMonthlyRun, ControlReportMonthlyRun>();
    // TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, ControlReportMonthlyUpdater>())
```

Rules the tests pin:
- **Tick.** Each tick creates one scope. It first resolves only `BackendConfigurationPnDbContext` and reads `ComplianceModuleSwitch.IsEnabledAsync`. Off → the scope is disposed, and `IControlReportMonthlyRun` is never resolved, so the renderer, core and archive graph is never built. On → resolve `IControlReportMonthlyRun` and call `RunDueAsync`. Nothing escapes the loop: exceptions are logged and wait for the next tick, and cancellation stops it promptly (as `TaskReminderPlanner`). `RunDueAsync` reads the switch again first (it is also called directly by tests).
- **Due reports:** live, `AutoUpdate`, `NextRunOn` set and `IsDue(NextRunOn, CopenhagenTimeOf(utcNow))`. Each is claimed with `ExecuteUpdate` of `ClaimedAt = utcNow` where `ClaimedAt` is null or older than one hour, as `LockedTemplatePublisher.cs:491-492` does; 0 rows → skip (another pod has it). **After each property** the claim is refreshed: an `ExecuteUpdate` of `ClaimedAt = now` where `ClaimedAt` equals the value this run last wrote; 0 rows → the claim was lost, so stop the report without touching `NextRunOn`.
- **Culture (ruling R-7):** for each report, set `CultureInfo.CurrentCulture` and `CurrentUICulture` to the saved language's `LanguageCode`, and restore both in a `finally`.
- **Per property.** `cut = CutOff(today)` and `year = cut.Year`. The scope is read without throwing (ruling R-10): the saved `PropertyIdsJson` intersected with `LivePropertiesAsync(setId)`, or all of the latter when it is null. Each property gets its own try/catch and a linked `CancellationTokenSource` of 10 minutes covering read, render and archive. The converter's own 5-minute `soffice` timeout sits inside that.
  - An open file row for `year` with `LastCutOff == cut` → skip (Review Focus 2).
  - An open file row → render `[1 Jan year, cut]` and `ReplaceAsync(fileId, pdf, "pdf", cut, CreatedByUserId, inTransaction)`. The `inTransaction` callback is an `ExecuteUpdate` of the file row (`UpdateCount + 1`, `LastCutOff = cut`, and `ClosedAt = utcNow` when `cut` is 31 December) where `Id` matches, `LastCutOff != cut` and `ClosedAt` is null. It returns whether one row changed, so a second runner that got this far is a no-op, and nothing it uploaded is committed.
  - A closed row for `year` (closed because the property left, so `cut.Year == row.Year` and `cut` is not 31 December), and the property is in scope again → reopen it (ruling R-10): `ClosedAt = null` and the same file. Then treat it as an open row.
  - No row for `year` and the property is in scope → `ArchiveAsync` into `ArchiveFolderId` as `CreatedByUserId`, with `folderAllowed: null` (ruling R-6: the folder must be live; access was checked at save time). The row is written in `inTransaction` (`Year = year`, `UpdateCount` 0, `LastCutOff = cut`). This is how the new year's file appears at the February run (correction 3), and how a property added to the set gets one. For a CalendarYear report, `PeriodYear` becomes `year`.
  - An open row whose property is not in scope (it left the rollout or was removed) → `ClosedAt = utcNow`, with no render (Review Focus 3).
- `ArchiveFileUnavailableException` or `ArchiveFolderUnavailableException` → `AutoUpdate = false`, `NextRunOn = null`, stop the report and log a warning. Any other exception (a render failure or timeout included) → Sentry and the log, then continue with the next property.
- At the end: `ClaimedAt = null`, and `NextRunOn = NextRunOn(today)` only when every property succeeded or was skipped. Fixed periods (Free, a past CalendarYear) never have `AutoUpdate`, so they are never selected.

- [ ] **Step 1: Write the failing tests**

```csharp
// INT ComplianceStatusReportMonthlyRunTests (FakePdf; utcNow passed in)
Run_ReplacesYearFile_KeepsFileId_CountsAndCutOff        // 1 April 02:00 -> 1 Jan..31 Mar, UpdateCount 1, NextRunOn 1 May
Run_TwoPodsAtOnce_OneRun                                // two RunDueAsync in parallel on two contexts: one returns 1, one 0
Run_StaleClaimTakenOver_FirstRunnerStops_NoDoubleCount  // runner A's claim older than 1 h is taken by B; A's refresh hits 0 rows;
                                                        // A's in-flight replace is a no-op (LastCutOff already cut); UpdateCount 1
Run_January_ClosesOldYear_FebruaryOpensNewYear_CalendarYearRollsOn
Run_FixedPeriods_NeverUpdate
Run_AsSavingUser_InSavedLanguageCulture                 // UploadedData.UpdatedByUserId, the new year's File.CreatedByUserId;
                                                        // CurrentUICulture inside the converter fake is the saved language; restored after
Run_OnePropertyFails_OthersReplaced_RetrySkipsDone      // Review Focus 2
Run_PropertyLeftTheSet_FileClosedNotRendered            // Review Focus 3
Run_PropertyBackInSameYear_RowReopened_SameFile         // ruling R-10
Run_DeletedFileStops_ListShowsStopped                   // Review Focus 4, list half
Run_SwitchOff_TouchesNothing                            // the interceptor sees only the switch read
// UNIT ControlReportRegistrationTests
Registration_AddsOneHostedService_Idempotent            // as LiveFeedRegistrationTests
Tick_SwitchOff_NeverResolvesTheRun                      // a scope factory whose provider throws on IControlReportMonthlyRun
```

- [ ] **Step 2: Build.** Expected: fails.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run `UNIT` locally; push.** CI: the classes and the guard run.
- [ ] **Step 5: Commit** `feat: update saved control reports in the archive every month`.

### Task 8: CI job: real PDFs, text extraction and artifacts

This proves the PDF itself, which every other test fakes.

**Files:**
- Create: `INT/ControlSets/Reports/ComplianceStatusReportPdfTests.cs` (`[Category("ControlReportPdf")]`; `[SetUp]` calls `Assert.Ignore` unless `CONTROL_REPORT_PDF=1`, so the normal shards skip it). The fixture overrides the test base's fake: it registers the real `ControlReportPdfConverter` as `IControlReportPdfConverter`, so `soffice` runs.
- Modify: `.github/workflows/dotnet-core-pr.yml` (one new job `control-report-pdf`, modelled on the integration test job: `sudo apt-get install -y libreoffice-writer-nogui poppler-utils fonts-dejavu-core`, build, `CONTROL_REPORT_PDF=1 dotnet test --filter "TestCategory=ControlReportPdf" --logger trx`, then fail when the TRX reports 0 executed tests, and upload `control-report-pdfs`: every PDF, `pdftoppm -r 80 -png` pages and `pdftotext -layout` text)

Rules the tests pin (real renderer, real `soffice`, text read with `pdftotext -layout`, files written to `$CONTROL_REPORT_PDF_OUT`):
- The header on every page holds "Kontrolrapport · Miljøtilsyn", "CHR 12345 · <adresse>" and the period. The footer reads "p. n/N".
- The key figures read "412/431" style counts and "96 %" from the seeded rounds. Initials appear, and the seeded registrar's full name and the worker's full name appear nowhere.
- Portrait gives a page box of 595×842 pt and landscape 842×595 (`pdfinfo`).
- A 53-round weekly control: the header row "Delkontrol" is on every page of its matrix.
- R8: the old label is on the January page and the new label on the April page.

- [ ] **Step 1: Write the tests**

```csharp
Pdf_HeaderChrPeriodAndFooter_OnEveryPage
Pdf_KeyFiguresAndInitials_NoFullNames
Pdf_PortraitAndLandscape_PageBox
Pdf_LongMatrix_HeaderRowRepeats
Pdf_RenamedLabel_OldOnOldPages
```

- [ ] **Step 2: Push.** Expected: the new job runs 5 tests (the TRX check fails the job on 0), and the normal shards list the class as ignored. A red test here means the real PDF differs from what Tasks 2-5 promised.
- [ ] **Step 3: Fix what the PDF shows**, if needed, and push. CI: `control-report-pdf` green; download the artifact with `gh run download` and compare the PNGs with the spec's report section and the mock before merge.
- [ ] **Step 4: Commit** `ci: render control reports with LibreOffice and check their text`.

### Angular notes (Task 9)

The specs run in CI's `test-angular-client` job (`npx ng test --watch=false --include='src/app/plugins/modules/backend-configuration-pn/**/*.spec.ts'` inside the host checkout); push and read that job. Services are `providedIn: 'root'` and use `COMPLIANCE_API_ROOT`; models are camelCase mirrors of the C# ones. A file is downloaded the way the Compliance page's export downloads it (blob plus the `Content-Disposition` name). SCSS and i18n follow the Global Constraints. Commit any HOST SCSS rule separately in eform-angular-frontend: `style: control report form and saved list`.

### Task 9: Angular "Rapporter": tab, form, save dialog, saved list and the archive deep link

**Files:**
- Create under `CM/`: `components/reports-page/`, `components/report-save-dialog/`, `components/saved-reports-list/` (standalone, each `*.component.ts/html` + `*.spec.ts`), `services/compliance-reports.service.ts`, `models/compliance-reports.models.ts`
- Modify: `CM/components/module-tabs/module-tabs.component.ts:8,25-30` (`'reports'` in `ComplianceModuleTab`, `{tab: 'reports', label: 'Compliance module: Reports'}` after status), `CM/compliance-module.routing.ts:24` (`{path: 'reports', component: ComplianceReportsPageComponent}` after status), the two sanctioned one-entry spec extensions; `NG/modules/files/components/files-container/files-container.component.ts` (ruling R-8: only when a `?file=<id>` query parameter is present, on init it calls today's `BackendConfigurationPnFilesService.getFile(id)` once, selects the returned model's `folderId` with today's `selectFolder` (`:291`), and opens the panel by id as `openFile` does (`:313-316`, `currentFileId = id`), without waiting for the row to be on the first list page. A file the caller cannot read answers 404, and then nothing opens. Without the parameter, `ngOnInit` does exactly what it does today); i18n files
- Create: `NG/modules/files/components/files-container/files-container.deep-link.spec.ts`

**Interfaces:**
- Consumes: Task 5's and Task 6's routes and models.
- Produces: `ComplianceReportsService` with `getForm(setId?)`, `render(spec)` (blob + name), `getSaved()`, `save(model)`, `setAutoUpdate(id, on)`, `delete(id)`. "Åbn i Arkivet" links to `/plugins/backend-configuration-pn/files?folderId=<folder>&file=<fileId>`.

UI copy (Danish): "Rapporter", "Kontrolsæt", "Ejendomme", "Alle ejendomme", "{{name}} – CHR {{chr}}", "Kontrolområde", "Alle kontrolområder", "Kontroller i rapporten", "Periode", "År til dato", "Kalenderår {{year}}", "Valgfri periode", "Fra", "Til", "Tabel", "Datoer i kolonner", "Datoer i rækker", "Datoformat", "3. jan", "fr 03.01", "03.01.2026", "Side", "Stående", "Liggende", "Indhold", "Nøgletal", "Delkontroller", "Kommentarer og påmindelser", "Afvigelser", "Billedbilag", "Der laves en rapport pr. CHR. Rapporterne bruger kun initialer.", "Gem som PDF", "Gem i Arkivet", "Navn", "Mappe i Arkivet", "Opdater automatisk hver måned", "Gem", "Annuller", "Gemt i Arkivet ({{count}})", "Næste opdatering {{date}}", "{{year}}: opdateret {{count}} gange, til og med {{date}}", "Afsluttet", "Stop opdatering", "Opdater hver måned", "Åbn i Arkivet", "Slet", "Opdateres ikke længere: filen er slettet". The defaults are all properties, all folders, År til dato, dates in columns, "3. jan", landscape and every content box ticked. "Opdater automatisk hver måned" is shown, and on by default, only for År til dato and the current calendar year. Server messages are shown as they come.

- [ ] **Step 1: Write the failing tests**

```ts
// reports-page
it('loads the form for the chosen set, lists properties as "navn – CHR", unticks controls under a folder, and shows the CHR note')
it('posts the chosen spec on Gem som PDF and saves the returned blob under its server name; disables the button in flight')
it('offers Opdater automatisk hver måned only for År til dato and the current calendar year')
// report-save-dialog + saved-reports-list
it('requires a name and a folder, posts the save, and adds the report to Gemt i Arkivet')
it('shows next update, per year count and cut-off, toggles Stop opdatering / Opdater hver måned, shows the stopped text, and links Åbn i Arkivet with folderId and file')
// files-container.deep-link.spec
it('for ?file=42 fetches file 42 once, selects its folder and opens its panel even when it is not on the first list page')
it('without ?file makes no getFile call and dispatches no extra folder selection: the same calls as today')
// sanctioned: module-tabs spec expects [..., 'Status', 'Rapporter']; routing spec adds ['reports', ComplianceReportsPageComponent]
```

- [ ] **Step 2: Push.** Expected: the new specs FAIL in `test-angular-client`.
- [ ] **Step 3: Implement** with mocked services in the specs.
- [ ] **Step 4: Push.** CI: `test-angular-client` green.
- [ ] **Step 5: Commit** `feat: Rapporter tab with control reports per CHR and their archive copies`.

### Task 10: Playwright (shard `zo`)

**Files:**
- Create: `PW/zo/compliance-reports-off.spec.ts`, `PW/zo/compliance-reports.spec.ts`, `PW/zo/compliance-reports.helpers.ts` (seeding through the API, as `PW/zn/compliance-control-sets.helpers.ts` does)
- Modify: `.github/workflows/dotnet-core-pr.yml`: add `zo` to the `pn-playwright-test` matrix (`:123`), and to the same matrix in `.github/workflows/dotnet-core-master.yml:124`, so master runs it too. Add a step after "Start the newly build Docker container", `if: matrix.test == 'zo'`: `docker exec -u root my-container bash -c "apt-get update && apt-get install -y --no-install-recommends libreoffice-writer-nogui fonts-dejavu-core"`. Add an upload of `playwright-results/compliance-reports/` as `compliance-report-pdfs`, next to the compliance screenshots upload. No other shard changes.

- [ ] **Step 1: Write the specs**

```ts
// compliance-reports-off.spec.ts (never sets the switch)
test('no "Rapporter" tab, /compliance-module/reports redirects, and every reports route answers 404')
// compliance-reports.spec.ts (setup: PUT compliance-module/status true; teardown: false)
test('Gem som PDF for one property downloads "Kontrolrapport … – CHR … .pdf" starting with %PDF; two properties download a zip with two entries')
test('Gem i Arkivet with Opdater automatisk: the list shows next update on the 1st, the year with 0 updates; Stop opdatering and back; Åbn i Arkivet opens the file panel')
```

Downloads are saved to `playwright-results/compliance-reports/` for the artifact.
- [ ] **Step 2: Push and let CI run.** Check `gh pr checks` / `gh run view`: shard `zo` and every existing shard green. Classify any red shard per `CLAUDE.md` rule 10 first. Download `compliance-report-pdfs` and look at the PDFs before merge.
- [ ] **Step 3: Report to the maintainer**: what was run, with counts against the spec's table for p4s5 + p4s6, the two PDF artifacts, and the pull requests (base, plugin, and eform-angular-frontend if a style was added).

---

## Gaps found in the spec, ruled here

- `controls` is not a mode of the public export; the module has its own renderer over the same pipeline (correction 1).
- The language overload is not needed; the reader takes the language explicitly (correction 2).
- The new year's file is made at the February run (correction 3).
- The API table has no read for the screen's choices: `GET reports/form` is added.
- Integration shards and the CI app container have no `soffice`. The PDF is proven by a new CI job (Task 8) and a `zo` shard with LibreOffice in the container (Task 10); every other test uses a fake converter seam.
- R8's "at or before the done date" is read as "by the end of the done day", because `DoneAt` is a date without a meaningful time.
- The "Content" flags, date formats, B/A/K references, chunk sizes and the deviation marker " (!)" are fixed here (Task 3). The existing check glyph ✔ is reused for ✓, so the platform keeps one glyph.
- The PDF's section texts are Danish constants. The monthly run sets the saved language as its culture (ruling R-7), which affects only the Word writer's own localized texts.
- Only an interactive render is capped at 50 properties (ruling R-9); saves and the monthly run have no cap.
- A save that fails part way keeps the files already archived (archive files are never withdrawn silently).
- "Stopped" is derived from the archive's state; `ControlReports` gets no stop column.
- A property that leaves the set closes its file, and one that comes back in the same year reopens it (ruling R-10). A property added to the set gets a file at the next run.
- The archive page gets a `?file=<id>` deep link that selects the file's folder and opens it by id, only when the parameter is present (ruling R-8).
- Fixture names start with `ComplianceStatusReport` so that 4a's guard needs no edit; a third guard watches the report tables.
- The replacer follows `ArchiveFolderLock`'s order (folder shared, then document) and writes with conditional `ExecuteUpdate`, because today's archive `Delete` takes no lock (Review Focus 4).
- On two pods, the claim is refreshed after each property, and the file row's update is conditional inside the replace transaction, so a runner that lost its claim commits nothing.
