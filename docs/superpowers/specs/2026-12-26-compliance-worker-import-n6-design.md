# Medarbejdere › Importér medarbejdere, CSV/XLSX dry run then commit (N6, phase 8g): design

Status: design for roadmap step N6, "Employee import CSV/XLSX: dry run, then commit; group optional; no SMS". Size L.
Deps: R9, R11, R13 (all merged on `stable`). Roadmap note: "M8: a missing group is a warning. X4: no welcome SMS. Dep
R13 added so import uses the shared assign service." It builds on:

- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`,
  section "Step N6 (8g)" and the rulings M8, X4, X5 and HIRE;
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-medarbejdere-r9-design.md`
  (Opret);
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-grupper-r11-design.md`
  ("Ny gruppe");
- `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-bulk-assign-r13-design.md`
  (the shared assign service).

The Skallen screens are the "Importér medarbejdere" dialog and the "Sådan skal filen se ud" / "Regler for nem import"
texts of `adm/medarbejdere.html` in René's copy "Skallen for M6 (kopi)". That copy predates M8 and X4; where it
differs from a ruling, the ruling wins and the section says so. Choices this spec makes on its own are marked
*(my call)*.

## Hard rule

- **No existing tenant sees a change.** Everything new sits under `api/backend-configuration-pn/compliance-module`, is
  admin only and answers 404 while the module is off (`ComplianceModuleFilter`). The only screen change is a new button
  and a new dialog on the new Medarbejdere view (route `workers`, behind `complianceModuleGuard`). The old Medarbejdere
  page, its endpoints and the CSV export are not touched.
- **No new save path.** Every imported worker is created by `ComplianceWorkersService.CreateAsync`, the R9 Opret path:
  `CreateDeviceUser`, then the R13 shared assign service (`IBackendConfigurationAssignmentWorkerService.Assign`), then
  the `WorkerProfile` with initials. The import does not write SDK, login, TimePlanning or `PropertyWorker` rows itself.
  So "commit equals N Opret calls" holds by construction.
- **No SMS (X4).** No "Send velkomst-sms" box, no sending code, no setting. The texts that mention the SMS are dropped.
- **No migration.** N6 adds no table or column.

## The file

Twelve columns, matched by the header in row 1: the order does not matter, case and surrounding spaces are ignored,
and an unknown column is ignored (Skallen "Regler for nem import"). There is no Hold column (M2).

| # | Column | Required | Valid values | Empty |
|---|---|---|---|---|
| 1 | Fornavn | yes | text | Fejl |
| 2 | Efternavn | yes | text | Fejl |
| 3 | Mobilnummer | yes | Danish 8 digits, with or without +45; foreign with + and country code | Fejl |
| 4 | E-mail | no | an address | no e-mail |
| 5 | Lønnummer | no | text, unique among active workers and in the file | none |
| 6 | Ansættelsesdato | yes (HIRE) | `dd-mm-åååå`, or an Excel date cell | Fejl |
| 7 | Rolle | no | a role's name or key (X5) | Medarbejder |
| 8 | Medarbejdergruppe | no (M8) | group names, `;` between them | warning |
| 9 | Sprog | no | an active language code; `da`, `en`, `uk` | da |
| 10 | Ejendomme | yes (Opret) | property names, `;` between them | Fejl |
| 11 | Timeregistrering | no | Ja, Nej | Nej (Ja switches it on after Opret, open question 1: B) |
| 12 | 48 t-periode | no | 4 or 12 | none |

Where Skallen's copy differs:

- **Ansættelsesdato.** Skallen fills an empty date with the import day. HIRE rules "Import (N6) follows Opret for new
  rows", and Opret refuses a save without the date, so an empty date is Fejl "Ansættelsesdato mangler".
- **Medarbejdergruppe.** Skallen requires a group. M8 drops that: an empty cell is a warning and the row stays Klar.
- **Rolle.** Skallen defaults to "Staldmedarbejder" from an older list. The seeded roles of X5 are used, matched by
  name or key ignoring case, and an empty cell is Medarbejder (`employee`), as Opret's default.
- **48 t-periode.** Skallen defaults an empty cell to 4. Opret stores none when none is chosen, so the import does too
  *(my call)*.

### Parsing

`WorkerImportParser` (pure, unit tested) in `Services/ComplianceWorkers/Import/` turns the file into a header list and
rows of trimmed strings, numbered as in the spreadsheet (row 2 is the first worker).

- **CSV.** UTF-8, a BOM is stripped. The separator is `;` or `,`, whichever occurs more often in row 1 outside quotes
  (Skallen). Quoted fields with `""` escapes and line breaks inside quotes are read as RFC 4180. A file that is not
  valid UTF-8 is refused with "Filen kunne ikke læses. Brug CSV (UTF-8) eller XLSX."
- **XLSX.** `DocumentFormat.OpenXml` (already a dependency): the first sheet, shared and inline strings, numbers as
  invariant text, and a number cell in the Ansættelsesdato column as an Excel date serial. `.xls` and any other file are
  refused with the same text.
- Rows whose cells are all empty are skipped. At most 200 worker rows and 2 MB per file *(my call: each Opret call is
  several SDK round trips, and the commit is one HTTP request)*; more is refused with "Filen har mere end 200
  medarbejdere. Del den op."
- A missing required column (Fornavn, Efternavn, Mobilnummer, Ansættelsesdato, Ejendomme) refuses the file: "Filen
  mangler kolonnen ‹navne› i række 1."
- **Memory limits (security review).** An admin uploads the file, but a crafted file must not exhaust the server's
  memory:
  - rows are kept by row number and cells by column index, and gaps are never padded. A row number above 1,048,576 or a
    column past XFD (index 16,383) makes the file unreadable. The column index is computed with an early exit, so it
    cannot overflow;
  - the 200-row cap counts rows with text while reading, and reading stops at row 201;
  - before an XLSX is opened, the ZIP's declared uncompressed sizes are summed, and over 50 MB the file is "too large".
    It is opened with `MaxCharactersInPart` 20,000,000, and the sheet is streamed with `OpenXmlPartReader`, so a part
    over that is unreadable before it is loaded.

### Row check

`WorkerImportRules` (pure, unit tested) maps a row to the `WorkerSaveModel` Opret would get and checks it against a
lookup snapshot: roles, groups, properties, active languages, the E.164 numbers of live workers, the employee numbers of
active workers, and the rows above it in the file.

- **Opret's own rules are not repeated.** The mapped model runs `WorkerValidation.Save(model, isCreate: true)`, so
  Fornavn, Efternavn, Mobilnummer, Ansættelsesdato, Ejendomme and 48 t give exactly Opret's refusal keys and texts
  (`ComplianceWorkerFirstNameRequired`, …). The Lønnummer rule is R9's (`ComplianceWorkerEmployeeNoInUse`, trimmed,
  ordinal), applied to active workers and to the rows above. The no-group note is R9's `ComplianceWorkerNoGroup`.
- **The file adds only what a file can get wrong**, as new keys in `Resources/localization.json`:

| Code | Kind | Text (da) |
|---|---|---|
| `PhoneInvalid` | error | Dansk mobilnummer skal have 8 cifre. Udenlandsk skal starte med + og landekode |
| `EmailInvalid` | error | E-mail er ugyldig |
| `HireDateInvalid` | error | Ansættelsesdato skal skrives dd-mm-åååå |
| `RoleNotFound` | error | Rolle "‹x›" findes ikke |
| `GroupNotFound` | warning (open question 2) | Medarbejdergruppen "‹x›" findes ikke |
| `LanguageNotFound` | error | Sprog "‹x›" findes ikke. Brug da, en eller uk |
| `PropertyNotFound` | error | Ejendom "‹x›" findes ikke |
| `PropertyAmbiguous` | error | Der er flere ejendomme, der hedder "‹x›" *(my call)* |
| `TimeRegistrationInvalid` | error | Timeregistrering skal være Ja eller Nej |
| `ReferencePeriodInvalid` | error | 48 t-periode skal være 4 eller 12 |
| `PhoneTwiceInFile` | error | Samme mobilnummer står to gange i filen |

Every issue is answered as `{ code, kind, message, value? }` with `message` already localised by the server (the
`{0}` pattern of `localization.json`), so the client shows it as it comes.

Then the row's status:

- **Findes allerede** (`exists`): the mobile number, as E.164 (the shared save's rule: spaces, dashes, dots and
  brackets dropped, `00` is `+`, 8 digits not starting with 0 are `+45`), equals the E.164 number of a live worker,
  active or resigned. Stored numbers that do not parse are left out of the comparison (they never match each other).
  The row is skipped, never updated, and its other issues are not shown ("Mobilnummeret findes. Rækken springes
  over."). The HIRE line "existing rows follow Redigér" has nothing to apply to, because existing rows are not saved
  (open question 3).
- **Fejl** (`error`): any error. Not imported.
- **Klar** (`ok`): no error; warnings are shown under the status, and the row is imported.

**Commit-only refusals.** The dry run reads no login table, so the shared save's own refusals show only at commit, in
step 3's failure list: a mobile number or e-mail that another login holds (`PhoneIsAlreadyInUse`,
`EmailIsAlreadyInUse`), or an e-mail Identity refuses.

Matching rules:

- Groups: a live group of R11 (a live tag with a live member or a live setting), by name, ignoring case and surrounding
  spaces, `;` between names. Miljøteam is a group like any other. A group or property whose name contains `;` cannot
  be named in the file (a known limit; such names are not expected).
- Properties: a live property by `Name`, ignoring case and surrounding spaces, `;` between names (an address contains
  commas, so `,` never separates).
- Languages: an active SDK language by its code, ignoring case; a short code (`en`, `uk`) matches the one active code
  that starts with it (`en-US`, `uk-UA`). Empty is `da`.
- Mobile: a row above with the same E.164 number makes this row Fejl. The stored number is the E.164 form *(my call:
  the shared save's phone-only login is E.164 anyway)*. An XLSX cell typed as a number keeps its digits, so `20112233`
  works and `4520112233` (no `+`) is Fejl; the template's help says to write numbers as text with `+`.

## API

All under `api/backend-configuration-pn/compliance-module`, on a new `ComplianceWorkerImportController` with
`[Authorize(Roles = EformRole.Admin)]` and `[ServiceFilter(typeof(ComplianceModuleFilter))]`, so 404 while the module
is off and covered by `ComplianceModuleControllersTests` unedited. Refusals answer HTTP 200 with `success = false` and a
localised message (`ComplianceModuleResponses.RunRefusalsAsResultAsync`).

| Call | Body | Answer |
|---|---|---|
| `GET workers/import/template?format=csv\|xlsx` | | the file (`medarbejdere-skabelon.csv` / `.xlsx`) |
| `POST workers/import/dry-run` | multipart, `file` | `WorkerImportPreviewModel` |
| `POST workers/import/commit` | multipart, `file` | `WorkerImportResultModel` |

- `WorkerImportPreviewModel { fileName, rows: [WorkerImportRowModel] }`. The counts and the unknown groups are derived
  by the client from `status` and the `GroupNotFound` issues.
- `WorkerImportRowModel { rowNumber, status: "ok"|"error"|"exists", firstName, lastName, phone, email, employeeNo,
  hireDate?, roleName, groups: [string], properties: [string], languageCode, referencePeriodMonths?, issues }`.
- `WorkerImportResultModel { importedCount, results: [{ rowNumber, name, outcome: "imported"|"skipped"|"failed"|
  "partial", siteId?, message? }] }`.

**Stateless** *(my call, a change from the phase 8 sketch's `{ token }`)*. The client keeps the chosen file (at most
2 MB) and posts it to `dry-run` again after "Opret ‹gruppe›", and to `commit`. Commit checks every row again anyway,
so a server-side cache would save nothing, and there is no expiry or replica affinity to get wrong.

**The dry run writes nothing** (no SDK, plugin or TimePlanning row; it only reads).

**Commit**, under a MySQL named lock `compliance-worker-import` (a private constant of the import service passed to
`InboxNamedLock.RunAsync`, as R10 and R11 do; a second commit while one runs is refused with R10's
`ComplianceWorkerBusy`):

1. The file is parsed and every row checked again against the current state. Only rows that are still Klar are
   imported; the others are answered as `skipped` with their status. A double click therefore imports once: the
   second call waits for the lock and then finds every number as Findes allerede.
2. Each Klar row, in row order, becomes its `WorkerSaveModel` (first and last name, E.164 mobile, e-mail, Lønnummer,
   language, role id, hire date, 48 t, the matched group and property ids) and goes through
   `ComplianceWorkersService.CreateAsync`. The loop runs with `CancellationToken.None`, so a closed browser does not
   stop it between the SDK site and the profile. A refusal (a failure result, or a `ComplianceRequestException`) is
   recorded as `failed` with its localised message and the next row goes on.
3. **Timeregistrering = Ja** (open question 1: B). After a successful Opret, time registration is switched on through the
   old page's save path: the worker's current model with `TimeRegistrationEnabled = true` goes through
   `UpdateDeviceUser`, exactly as the old page does, so the worker also gets its TimePlanning site. Nej or an empty cell
   leaves it off. If that save fails, the worker stays created and nothing is rolled back: the row is answered
   `partial` with "Medarbejderen er oprettet, men timeregistrering kunne ikke slås til. Slå den til under
   Medarbejdere." and the save's reason, and step 3 lists it.
4. **Partly created.** `CreateAsync` keeps the SDK worker when the property assignment fails after it (R9: "a failure
   after the SDK site exists keeps the worker"). When a failed row's number now belongs to a live worker, the row is
   answered `partial`: "Medarbejderen er oprettet, men uden ejendomme. Ret den under Redigér." A re-import would show it
   as Findes allerede, so the message says where to finish it.
5. Cost: each row is one Opret (plus one `UpdateDeviceUser` for a Ja row), that is one SDK site, worker and unit, a login, the property assignment with its
   document and work-order deploys, and the profile; seconds per row. 200 rows can take minutes; the dialog shows
   "Importerer ‹n› medarbejdere …" while it waits.

The template is built with `ChemicalXlsxWriter` (XLSX, sheet "Medarbejdere") and as CSV (UTF-8 BOM, `;`, CRLF): the 12
headers and two example rows (a Danish and a foreign number) whose Ejendomme cell reads "Navn på ejendom", so an
unchanged template gives two Fejl rows, never a worker *(my call)*.

## Screens

The Medarbejdere view (`ComplianceWorkersPageComponent`): a new button "Importér medarbejdere" (`#complianceWorkersImport`,
icon `upload_file`) in the header, between "Medarbejdergrupper" and "Opret medarbejder", as Skallen draws it. It opens
`ComplianceWorkerImportDialogComponent` (`components/workers-page/import/`), id `#complianceWorkerImportDialog`, title
"Importér medarbejdere", with the step bar "1 Vælg fil · 2 Tjek rækker · 3 Færdig" (`.complianceWorkerImportStep`,
the current one marked).

