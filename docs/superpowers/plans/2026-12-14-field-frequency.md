# Field frequency Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A form field can have its own frequency, and each round of a calendar task contains only the fields due, with no change for any tenant that doesn't use it.

**Architecture:** The SDK stores a frequency on `Field` and, per case, which fields were left out; `CheckRead` leaves those out for every reader. The backend-configuration plugin decides which fields are due when it creates a round, using the calendar engine's own date code. Everything is skipped when no field in the form has a frequency.

**Tech Stack:** .NET 11, EF Core on MariaDB/MySQL, NUnit, NSubstitute, Testcontainers, Angular/Jest for report cells, gRPC to the Flutter app.

**Spec:** `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-field-frequency/docs/superpowers/specs/2026-12-13-field-frequency-design.md`

## Global Constraints

- No existing tenant may notice anything. New behaviour runs only for a task whose form has a field with a frequency, with compliance on, on a tenant with `skipCloudDeploy` on.
- Existing tests are not edited. If one must change, stop and report it. The only exceptions are the two test database files named in Tasks 1 and 4.
- Migrations only in eform-sdk and eform-backendconfiguration-base. New columns are nullable; no existing row is rewritten.
- All dates in the due rule are original dates, never moved ones.
- **One round, one row.** For a task with frequencies, `Compliance.Deadline` is the day the round is shown on and `Compliance.OriginalDate` the day the pattern gave it. Moving a round moves its row. Overdue lists, the dashboard, emails and the done date read `Deadline` and need no change.
- **Finding a round.** Code that looks for a round or for its exception, or picks rows from a cut-off date, uses `OriginalDate ?? Deadline`. Code that moves a row to a new date in the pattern writes `OriginalDate` too, when it is set. For other tasks `OriginalDate` is always null, so all of this is `Deadline`, as today.
- Dates sent by a client are the day shown. Convert them with `ToOriginalDate` before looking up an exception.
- Every new constructor parameter, in every service this plan touches, is optional; null means no frequencies. The recorded tests then build the services unedited.
- A left-out field is never sent to the app, not even with a default value ("0", "False").
- If the due fields can't be worked out: log an error and create the round with the whole form.
- An open round can gain fields, never lose them.
- Report text for a left-out field: `Ikke i denne runde`.
- Before every commit: code-reviewer and code-simplifier subagents in parallel. Stage files by name, in a separate call from the commit.
- Playwright runs in CI only. The other suites run locally, with Docker for the databases.
- Publishing a package needs the user's go-ahead. A pull request is merged when all its relevant checks are green.

## Review Focus

1. A worker completes a round in the app that was opened before an open round gained fields: the answers sent are saved, and the app shows the new fields on next read. (Tasks 7 and 8)
2. Two workers open the same round at the same moment: both cases have the same fields. (Task 6)
3. A field group is left out, but one of its children has no frequency: the child is left out with it, and doesn't block completion. (Tasks 1 and 8)
4. A field is added to a form after the task has started: it is due in the next round, not a whole cycle later. (Task 5)
5. A form's only required field is not due: the round can be completed straight from the calendar. (Task 8)

## Paths

- `SDK` = `/home/rene/Documents/workspace/microting/eform-sdk` (new worktree from origin/master)
- `BASE` = `/home/rene/Documents/workspace/microting/eform-backendconfiguration-base` (new worktree from origin/master)
- `PN` = `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-field-frequency/eFormAPI/Plugins/BackendConfiguration.Pn`
- `SVC` = `PN/BackendConfiguration.Pn/Services`, `INT` = `PN/BackendConfiguration.Pn.Integration.Test`, `UNIT` = `PN/BackendConfiguration.Pn.Test`

Run plugin tests with `dotnet test <project> --filter "FullyQualifiedName~<TestClass>"`. **The baseline run** is `--filter "FullyQualifiedName~FieldFrequency"` on `INT`: it covers the tests recorded in P0, the inherited classes from Task 6 and this plan's own classes.

Order: Tasks 1 and 2 are separate packages and can start at once. Task 3 is done. Before Task 4: both packages are released, the plugin's P0 pull request (#1625) is merged, and this branch is updated from stable, because Tasks 5 to 9 build on P0's test classes.

---

### Task 1: SDK stores frequencies and leaves fields out

**Files:**
- Create: `SDK/eFormCore/Infrastructure/Constants/FieldFrequencyUnit.cs`, `SDK/eFormCore/Infrastructure/Data/Entities/CaseExcludedField.cs`, `.../CaseExcludedFieldVersion.cs`, one migration `AddFieldFrequency`
- Modify: `.../Entities/Field.cs`, `.../Entities/FieldVersion.cs`, `SDK/eFormCore/Infrastructure/MicrotingDbContext.cs`, `SDK/eFormCore/Infrastructure/SqlController.cs` (`CheckRead` at 1495 and 1563, `SubChecks` at 1628), `SDK/eFormCore/Core.cs`
- Test: `SDK/eFormSDK.CheckLists.Tests/FieldsUTest.cs` (add only), new `SDK/eFormSDK.Integration.CheckLists.SqlControllerTests/SqlControllerTestExcludedFields.cs`

