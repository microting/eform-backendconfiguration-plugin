# Field frequency: design (Compliance part 1 of 5)

Date: 2026-12-13
Status: approved 2026-12-13. Revised 2026-12-14 after a second review against the code, see the last section

## Intent

The new Compliance module needs controls where each field has its own frequency: one control
contains fields for every week, every month and every 3 months, and the worker gets one task with
only the fields due that day. The template itself has no frequency.

We add this to the existing forms and calendar tasks instead of building a second engine. A field
without a frequency means "always", so every existing form and task works exactly as before, and the
app already in the stores works without an update: it shows whatever fields the server sends.

The five parts, each with its own design: **1. field frequency (this document)**, 2. templates
("Skabeloner"), 3. control sets and rollout to properties, tanks and sections, 4. status, office
registration and reports, 5. the show-only calendar.

## Goals

1. A field can have a frequency, and a round contains only the fields due on its date.
2. The app, the web form and saving all agree on which fields a round has.
3. A round keeps its fields: opened weeks late, or after a frequency was changed. The only exception is
   that an open round can gain a field that would otherwise be lost.
4. Existing customers see no change in forms, tasks, calendar or reports.

## Non-goals

- Any screen for setting a frequency (part 2). In part 1 it is set by tests and directly in a test
  database.
- Working out how often a task must come from its fields (part 3). In part 1 the task's repeat rule is
  set in the calendar as today.
- Menu entry, control sets, facilities, show-only calendar, answer conditions.
- Cloud deploy. It is deprecated; its existing code is left alone.

**It has failed if** a customer without frequencies can see any difference, if a check silently goes
missing, or if an old report changes because a template was edited.

**No existing tenant may notice anything, at any step.** New behaviour runs only for a task whose form
has a field with a frequency. Every other task takes the code path it takes today, including its known
faults.

The switch per tenant in the roadmap comes with the first screen (part 2). Until then there is nothing
to switch on.

## Rules

Decided in the conversation unless marked *(my call)*.

| Topic | Rule |
|---|---|
| First round | The start date is the first day due, with all fields |
| Later rounds | A field is due again by its own frequency, counted from the start date |
| Months | 1, 3, 6 and 12 months mean the same weekday in the month as the start date, e.g. "1st Friday". If the month has no 5th, the last one |
| Task that repeats by month or year | Whole calendar months are counted, so its fields follow the round, whatever day of the month it is on, so a 12-month field on a yearly task is always in that year's round *(my call)* |
| Field date without a round | The field joins the next round |
| Tasks where frequencies work | Tasks with compliance turned on, on tenants that run without cloud deploy. Others get the whole form: with compliance off a missed round is hidden, so its fields would be lost *(my call)* |
| Missed round | Stays open and overdue on its own date, with its own fields. It can be filled in later |
| Not filled in, or filled in late | The cycle does not move. Missed 2 Apr and done 20 Apr: next is still 2 Jul |
| One round moved | Its fields go with it. The original date decides which fields are due |
| Frequency changed | Applies to rounds dated after the day it was saved. Earlier rounds keep the old frequency, even if created later. Choosing another date is not possible *(my call)* |
| "This and following" moved | The field cycle still counts from the original start date, but follows the new weekday: "1st Friday" becomes "1st Monday". The moved round keeps its fields, also when it crosses a month or week boundary: the cycle moves along. One exception: on a task that repeats by day or week, a month field can wait for the next round, as when its date has no round. If the first round is the one moved, it counts as a changed start date *(my call)* |
| Start date changed for the whole series | The cycle starts over: all fields are due on the new start date *(my call)* |
| Round already created when a frequency is changed | Keeps the fields it was created with *(my call)* |
| One round moved onto a day with another round of the same task | Refused, but only for tasks whose fields have a frequency. It applies to every day the repeat rule has a round on, also if that round was moved away or deleted. The database holds one round per task and day, so one set of fields would be lost *(my call)* |
| One round deleted, or the task paused | Fields due in that time join the next round that exists, so a 12-month check isn't skipped for a year. If that round is already created and still open, it gains them. Today's pause withdraws the open rounds for good, while dates that passed during the pause are created as overdue on resume. Both stay so |
| Frequency "never" | The field is left out of every round, including the first *(my call)* |

Example, start Fri 1 Jan 2027, weekly task:

| Round | Weekly | Monthly | 3 months | 12 months |
|---|---|---|---|---|
| 1 Jan | yes | yes | yes | yes |
| 8 Jan | yes | | | |
| 5 Feb | yes | yes | | |
| 2 Apr | yes | yes | yes | |
| 7 Jan 2028 | yes | yes | yes | yes |

Example of joining: a task every 2 weeks from 1 Jan has rounds 29 Jan and 12 Feb. A monthly field is
due 5 Feb, so it is in the 12 Feb round.

## Approaches