1. **Vælg fil.** The lead "Importér medarbejdere opretter mange medarbejdere på én gang fra en CSV- eller XLSX-fil med de
   samme felter som Opret medarbejder. Medarbejdere, hvis mobilnummer findes i forvejen, springes over." (Skallen
   without the SMS sentence). A drop zone "Træk en CSV- eller XLSX-fil hertil" · "eller" · "Vælg fil"
   (`#complianceWorkerImportFile`, accept `.csv,.xlsx`). "Hent skabelon (XLSX)" and "Hent skabelon (CSV)"
   (`#complianceWorkerImportTemplate-xlsx`, `-csv`). A collapsible "Sådan skal filen se ud" with the column table above
   and the rules list (Skallen's "Regler for nem import" without the group-required line, M8). The file error shows in
   `#complianceWorkerImportError`. Footer "Annullér". Skallen's "Prøv med eksempelfilen" is not built: it would
   import made-up people.
2. **Tjek rækker.** "Fil: ‹fil› · N rækker" and the chips "n klar", "n med fejl", "n findes allerede"
   (`#complianceWorkerImportCounts`). When groups are unknown: the box "Medarbejdergrupper, der ikke findes:" with one
   button "Opret ‹gruppe›" each (`.complianceWorkerImportCreateGroup`), which calls R11's existing "Ny gruppe"
   (`POST worker-groups`), then `dry-run` with the same file; "Når gruppen er oprettet, tjekkes rækkerne igen." The table
   (`#complianceWorkerImportRows`, one `tr.complianceWorkerImportRow` per row with `data-row`): Række, Status (chip
   Klar / Fejl / Findes allerede, with the issues under it), Navn (with the e-mail under), Mobil, Lønnr., Ansat, Rolle,
   Gruppe, Ejendomme, Sprog, 48 t. Footer "Rækker med fejl og rækker, der findes allerede, bliver ikke importeret.",
   "Vælg en anden fil" and "Importér N medarbejdere" (`#complianceWorkerImportCommit`, disabled at 0).
3. **Færdig.** "N medarbejdere er importeret." and "De er markeret med grønt i listen." Rows that failed at commit are
   listed "Række ‹n› · ‹navn›: ‹årsag›" (`#complianceWorkerImportFailures`). Footer "Luk". No SMS text (X4).

After "Luk" the list reloads and the imported workers carry a green "Importeret" chip in the Navn cell
(`.complianceWorkerImported`) until the page is left *(Skallen; held in the page, not stored)*.

Texts are translation keys `Compliance import: …` in da, en-US, de-DE and uk-UA; the server's refusals are new keys in
`Resources/localization.json`. The styling reuses the compliance dialogs', tables' and chips' classes; no new SCSS
unless the drop zone needs one, and then the existing upload styles in `eform-angular-frontend` are searched first.

## Tests

No existing test file is edited.

- **Unit (C#, new `WorkerImportParserLimitsTests`).** A row number far away but within Excel's limit is read at its
  number; a RowIndex of 1,048,577 and of 4,000,000,000 is unreadable; a cell in XFD is read, and XFE and a very long
  reference are unreadable; 201 rows far apart are refused while reading; a ZIP entry that unzips past 50 MB is too
  large; a sheet part past 20,000,000 characters is unreadable.
- **Integration (CI), new `ComplianceWorkerImportTimeRegistrationTests`.** A Ja row ends with time registration on and
  a TimePlanning site; a Nej row ends with it off and no TimePlanning site.
- **Unit (C#, new `WorkerImportParserTests`, `WorkerImportRulesTests`).** CSV with `;` and `,`, quotes, BOM, empty
  rows, header order and case, a missing required column, more than 200 rows; XLSX built in the test with shared
  strings, a date cell and a text date; every issue code of the table; the status order (exists wins, then error,
  then ok with warnings); E.164 matching of `20 11 22 33`, `+45 20112233`, `004520112233`; a duplicate mobile and
  Lønnummer in the file; role by name and by key; `en` → `en-US`.
- **Integration (CI), new `ComplianceWorkerImportTests`** in `…Integration.Test.ComplianceWorkers` on
  `LederWorkerTestBase` (part 8 namespace, so `PartEightTableGuard` passes unedited):
  - the dry run writes nothing: the SDK sites and workers, the plugin's `PropertyWorkers` and `WorkerProfiles`, and
    TimePlanning's `AssignedSites` have the same counts before and after;
  - commit of N Klar rows equals N Opret calls: each worker exists with its property, its groups and a
    `WorkerProfile` with initials, role, hire date and 48 t (the per-table detail is R9's tests);
  - a row without a group is Klar with the `NoGroup` warning and is imported without a group;
  - a row whose mobile belongs to an existing worker is Findes allerede and is not touched;
  - a row that became invalid between dry run and commit (its property removed) is not imported, the others are;
  - committing the same file twice imports once (the second answer is all `skipped`);
  - after "Ny gruppe" with the unknown name, the dry run of the same file matches the group.
- **Unit (vitest, new files).** `import-dialog.component.spec.ts`: the steps, the counts and chips, the commit button's
  count and disabled state, "Opret ‹gruppe›" re-checking, "Vælg en anden fil", the result text and failures, and no
  SMS text anywhere. `workers-page.import.spec.ts`: the button opens the dialog and the imported rows get the chip.
- **Playwright (CI, shard zp, new `compliance-medarbejdere-import.spec.ts`).** Setup through the API with names unique
  to N6 (properties "N6 Import Engvej" and "N6 Import Mosevej", group "N6 Malkning", mobiles in a range no other zp
  spec uses). It uploads a CSV made in the test with four rows (Klar, Klar without a group with an unknown group, Fejl,
  Findes allerede), checks the step 2 table and counts, presses "Opret ‹gruppe›" and sees the re-check, commits, and
  checks step 3 and the list (rows and "Importeret"). XLSX is covered by the parser's unit tests. The screenshots `import-vaelg-fil`,
  `import-tjek`, `import-faerdig` and `import-liste` go into the zp artifact folder.

## Before and after

One claude.ai page built from the CI screenshots: before is R13's Medarbejdere list without the import button; after
is the button, the three steps and the list with "Importeret".

## What existing tenants see

Nothing (see the hard rule).

## Open questions to René (the recommendation is what is built)

René's answers (2026-12-26): **1 = B**, **2 = A**, **3 = A**. The options are kept below for the record.

1. **Timeregistrering.** R9's Opret creates every worker with time registration off and the new view has no field
   for it; Skallen's column defaults to Ja. **Answered B**: built as in "Commit", step 3.
   - A: read and check the column, but create every worker with time registration off, as Opret; a row with Ja gets
     the warning "Timeregistrering slås ikke til ved import. Slå den til under Medarbejdere." Commit stays exactly N
     Opret calls. *(Recommended before the answer.)*
   - B: honour Ja with an `UpdateDeviceUser` after the Opret call (the old page's save). Imported workers get time
     registration and a TimePlanning site; this is a save path Opret does not have.
   - C: drop the column (11 columns).
2. **A group in the file that does not exist.** M8 makes an empty group cell a warning; Skallen makes an unknown name
   an error that "Opret ‹gruppe›" clears.
   - A: a warning; the row stays Klar and the worker is imported without that group; "Opret ‹gruppe›" is offered.
     *(Recommended: it follows M8's "warn only", and the dry run shows the warning before anything is written.)*
   - B: an error until the group is created or the cell is fixed (Skallen).
3. **A mobile number that already exists.** HIRE says existing rows follow Redigér; Skallen and the roadmap ledger
   say Findes allerede is skipped.
   - A: skipped, never updated (Skallen). *(Recommended: an import that edits workers needs the R10 pre-check per row.)*
   - B: update the worker through Redigér, with R10's pre-check.

## Left for later

- Welcome SMS (X4).
- Hold columns (EB4).
- Updating existing workers from a file (open question 3, B).