**Interfaces:**
- Produces:
  - `enum FieldFrequencyUnit { Week = 1, Month = 2, Never = 3 }` in namespace `Microting.eForm.Infrastructure.Constants`. It must not be in the `...Data.Entities` namespace: `PnBase.MapVersion` skips property types from there, so history would silently miss it.
  - `Field.FrequencyUnit : FieldFrequencyUnit?`, `Field.FrequencyEvery : int?`, the same two on `FieldVersion`
  - `CaseExcludedField { int CaseId; int FieldId; }`, unique index on both
  - `Task Core.CaseExcludeFields(int caseId, IReadOnlyCollection<int> fieldIds)`: makes the left-out set exactly this. Adds the children of a left-out group. Revives a removed row instead of inserting a duplicate.
  - `Task<Dictionary<int, HashSet<int>>> Core.CaseExcludedFieldsRead(IReadOnlyCollection<int> caseIds)`: only cases with left-out fields are in the result.

- [ ] **Step 1: Write the failing tests**

```csharp
Field_Update_WithFrequency_WritesUnitAndEveryToFieldVersion      // Month, 3 -> version row has Month, 3
CaseExcludeFields_CalledTwice_KeepsExactlyTheLastSet             // {a,b} then {b,c} -> {b,c}; then {a} -> {a}, no exception
CaseExcludeFields_Group_ExcludesItsChildren                      // {group} -> {group, child1, child2}
CheckRead_WithoutExcludedFields_IsUnchanged                      // both overloads: serialized ReplyElement equals a recorded one
CheckRead_WithExcludedField_LeavesItOut                          // both overloads
CheckRead_GroupWithAllChildrenExcluded_LeavesGroupOut
CheckRead_PageEmptiedByExclusion_IsLeftOut
CheckRead_PageAlreadyEmptyInTemplate_IsStillReturned
CheckRead_ExcludedField_CreatesNoFieldValueRow                   // FieldValues count for the field stays 0
```

- [ ] **Step 2: Run them.** `dotnet test eFormSDK.Integration.CheckLists.SqlControllerTests` and `dotnet test eFormSDK.CheckLists.Tests`. Expected: build fails on the missing members.
- [ ] **Step 3: Add the columns, the entity and the migration.** The migration may contain only `AddColumn` (nullable) and `CreateTable`/`CreateIndex`.
- [ ] **Step 4: Implement the two `Core` methods and the filtering.** Load the case's left-out ids once per `CheckRead` and pass them to `SubChecks`; skip a field before its value row is created. Keep the existing difference between the two overloads (only one skips removed pages).
- [ ] **Step 5: Let the test databases accept the two new tables.** `DbTestFixture` runs `EnsureCreated()`, then `eformsdk-tests.sql`, then `Migrate()`, so without this the migration fails with "Table already exists". Add `DROP TABLE IF EXISTS` for `CaseExcludedFields` and its version table to `SDK/eformsdk-tests.sql`. This is test setup, the only existing test file this task may change. No existing assertion or recording changes.
- [ ] **Step 6: Run both projects in full.** Expected: PASS, no existing test class edited, `SqlControllerTestCheckReadRecorded` included.
- [ ] **Step 7: Commit** `feat: frequency on fields and fields left out per case`. Ask the user before releasing.

### Task 2: Base stores the field cycle and a round's original date

**Files:**
- Modify: `BASE/Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities/AreaRulePlanning.cs`, `AreaRulePlanningVersion.cs`, `Compliance.cs` and `ComplianceVersion.cs`
- Create: migration `AddFieldCycleAndOriginalDate`
- Test: `BASE/Microting.EformBackendConfigurationBase.Tests/AreaRulePlanningUTest.cs` (add only), new `ComplianceUTest.cs` in the same style, new `FieldCycleMigrationUTest.cs` modelled on `LederAssignmentMigrationUTest.cs`

**Interfaces:**
- Produces: `AreaRulePlanning.FieldCycleStartDate : DateTime?`, `AreaRulePlanning.FieldCycleForStartDate : DateTime?`, `AreaRulePlanning.FieldCycleShift : int?`, `Compliance.OriginalDate : DateTime?`, the same on the version entities

- [ ] **Step 1: Write the failing tests**

```csharp
AreaRulePlanning_Create_LeavesFieldCycleColumnsNull
AreaRulePlanning_Update_CopiesFieldCycleColumnsToVersion
Compliance_Update_CopiesOriginalDateToVersion
Migration_OnDatabaseWithExistingRows_KeepsThemAndAddsNullColumns   // both tables
```