| | A. Extend what we have (chosen) | B. One task per frequency | C. Separate module |
|---|---|---|---|
| How | Frequency on the SDK's fields, server sends only the fields due | Control split into one task and form per frequency | Own tables and own engine |
| For | One task for the worker, today's app works, engine reused | Shared code untouched | Fully isolated |
| Against | Shared code changes, rule must hold everywhere a form is used | Several tasks for one control on the same day, template split up | Builds calendar, overdue, moving and reports twice, needs a new app |

The user picked A on 2026-12-13.

## Design

### 0. First: check moving one round

Reading the code suggests two existing faults. Write a failing integration test for each before
building anything else. If a test proves the fault, the fix applies only to tasks whose fields have a frequency.
Other tasks keep today's behaviour, which a second test pins. Report a proven fault to the user, who
decides separately whether to fix it for everyone.

1. `PastOccurrenceCatchUpService.DaysToLeaveAloneAsync` skips existing and deleted dates but not
   moved ones. Moving Tue 12 to Fri 15 may create Tue 12 again as overdue.
2. `complianceWeekSet` in `BackendConfigurationCalendarService.GetTasksForWeek` shows one round per
   week for a weekly task. A round moved into the next week may hide that week's own round.

**Result (14 December):** moving a round does neither by itself. Both faults appear when the moved round is
opened before the catch-up has run: its row is then written on the day it is shown, while everything else
looks for it on its original date.

For tasks with frequencies the row therefore stores both dates: the day the round is shown on and its
original date. Moving a round moves its row, and everything that looks for the round uses the original date.

### 1. Data

**eform-sdk** (`/home/rene/Documents/workspace/microting/eform-sdk`, migration there):

- `Field` and `FieldVersion`: `FrequencyUnit` (nullable: Week, Month, Never) and `FrequencyEvery`
  (nullable int). Null unit = always. The columns must be on `FieldVersion` with the same names,
  because `PnBase.MapVersion` copies by name and only logs when one is missing.
- New `CaseExcludedField` with its version table: `CaseId`, `FieldId`, unique together. It lists the
  fields that were *not* due for that case. No rows = the whole form.

Storing what is left out, not what is included, means no existing case needs any data, and an error
shows the worker too much instead of hiding a check.

**eform-backendconfiguration-base** (migration there):

- `AreaRulePlanning` and its version table: `FieldCycleStartDate` and `FieldCycleForStartDate` (both
  nullable). The first holds where the cycle started, the second the task's start date it was saved for.
  The cycle start applies only while the second still equals the task's start date. Otherwise the cycle
  starts on the task's start date.
- `FieldCycleShift` (nullable): how many months or weeks "this and following" has moved the rounds in total.
- `Compliance` and its version table: `OriginalDate` (nullable), filled only for tasks with frequencies.
- Only "this and following" writes the cycle columns (`MoveTask` and `UpdateTask` in
  `BackendConfigurationCalendarService`), because it overwrites the start date. Every other place that
  changes the start date, such as the wizard and the older area rule helper, then starts the cycle over
  without having to know about it. Tasks moved before this release count from the date they have now.

### 2. Which fields are due

One class in the backend-configuration plugin answers: given a task and a round's original date,
which fields are left out?

- It reuses the calendar engine's date code (`EnumerateOccurrences`, `NthWeekdayOfMonth`,
  `OrdinalWeekOf`). No second implementation of date rules.
- **The rule:** take the field's latest cycle date on or before this round. The field is due unless an
  earlier round, dated on or after that cycle date, already has it.
- All dates in the rule are original dates, never the dates rounds were moved to.
- An earlier round counts if it is open, overdue or completed, or will still be created by the catch-up.
  It doesn't count if it was deleted or withdrawn. These look alike in `Compliances`, where completing
  also removes the row, so they are told apart like this:

  | `Compliance` row | Deleted exception for the date | SDK case | Counts |
  |---|---|---|---|
  | Live | no | any | yes |
  | Removed | no | completed (status 100) | yes |
  | Removed | no | not completed | no, withdrawn |
  | None | no | none | only if the catch-up will create it |
  | Any | yes | any | no, deleted |

- After "this and following", the weekday is the new one and the week or ordinal is the original one.
  Rounds before the move come from `Compliances` and `CalendarOccurrenceExceptions`, since the old pattern
  is overwritten. A field can come once extra at the changeover; it is never lost.
- It uses the frequency in force at the start of the round's original date, read from
  `FieldVersions`. If the round is older than the field's first version, the first version is used.
- If no field in the form has a frequency it returns nothing at once, before any date work. The same when
  the task has compliance off or the tenant uses cloud deploy.

### 3. When it is decided

When the round's SDK case is created, and before the `Compliance` row makes it visible, in:

- `EventDeployService.DeployForRotationAsync` (app, on demand, catch-up and backfill)
- `EventDeployService.SwapCaseEformAsync` (the form on a task is changed)

From the app and calendar both get the date the round is *shown* on, and one lookup in
`CalendarOccurrenceExceptions` turns it into the original date. The row gets both. The
catch-up knows the original date already, so it passes both dates. Otherwise the lookup could pick the wrong round when
another round was moved onto that date.

