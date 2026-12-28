# Show-only calendar: design (Compliance part 5 of 6)

Date: 2026-12-19
Status: approved

"Today" claims were checked against: this repository on `stable` at `099a30173` (part 3 merged; part 4 designed,
not built), eform-backendconfiguration-base at master `c68d079` (part 3's tables), eform-angular-frontend at stable
`edf15d060`, and eform-kanban-plugin at stable `1ff5979` (for its anonymous pages). Paths without a repository name
are in this repository, under `eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`. Angular paths
start at `eform-client/src/app/plugins/modules/backend-configuration-pn/`. Base paths are under
`Microting.EformBackendConfigurationBase/Infrastructure/Data/Entities/`.

## Intent

Each property gets one shared calendar of its controls. It shows what is due, when, and whether it was done. The
office chooses which control sets it shows. It can share the calendar with a link that opens without login, for an
inspector, an advisor or a buyer, and it can withdraw that link again.

The calendar has no dates of its own. It reads them from the same calculation that draws today's calendar, so the
two can never disagree. It shows only the control, the place, the date and the state. It never shows who did a
round, who is assigned, or what was answered.

Everything is behind part 2's per-tenant switch. With it off, nothing is different.

## Goals

1. **p5s1 (K1, K4).** The tab "Kalender" in "Compliance (ny)", and a read-only month and week view of one
   property's controls, built on `GetTasksForWeek`, with an answer type that holds only control, place, date and
   state.
2. **p5s2 (K2).** A link with a random code that opens the calendar without login and stops working when withdrawn.
3. **p5s3 (K3).** "Opsæt kalender": choose which control sets the calendar shows.

## Non-goals

- Editing anything from the calendar. It is show-only, also for administrators.
- Sub-controls per round (the mock's field names under a deadline). Part 1's per-round fields are not in the
  calendar model; the answer type can take a `fields` list later.
- Logbooks, eBoard tasks and non-control tasks. Only tasks a rollout made (part 3) are shown.
- A calendar across several properties. Roles.
- Any change to today's calendar, its endpoints, the mobile app or the gRPC services.

**It has failed if** a tenant with the switch off sees anything different; if a public answer contains a worker's
name, a user's name or an answer; if a withdrawn link still shows data, or answers differently from a link that never
existed; if the shared calendar shows a date the internal calendar does not; if a code can be guessed; or if a code
reaches a server log.

## Constraints

- The binding rule: no existing tenant may see any change in what they already use. Every new path checks
  `BackendConfigurationSettings:ComplianceModuleEnabled` first (`Services/ComplianceModule/ComplianceModuleSwitch.cs:18`).
- Migrations only in eform-backendconfiguration-base, only `CreateTable`/`CreateIndex`. No new column on any existing
  table. No SDK change.
- Existing tests are not edited. A recorded test that has to change is a stop.
- All projects on .NET 11. English identifiers, Danish UI text. Playwright follows this repository's `CLAUDE.md`.

## Today

| Topic | What the code does |
|---|---|
| Week calculation | `GetTasksForWeek` (`Services/BackendConfigurationCalendarService/BackendConfigurationCalendarService.cs:76`) takes one property and one week. It loads every live task, inactive ones too, to draw them dimmed (`:121-133`), the week's `Compliance` rows (`:194-222`), expands repeat rules (`:761-769`), and adds moved, orphan and compliance-row events (`:945-1437`). It writes nothing. The web month view makes six such calls, Monday to Sunday (`modules/calendar/components/calendar-container/calendar-container.component.ts:753-770`) |
| Dates and state | A done round sits on its done date (#1373, `:1336-1344`); a not-done round on its deadline or moved date (`:1349-1355`). `Completed` = SDK case `Status == 100` (`:1312-1314`). `TaskIsExpired` is also true for a retracted round, SDK case removed with `Status == 77` (`ComputeTaskIsExpired`, `:6826-6837`) |
| Names in the answer | `CalendarTaskResponseModel` carries `AssigneeIds`, `WorkerNames`, `WorkerTagNames`, `DoneByName` and case ids (`Infrastructure/Models/Calendar/CalendarTaskResponseModel.cs:19-108`), filled at `:875-877`, `:1375-1378`, `:1394-1396` |
| Language and filters | Without `LanguageId` it reads the logged-in user's language (`:89`); the gRPC path passes one (`Infrastructure/Models/Calendar/CalendarTaskRequestModel.cs:56-60`). `ShouldIncludeTask` has no planning filter (`:6846-6890`). Every event carries `PlanningId` (`:895`, `:1409`) |
| Controls | `ControlTaskLink` holds `ControlRolloutId`, `PropertyLocationId`, `Part`, `Generation`, `ItemPlanningId`, `State` (base `ControlTaskLink.cs:36-78`); a rollout belongs to one set. The shown state comes from `ControlEffectiveStateReader.Read` (`Services/CompliancePlanning/ControlEffectiveStateReader.cs:15-26`) |
| Module gate | Module controllers are admin-only with `ComplianceModuleFilter` (`Controllers/ComplianceModuleFilter.cs:14-25`). A reflection test fails if a controller under the `compliance-module` route is anonymous (`BackendConfiguration.Pn.Test/Controllers/ComplianceModuleControllersTests.cs:51-75`). Tabs at `modules/compliance-module/components/module-tabs/module-tabs.component.ts:8` |
| Public pages | The host routes `/p` to `PublicPluginsModule`, no guard (eform-angular-frontend `eform-client/src/app/app.routing.ts:133-139`); plugins insert at `// INSERT PUBLIC ROUTES HERE` (`eform-client/src/app/plugins/public-plugins.routing.ts:5`), as kanban's `testinginstallpn.sh:7-11` does. Kanban's public pages call their API through `HttpBackend` (eform-kanban-plugin `eform-client/src/app/plugins/modules/kanban-pn/public/kanban-accounts.service.ts:29-38`) |
| Brakes and codes | The host brakes only failed logins (eform-angular-frontend `eFormAPI/eFormAPI.Web/Hosting/Security/LoginRateLimit.cs:55-66`); its `ClientKey` walks `X-Forwarded-For` from the right under `TrustedProxies` and `ForwardLimit`, IPv6 per /64 (`:286-329`). There is no ASP.NET rate limiter. Kanban's invitation token is 32 bytes from `RandomNumberGenerator`, base64url (`Kanban.Pn/Infrastructure/Accounts/InvitationTokens.cs:11-16`) |
| Tenants | One API process per tenant, built from one connection string (`EformBackendConfigurationPlugin.cs:878-937`); the tenant is the host name the request reaches |

## Approaches

**Month from the week calculation (K1).** Chosen: a reader loops the unchanged `GetTasksForWeek` once per week, as
the web month view does, so the dates are the same by construction. Rejected: extracting a range core (touches the
most-edited method in the plugin and its 7-day window assumption, `:6495-6517`), and an own month calculation (a
second engine whose dates drift on moves, #1373 and #1375).

**Where the open endpoint lives (K2).** Chosen: an anonymous controller in this plugin; the code is looked up in the
tenant's own database on the host the link points to. Rejected: a central directory mapping codes to tenants (a new
service and new trust), and a static snapshot in storage (withdrawal is not instant, data goes stale).

## Design

### 1. Switch and gating

- Admin endpoints: a new `ComplianceSharedCalendarController` under the module route, admin-only with
  `ComplianceModuleFilter`. The tab "Kalender" sits after "Planlægning" and before "Status".
- Public endpoint: a separate `PublicSharedCalendarController`, `[AllowAnonymous]`, with the same filter. Its route is
  outside `compliance-module` *(our call: the reflection test above forbids an anonymous controller there)*.
- Switch turned off later *(our call)*: rows stay; every public request answers 404. Turned on again, live links work
  again.

### 2. Data

One migration per step, `CreateTable`/`CreateIndex` only, each table with its `...Versions` table and the `PnBase`
columns. Ids are loose keys.

- **p5s2 `AddSharedCalendarLinks`.** `SharedCalendarLinks`: `PropertyId` (index), `Code` (varchar 64, unique),
  `LanguageId`, `CreatedByUserId`, `ExpiresAt` (date, null), `RevokedAt` (null), `RevokedByUserId` (null).
- **p5s3 `AddSharedCalendarSets`.** `SharedCalendarSets`: `PropertyId`, `ControlSetId`, unique on both. Kept per
  property, not on the link, so "Nyt link" keeps the choice and the admin preview works without a link.
- **One rule for sets** *(our call)*: with no choice saved, all sets with a control on the property; otherwise
  only the chosen sets that still exist. A saved choice never widens to unchosen sets (with none left, nothing shows).
- **One live link per property** *(our call: the mock shows one)*. Create and withdraw run in one transaction that
  first locks the property's own row (`SELECT ... FROM Properties WHERE Id = @id FOR UPDATE`; a read, no schema
  change). Two parallel "Nyt link" are serialised and leave one live link.
- **Expiry** *(our call)*: `ExpiresAt` is optional, none by default.

### 3. The calendar reader (K1, K4)

`SharedCalendarReader.ReadAsync(propertyId, from, to, languageId)` is the only data source of both endpoints.

1. **Controls.** All `ControlTaskLinks` of the property, every generation, joined to their rollout's set and
   filtered to the effective sets. Map `ItemPlanningId` → link.
2. **Weeks.** For each Monday in the range, call `GetTasksForWeek` with the property, the week as `yyyy-MM-dd`, no
   board, tag or assignee filter, `ActionableOnly = false` and `LanguageId` set, so no user is read. The service is
   not changed.
3. **Filter.** Keep an event only when its `PlanningId` is in the map. A compliance-row event is kept, also for a
   closed or older generation, because past rounds are history *(our call)*. A planned event is kept only when
   `ControlEffectiveStateReader.Read` gives `Running` or `RunningOutside` *(our call: paused controls are left out,
   not dimmed)*.
4. **State, by the reader's own rule** *(our call)*, not `TaskIsExpired` as is: a retracted round (removed SDK case,
   `Status == 77`) is left out; `Completed` → `done` with `doneOn`; not done and dated before today → `missed`;
   otherwise `upcoming`. A moved round shows at its new date, as the calendar places it.
5. **Own points** show as their own entries *(our call)*.
6. **Map** field by field to the answer type (section 4). The calendar model is never serialised.

Dates are the calendar's *(our call)*: a done round is on the day it was done. The mock's legend line becomes
"Ikke udførte kontroller står på fristen, udførte på den dag, de blev udført."

### 4. Answer type (K4)

```json
{
  "property": "Ejendom A",
  "sets": [{"key": 1, "name": "Miljøtilsyn"}],
  "generatedAt": "2026-12-19T08:14:00Z",
  "from": "2026-11-30", "to": "2027-01-10",
  "entries": [
    {"date": "2026-12-03", "set": 1, "group": "Kontrolplan", "control": "Vandsystem",
     "place": "Stald 2", "state": "done", "doneOn": "2026-12-03"}
  ]
}
```

- New classes `SharedCalendarModel` and `SharedCalendarEntryModel`; the fields above are the allow-list.
- `group` = the template's top-level `ControlFolder` name; `place` = the `PropertyLocation` name, null for the whole
  property; `control` = the event's `Title`.
- `set` is a key local to the answer, not a database id *(our call)*. No task, planning, case, site, user or tag id,
  no description, attachments or times of day. Q9 allows whether a control is done; `doneOn` is a date only.

### 5. Codes and the public endpoint (K2)

**Code.** 32 bytes from `RandomNumberGenerator.GetBytes`, base64url without padding: 43 characters, 256 bits. Stored
as is, not hashed *(our call: the office must be able to copy the link again, as the mock's "Kopiér link" does; a
reader of the database already sees the calendar's data)*.

**Where the code travels** *(our call)*. Never in a URL path or query. The link is `<origin>/p/kalender#<code>`; the
fragment is not sent to any server, so access logs, proxies and Sentry never see it. The page reads the fragment and
sends the code in the header `X-Calendar-Code`. The URL is built in the browser; the API returns the code only, so
the request's Host header is not trusted. The controller never logs the header.

**Request checks**, in this order:

1. Switch (filter): off → 404.
2. Brake (below): over the limit → 429.
3. Code: must match `^[A-Za-z0-9_-]{43}$`, else 404 with no query.
4. Dates: `from` and `to` must match `yyyy-MM-dd` before they are parsed; `from` a Monday, `to` a Sunday, at most 42
   days; inside the browse window, 1 January of last year to 12 months after today *(our call: it bounds how much
   history a link holder sees; cheap to widen later)*. Else 400.
5. Lookup: one query on the unique index with `RevokedAt` null, `ExpiresAt` null or on or after today, the row not removed
   and its property live, all in one `WHERE`. Unknown, withdrawn, expired, deleted property: the same empty 404. No
   clean-up hook is needed for a deleted property.
6. Cache: the computed answer is kept 60 seconds per (property, language, range) *(our call)*, and evicted when the property's sets
   are saved. Withdraw and "Nyt link" need no eviction: the lookup runs before the cache, so a dead code never
   reaches it.
7. Reader with the link's property and language.

**Withdraw at once.** "Stop link" sets `RevokedAt`, `RevokedByUserId` and removes the row; the next request fails
step 5. "Nyt link" withdraws and creates in the transaction of section 2.

**Brake** *(our call)*. 10 requests a minute per client, in process. The key is the remote address after the host's
trusted walk: this plugin reads the host's `LoginRateLimit:TrustedProxies` and `LoginRateLimit:ForwardLimit` and
copies its `ClientKey` logic (a plugin does not reference the host assembly), IPv6 per /64. Keys live in a size-capped
dictionary that evicts the oldest entries. The limit is per pod.

**Header.** The JSON answer has `Cache-Control: no-store`.

### 6. The public page (K2)

`/p/kalender`, a standalone `SharedCalendarPublicModule` in the plugin's Angular tree, added at
`// INSERT PUBLIC ROUTES HERE` by `testinginstallpn.sh` and `testinginstallpn.py`. It calls the API through an
`HttpClient` built on `HttpBackend`, as kanban's public pages do *(our call)*: no host interceptor, no JWT, no login
redirect, no error toast, no Sentry breadcrumb. While shown, it adds `<meta name="robots" content="noindex">` and
`<meta name="referrer" content="no-referrer">`. As in `adm/kalender_offentlig.html`:

```
Ejendom A
Miljøtilsyn · frister for de kontroller, der kører · opdateret 19. dec. 2026
[<] [I dag] [>]  December 2026                  Vis: [✓ Miljøtilsyn] [Egen]         [Uge|Måned]
Man   Tir   Ons ...
 1     2     3
             ✓ Vandsystem
             ✓ Gyllebeholder – Tank 2
Forklaring: ✓ Udført  ! Ikke udført til fristen  ○ Kommende
```

- Month grid Monday to Sunday over six weeks; days outside the month greyed; today marked. "+ n mere" when a day
  holds more than fits; it opens that week.
- Week view: seven columns; each entry has its state ("Udført 3. dec.", "Ikke udført til fristen", "Kommende"), its
  set when there are several, and the control with its place.
- Sets as toggle chips, shown when the calendar has more than one set. Entries are coloured by set.
- Navigation stops at the browse window. A 404 or a missing fragment shows "Linket virker ikke. Linket er
  ufuldstændigt eller er blevet stoppet. Bed om et nyt link fra ejendommen."; 429 shows "For mange forsøg. Prøv igen
  om lidt."
- Texts in Danish and English from the plugin's i18n, picked by the link's language (the creator's at creation).

### 7. The tab "Kalender"

As in `adm/kontroller_kalendere.html`. Lead text: "Hver ejendom har én fælles kalender over frister for de
kontroller, der kører. Vælg, hvilke kontrolsæt den viser. Kalenderen kan deles med et link og ses uden login. Den
viser kun kontroller, frister og om de er udført, ingen navne."

| Ejendom | Kontrolsæt med kontroller, der kører | Vises i den fælles kalender | |
|---|---|---|---|
| Ejendom A · CHR 12345 | [Miljøtilsyn] [Egen] | [✓ Miljøtilsyn] | [Opsæt kalender] [Vis kalender] |

- Rows: properties with at least one control link; Miljøtilsyn first; "Ingen kører endnu" when nothing runs.
- "Vis kalender" opens the page component full screen, fed by the admin endpoint in the admin's language.
- Its top bar holds the link: "Del med link" with an optional "Slutdato" when there is none; else the URL read-only,
  its end date if any, "Kopiér link", "Nyt link" and "Stop link" (confirm: "Linket holder op med at virke med det
  samme."), and the note "Sådan ser alle med linket kalenderen – uden login."
- "Opsæt kalender" opens an inline panel with one checkbox per set on the property and "n kontroller kører". Saving
  replaces the property's rows in one transaction and says "Kalenderen for <ejendom> viser nu: <sæt>."

## API

Admin, under `api/backend-configuration-pn/compliance-module`, admin only, 404 while the switch is off:

| Method and path | Step | Does |
|---|---|---|
| `GET shared-calendars` | p5s1 | Tab rows: property, CHR, sets with running count, shown sets, link (code, created, expires) |
| `GET shared-calendars/{propertyId}?from=&to=` | p5s1 | Section 4's answer; dates checked as in section 5 |
| `POST shared-calendars/{propertyId}/link` | p5s2 | `{ "expiresAt": null }`; new link, withdrawing the live one; returns the code |
| `DELETE shared-calendars/{propertyId}/link` | p5s2 | Withdraw |
| `PUT shared-calendars/{propertyId}/sets` | p5s3 | `{ "controlSetIds": [..] }`, each a set with a control on the property |

Public: `GET api/backend-configuration-pn/public/shared-calendar?from=&to=` with header `X-Calendar-Code`; anonymous;
status codes as in section 5.

## Order and release

p5s1 is plugin and web only (no migration) and can ship alone. p5s2 adds `AddSharedCalendarLinks`, the codes, the
public controller, the brake, the cache, the link bar and the public module with its `testinginstallpn` lines; the
host needs nothing, `/p` exists. p5s3 adds `AddSharedCalendarSets`, the sets endpoint and "Opsæt kalender". Each base
migration is released before its plugin step; the release cascade follows. Only the pilot tenant has the switch on.

## Tests

### Baseline: switched-off tenants see no change

1. **Recorded calendar.** Before p5s1, record against a seeded Testcontainers database (random port, never 3306) the
   JSON of `GetTasksForWeek` for six weeks of a property with control and non-control tasks, both switch states, and
   of `ListEvents`. Every step reproduces it byte for byte. `BackendConfigurationCalendarService.cs` is in no part 5
   diff.
2. **No new queries.** Part 3's EF interceptor runs the existing suite with the switch off and fails on any statement
   naming a part 5 table.
3. **Switch off.** Every admin action and the public action answer 404. Playwright: no "Kalender" tab;
   `/p/kalender#<valid code>` shows "Linket virker ikke".
4. **Anonymous surface.** The only `[AllowAnonymous]` action part 5 adds is the public GET; the existing
   `ComplianceModuleControllersTests` pass unedited.

### Proofs per goal

- **Same dates (K1).** The reader's dates equal the internal calendar's for the same weeks, filtered to control
  plannings: weekly, monthly, nth-weekday, a moved round (at its new date), a done-late round (on its done date), a
  round done by another worker, a round on a week boundary.
- **States.** A retracted round (removed case, `Status == 77`) is in the internal calendar as expired and absent from
  the shared answer; a plain overdue round is `missed`; a paused control's planned rounds are absent, its past rounds
  present; own points are their own entries.
- **No names (K4).** Seed workers, a team and a completing worker with distinctive names; none appears in the
  serialised answer. A schema test asserts the answer's property names equal section 4's allow-list.
- **Withdraw (K2).** A link opens with no cookie or token. After `DELETE` the same request gives a 404 identical in
  body and headers to a never-created code of the same format, also within 60 seconds of a cached answer; an expired
  link and a deleted property give the same.
- **One live link.** Two parallel "Nyt link" for one property leave exactly one live row.
- **Code travel.** 1,000 codes are 43 characters, match the pattern and are distinct; a malformed code makes no query;
  a code in the path or query is not read; the request log holds no code; the page puts the code only after `#`.
  Jest: the page's service uses `HttpBackend`, sends `X-Calendar-Code`, and the meta tags are added and removed.
- **Brake.** The 11th request in a minute from one client gets 429, another client does not; a spoofed first
  `X-Forwarded-For` entry is ignored; two IPv6 addresses in one /64 share a key; the key table stays under its cap.
- **Dates.** `from=2026-13-01`, a non-Monday, 43 days, and a range outside the browse window each give 400 without a
  parse exception.
- **Sets (K3).** No rows = all sets; a saved choice limits the entries and evicts the cache; a deleted chosen set
  drops out, and a saved choice never widens to unchosen sets (with none left, nothing shows).

## Risks to existing tenants

| Risk | Mitigation |
|---|---|
| An anonymous route opens more than intended | Own controller outside the module route; reflection test; allow-listed answer with no ids |
| A worker's name leaks through a new calendar field later | The answer is copied field by field, never serialised from the calendar model; schema test |
| Six week calls per view load a tenant | 10 requests a minute per client; 60-second answer cache; only live links on switched-on tenants reach the reader |

## Gaps, rulings and open questions

### Gaps found in today's code

1. `GetTasksForWeek` has no planning filter (`:6846-6890`). Part 5 filters after the call, so the method stays as it
   is.

### Rulings

Each is marked *(our call)* where it is made: section 1 (public route outside the module, switch off later);
section 2 (one rule for sets, one live link under a property row lock, optional expiry); section 3 (history kept,
paused left out, the reader's own state rule, own points as entries, done on its done date); section 4 (answer-local
set keys); section 5 (code stored plain, code only in the fragment and a header, browse window, 60-second cache,
brake); section 6 (`HttpBackend`).

### Open questions

None.

## Decided by the maintainer

1. **Q9:** the shared calendar shows the control, the place, the date, and whether the control is done. No names of
   workers and no answers.
2. **Roles:** part 5 is admin-only to configure, like the rest of the module.