- [ ] **Step 2: Run.** `dotnet test Microting.EformBackendConfigurationBase.Tests`. Expected: build fails.
- [ ] **Step 3: Add the properties and the migration.**
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat: store the field cycle and the original date of a round`. Ask the user before releasing.

### Task 3: Record today's behaviour (done in P0, nothing to do)

Carried out by `2026-12-14-p0-safety-net.md`, Task 2. What it showed, for tasks without frequencies:

- A missed round moved from Tuesday to Friday and then caught up is one round: its row has the original Tuesday and is shown on Friday. It becomes two rows only when the moved round was opened, or listed by the app, on its new day first.
- A round moved into the next week doesn't hide that week's own round, unless the moved round was opened first. Once it has a row, the week shows it a second time as a tile without a row, and opening that tile creates a second row.

This plan avoids both for tasks with frequencies by storing the original date on the row. Whether they are ever fixed for everyone is the user's decision.

### Task 4: The due rule

**Files:**
- Modify: package versions in `PN/BackendConfiguration.Pn/BackendConfiguration.Pn.csproj`, `INT/SQL/420_SDK.sql`
- Create: `SVC/FieldFrequency/FieldCycleCalculator.cs`
- Test: `UNIT/Services/FieldCycleCalculatorTests.cs`

**Interfaces:**
- Consumes: `FieldFrequencyUnit` (Task 1); `BackendConfigurationCalendarService.EnumerateOccurrences(planning, fromInclusive, toExclusive, repeatWeekdaysCsv, repeatOrdinalWeek, dayOfWeekOverride)`, `OrdinalWeekOf`
- Produces:

```csharp
// CycleStart: where the cycle counts from. TaskStart: the task's start date now; differs after "this and following".
// Shift: how far "this and following" has moved the rounds, in calendar months (task repeats by month) or Monday weeks (by day or week).
internal sealed record FieldCycle(DateTime CycleStart, DateTime TaskStart, RepeatType RepeatType, int Shift);
internal static class FieldCycleCalculator
{
    // null when no cycle date is on or before originalDate
    internal static DateTime? LatestCycleDate(FieldCycle cycle, FieldFrequencyUnit unit, int every, DateTime originalDate);
    // earlierRoundsWithField: original dates of earlier counted rounds that contain the field
    internal static bool IsDue(FieldCycle cycle, FieldFrequencyUnit? unit, int? every,
        DateTime originalDate, IReadOnlyCollection<DateTime> earlierRoundsWithField);
}
```

Rules the tests pin:

- Unit null, or `every` missing or below 1 → due. `Never` → not due.
- Otherwise due, unless `earlierRoundsWithField` has a date in `[LatestCycleDate, originalDate)`. When `LatestCycleDate` is null, due only if `earlierRoundsWithField` is empty.
- **Unit Month on a task that repeats by month or year:** whole calendar months are counted. A monthly task counts from `CycleStart`'s month plus `Shift`. A yearly task counts from `TaskStart`'s month in `CycleStart`'s year; its `Shift` is stored as 0. The cycle date is the 1st of the month, except in `TaskStart`'s own month, where it is `TaskStart`. The field then follows the round whatever day it is on: a day of month that differs from the start date, the calendar's limit of day 28, an ordinal weekday, or a day changed by "this and following".
- **Unit Week:** every `every` weeks from the Monday of `CycleStart`'s week plus `Shift` weeks when the task repeats by day or week, otherwise without `Shift`, on `TaskStart.DayOfWeek` (`((int)weekday + 6) % 7` days after Monday).
- **Unit Month on a task that repeats by day or week:** the ordinal of `CycleStart` (`OrdinalWeekOf`) with `TaskStart.DayOfWeek`, without `Shift`.
- A round dated before `TaskStart` uses `Shift` 0 and the 1st of the month.

- [ ] **Step 1: Write the failing tests** as `[TestCase]`s with these values:

| Test | Values |
|---|---|
| `WeeklyTask_FromFri1Jan2027` | The spec's table: 1 Jan all; 8 Jan week only; 5 Feb week and month; 2 Apr week, month, 3 months; 7 Jan 2028 all |
| `TwoWeeklyTask_MonthlyField_JoinsNextRound` | rounds 29 Jan and 12 Feb → due 12 Feb, not 29 Jan |
| `FifthWeekday_UsesLastInMonth` | start Fri 29 Jan 2027, monthly → 26 Feb, 26 Mar, 30 Apr |
| `MonthlyTaskFrom31Jan_FollowsTheCalendar` | rounds 31 Jan, 28 Feb, 28 Mar, 28 Apr 2027 → monthly field in all; 3-month field in 31 Jan and 28 Apr |
| `MonthlyTask_DayOfMonthDiffersFromStart` | start 20 Sep 2027, rounds 20 Sep, 8 Oct, 8 Nov → monthly field in all |
| `MonthlyTask_OrdinalDiffersFromStart` | start Wed 8 Sep 2027, then first Mondays 4 Oct and 1 Nov → monthly field in all |
| `MonthlyTask_MovedToAnEarlierDay` | cycle from 20 Sep 2027, task now from 5 Nov → monthly field due 5 Nov |
| `YearlyTask_TwelveMonthField_EveryYear` | start 1 Mar 2027 → due 1 Mar 2028 and 2029 |
| `YearlyTask_MovedBack_KeepsTheYearlyField` | cycle from 15 Mar 2027; task now from 1 Mar 2028, and from 10 Feb 2028 → due in both |
| `ThreeMonthlyTask_MovedBackOverMonthEnd` | start 15 Jan 2027, 15 Apr → 30 Mar: `Shift` -1, 3-month field due 30 Mar and in June, not in between |
| `ThreeMonthlyTask_MovedForwardOverMonthEnd` | same task, 15 Apr → 3 May: `Shift` 1, due 3 May and 3 Aug |
| `SixMonthlyTask_MovedBack` | start 15 Jan 2027, 15 Jul → 28 Jun: `Shift` -1, 6-month field due 28 Jun and in December |
| `MonthlyTask_MovedBack_TwoRoundsInOneMonth` | 15 Mar done, 15 Apr → 30 Mar: monthly field due 30 Mar too |
| `TwoWeeklyTask_MovedBackOverWeekEnd` | start Fri 1 Jan 2027, 15 Jan → Thu 7 Jan: `Shift` -1, 2-week field due 7 and 21 Jan |
| `TwoWeeklyTask_MovedBack_MonthlyFieldStaysFirstWeekday` | same move: monthly field's February date is Thu 4 Feb |
| `SundayTask_WeeklyField` | start Sun 3 Jan 2027 → due 10 and 17 Jan |
| `EarlierRoundLacksField_FieldStaysDue` | 3-month date 2 Apr, rounds 9 and 16 Apr without the field → due 23 Apr |
| `SplitFridayToMonday_IsNotLost` | start Fri 1 Jan, weekday now Monday, monthly → latest date on 8 Feb is Mon 1 Feb |
| `DailyTask_WeeklyField_OncePerWeek` | start Fri 1 Jan → 8 Jan due; 9 to 14 Jan not |
| `Never_NotEvenFirstRound`, `NullUnit_AlwaysDue`, `InvalidEvery_AlwaysDue` | start date |

- [ ] **Step 2: Run.** `dotnet test PN/BackendConfiguration.Pn.Test --filter "FullyQualifiedName~FieldCycleCalculatorTests"`. Expected: build fails.
- [ ] **Step 3: Implement.** Cycle dates come from `EnumerateOccurrences` on an in-memory `Planning` with `StartDate`, `RepeatType` Week or Month and `RepeatEvery = every`. The only date arithmetic of its own is the Monday step, the shift and the whole-month count.
- [ ] **Step 4: Let the test database accept the SDK's two new tables.** The new SDK package is used from this task on. Add the two `DROP TABLE IF EXISTS` lines from Task 1, Step 5 to `INT/SQL/420_SDK.sql`, or every integration test fails with "Table already exists".
- [ ] **Step 5: Run** the new class, then the baseline run. Expected: PASS.
- [ ] **Step 6: Commit** `feat: work out which fields are due in a round`.

### Task 5: Find the rounds that count

**Files:**
- Create: `SVC/FieldFrequency/IRoundFieldsService.cs`, `SVC/FieldFrequency/RoundFieldsService.cs`
- Modify: `PN/BackendConfiguration.Pn/EformBackendConfigurationPlugin.cs:191` (registration)
- Test: `INT/RoundFieldsServiceTests.cs`

**Interfaces:**
- Consumes: Tasks 1, 2 and 4
- Produces:

```csharp
public interface IRoundFieldsService
{
    Task<bool> UsesFrequencies(AreaRulePlanning arp, int eformId, CancellationToken ct = default);
    Task<IReadOnlyCollection<int>> GetExcludedFieldIds(AreaRulePlanning arp, int eformId, DateTime originalDate, CancellationToken ct = default);
    // Never throws: logs an error and leaves the whole form.
    Task ApplyToCase(AreaRulePlanning arp, int eformId, int sdkCaseId, DateTime originalDate, CancellationToken ct = default);
    // Open rounds with a Compliance row only (its case), and only removes exclusions.
    Task RecalculateOpenRounds(AreaRulePlanning arp, int eformId, CancellationToken ct = default);
    // The pattern's date for the round shown on a day. Returns shownDate when no live, not deleted
    // move ends on that day, and when the task neither has frequencies nor rows with OriginalDate.
    Task<DateTime> ToOriginalDate(AreaRulePlanning arp, int eformId, DateTime shownDate, CancellationToken ct = default);
    // The round's row in any state, or null. The only place that knows how rows without OriginalDate are matched.
    // Several rows with the same original date: live first, then completed, then withdrawn.
    Task<Compliance?> FindRow(AreaRulePlanning arp, int eformId, DateTime originalDate, CancellationToken ct = default);
}
```

Other tasks call `UsesFrequencies` directly only to choose between today's path and the new one.

- [ ] **Step 1: Write the failing tests**

```csharp
UsesFrequencies_FalseWhen("no field has one" | "compliance off" | "skipCloudDeploy off")
NoFrequencies_ReturnsEmpty_WithoutReadingCompliances     // EF command interceptor: no query on Compliances
RoundCounts("live", true) ("removed, case 100", true) ("removed, case open", false)
           ("no row, catch-up will create it", true) ("no row, won't be created", false) ("deleted exception", false)
