# E2E: compliance rows from backdated series under skipCloudDeploy

Date: 2026-11-30 · Issue: #1531 (first consumer) · Status: draft

## Intent

The Playwright suite cannot produce a compliance row in the past. The calendar
refuses a past `StartDate`, no API backdates an occurrence, and CI runs none of the
background services that create rows as time passes. So the suite cannot reach
overdue rows, non-null compliance percentages, pill bands, done-late, or a
deleted property that still has history (#1531). The specs say so in their
headers (`s/compliance-overview.spec.ts`).

In production the rows come from the plugin itself. Every tenant now runs with the
SDK setting `skipCloudDeploy=true`; tenants with it set to `false` are no longer
deployed. A list read (compliance report, task tracker, compliances list, gRPC
events) calls `PastOccurrenceCatchUpService.CatchUpAsync`. That method creates a
Compliance row and an SDK case for every past occurrence of every eligible series,
through `EventDeployService.EnsureComplianceForOccurrenceAsync`.

The design: **move the task back in time instead of the clock forward.** A spec
creates its task through the UI as today and moves the series' start date into the
past. The production code then writes the rows.

**Revision found while planning (2026-11-30): no SQL is needed at all.** The task
list's batch action **"Skift startdato"** (#1122, `POST task-list/change-start-date`)
re-anchors a series into the past and backfills every overdue occurrence through
the same `EnsureComplianceForOccurrenceAsync`.
`i/task-list-eform-change-overdue-compliance.spec.ts` already does this
(`TaskListPage.pickPastStartDate(monthsBack)`). Specs use that UI action as their
"backdate"; the catch-up on list reads runs on top and is idempotent.

Completing an occurrence goes through the Detaljer complete dialog. The calendar's
default eForm has mandatory fields, which is why `p/calendar-complete.spec.ts`
X03 is parked. So the fixture creates its own eForm from core's `XMLForEform`,
which has no mandatory fields (`MyEformsPage.createNewEform`), and switches the
task to it with "Skift eForm".

## Goals

- The whole Playwright suite runs with `skipCloudDeploy=true`, as production does.
- A reusable helper that backdates a series a spec created, so any spec can get
  real past occurrences from production code.
- New specs for:
  1. **#1531**: a deleted property, with overdue and completed history, is absent
     from Oversigt, Detaljer and Rapport, and from the property filter.
  2. **Overdue rows**: a backdated weekly task lists its missed occurrences as
     overdue in Detaljer and counts them in Oversigt.
  3. **Percentage and pill bands**: completing some of them gives a non-null
     percentage and the matching band.
  4. **Done-late**: a completed occurrence whose done date is set through the
     Detaljer dialog's done-date edit (#1370) is placed by its done date.

## Non-goals

- A server-side or test-controlled clock (approach B below).
- Running the items-planning / backend-configuration background services in CI.
- Coverage of `skipCloudDeploy=false`, which is no longer deployed.
- Rewriting existing specs that already pass, apart from those the setting change
  breaks.

## Anti-goals

- Rows written straight into `Compliances` / SDK `Cases` by SQL. The point is that
  production code creates them, and the UI only moves a date.
- Retries, sleeps or unbounded waits (CLAUDE.md "Playwright tests fail fast"). The
  catch-up is awaited inside the list request, so the response is the condition to
  wait for.
- Production code or test-only endpoints added just to make this testable.

## Approaches

| | Approach | Trade-off |
|---|---|---|
| **A (chosen)** | Backdate the series ("Skift startdato" in the UI; SQL was the first idea); production code creates the rows. | Small. Exercises the real creation path end to end, with no SQL. |
| B | Injectable server clock moved by a CI-only endpoint. | True "time moves on", but `DateTime.UtcNow` spans plugin, SDK and items-planning, so this is a multi-repo refactor plus a test endpoint in the production build. |
| C | SQL-seed finished Compliance/Case rows. | Any state, fast. But it bypasses the code under test, and seeds drift from what production writes. |

The owner picked A. It is also the production route now that every tenant skips
cloud deploy.

## Decided

- **Two PRs, in this order.**
  - **PR 1:** turn `skipCloudDeploy=true` on for every shard and fix what turns red.
  - **PR 2:** add the shared fixture (property, worker, simple eForm, weekly task,
    backdated through the UI) and the four scenario specs.
  - Keeping them apart means a failure from the global switch is never confused
    with one from the new specs.
- **PR #1533 (the #1531 fix) merges on its own** once CI is green; its Playwright
  coverage arrives in PR 2.
- The setting is switched in CI, in `.github/workflows/dotnet-core-pr.yml` and
  `dotnet-core-master.yml`, beside the existing "Change rabbitmq hostname" step:
  `update 420_SDK.Settings set Value = "true" where Name = "skipCloudDeploy"`, for
  every shard (both the non-`a` and the `a` branch).
- `r/property-workers-customer-otp-column.spec.ts` asserts the `false` premise
  today. It flips to asserting that the column is hidden.
- Done-late uses the existing done-date edit in the Detaljer dialog, not SQL.
- **A real product bug exposed by PR 1's switch** (owner, 2026-11-30):
  - a bug in **this plugin** is fixed inside PR 1;
  - a bug whose fix lives in **another repo** (items-planning, SDK, frontend) gets
    its spec parked with `test.fixme`, a link to a new issue and a comment saying
    why, so PR 1 can merge;
  - every parked spec is listed in the PR description, never parked silently.
  - Test bugs are fixed, never parked. With the switch on, every list read runs the
    catch-up, so counts asserted by existing specs (old SQL seeds, shard `a`'s dump)
    can change legitimately.
- Shard `a` reloads `420_SDK` from a dump, so its `UPDATE` runs after the dump
  loads, not before (builder's call).
- Occurrences are completed through the UI (`prepare-complete` and saving the
  eForm), the route existing specs already use, not through SQL (builder's call).
- Each spec backdates its series before its first list read for that property, so
  the catch-up throttle never hides a run (builder's call).

## How the catch-up decides what to create (constraints on the helper)

From `PastOccurrenceCatchUpService.CatchUpAsync` and
`CalendarPastSeriesBackfillService.PlanPastSeriesBackfillAsync`:

- It runs only when the SDK setting `skipCloudDeploy == "true"`.
- **Eligible series:**
  - the ARP is not removed, `Status`, `ComplianceEnabled`, `ItemPlanningId > 0`;
  - its items-planning `Planning` is not removed, `Enabled`, `IsLocked`,
    `!IsEditable`. The task wizard creates plannings that way.
- **Dates:**
  - The anchor is `Planning.StartDate.Date`.
  - Occurrences are created for dates `>= 2026-09-17` (`SkipCloudDeployGapStart`)
    and `< today`.
  - Days with an occurrence exception are skipped (`DaysToLeaveAloneAsync`).
- **Sites:** it creates one row per occurrence per assigned site (`plan.SiteIds`),
  so the task needs an assigned worker.
- **Throttle:** 10 minutes per property, in a static dictionary on the API process.
  A spec that creates its own property is never throttled on first read. A spec
  that needs a second catch-up for the same property within 10 minutes is not
  supported; design the spec so it does not need one.

## What is left to the builder

- How many months back to move the series: enough occurrences for each scenario,
  few enough that the synchronous backfill inside change-start-date stays fast.
  The anchor is `Planning.StartDate`, which "Skift startdato" sets.
- **Which shards the new specs go in.**
  - One new shard, or an existing light shard.
  - The specs must not share a property with any other spec, because of the throttle.
- How PR 1's fallout is classified: infrastructure vs. a spec depending on cloud
  deploy. Each real failure is fixed or reported, never retried or weakened.
- The band thresholds come from `compliance-overview.helper.ts`; seed counts that
  land clearly inside one band.
