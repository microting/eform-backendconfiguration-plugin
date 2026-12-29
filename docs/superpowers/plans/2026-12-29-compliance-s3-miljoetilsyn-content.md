# Compliance (ny) S3: Microting's Miljøtilsyn checklists from Skallen — implementation plan

Date: 2026-12-29
Status: plan for review. Roadmap step S3 of the Compliance (ny) correction plan (artifact
8206b0b8-77bc-409d-8e6d-aea85051e37e). Not implemented by this document.

Decision: René, 2026-12-29: the checklists Skallen's "Skabeloner" page shows "are the ones the backend should be
seeded with for now". S3 no longer waits on Niels. A later update from Niels ships as a new version of the same
templates (stable keys), never as duplicates.

Sources, read 2026-12-29 (Skallen for M6, artifact 570e17fe-5ff3-46e2-9792-5ede9020f72e, version 1798519050-8ce3):
`adm/kontroller_skabeloner.html` (folder tree `MP`, element → folder map `ELMP`, the Fodersystem demo, field types
`TY`, frequencies `FREK`, rule fields `bet`/`gr`), `adm/tjek-data.js` (`SKAB`, `GBSKAB`, `AARSKAB`, the seeding and
migration functions), and the shared db docs `fast/gyllebeholdere` and `fast/fodersystem` (Niels's fixed versions,
both saved 2026-12-05; they win over the code defaults, as Skallen itself does for a user without saved data).

"Today" claims were checked against this repository at `origin/stable` `919b1f581` and eform-backendconfiguration-base
`origin/master` (package 11.0.28). Plugin paths without a prefix are under
`eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/`.

Before/after page (855 today, real screenshot, next to a mock of the result):
https://claude.ai/artifact/2tUA7dX4wAbknNozd8QVRa

Open question for René (decision page, card **S3-aarshjul**): seed Skallen's 8 Årshjul checklists or not. This plan is
written for the recommended answer A (not seeded); B and C are described in section 4.

## 1. What Skallen's Skabeloner page shows

