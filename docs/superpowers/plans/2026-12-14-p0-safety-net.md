# P0 Safety net Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

> **Status: carried out on 14 December 2026. Kept as a record, do not run it again.** Merged: SDK pull request #5039 and service pull request #630. Open: plugin pull request #1625. The steps below are the plan as written; the code is the truth where they differ:
> - The plugin tests are in two classes, `FieldFrequencyBaselineTests` and `FieldFrequencyReportBaselineTests`, on the shared `FieldFrequencyTestBase`, whose `AddServices` lets later work run the same tests with more services. Recordings are in `Recordings/`.
> - There are more tests than listed here, among them report v1, more ways of moving a round, and the menu seen by a user who is not an administrator.
> - The two suspected faults: moving a round does neither by itself. Both appear when the moved round is opened, or listed by the app, on its new day first. Details are in the test comments marked SUSPECT.

**Goal:** Record in tests how forms, calendar rounds, reports, reminders and pages behave today, so every later Compliance step can prove it changed nothing.

**Architecture:** Tests only, in three repositories, each in its own branch and pull request. A recorded test compares the whole result, not single properties, so a new or missing value is noticed.

**Tech Stack:** .NET 11, NUnit, NSubstitute, Testcontainers (MariaDB), Playwright.

**Spec:** `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-field-frequency/docs/superpowers/specs/2026-12-13-field-frequency-design.md`. Kanban card: #5606.

## Global Constraints

- No product code is changed: only test files and test helpers are added. If something can't be tested without a product change, write down what and why, and leave it.
- Existing tests and existing test helpers are not edited.
- A test asserts what the code does today, also when that looks wrong. A suspected fault gets a comment saying so; it is not fixed.
- Don't repeat what an existing test already pins. Name the existing test in the report instead.
- A recorded result is stored in the test file or beside it as readable JSON. Ids, GUIDs and times are replaced with stable names before comparing, never left out silently.
- No test may depend on today's date, weekday, time zone or language of the machine.
- The implementer stages files by name and does not commit. The controller runs code-reviewer and code-simplifier, then commits.
- Playwright runs in CI only, follows the rules in the plugin's `CLAUDE.md`, and never uses retries.

## Review Focus

1. A recorded result is compared loosely, so a later change slips through: changing one value in the recording must make the test fail. (All tasks)
2. A test passes only on certain weekdays or close to midnight. (Tasks 2 and 3)
3. The test seeds data that production code never creates, and so records behaviour nobody has. (Task 2)

## Worktrees

- `SDK` = `/home/rene/Documents/workspace/microting/eform-sdk-safety-net`, branch `test/record-form-reading`, from origin/master
- `PLUGIN` = `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-safety-net`, branch `test/compliance-safety-net`, from origin/stable
- `SERVICE` = `/home/rene/Documents/workspace/microting/eform-service-backendconfiguration-plugin-safety-net`, branch `test/compliance-safety-net`, from origin/stable

---

### Task 1: Record how the SDK reads a form

**Files:**
- Create: `SDK/eFormSDK.Integration.CheckLists.SqlControllerTests/SqlControllerTestCheckReadRecorded.cs`
- Read for patterns: `SqlControllerTestReplyElementy.cs` in the same folder; the code under test is `SDK/eFormCore/Infrastructure/SqlController.cs`, both `CheckRead` overloads (1495 and 1563) and `SubChecks` (1628)

**Interfaces:**
- Produces: the recordings that Task 1 in `2026-12-14-field-frequency.md` must keep green

- [ ] **Step 1: Write the tests.** The form has two pages, a field group with two children, and at least text, number with unit, min and max, checkbox and single select fields.

```csharp
CheckRead_ByUids_WholeForm_MatchesTheRecording
CheckRead_ById_WholeForm_MatchesTheRecording
CheckRead_RemovedPage_ByUidsReturnsIt_ByIdLeavesItOut       // today's difference between the two
CheckRead_PageWithoutFields_IsReturned                      // both overloads
CheckRead_RemovedField_IsLeftOut                            // both overloads, also a child of a group
CheckRead_UnansweredField_CreatesOneEmptyValueRow           // a second read creates no more
CheckRead_GroupWithOnlyRemovedChildren_IsReturnedEmpty
CheckRead_FieldsAndPages_FollowDisplayIndex
```

- [ ] **Step 2: Run** `dotnet test eFormSDK.Integration.CheckLists.SqlControllerTests` and set each recording to what the code returns. Where a result differs from the test's name, rename the test to what happens and report it.
- [ ] **Step 3: Prove the recordings bite.** Change one value in each recording, see the test fail, change it back.
- [ ] **Step 4: Run the whole project.** Expected: PASS.
- [ ] **Step 5: Stage** for `test: record how a form is read`.

### Task 2: Record calendar rounds, the app's answers and reports

**Files:**
- Create: `PLUGIN/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn.Integration.Test/FieldFrequencyBaselineTests.cs`. Split into a second file `FieldFrequencyReportBaselineTests.cs` if it passes 800 lines.
- Read for patterns, same folder: `PastOccurrenceCatchUpServiceTests.cs`, `CalendarWeeklyComplianceWeekRenderTests.cs`, `CalendarComplianceMoveTests.cs`, `EventDeployServiceTest.cs`, `EventsGrpcGetEventCalendarTests.cs`, `ComplianceReportEformColumnsTests.cs`

**Interfaces:**
- Produces: class `FieldFrequencyBaselineTests`, which Tasks 6 and 7 in `2026-12-14-field-frequency.md` run unedited

- [ ] **Step 1: Write the tests.** Rounds are created through `EventDeployService` and the catch-up, not inserted as rows.