FrequencyChanged_RoundDatedBefore_UsesOldVersion          // FieldVersions: Month until 10 Mar, then 3 Month
FieldAddedAfterTaskStarted_IsDueInNextRound
CycleStart_AppliesOnlyWhile_ForStartDateEqualsStartDate   // equal -> old start; different -> StartDate
ToOriginalDate("moved here" | "not moved" | "move was undone" | "task without frequencies")
FindRow("row with OriginalDate" | "row from before, not moved" | "row from before, opened on its new day" | "row from before, moved afterwards")
RowOnShownDate_FromBeforeTheFrequency_CountsOnItsOriginalDate  // moved 12 -> 15 and opened before the field got a frequency
RoundsWithoutRow_HaveTheFieldsTheRuleGivesThem            // weekly task, monthly field, no rows yet: only one of five rounds has it
Cycle_AfterThisAndFollowing_UsesSavedStartShiftAndCurrentStart
ApplyToCase_WhenLookupThrows_LogsErrorAndKeepsWholeForm
FrequencyRemoved_RowsWithOriginalDate_AreStillFoundByIt
RecalculateOpenRounds_AddsDueField_KeepsAnswersAndCompletedRounds
```

- [ ] **Step 2: Run.** Expected: build fails.
- [ ] **Step 3: Implement.** `UsesFrequencies` is the first call in every other method. Read `Compliances`, exceptions, cases and left-out fields once per call, not per field. The frequency in force is the latest `FieldVersion` with `UpdatedAt` before the original date at 00:00 UTC, otherwise the first version. A round has a field only if the field isn't left out for its case and was created before the case; otherwise a field added later would look as if earlier rounds had it. "Will be created" uses the catch-up's own limits: from 2026-09-17, not a day it leaves alone, or today and later.
  - **The cycle:** `CycleStart` and `Shift` are `FieldCycleStartDate` and `FieldCycleShift` while `FieldCycleForStartDate` is the same date as the task's start date, otherwise the task's start date and 0. `TaskStart` and `RepeatType` come from the planning.
  - **Fields of a round:** go through the counted rounds in order of original date, from the earlier of `CycleStart` and the first round. A round with a case has the fields its case has. For a round without one, apply `IsDue`, using the rounds before it and the frequency in force on its own date.
  - **A task that stops using frequencies** can still have rows with `OriginalDate`. How a round is found therefore depends on its row, not on `UsesFrequencies`: a row with `OriginalDate` is always matched by it, also in the catch-up, when creating rounds and in the week view. `UsesFrequencies` decides only whether fields are left out and whether `OriginalDate` is written on new rows.
  - **A row's original date** is `OriginalDate`. When that is null (made before the task had frequencies) it is the original date of the round moved onto its `Deadline`, if there is one and no row has that original date; otherwise its `Deadline`.
- [ ] **Step 4: Run.** Expected: PASS.
- [ ] **Step 5: Commit** `feat: find the rounds that already have a field`.

### Task 6: Create rounds with only the fields due

**Files:**
- Modify: `SVC/EventDeployService/EventDeployService.cs` (constructor; `DeployForRotationAsync` after the case is created and before `EnsureComplianceRowAsync`; `SwapCaseEformAsync` after the null check on `newCaseId`), `SVC/EventDeployService/IEventDeployService.cs`, `SVC/PastOccurrenceCatchUp/PastOccurrenceCatchUpService.cs`, `CalendarPastSeriesBackfillService.cs` (~202)
- Test: `INT/FieldFrequencyDeployTests.cs`, `INT/FieldFrequencyBaselineWithServiceTests.cs` (two classes, see Step 4)

**Interfaces:**
- Consumes: `IRoundFieldsService`
- Produces: `EventDeployService(..., IWorkerTagMembershipService? = null, IRoundFieldsService? roundFieldsService = null)`; `EnsureComplianceForOccurrenceAsync(AreaRulePlanning, DateTime deadline, int sdkSiteId, CancellationToken = default, DateTime? originalDate = null)`. `deadline` is the day shown.

- [ ] **Step 1: Write the failing tests**

```csharp
Deploy_From("app window" | "on demand" | "catch-up" | "backfill")_LeavesOutFieldsNotDue
Deploy_NoFrequencies_WritesNoCaseExcludedFieldRows
Deploy_SecondWorker_GetsSameFieldsAfterFrequencyChange
Deploy_TwoWorkersAtOnce_BothCasesHaveSameFields
Deploy_WorkerAddedLater_GetsSameFieldsAsTheRound
SwapEform_AppliesFrequenciesOfNewForm
Deploy_MovedRound_FromEveryPath_WritesOneRow               // Tue 12 -> Fri 15: one row, Deadline 15, OriginalDate 12
CatchUp_MovedRound_AfterItWas("opened" | "completed" | "listed by the app")_AddsNothing  // two passes, one SDK case
CatchUp_RoundMovedToTodayOrLater_IsNotCreatedYet
("Open" | "CatchUp")_RowFromBeforeTheFrequency_IsUsed_AndGetsItsOriginalDate
SwapEform_CaseOfUnknownRound_GetsWholeForm
Deploy_DayTakenByAnotherRound_LogsErrorAndCreatesNothing
CatchUp_FrequencyRemovedAfterAMove_AddsNothing
PairedCaseWithoutCompliance_IsNotListedInAppOrCalendar
Deploy_RoundWithNoFieldsDue_IsCreatedEmpty_AndLogsWarning
```

- [ ] **Step 2: Run.** Expected: FAIL.
- [ ] **Step 3: Implement.**
  - When `UsesFrequencies`, `EventDeployService` finds the round's original date (the argument, otherwise `ToOriginalDate`) and then its row with `FindRow`. It writes `Deadline` = the day shown and `OriginalDate`, also on a row from before.
  - The catch-up and the past-series backfill walk the pattern's dates. For tasks with frequencies they pass the day shown as `deadline` and the pattern's date as `originalDate`. For other tasks they make the same call as today, without the argument, because the recorded tests and mocks expect it.
  - The database allows one row per task and `Deadline`, in any state. If the day shown is taken by another round's row, log an error and create nothing. It can only happen after a whole series was changed, since single moves onto such a day are refused (Task 7).
  - `SwapCaseEformAsync` is also called for cases without a `Compliance` row, with today as date. Their round is unknown: they get the whole form, with a log line.
  - If the round already has another worker's case on the same form, copy its left-out fields instead of working them out.
  - The catch-up creates a moved round when the day it was moved to is before today, and leaves alone every round for which `FindRow` finds a row.
- [ ] **Step 4: Run every recorded test with the service too.** Add two classes that inherit `FieldFrequencyBaselineTests` and `FieldFrequencyReportBaselineTests` and register the real `IRoundFieldsService` by overriding `AddServices`. Every recorded test then runs twice, unedited: without the service and with it. This proves that nothing changes for tasks without a frequency. Never run `FIELD_FREQUENCY_REWRITE_RECORDINGS=1` on these classes: they share the recordings and would turn the new result into the baseline.
- [ ] **Step 5: Run** the baseline run plus `EventDeployServiceTest`, `EventDeployServiceEformRepairTests` and `PastOccurrenceCatchUpServiceTests`. Expected: PASS, none edited.
- [ ] **Step 6: Commit** `feat: create rounds with only the fields due`.

### Task 7: Moving, deleting, pausing and changing the start date

**Files:**
- Modify: `SVC/BackendConfigurationCalendarService/BackendConfigurationCalendarService.cs` (constructor, optional `IRoundFieldsService?`; `GetTasksForWeek`, the pass that adds rounds moved into the week, ~1019; `UpdateTaskThisOccurrence` 2541; `UpdateTaskThisAndFollowing` 2719; `DeleteTask` 3141; `IsTaskOccurrenceCompleted` 3600; `ResizeTask` ~4402; `MoveTask` 3979), `SVC/BackendConfigurationCompliancesService/BackendConfigurationCompliancesService.cs` (`Delete`, ~1002: deleting a completed round writes the same deleted exception), `PN/BackendConfiguration.Pn/Resources/localization.json`
- Modify, finding a round by its original date: in the calendar service `TaskTrackerListAsync`, `RelocateNonCompletedComplianceRowsToNewPattern` (~3759), `ExcludeDeletedCompletedLogMarkers` (~3478), `ToggleComplete`, `PrepareComplete`, `ResolveEffectiveTaskDateAsync`; `BackendConfigurationComplianceReportService.cs` (~767, ~879, ~1258); `CalendarOccurrenceRetractionService.cs` (~247); `CalendarMonthlyReanchorRepairService.cs` (~938)
- Test: `INT/FieldFrequencyMoveTests.cs`

**Interfaces:**
- Consumes: `IRoundFieldsService`
- Produces: localization key `AnotherRoundOfThisTaskIsAlreadyOnThatDay`

- [ ] **Step 1: Write the failing tests**

```csharp
MoveOne_KeepsFields_AndNextRoundIsUnchanged               // Fri 5 Feb -> Wed 10 Feb, 12 Feb weekly only
MoveOne_IntoNextWeek_EachRoundIsShownOnce("before" | "after opening" | "after completing")  // calendar, app list, tracker, report
MoveOne_IntoNextWeek_OpenedFromItsTile_AddsNoSecondRow
MoveOne_Twice_AndBackToItsOwnDay_KeepsOneRow              // Deadline follows, OriginalDate stays
MoveOne_OpenedThenCompleted_IsDoneOnTheDayShown           // calendar and app; week view and report
MoveOne_ToAComingDay_IsNotOverdueAnywhere                 // tracker, compliance list, dashboard, property status
MoveOne_OntoADayOfAnotherRound_IsRefused_NothingWritten("shown there" | "moved away from there" | "deleted or completed there")
MoveOne_NoFrequencies_AsBaseline
EditMovedRound_("only the time" | "resize" | "delete")_ChangesThatRoundOnly   // one exception, one tile
MoveFollowing_("15 Apr -> 3 May" | "15 Apr -> 30 Mar")_MovedRoundKeepsItsFields  // task every 3 months from 15 Jan, 3-month field
MoveFollowing_FromAMovedRound_MovesItsRow_AndLeavesNoTileOnTheOldDay
MoveFollowing_SavesStart_Shift_AndTheStartTheyWereSavedFor // MoveTask, and UpdateTask with a new date or only a new pattern
MoveFollowing_NoFrequencies_LeavesCycleColumnsNull
MoveFollowing_FromFirstRound_StartsCycleOver
MoveFollowing_Twice_KeepsTheFirstStart_AndAddsTheShifts
MoveFollowing_OntoADayWithAnotherRow_IsRefused_NothingWritten
DeleteFollowing_And_MoveFollowing_LeaveAnEarlierRoundThatWasMovedLater
MoveOne_IntoNextMonth_Completed_NextMonthsOwnRoundIsStillShown  // calendar and report
MoveOne_WithNewTime_IsDoneAtThatTime
DeleteMovedRound_IsGoneFrom("calendar" | "app" | "tracker" | "report")
DeleteCompletedMovedRound_StaysDeletedAfterASeriesEdit
ChangeSeries_("all" | "pattern only")_OpenRowsGetTheirNewOriginalDate_NoSecondTile
MoveAll_AndWizardNewStartDate_StartCycleOver              // all fields due on the new date
WizardSave_WithoutChanges_AfterMoveFollowing_KeepsCycle
DeleteRound_NextOpenRoundGainsItsFields
DeleteRound_LaterRoundsCompleted_NextNewRoundGetsItsFields
DeleteCompletedRoundFromTheLog_NextOpenRoundGainsItsFields
OpenRoundGainsField_AnswersSentBeforehandAreKept
PauseAndResume_("same start" | "new start")_FieldsJoinNextRound
```

- [ ] **Step 2: Run.** Expected: FAIL.
- [ ] **Step 3: Implement**, for tasks with frequencies only:
  - **Week view:** match rows to rounds by original date (`FindRow`'s rule, batched), both for rounds of the pattern and for rounds moved into the week. A round with a row is shown once, as that row, with the time and other changes from its own exception. The rules that show one round per week, month or year (`complianceWeekSet`, `completedPeriodSet`, and the same in the compliance report's planned rounds) count a row in the period of its original date. Resolve `UsesFrequencies` once per call for all the week's tasks, so other tasks cost at most one extra query.
  - **Client dates:** convert the date sent with `ToOriginalDate` before any lookup in `UpdateTask`, `MoveTask`, `ResizeTask`, `DeleteTask` and the check for a completed round.
  - **Moving one round** also sets its open row's `Deadline` to the new day and fills `OriginalDate`. It is refused when the new day belongs to another round of the task: one is shown there, the pattern has one there (even if moved away or deleted), a row in any state has that `Deadline`, or a row or exception of another round has it as original date. A round can always go back to its own day, unless another row has that `Deadline`. Check before anything is written; `UpdateTaskThisOccurrence` writes the exception first today.
  - **"This and following"** (`MoveTask`, and both the date and the `patternOnlyChange` branch of `UpdateTaskThisAndFollowing`) writes the three cycle columns before it overwrites the start date: the cycle start in force, the shift so far plus the months or Monday weeks between the moved round's original and new date, and the new start date. Not when the first round is the one moved, as that starts the cycle over. The cut-off and "is this the first round" use the round's original date. The round's row gets the new date as both `Deadline` and `OriginalDate`, and its own single-move exception is removed. It is refused with the same message, before anything is written, when another round's row in any state has the new day as `Deadline`.
  - **Recalculate** (`RecalculateOpenRounds`) after every delete of a round, including from the log, and after "this and following". After a new start date for the whole series, recalculate the open rounds from that date on, as all fields are due there. Rounds only gain fields.
- [ ] **Step 4: Run** the baseline run and all classes matching `Calendar`, `TaskWizard` and `Compliances`. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: keep the field cycle when rounds are moved or deleted`.