What a new user sees on the page (no saved data of their own, so `M6DBINIT` applies Niels's fixed docs):

1. `TJ` gets one checklist per element of `SKAB`, named after the element, with the points of the element's **first**
   template only (`tjek-data.js`: `l.slice(0,1)`). Points without a field list become required checkboxes
   (`felter0` → `nf('tjek')`, `req: type !== 'info'`) shown every round (no `frek`).
2. `M6GBSIKR` adds the four tank-type checklists (`gbtype` ao, aa, lo, la) and `M6GBRENS` removes Microting's
   element checklist "Gyllebeholdere" from that folder. With `fast/gyllebeholdere` present, the four take Niels's
   fields.
3. With `fast/fodersystem` present, Tørfodersystem and Vådfodersystem take Niels's fields and are locked against
   delete (`fast: 'foder'`); they stay in "Foder og vand" (`mp: 'kp-fv'`).
4. On the page itself the Fodersystem checklist gets a demo upgrade (a Ja/Nej field with conditions, a temperature
   field with limits, a frequency on the first field and an SOP field). It is the same content as Niels's fixed
   Tørfodersystem.
5. `M6AARSIKR` adds the folder Årshjul (Indenfor, Udenfor) with 8 checklists marked `egen: true` (dummy examples).
6. `ebSeed` adds 4 eBoard-opgaver (Udmugning, Fodring og tilsyn, Vask af sti, Medicinlog) without a folder.

So the page shows 32 checklists: 16 Miljøtilsyn (12 element checklists + 4 tank types), 8 Årshjul and 4 eBoard. (The
"28 Miljøtilsyn templates" in the program spec is not a count of Skallen's page; it is superseded by this table.)
Defined in code but never shown: Fodersystem – udvidet, Ventilation – alarm, Gyllebeholder – lovpligtig,
Gyllebeholder – med alarm.

**S3 seeds the 16 Miljøtilsyn checklists.** Årshjul: question S3-aarshjul (section 4). eBoard: out of scope.

## 2. The content table

### 2.1 Folders (all locked, all Microting's)

Ten folders, three levels (Skallen's `MAXD = 2` and our S2 depth rule). `SortOrder` is Skallen's order; today's
folder list sorts by `SortOrder`, then name (`Services/ComplianceTemplates/ComplianceFolderService.cs:29`), so without
it Gyllebeholdere would come before Kontrolplan and Forsuring before Gylleudslusning.

| SourceKey | Name | Parent | SortOrder | Today |
|---|---|---|---|---|
| `miljoetilsyn` | Miljøtilsyn | – | 0 | exists (pilot) |
| `kontrolplan` | Kontrolplan | miljoetilsyn | 0 | exists (pilot); its stored 0 already sorts first |
| `kp-foder-og-vand` | Foder og vand | kontrolplan | 1 | new |
| `kp-stald-og-inventar` | Stald og inventar | kontrolplan | 2 | new |
| `gyllebeholdere` | Gyllebeholdere | miljoetilsyn | 2 | new |
| `miljoeteknologi` | Miljøteknologi | miljoetilsyn | 3 | new |
| `mt-gylleudslusning` | Gylleudslusning | miljoeteknologi | 1 | new |
| `mt-gyllekoeling` | Gyllekøling | miljoeteknologi | 2 | new |
| `mt-forsuring` | Forsuring | miljoeteknologi | 3 | new |
| `mt-luftrensning` | Luftrensning | miljoeteknologi | 4 | new |

`kontrolplan` and `miljoeteknologi` are the keys E3 already reads to group step 1's columns
(`Services/ComplianceMiljoetilsyn/MiljoetilsynSetupService.cs:401-402`); the group is the folder right below
Miljøtilsyn, so checklists in the subfolders still count as Kontrolplan or Miljøteknologi.

### 2.2 Field types

| Skallen `type` | Field | Options | Notes |
|---|---|---|---|
| `tjek` | CheckBox | – | |
| `okikke` | SingleSelect | `ok` "OK", `ikke-ok` "Ikke OK" | the S2 preset's texts (`template-editor.component.ts:52-57`) |
| `janej` | SingleSelect | `ja` "Ja", `nej` "Nej" | the S2 preset's texts |
| `tal` | Number | – | `unit` → UnitName |
| `sop` | ShowPdf | – | **not seeded**, see 2.5 |

Frequency (`frek`): none → no frequency ("Altid", every round); `1m` → Month 1; `3m` → Month 3; `12m` → Month 12
(the rhythm calculator turns 12 months into yearly, `Services/ComplianceRollouts/ControlRhythmCalculator.cs:78`).
Required = Skallen's `req`.

Rules (Skallen `bet` per answer, `gr` per limit) map to today's rule model
(base `Infrastructure/Const/ComplianceTemplateEnums.cs`): "Kræv billede" → RequirePhoto, "Kræv kommentar" →
RequireComment, "Ny påmindelse" → SendReminder `7` (Skallen's default `pv` is 1 week), "Ny adhoc opgave" →
CreateFollowUp `7;u=1;c=1;t=<Skallen's text>` (all of Skallen's follow-ups here are "Haster"; `c=1`: Skallen says
the task carries the round's photo and comment; 7 days: see 2.5). A Skallen group (`til`) is dropped (2.5). An answer rule is `Equals` with the option key; a limit is `LessThan` /
`GreaterThan` with the number (C1's limit conditions, accepted by `ComplianceTemplateValidator.cs:182`).

### 2.3 The 16 checklists

All type **Planlagt kontrol** (`ScheduledControl`), locked, Danish names as in Skallen. "Req" = required.
"Every" = frequency ("–" = Altid). Template keys and field keys are new and stable from v1 on.

**Kontrolplan › Foder og vand (5)**

| # | Key | Name | Source | Fields (key: type, label, every, req, rules) |
|---|---|---|---|---|
| 1 | `fodersystem` | Fodersystem | page demo | `doseringer`: CheckBox "Doseringer kontrolleret", 3m, req · `taet`: Ja/Nej "Er fodersystemet tæt?", –, req, Nej → photo, comment, follow-up urgent "Utæthed i fodersystem" · `temperatur`: Number "Temperatur i foderkøkken" °C, –, req, < 5 → comment; > 25 → photo, comment, follow-up urgent "For høj temperatur i foderkøkken" · `foderrester`: CheckBox "Foderrester fjernet", –, req · `alarmer`: CheckBox "Alarmer testet", –, req |
| 2 | `toerfodersystem` | Tørfodersystem | fast/fodersystem | the same five fields and rules as Fodersystem (Niels's fixed copy is identical) |
| 3 | `vaadfodersystem` | Vådfodersystem | fast/fodersystem | `doseringer`: CheckBox "Doseringer kontrolleret", 3m, req |
| 4 | `vandsystem` | Vandsystem | **pilot, kept** | unchanged; see 3.3 |
| 5 | `siloer-og-roerfoering` | Siloer og rørføring | SKAB | `revner` "Ingen revner" · `laag` "Låg lukker tæt" · `roer` "Rør fastgjort" — CheckBox, –, req |

**Kontrolplan › Stald og inventar (3)**

| # | Key | Name | Fields (all CheckBox, –, req) |
|---|---|---|---|
| 6 | `ventilationssystem` | Ventilationssystem | `spjaeld` "Spjæld bevæger sig frit" · `foelere` "Følere rengjort" · `noedopluk` "Nødopluk testet" |
| 7 | `staldinventar` | Staldinventar | `kanter` "Inventar uden skarpe kanter" · `laager` "Låger lukker" · `gulve` "Gulve hele" |
| 8 | `gyllepumper` | Gyllepumper | `pumpe` "Pumpe kører" · `utaetheder` "Ingen utætheder" · `omroerer` "Omrører virker" |

**Gyllebeholdere (4, Niels's fixed versions)** — the four "Kabler, Kabelomslutning, Fugemassen,
Advarselsmærkning" fields are 12m, req; the others 1m.

| # | Key | Name (gbtype) | Fields |
|---|---|---|---|
| 9 | `gyllebeholder-aaben` | Åben (ao) | `kabler` OK/Ikke OK · `kabelomslutning` OK/Ikke OK · `fugemasse` OK/Ikke OK · `advarselsmaerkning` OK/Ikke OK · `flydelag` Ja/Nej "Er flydelaget skorpet og fri for sprækker med blank gylleoverflade?", not req, Nej → reminder 7 · `flydelag-daekning` Number "Skriv i % flydelagets dækning" %, req, no rules (2.5) |
| 10 | `gyllebeholder-aaben-alarm` | Åben alarm (aa) | the four 12m fields (all OK/Ikke OK) · `flydelag` Ja/Nej "Er flydelaget skorpet og fri for spækker med blank gylleoverflade?", req, Nej → reminder 7 |
| 11 | `gyllebeholder-lukket` | Lukket (lo) | `kabler` OK/Ikke OK · `kabelomslutning` **CheckBox** · `fugemasse` OK/Ikke OK · `advarselsmaerkning` OK/Ikke OK · `telt-lukket` Ja/Nej "Telt lukket", req · `telt-uden-skader` Ja/Nej "Telt uden skader", req, Nej → follow-up urgent "Telt uden skader: Nej" |
| 12 | `gyllebeholder-lukket-alarm` | Lukket alarm (la) | the four 12m fields (all OK/Ikke OK) · `telt-lukket` · `telt-uden-skader` as in Lukket |

**Miljøteknologi (4, one per subfolder)** — all CheckBox, –, req

| # | Key | Name | Folder | Fields |
|---|---|---|---|---|
| 13 | `gylleudslusning` | Gylleudslusning | mt-gylleudslusning | `prop` "Proppen tæt" · `kanal` "Kanal tømt" · `dato` "Dato for udslusning noteret" |
| 14 | `gyllekoeling` | Gyllekøling | mt-gyllekoeling | `koeleanlaeg` "Køleanlæg kører" · `driftstimer` "Driftstimer aflæst" · `temperatur` "Temperatur noteret" |
| 15 | `forsuring` | Forsuring | mt-forsuring | `ph` "pH målt" · `syretank` "Syretank kontrolleret" · `logbog` "Logbog udfyldt" |
| 16 | `luftrensning` | Luftrensning | mt-luftrensning | `pumper` "Pumper kører" · `vandstand` "Vandstand ok" · `driftsdata` "Driftsdata aflæst" |

**Counts:** 16 checklists (15 new, Vandsystem kept), 10 locked folders (8 new), 61 fields (58 new): CheckBox 34,
OK/Ikke OK 15, Ja/Nej 8, Number 4. Rules: 18 (Fodersystem and
Tørfodersystem 7 each, the two open tanks 1 each, the two closed tanks 1 each), plus Vandsystem's 2.

### 2.4 The Miljøtilsyn set (`Resources/ComplianceSets/miljoetilsyn.json`) v2 and how E4 uses it

| SortOrder | Template | AppliesTo | E3/E4 |
|---|---|---|---|
| 1–8 | fodersystem, toerfodersystem, vaadfodersystem, vandsystem, ventilationssystem, siloer-og-roerfoering, staldinventar, gyllepumper | Property | step 1 Kontrolplan columns, task "Kontrol af <element>" |
| 9 | gylleudslusning | EachSelectedStable | step 1 Miljøteknologi column; step 2 stall sections; one task per ticked section "Gylleudslusning: <afsnit>" |
| 10–12 | gyllekoeling, forsuring, luftrensning | Property | step 1 Miljøteknologi columns, "Drift af <element>" |
| 13–16 | gyllebeholder-aaben, -aaben-alarm, -lukket, -lukket-alarm | EachOpenTank, EachOpenTankWithAlarm, EachClosedTank, EachClosedTankWithAlarm | step 3 "Beholdere pr. ejendom", fixed by type |

The order is Skallen's `GR` (`kontroller_skabeloner.html`). The enum values exist (base `ComplianceControlEnums.cs`,
values 4–8); no base change. Every tank row's link slot is the first tank row's template
(`gyllebeholder-aaben`), so a tank that changes type is a form change on the same control (program spec section 6).
`LockedSetPublisher` gives every row added in v2 `AddedInVersion = 2`
(`Services/ComplianceControlSets/LockedSets/LockedSetPublisher.cs:159-167`), so on 855 the E5 banner names the 15 new
elements "Ny i v2" and they are off everywhere until ticked; Vandsystem's row only moves from SortOrder 1 to 4. Set
`FallbackRepeatType` stays null: a checklist with only "Altid" fields (the 7 SKAB element checklists without a
frequency) runs monthly (`ControlRhythmCalculator.cs:82-85`), Fodersystem, Tørfodersystem and Vådfodersystem every 3
months, the tanks monthly with the four cable fields once a year.

### 2.5 Where we deviate from Skallen, and why

| Item | Skallen | Seeded | Why |
|---|---|---|---|
| SOP field "Varemodtagelse af foder" in Fodersystem and Tørfodersystem | SOP s8 from Skallen's demo library | left out | A ShowPdf field needs a PDF per tenant, and only an unlocked template can have one (`Services/ComplianceTemplates/IComplianceTemplateSopService.cs:11-12`). A customer adds it in a copy or as own points |
| Group "Teknik og vedligehold" / "Teknik" on follow-ups | named group | none ("Til fordeling") | a locked template names no group (`EmbeddedLockedTemplateSource.cs:72-76`) |
| "Skriv i % flydelagets dækning" limits `> 89` and `< 90` | no action on either | no limits, no rules | without an action the limits do nothing in Skallen either; looks like test data, flagged for Niels |
| Follow-up due days | none | 7 | our model needs 1–365 |
| Typo "spækker" in Åben alarm, missing "Alarm testet" in the two alarm tanks, Kabelomslutning a checkbox only in Lukket | as Niels saved them | verbatim | "exactly as Skallen shows"; a later Niels version fixes them in place (new version, same keys; a key that changes type gets a new key) |

## 3. How it is seeded

### 3.1 Mechanism: the existing locked publishers, nothing new

Each checklist is one embedded file `Resources/ComplianceTemplates/<key>.json` in today's format
(`vandsystem.json`), published by `LockedTemplatePublisher`
(`Services/ComplianceTemplates/LockedTemplates/LockedTemplatePublisher.cs`):

- **Idempotent and versioned already.** Templates are matched by `SourceKey` (unique; a second pod skips,
  `:102-114`), fields by `FieldKey`; a higher `version` updates the same form and fields in place, adds new keys,
  retires dropped ones and never touches answers, cases or the form id (`:276-363`). A field whose type changes needs
  a new key (`:300-305`). So Niels's next update is a new version of the same files, not a duplicate. Nothing
  changes here.
- **One code change:** `LockedFolderRef(string Key, string Name, int? SortOrder = null)` in
  `LockedTemplateDefinition.cs`; `EnsureFoldersAsync` (`:437-472`) uses `wanted.SortOrder ?? 0` when it creates a
  folder (today a fixed 0). Existing folders keep theirs (Kontrolplan's 0 already sorts first), so there is no
  update branch. Existing files and tests that build `LockedFolderRef(key, name)` are unchanged; the JSON reader
  fills the default. A folder key in several files carries the same sortOrder everywhere (unit test).
- The set file `miljoetilsyn.json` goes to version 2 with the 16 rows of 2.4. `LockedSetPublisher` adds rows, moves
  Vandsystem's SortOrder, and leaves rollouts, their properties and task links alone (`LockedSetPublisher.cs:31`).
  It runs after the templates; a row whose template has no form yet is retried next run (`:142-147`). A template
  whose form exists but whose translations are still pending is already listed (`:139` takes `CheckListId > 0`);
  the window is one publish run, and E3/E4 only read the template's Danish name and form, so this is accepted.

### 3.2 Translations: the existing publisher flow, not "Oversæt N skabeloner"

Danish is the source. The publisher machine-translates every other active language (en-US, de-DE, uk-UA, …) and
marks the template current only once all texts are translated (`LockedTemplatePublisher.cs:203-212`); the SDK needs
a row in every language to read a form. No "Oversæt N skabeloner" button: nobody can edit a locked template. Skallen
also translates Miljøtilsyn's checklists automatically.

English: where Niels's fixed English glossary (`OV_ORDLISTE_EN`, the "Engelske oversættelser – Skabeloner" list)
has an exact Danish text, the file ships it as `en` and the publisher marks it as edited, so machine translation
never overwrites it (`:192-197`, `:330-337`). From the reserve copy in `kontroller_skabeloner.html`: Staldinventar →
"Pen equipment", Gyllekøling → "Slurry cooling", "Er fodersystemet tæt?" → "Is the feeding system leak-proof",
"Drikkenipler virker" → "Drinking nipples are working", "Spjæld bevæger sig frit" → "Dampers move freely". Task 1 reads
the full list (`adm/ov-ordliste.js`) and applies every exact match. Other languages are machine
translated; Ukrainian is not corrected (Skallen's rule).

### 3.3 The Vandsystem pilot

Skallen's "Vandsystem" (seeded from "Vandsystem – standard") has the same name and the same three labels as the pilot;
the pilot is richer (Vandmåler is a Number with limits and rules). **The pilot keeps its key, form, fields, field
keys, types and rules.** Vandsystem goes to version 2 with two changes only: its folder path gains
`kp-foder-og-vand` (Skallen's place), and `drikkenipler` gets Niels's English text. On 855 the checklist moves into
Kontrolplan › Foder og vand, keeps its form id, answers and any task built on it; `Field.Update` writes nothing for
unchanged fields, the moved template stays in the Kontrolplan group of step 1, and its set row keeps its id.

### 3.4 Startup time

855's first startup after the release publishes 15 templates and their translations (about 60 distinct Danish
texts per language) on the startup thread (`EformBackendConfigurationPlugin.cs:1169-1172`), once. Every later boot
is one flag read, so the publishers stay where they are. The PR logs the duration of that run; if a first boot
turns out too slow, moving the step to the background is its own PR.

## 4. Årshjul (question S3-aarshjul)

Skallen's 8 Årshjul checklists (Indenfor: Rengøring af ventilationsanlæg, Eftersyn af brandslukkere og nødudgange,
Kontrol af el-tavler og stik; Udenfor: Rensning af tagrender og nedløb, Vinterklargøring af vandinstallationer,
Eftersyn af hegn og porte, Kontrol af kørearealer og pladser, Eftersyn af tag og facader; 3–4 fields each with
6m/12m frequencies and photo fields) are marked `egen: true`: dummy examples of a customer's own checklists, editable
and deletable, in an unlocked folder.

- **A (recommended): not seeded.** They are not Microting content; the publisher only ships locked content.
- B: seeded once as the customer's own, unlocked checklists in an unlocked folder Årshjul. Needs a new one-time
  seeding path with a marker (a deleted example never comes back), and later releases can never update them.
- C: seeded as locked Microting checklists. Against Skallen (they can be deleted there).

## 5. The no-change rule

No existing customer sees any change:

- Both publishers return after one flag read when the switch is off
  (`LockedTemplatePublisher.cs:60-63`, `LockedSetPublisher.cs:42-45`); the switch is the row
  `BackendConfigurationSettings:ComplianceModuleEnabled`, missing = off
  (`Services/ComplianceModule/ComplianceModuleSwitch.cs:18-23`). They run at startup (`EformBackendConfigurationPlugin.cs:1169-1172`)
  and in the switch-on request (`LockedTemplateActivationStep.cs`, `LockedSetActivationStep.cs`) only.
- The forms are created locked and hidden (`ComplianceFormWriter.CreateFormAsync(..., locked: true)`, called at
  `LockedTemplatePublisher.cs:159-160`), so they are in no "Mine eForms" list, and every compliance endpoint is
  admin only and 404 while the switch is off (`ComplianceModuleFilter`).
- A read-only scan of every tenant database on 2026-12-28 found the switch on for 855 only (program spec,
  "Today in production"). 855 is the admin-only pilot; its change (15 new checklists, Vandsystem moved, the E5 banner
  "Ny i v2") is the point of S3.
- No migration, no base or SDK change, no seeded `Areas` touched.

## 6. Tasks

Implementation worktree `eform-backendconfiguration-plugin-s3` off `origin/stable` (this plan was written in `-s3plan`); one PR.

1. Read `adm/ov-ordliste.js` (one approved read) and list the exact glossary matches for the 61 labels and 16 names.
2. `LockedFolderRef` gets `int? SortOrder = null`; `EnsureFoldersAsync` writes it when given. Unit test.
3. Write the 15 new files in `Resources/ComplianceTemplates/` and bump `vandsystem.json` to version 2 (section 2.3,
   3.3), each with the full folder path and sort orders of 2.1.
4. `miljoetilsyn.json` to version 2 with the 16 rows of 2.4.
5. Tests (section 7), local integration on Testcontainers (random port), then push once; CI is the main test place.
6. Before/after from the CI screenshot of the new Playwright spec against the mock on the before/after page; dual
   review gate; merge when green.

## 7. Tests (new only)

Unit (`BackendConfiguration.Pn.Test`, new class `MiljoetilsynContentDefinitionTests`):
- the 16 keys, names and folder paths of 2.3, field keys unique per template, every field passes
  `ComplianceTemplateValidator.ValidateField`, counts 16 / 61, folder sort orders as 2.1;
- the set file has the 16 rows with the AppliesTo of 2.4, every template key is shipped, exactly one row per tank
  type and one EachSelectedStable row;
- no rule names a group; every follow-up has days 7 and its text; the urgent ones are the 6 of 2.3 (two each in Fodersystem and Tørfodersystem, one in each closed tank).

Integration (`BackendConfiguration.Pn.Integration.Test/ControlSets/MiljoetilsynContentTests.cs`, Testcontainers):
- **Idempotency:** publish twice (and two publishers concurrently): 16 templates, 10 folders, 16 set rows, one form
  each; the second run writes nothing.
- **Pilot upgrade:** start from v1 (Vandsystem in Kontrolplan with a case and an answer), publish v2: same
  ControlTemplate id, form id, field ids and FieldValues; folder is Foder og vand; set row id kept, SortOrder 4;
  15 new set rows with `AddedInVersion = 2`.
- **Version update:** a test source with v3 of one tank template (a changed label, a new key, a dropped key): the
  form and field ids are kept, FieldVersions written, the dropped key retired, no duplicate template.
- **Folder locks:** the 10 seeded folders are locked, with the parents and sort orders of 2.1.
- **Tank-type mapping:** a property with one tank of each type, Miljøtilsyn run through E4: each tank gets the
  checklist of its type, and all four share the slot of `gyllebeholder-aaben`.
- **Switch off:** after `SeedDatabase` and both publishers, no ControlFolders, ControlTemplates, ControlSets or new
  CheckLists (extends nothing existing: a new test).

Playwright (new spec `zp/compliance-s3-content.spec.ts`, own switch on/off as the zp pattern): Tjeklister shows 16
tjeklister and the folder tree of 2.1 with counts (Miljøtilsyn 16, Kontrolplan 8, Foder og vand 5, Stald og
inventar 3, Gyllebeholdere 4, Miljøteknologi 4); a full-page screenshot golden of Tjeklister; opening Åben shows its
six fields read-only; Miljøtilsyn step 1 shows 8 Kontrolplan and 4 Miljøteknologi columns.

**Existing tests that fail directly because of this step** (each edit listed in the PR body; each only updates a
count, version or list to the shipped content, none changes what is checked):
- `BackendConfiguration.Pn.Test/TestData/LockedTemplateFieldTypes.json`: the recorded `template/field` → type list
  that `LockedTemplateDefinitionTests.EveryShippedField_KeepsItsTypeAgainstRecordedList` reads gets the 58 new keys
  (the test asks for exactly this on a new key).
- `LockedTemplateDefinitionTests.Vandsystem_IsShippedAsSpecified`: version 2 and the new folder path.
- `LockedSetDefinitionTests.cs:21` (version 1 → 2) and `:24` (`Templates.Single()` → the 16 rows).
- `Integration.Test/LockedTemplatePublisherTests.cs` `Publish_CreatesFolderPathTemplateAndLockedHiddenForm`:
  result (1,0,0,0) → (16,0,0,0), 2 → 10 folders, `SourceVersion` 2, Vandsystem's folder Foder og vand;
  `TurningOn_RunsThePublisher_InTheSameRequest`: `SourceVersion` 2.
- `Integration.Test/ControlSets/LockedSetPublisherTests.cs:399-410`: one set row → 16, `SourceVersion` 2.
- Playwright candidates that may count Vandsystem as the only checklist or column, checked on the CI run:
  `zn/compliance-module-templates.spec.ts`, `zn/compliance-sets.spec.ts`, `zn/compliance-shared-calendar.spec.ts`,
  `zo/compliance-templates-small-items.spec.ts`, `zp/compliance-miljoetilsyn*.spec.ts`.
- Not failing but slower: `ComplianceOwnPointsTests.LockedUpdate_DoesNotTouchOwnPoints` now publishes all 16.

## 8. Not confirmed from Skallen

- The full English glossary (`adm/ov-ordliste.js`) was not read; only the reserve copy inside
  `kontroller_skabeloner.html`. Task 1.
- Whether Niels meant Fodersystem to stay next to Tørfodersystem and Vådfodersystem. Skallen's code comment says
  "Fodersystem er delt i Tørfodersystem og Vådfodersystem" (2026-12-04), yet the page still seeds Fodersystem, step 1
  (`GR`) still lists all three, and Niels's fixed Vådfodersystem has one field. Seeded as shown; flagged for Niels.
- The three Skallen oddities in 2.5 (tank limits, typo, alarm tanks without an alarm field), flagged for Niels.
- Niels's own tree had a folder "Fodersystem" (`fast/fodersystem.mappe`); the default tree (`MP`) has none and puts
  the two in Foder og vand, which is what a new user sees.
