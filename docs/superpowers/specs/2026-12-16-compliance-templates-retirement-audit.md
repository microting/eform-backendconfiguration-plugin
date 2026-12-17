# Compliance templates: reader audit for retiring a field

Date: 2026-12-16. Task 0 of part 2 ("Templates"). Docs only: no product code was changed.

## Question

Part 2 may retire a template field. Retiring with frequency "never" (`FieldFrequencyUnit.Never`, which part 1
turns into "left out of every new case") is allowed only if no reader that ignores frequency loses, hides or
misplaces an answer. This audit checks every reader. It decides nothing in code: task 9 keeps a retired field on
new rounds with its old frequency either way. The result goes to René, who decides whether a later part may use
"never".

## How a field is left out (what the readers see)

- The SDK stores the left-out fields of a case as `CaseExcludedField` rows. The SDK has had them since `v11.0.3`;
  `v11.0.2` and older have neither the rows nor `Field.FrequencyUnit`.
- Part 1 (plugin pull request #1629, branch `feat/field-frequency-p1`, head `f4946acc2`, not yet on `stable`)
  writes the rows with `RoundFieldsService.ApplyToCase` / `Core.CaseExcludeFields`. It does so only for a task with
  compliance on and without cloud deploy (`RoundFieldsService.UsesFrequencies`). `Never` is never due
  (`FieldCycleCalculator.IsDue`), so it is left out of every such case.
- A left-out field gets no `FieldValue` row, unless a reader creates an empty one.
- Cases created before a retirement keep their rows and answers unchanged. Nothing deletes a `FieldValue`.

"Passes" below means: no answer is lost, hidden or put in the wrong column. "Fails" names the cause.

Code was read at: eform-sdk tag `v11.0.3`; eform-angular-frontend `origin/master` (`fa6bc716b`; `origin/stable`
has the same SDK version); eform-debian-service `origin/master` (`5a069d2`); eform-service-backendconfiguration-plugin
`origin/stable`; the plugin at the part 1 head named above; flutter-eform at tag `v4.1.22`.

## Verdicts

| # | Reader | Where (file:line) | SDK it runs | Verdict |
|---|---|---|---|---|
| 1a | Host case page and case mail | eform-angular-frontend `eFormAPI/eFormAPI.Web/Services/CasesService.cs:183` (`CaseRead`), `:244-245` (`CaseUpdate`, `CaseUpdateFieldValues`); `Services/Mailing/CasePost/CasePostService.cs:93`, `:399` | 11.0.3 (`eFormAPI.Web.csproj:58`) | passes |
| 1b | eform-debian-service | `MicrotingService/MicrotingService.csproj:37`; no `CaseRead`, `FieldValueRead*` or `TemplateRead` call anywhere in the repo | 11.0.3 | passes (no reader) |
| 1c | eform-service-backendconfiguration-plugin | `Handlers/MorningTourCaseCompletedHandler.cs:89`, `Handlers/PoolHourCaseCompletedHandler.cs:98-132`, `Handlers/OldWorkorderCaseCompletedHandler.cs:105-258` | 11.0.3 (`ServiceBackendConfigurationPlugin.csproj:27`) | passes for template fields; see note 1 |
| 1d | Other plugins' hosts (csproj `Microting.eForm` on `stable`) | see the version list below | 10.0.41 to 11.0.3, and older | fails for the oldest, see note 2 |
| 2 | eform-sdk `SqlController.CheckRead` for cases without rows | `SqlController.cs:1495` and `:1565` (both read the rows at `:1542`, `:1613` via `ExcludedFieldIdsRead` `:1634`); skip at `:1772`, `:1790`; empty-group rule `:1783`; blank row created at `:1805`, `:1859` (`EnsureFieldValueExists` `:1976`) | 11.0.3 | passes |
| 3 | App versions before part 4 (flutter-eform `v4.1.22`) | The app has no frequency or left-out code. The plugin filters on the server: `EventsGrpcService.cs:641` (form fields), `:1924`, `:2048`, `:3610`, `:4174` (values for left-out fields are dropped) | n/a (gRPC) | passes; see note 3 |
| 4a | `ComplianceReportEformProjector` | `ComplianceReportEformProjector.cs:332` calls `MarkLeftOutFields` (`:400-418`); columns come from the template, cells are keyed by field id | plugin on 11.0.3 | passes |
| 4b | `BackendConfigurationReportService` | `BackendConfigurationReportService.cs:146`, `:686` read the rows (`ReadLeftOutFields` `:568`); `TryAddLeftOut` `:404`, `:904`, defined `:575-586` adds a "not in this round" cell, so no column shifts | plugin on 11.0.3 | passes |
| 4c | Host case PDF (`download-case-pdf`) and XML (`download-eform-xml`) | `EFormFilesController.cs:529` (`CaseToPdf`), `:567` (`CaseRead`); SDK `Core.cs:2873` (`CaseToPdf`), `:2896` (Jasper path uses `CaseRead`, so the field is absent from the XML), `:2224` (`CaseToJasperXml`) | 11.0.3 | passes; see note 4 |
| 4d | Host case Docx export | SDK `Core.cs:2447` (`DocxToPdf`): values from `FieldValueReadList` `:2476-2477`, every template field pre-seeded with `""` at `:2479-2484` | 11.0.3 | passes |
| 4e | Host case report (Excel/Word, `GetReportEformCases`) | eform-angular-frontend `Services/EformCaseReportService.cs:138` (one header per template field), `:217-222` (`FirstOrDefault` of the case's value), `:222-292` (a cell is added only inside `if (caseField != null)`) | 11.0.3 | **fails**, see below |
| 4f | SDK `FieldValueReadList` | `SqlController.cs:2483` (case list), `:2435` (history of one field), `:2461` | 11.0.3 | passes |
| 4g | SDK `CaseUpdateFieldValues` | `SqlController.cs:3839` (Core `:1977`, `:5501`); called on every reply at `SqlController.cs:1475` | 11.0.3 | passes; see note 5 |

### 4e fails, because a left-out field shifts every later column

`EformCaseReportService.GetReportEformCases` builds one header per template field (`:138`) and then, per case,
adds one cell per header in the same order (`:217`). The cell is added only when the case has a `FieldValue` for
that field (`:222`); there is no `else`, so a missing value adds nothing. A case that leaves a field out has no `FieldValue` row (only `CheckRead` creates one, `SqlController.cs:1805`),
so its row has one cell fewer and every later cell sits under the wrong header. No answer is lost in the database,
but the report puts answers under the wrong question. This is how the host's report behaves for any left-out field,
so it already applies to part 1 (frequency `Week`/`Month` leaves a field out of most rounds), not only to "never".

### Hosts and services by SDK version (1d)

`Microting.eForm` per project on the default branch (`stable`), as written in the csproj. Frequencies need 11.0.3.

| Repository | Version |
|---|---|
| eform-angular-frontend (`eFormAPI.Web`), eform-debian-service, eform-service-backendconfiguration-plugin, eform-angular-items-planning-plugin, eform-angular-timeplanning-plugin | 11.0.3 |
| eform-angular-basecustomer-plugin, eform-angular-greate-belt-plugin, eform-angular-insight-dashboard-plugin, eform-angular-outer-inner-resource-plugin, eform-angular-trashinspection-plugin, eform-angular-workflow-plugin, eform-service-chemical-plugin, eform-service-items-planning-plugin, eform-service-outer-inner-resource-plugin, eform-service-timeplanning-plugin, eform-service-trashinspection-plugin, eform-service-workflow-plugin | 11.0.2 |
| eform-angular-chemical-plugin, eform-angular-inventory-plugin | 10.0.41 |
| eform-angular-monitoring-plugin, eform-angular-rentableitem-plugin, eform-service-monitoring-plugin, eform-service-rentableitem-plugin | 10.0.43 |
| eform-angular-work-orders-plugin | 7.0.75 |
| eform-angular-appointment-plugin, eform-angular-basiccasemgmt-plugin, eform-angular-eform-dashboard-plugin, eform-service-appointment-plugin | 5.5.65 |
| eform-service-workorder-plugin | 5.5.73 |
| eform-angular-banedanmarkla-plugin | 3.0.320 |

The `Microting.eForm` an installation runs is the one its host ships. The two hosts that matter here
(eform-angular-frontend, eform-debian-service) are on 11.0.3 on both branches, and the plugin projects are loaded
into the host. So these older plugin versions do not change what a left-out field does in a host on 11.0.3. The
repositories cannot show which host image each tenant runs; a tenant on a host image older than 11.0.3 has none of
the rows, shows the whole form, and so keeps asking a retired field (nothing is lost). That tenant case is not
verified here.

## Notes

1. The service handlers read fixed system forms (pool hour, old work order, morning tour) with `FirstAsync` on
   named fields. None of them reads a compliance template, and templates from part 2 get no handler of this kind.
   If a later part adds one, it must not `FirstAsync` a field that can be left out.
2. Plugins pinned below 11.0.3 compile against an SDK without `CaseExcludedField`. They are not hosts, so they
   decide nothing at runtime; listed so René can see the spread.
3. The app shows what the server sends and the server drops a value for a left-out field without an error
   (`EventsGrpcService.cs:4174`, `:2048`, `:3610`). That could lose an answer only if the app showed a field that the
   server then leaves out. `ApplyToCase` writes the rows when the case is deployed, before the app sees the form,
   and `RecalculateOpenRounds` only removes rows, so no such path was found. A form cached on a device from before
   a retirement is the one case to try in the part 4 app test.
4. The Jasper path was read, not run: a left-out field is absent from the XML, so its band is blank by design of
   the template. The Docx path does not depend on the XML.
5. `CaseUpdateFieldValues` sets `FieldValue1..10` of a case to the answers of the form's ten summary fields. A
   left-out field in one of those slots leaves that cell empty for that case in the case list. No answer is lost.

## Result

**Overall: fails.** Eleven of the thirteen rows pass. Reader 4e (the host's case report in eform-angular-frontend)
puts the answers after a left-out field under the wrong header. Reader 1d fails only for tenants on a host image
older than 11.0.3, which this audit could not check.

So "never" is not safe to offer for retiring a field until 4e is fixed (a cell for every header, as
`BackendConfigurationReportService.TryAddLeftOut` does), which needs a change in eform-angular-frontend and is outside
part 2. Until then task 9 keeps a retired field on new rounds with its old frequency, as planned.

## Baseline

Against `origin/stable` the branch adds only documents under `docs/superpowers/` (the spec, the plan and this audit),
so no product code changed and no tenant can see anything.