### Task 8: The app and saving

**Files:**
- Modify: `SVC/GrpcServices/EventsGrpcService.cs` (constructor, optional `IRoundFieldsService?`; `LoadFieldsByTaskIdAsync` and its callers; empty values for number fields ~1687; values sent with completion ~1814; `SetFieldValue` ~3825; photo upload: `FindPictureFieldIdAsync` and `ValidateClientPictureFieldIdAsync`), `BackendConfigurationCalendarService.cs` (`ToggleComplete` 4588, `HasMandatoryFields` 5121)
- Test: `INT/FieldFrequencyAppTests.cs`, `INT/FieldFrequencySaveTests.cs`

**Interfaces:**
- Consumes: `Core.CaseExcludedFieldsRead`, `IRoundFieldsService.UsesFrequencies`
- Produces: `HasMandatoryFields(Core core, int checkListId, IReadOnlySet<int> excludedFieldIds)`

- [ ] **Step 1: Write the failing tests**

```csharp
ListEvents_TwoRoundsOfOneTask_EachHasItsOwnFieldsAndAnswers
ListEvents_And_GetEvent_LeftOutField_IsNotSent            // not as a default value either
ListEvents_RoundWithNoFieldsDue_IsListed                  // not filtered out as "not deployed"
UploadPhoto_WithoutFieldId_SkipsLeftOutPictureField
UploadPhoto_ToLeftOutPictureField_SucceedsWithoutAttaching
CompleteEvent_LeftOutNumberField_GetsNoEmptyValue
CompleteEvent_ValueForLeftOutField_IsIgnoredAndSucceeds
SetFieldValue_LeftOutField_SucceedsWithoutWriting         // also when the same request is sent again
SetFieldValue_UnknownField_StillReturnsNotFound
ToggleComplete_OnlyRequiredFieldLeftOut_CompletesInPlace
ToggleComplete_LeftOutGroupWithRequiredChild_CompletesInPlace
ToggleComplete_RequiredFieldDue_StillOpensForm
WebSave_LeftOutFields_GetNoValues
```