`PairItemWithSiteHelper.Pair` is not included. It is called when workers are added or a task is
reactivated, creates a case with no round date and no `Compliance` row, and uses the older creation
call. The app and calendar take their case from the `Compliance` row, so it isn't listed. A test must show
this for a task with frequencies.

A second worker's case for a round that already has one copies that case's left-out fields, so both
workers get the same form even if a frequency was changed in between.

Rounds are created days ahead, so a later round may already exist when one is deleted or the series is
moved. The task's open rounds are then worked out again. They can only gain fields, never lose any, so
answers already given are kept and no check disappears.

If it cannot be worked out, log an error and create the round with the whole form.

### 4. Reading and saving

**Reading:** `SqlController.CheckRead` (both overloads), used by `Core.CaseRead`, leaves out the fields listed for the
case. App, change sync, older app service, web form and the host's case pages all read through it and
need no change. If a field group is left out, so are its fields. A group or page with nothing left is
left out too.

**One exception:** `HasMandatoryFields` in `BackendConfigurationCalendarService` reads the template, not
the case, to decide if a task can be completed straight from the calendar. It must skip left-out fields,
or a required field that isn't due forces the form open.

**Saving:**

- `CompleteEvent` writes an empty value into unanswered number fields. It must skip left-out fields.
- `SetFieldValue` and the values in `CompleteEvent` ignore a left-out field, log it and report success,
  so nothing gets stuck in the app's queue.
- The web save only sends the fields it was given. A test must show this holds.

**A round with no fields due** can only happen until part 3 sets the repeat rule from the fields. Part 1
shows the round without fields and logs a warning.

### 5. Reports

Reports read `FieldValues` directly, so they must ask the SDK which fields were left out. Where a
column belongs to a left-out field, the cell shows "Ikke i denne runde" instead of looking unanswered
or unticked. *(Wording is my call.)* This covers `ComplianceReportEformProjector`,
`BackendConfigurationReportService` and the Word and Excel exports they feed. Percentages count
rounds, not fields, and do not change.

`FieldValueReadList` and `CaseUpdateFieldValues` in the SDK also read answers directly. They find no answer
for a left-out field, as for any unanswered field today, and are not changed.

Reports still show today's field names for old answers. That is how it works now and belongs to part 4.

## Order and release

0. Moving one round: tests (plugin, separate pull request). Any fix comes in step 3, for tasks with
   frequencies only
1. SDK: columns, `CaseExcludedField`, reading; release the package
2. Base: the cycle columns and the original date; release the package
3. Plugin: which fields are due, creating rounds, saving
4. Plugin: reports

No field may get a frequency until every host that opens forms, including the background services, runs the
new SDK package. A host on the old one works, but would show the whole form.

The app is not changed. Nothing is visible to customers when this is released, since no field has a
frequency.

## Tests

- **No change:** with no frequencies, forms from `CaseRead`, app responses and reports are identical
  before and after, and no `CaseExcludedField` rows are written. Moving a round behaves as today.
- **Dates:** both examples above; start on the 29th to 31st; daily, 2-weekly and monthly tasks; New Year.
- **Which rounds count:** every row of the table in section 2; a round deleted when later ones are open, and
  when later ones are completed; pause and resume, with the same and a new start date; compliance off;
  cloud deploy on.
- **History:** frequency changed after a missed round, which is then created by the catch-up; late
  completion does not move the cycle.
- **Moving:** one round within and across weeks, also when missed and never opened; a refused
  move; "this and following" forward and backward; start date changed in the calendar and in the wizard;
  wizard saved without changes after "this and following".
- **Creating:** every path in section 3, with two workers on the same round; workers added later.
- **Saving:** a required left-out field does not block in the app, web form or calendar; number fields; a value sent for a left-out field.
- **App:** one run with the current app against a local server: a round with and one without the
  monthly fields, one filled in late.

## Left to the builder

Class and method names, how lookups are batched, whether the frequency is an enum or constants in the
SDK, test layout, and the exact SDK methods for writing and reading left-out fields.

## Changed after approval

- 2026-12-13: new behaviour, including any fix for moving a round, only runs for tasks with frequencies.
- 2026-12-14: the rule looks at each field instead of only the previous round. Deleting a round could
  otherwise lose a check when the next round was already created.
- 2026-12-14: an open round can gain fields.
- 2026-12-14: frequencies work only with compliance on and without cloud deploy.
- 2026-12-14: a second column on the task, so that every way of changing the start date is handled.
- 2026-12-14: a round's row stores its original date beside the day it is shown on, for tasks with
  frequencies. This prevents the double rounds found in the safety net tests. Keeping the row on the original
  date instead was considered and dropped: moved rounds would be overdue too early in emails and on the dashboard.
- 2026-12-14: one round can't be moved onto any day of the repeat rule, even if that day's own round was moved or
  deleted.
- 2026-12-14: "this and following" also stores how far the rounds were moved. Otherwise a 3-month field was
  skipped for a whole period when its round was moved back over the end of a month.
- 2026-12-14: on tasks that repeat by month or year, a field's months are counted as whole calendar months, so
  the field always follows the round, whatever day of the month it is on.