```csharp
// Rounds
MoveOneMissedRound_ThenCatchUp_RecordsWhichDatesExist    // weekly Tue, Tue 12 -> Fri 15, then CatchUpAsync
MoveOneRoundIntoNextWeek_RecordsWhichRoundsTheWeekShows  // weekly Tue, Tue 12 -> Wed 20, then GetTasksForWeek(18)
MoveOneRound_OntoADayWithARound_RecordsWhatHappens
DeleteOneRound_ThenCatchUp_RecordsWhichDatesExist
PauseAndResume_RecordsWhichRoundsExist                   // one open round, two dates pass, resume
CreateRound_Form_IsIdentical                             // CaseRead of the created case against a recording
// App
GetEvent_Response_IsIdentical                            // whole proto message, recorded
ListEvents_Response_IsIdentical
CompleteEvent_StoresExactlyTheSentValues                 // FieldValue rows before and after, recorded
CompleteEvent_EmptyNumberField_RecordsWhatIsStored
// Calendar completion
ToggleComplete_FormWithRequiredField_OpensTheForm
ToggleComplete_FormWithoutRequiredField_CompletesInPlace
// Reports
ComplianceReport_AnsweredAndUnansweredFields_IsIdentical // text, number and checkbox columns
ComplianceReport_CsvExport_IsIdentical
OldReport_GenerateReportV2_IsIdentical
```

- [ ] **Step 2: Run** `dotnet test <project> --filter "FullyQualifiedName~FieldFrequency"` and set each assertion to what the code does.
- [ ] **Step 3: Answer the two suspected faults** in a comment on the test and in the report: does Tue 12 come back as overdue after it was moved and the catch-up ran, and is the round of Tue 19 missing from the week when the round of Tue 12 was moved into it? State what the test saw.
- [ ] **Step 4: Prove the recordings bite,** as in Task 1.
- [ ] **Step 5: Run the new classes three times in a row,** then all classes matching `Calendar`, `PastOccurrence` and `ComplianceReport`. Expected: PASS.
- [ ] **Step 6: Stage** for `test: record calendar rounds, app answers and reports`.

### Task 3: Record emails, reminders and compliance status in the service

**Files:**
- Create: `SERVICE/ServiceBackendConfigurationPlugin.Integration.Test/ComplianceBaselineTests.cs`
- Read: `Scheduler/Jobs/SearchListJob.cs` (`GenerateComplianceList` 895, case 8 from 448), `Handlers/eFormCompletedHandler.cs`, the databases in `LiveFeed/LiveFeedDatabases.cs` and `TaskReminders/TaskReminderDatabases.cs`

Reminder payloads, badges and the choice of missed cases are already pinned by `TaskReminderDelivererTests`, `TaskReminderMessagesTests`, `TaskReminderBadgeTests` and `HiddenOverdueCaseRetractorTests`. Which tasks the Monday email contains can't be reached: the code asks the clock for Monday 8 UTC and creates its own SendGrid client. Only its rows can be recorded.

- [ ] **Step 1: Write the tests**

```csharp
MondayEmail_Rows_AreIdentical                            // GenerateComplianceList by reflection: two tasks, one with two workers
MondayEmail_Rows_AreOrderedByDeadline
MondayEmail_Template_HasExactlyThePlaceholdersTheJobFills // new_compliance_report.html
CompletedCase_ForACalendarTask_RecordsWhatChanges        // Compliances, PlanningCases and property status before and after, if the handler can run in a test
```

- [ ] **Step 2: Run** `dotnet test ServiceBackendConfigurationPlugin.Integration.Test --filter "FullyQualifiedName~ComplianceBaselineTests"`. If the handler can't run in a test, leave the last test out and report what stops it.
- [ ] **Step 3: Prove the recordings bite,** as in Task 1, then run the whole project. Expected: PASS.
- [ ] **Step 4: Stage** for `test: record the status email and case completion`.

### Task 4: Record the existing pages in the browser

**Files:**
- Create: `PLUGIN/eform-client/playwright/e2e/plugins/backend-configuration-pn/zm/compliance-existing-pages.spec.ts`
- Read for patterns: `../compliance-history-fixture.ts` (`newHistoryFixture`, `seedHistory`, `cleanupHistory`), `zd/compliance-history.spec.ts`, `t/calendar-month-view.spec.ts`, `../wait-helpers.ts`, `../task-list.page.ts`

- [ ] **Step 1: Write the tests,** serial, with one fixture of its own.

```ts
'seed: weekly task backdated one month'
'EP01: the plugin menu has exactly today\'s entries, in order, with one Compliance'  // administrator
'EP02: the calendar shows the task on its weekday in this week'
'EP03: the task list has exactly today\'s columns, and the task\'s row'
'EP04: the compliance report has exactly today\'s views and Detaljer columns'
'EP05: Rapport shows every answerable field of the form as a column, in the form\'s order'
```

- [ ] **Step 2: Check types** with the repository's own TypeScript setup. Do not run Playwright locally.
- [ ] **Step 3: Stage** for `test: record the existing compliance pages`.
- [ ] **Step 4 (controller): Push and read shard `zm` in CI.** Set the recorded lists from what the page shows. Expected: PASS.

### Task 5: Finish

- [ ] **Step 1:** Review each branch as a whole, open one pull request per repository, and see every check green except the five that are always ignored.
- [ ] **Step 2:** Tell the user about the two suspected faults, everything that couldn't be recorded, and the number of tests.
- [ ] **Step 3:** Tick the tasks on kanban card #5606. Move it to Resolved when the three pull requests are merged; that releases P1.