- [ ] **Step 2: Run.** Expected: FAIL.
- [ ] **Step 3: Implement.**
  - **List:** `LoadFieldsByTaskIdAsync` gives every round of a task the first round's fields and answers. For tasks with frequencies, load them per round (its SDK case). Tasks without keep today's answer, so `ListEvents_Response.json` stays as it is.
  - **Saving:** a left-out field has no value row, so check for left-out fields before the check that answers "not found", and also where a repeated request is answered from its request id. Log each ignored value with case and field id, without the value.
- [ ] **Step 4: Run** the baseline run and all classes matching `EventsGrpc` and `CalendarComplete`. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: the app and saving skip fields that are not due`.

### Task 9: Reports

Report v1 (`GenerateReport`, ~504) has its own branch for a field without a stored answer, which shows "". P0's recordings don't reach it, so it gets its own test here.

**Files:**
- Modify: `SVC/BackendConfigurationComplianceReportService/ComplianceReportEformProjector.cs` (`LoadAnswers` 331), the export's `AnswerCell` in `ComplianceExportDocumentBuilder` (~600), `SVC/BackendConfigurationReportService/BackendConfigurationReportService.cs` (~485 and ~965), the Angular `compliance-report-sections.ts` (~265), where a checkbox cell accepts only `checked` and `unchecked`
- Test: `INT/FieldFrequencyReportTests.cs`, the existing Jest spec beside `compliance-report-sections.ts` (add only)

- [ ] **Step 1: Write the failing tests**

```csharp
ComplianceReport_LeftOutField_ShowsIkkeIDenneRunde        // text, number and checkbox columns
ComplianceReport_DueButUnanswered_LooksAsToday
OldReport_LeftOutField_KeepsColumnsAligned                // GenerateReport and GenerateReportV2
OldReport_V1_LeftOutFieldWithoutValueRow_ShowsIkkeIDenneRunde
Exports_LeftOutCheckbox_ShowsIkkeIDenneRunde              // PDF, CSV, Word, Excel
Reports_NoFrequencies_AreIdentical                        // recorded result
```
```ts
it('shows the text instead of an unticked box for a field that was not due')
it('still shows a box for checked and unchecked')
```

- [ ] **Step 2: Run** the class and `npx jest compliance-report-sections`. Expected: FAIL.
- [ ] **Step 3: Implement.** Read left-out fields once per report with `CaseExcludedFieldsRead`, not per row.
- [ ] **Step 4: Run** the baseline run and all classes matching `Report`. Expected: PASS, none edited.
- [ ] **Step 5: Commit** `feat: show in reports which fields were not due`.

### Task 10: Check the whole before release

- [ ] **Step 1: Run all unit and integration tests in the plugin.** Expected: PASS. Compare the number of existing tests with stable: none removed or edited.
- [ ] **Step 2: Background service.** Repository `eform-service-backendconfiguration-plugin`, own worktree, branch `feat/field-frequency` and pull request: use the new packages. Its tests, with those recorded in P0, pass unedited. Add tests that its emails and reminders are the same for a task with left-out fields, and that a round moved to a coming day is not in the overdue part of the Monday email.
- [ ] **Step 3: App.** Repository `/home/rene/AndroidStudio/flutter-eform`: tests only, with a recorded form without the left-out fields, including an answer given offline. The app itself is not changed.
- [ ] **Step 4: Try it with the app version in the stores against a local server.** One round with and one without the monthly fields, one filled in late, and one task without frequencies.
- [ ] **Step 5: Hosts.** List every host that opens forms and its SDK version, starting with `eform-angular-frontend` and `eform-debian-service`. The plugin runs inside the host, so check which SDK version is loaded there: with an older one the new `Core` methods don't exist, and every task could fail, not only those with frequencies. If a host needs the new version, that is its own pull request, deployed before the plugin.
- [ ] **Step 6: Report to the user** what was run, with counts and the list of hosts, and ask before releasing. Order: SDK, base, hosts, background service plugin, this plugin. No field may get a frequency until all of them run the new version.
