# SOP library and the SOP field with a read receipt: design (phase 11, roadmap step SOP)

Status: design only, for René. It records the scope of roadmap step SOP ("SOP library (#5505), then the SOP field picks
from it with a read receipt") and the questions that still change what gets built (last section). No product code.

Related documents:

- Templates (part 2):
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-16-compliance-templates-design.md`
- Rules, SOP, signature and info fields (part 4, release 4b):
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-19-compliance-status-reports-design.md`
  (section 5) and its plan
  `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/plans/2026-12-20-compliance-rules-followups.md`
  (Tasks 3, 5, 10, 14)
- Kanban card #5505 "Compliance SOP" holds an older, wider design: a versioned model with per-step ticks, a snapshot
  per occurrence, a SOP row in the calendar task modal and a report section. This spec takes the library and
  versioning parts from it. Per-step ticks, the calendar modal and the report section are left out (see Non-goals).

## Hard rule

**No existing tenant may see any change in what they already use.**

- Everything new sits behind the Compliance (ny) module (`ComplianceModuleEnabled`, `ComplianceModuleFilter`,
  `complianceModuleGuard`) and is admin only (`[Authorize(Roles = EformRole.Admin)]`). Role rights come later in R17.
- Turning the module on writes nothing. The library starts empty.
- Old pages, old endpoints, ordinary eForms and their ShowPdf fields, the PDF archive and the legacy Halebid path are
  not touched.
- The app gets the new behaviour only behind a new server capability, `sop_library`. An older app, or an app talking to
  a server without the capability, works exactly as it does after 4b.
- **eBoard v1 keeps the checklist's own PDF.** A ShowPdf field with an uploaded PDF (4b) works exactly as today. Linking
  a field to the library is a choice the admin makes per field. A linked field still shows its file through the same
  `FieldTranslation.DefaultValue` hash and the same `FIELD_PDF` download, so every reader of a ShowPdf field keeps
  working, eBoard included. That covers today's app, EB3 and EB6.

## How the SOP field works today (4b, verified in the code)

- A control template's ShowPdf field ("SOP (PDF)") gets its PDF in the template editor:
  `POST compliance-module/templates/{id}/fields/{fieldId}/sop`
  (`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/eFormAPI/Plugins/BackendConfiguration.Pn/BackendConfiguration.Pn/Controllers/ComplianceTemplateSopController.cs`).
- `ComplianceTemplateSopService`
  (`.../Services/ComplianceTemplates/ComplianceTemplateSopService.cs`) stores the file as the host's visual editor does:
  - a temp file goes through `core.PdfUpload` and gets an MD5 hash;
  - `PutFileToStorageSystem(path, "<hash>.pdf")` puts it in S3 (locally that is Garage, never MinIO);
  - an SDK `UploadedData` row is written, with the original name in `OriginalFileLocation`;
  - the hash goes into `DefaultValue` of every live `FieldTranslation` of the field.
- Rules on the upload:
  - at most 20 MB, and the file must start with `%PDF-`;
  - a tenant without S3 is refused before anything is written;
  - locked templates carry no SOP.
- The app fetches the file with `Documents.GetAttachment { source = FIELD_PDF, event_id = AreaRulePlanning id,
  index = field id }` (`.../Services/GrpcServices/DocumentsGrpcService.cs`, `GetAttachmentFieldPdf`). The server
  checks:
  - the caller's `PropertyWorker` access;
  - that the field is a live ShowPdf field of a form written for that planning (`ControlTaskLinks`);
  - that the form is a control template.
  It then picks the hash from the worker's language translation first, then any translation, and returns the bytes.
- In flutter-eform (`packages/microting_mobile/lib/features/events/presentation/widgets/control_fields.dart`,
  `_SopField`), the "Åbn SOP" button shows only with `field_rules`. It fetches online and hands the file to the OS
  viewer (`document_page.dart`, OpenFilex). So the app cannot know whether the worker read the file. A read receipt
  therefore needs an explicit tap.
- The PDF archive (`File`, `PropertyFile`, `UploadedData` in the base, `FileArchiver` and `IArchiveStorage`) is a
  separate store with its own folders and read tags. Its `ReadTags` control access; they are not receipts. The
  library does not use the archive: the ShowPdf path already reaches the app, and the archive's rows would show in
  "PDF-arkiv".

## What Skallen draws (René's copy "Skallen for M6 (kopi)")

The copy holds two SOP designs.

- **The older "Web-SOP" mock** (`sop/web-sop-bibliotek.html`, `web-sop-rediger.html`, `web-sop-oversaet.html`):
  - a library with the columns Nummer, Navn, Trin, Sprog, Sidst ændret;
  - "Kopiér", and "Slet" with "N igangværende opgaver beholder den";
  - an editor with steps, "Obligatorisk", images with markers and video;
  - manual translation side by side.
- **Niels' newer "Skabeloner › SOP"** (`sop/mapper.html`, `sop/rediger.html`, `sop/app.html`). It overrides the older
  mock where they differ:
  - SOPs live in folders (Alle SOP'er, Ny mappe, Omdøb mappe), with the columns ☐, Nummer, Navn, Mappe, Trin, Oversat,
    Sidst ændret, and the bulk actions Flyt, Kopiér hertil and Slet;
  - SOPs are written in Danish only, with a live phone preview, and translated automatically into English and
    Ukrainian ("Oversat automatisk · ikke tjekket", "Markér som tjekket", "Forældet · dansk er ændret", "Oversæt
    igen");
  - a phone approval queue "Fra telefonen · til godkendelse", with the line "Medarbejderne … ser den forrige udgave";
  - "Skraldespand", a Log view and a Partner view.
- **What a SOP is in both designs:** an authored document. It has a title and numbered steps (heading, text, images,
  video). It is not a PDF upload.
- **The field** (`adm/kontroller_skabeloner.html`):
  - a field type "SOP" with the picker "SOP fra Skabeloner › SOP": "Søg SOP-nummer eller navn", then a folder tree
    with radio rows;
  - the chosen SOP shows as "nr navn · mappe · N trin" with "Rettes under Skabeloner › SOP";
  - the field label defaults to the SOP name;
  - the toggle **"Kræv at SOP'en er læst"**, with the help text "Kontrollen kan ikke gemmes, før medarbejderen har
    åbnet og læst SOP'en".
- **On the phone:**
  - the field shows "Læs" or "✓ Læst";
  - opening it shows the SOP with "Jeg har læst SOP'en", then "Du har læst SOP'en" and "Tilbage til kontrollen";
  - the error text is "SOP'en skal læses, før kontrollen kan gemmes";
  - the read state is per check round, not per SOP version.
- **Not in either design:** a list of who has read a SOP, reminders, or limiting a SOP to properties.

## Intent

An admin keeps one library of the farm's SOPs: folders, numbers, versions, translations. An admin points a template's
SOP field at a library SOP instead of uploading a PDF. Workers then always get the current published version in their
language. When the field requires it, the worker confirms "Jeg har læst SOP'en" in the round. The office can see who
read which version and when.

## Goals

1. Library under Skabeloner › SOP, with these parts:
   - folders, three levels, as Skabeloner's folders (S2);
   - SOP number "SOP-001", name and steps;
   - draft, then "Udgiv", which makes a new version that workers see;
   - automatic translation into the tenant's active languages through the existing translator;
   - "Kopiér";
   - "Slet" to Skraldespand, and "Gendan" (no "Slet for altid" in v1).
2. Every published version gets a server-made PDF per language, stored through the SDK storage exactly like a 4b SOP
   upload. Every reader of a ShowPdf field therefore works unchanged.
3. The SOP field of a template can pick a library SOP (picker as in Skallen) and set "Kræv at SOP'en er læst".
4. Read receipts:
   - a new app, behind `sop_library`, shows "Læs" / "✓ Læst" and "Jeg har læst SOP'en", and blocks "Afslut" offline
     until the worker confirms, when the field requires it;
   - the server records the receipt with the version, the worker and the round;
   - the server never refuses a completion (4b ruling).
5. The office sees receipts:
   - in Status (the round's side panel);
   - on the SOP: "Hvor bruges den" and "Læst af".

## Non-goals (v1)

- Video, image markers (Pil/Tal) and "Markér billede".
- Authoring SOPs on the phone, the approval queue "Fra telefonen · til godkendelse", Partner copy ("Fra Agri Nord")
  and the Log view. The base `*Version` tables keep the history the Log would show later.
- Per-step ticks ("Skal kvitteres", "X af Y obligatoriske trin"). That is eBoard's per-step model, and it comes with
  EB6 if wanted.
- A SOP row in the calendar task modal, SOPs on ordinary eForms, and a SOP section in the control report and the
  monthly archive.
- Limiting a SOP to properties. Templates and Program already decide where a SOP shows.
- A SOP list in the app outside tasks (Skallen's app folder view). See question Q3.
- Reminders to workers who have not read a SOP.

## Data: base release (eform-backendconfiguration-base)

One migration, `AddSopLibrary`, with `CreateTable` and `CreateIndex` only. No column is added to an existing table.
It is scaffolded and reviewed as the standing rules say. The tag is the highest existing tag + 1 patch at release
time. Each table has the base's usual columns (`CreatedAt`, `UpdatedAt`, `WorkflowState`, `CreatedByUserId`,
`UpdatedByUserId`, `Version`) and a `*Version` table.

| Table | Columns | Notes |
|-------|---------|-------|
| `SopFolders` | `Name` (250), `ParentId` (null, self FK), `SortOrder` | Shaped like `ControlFolder`; at most three levels, checked by the service |
| `Sops` | `Number` (int, unique among live and trashed rows), `SopFolderId` (null, FK), `PublishedVersionId` (null), `TrashedAt` (null) | "SOP-001" is formatted from `Number`. `TrashedAt` set = in Skraldespand |
| `SopVersions` | `SopId` (FK), `VersionNumber` (int, unique per SOP), `State` (1 Draft, 2 Published, 3 Superseded), `PublishedAt`, `PublishedByUserId` | One Draft at most per SOP (service check). A published version never changes |
| `SopVersionTexts` | `SopVersionId` (FK), `LanguageId` (SDK), `Title`, `Purpose` (null), `Origin` (1 Written, 2 Machine, 3 Checked), `SourceHash` | Danish is `Written`. `SourceHash` of the Danish text marks a translation "Forældet" |
| `SopSteps` | `SopVersionId` (FK), `StepKey` (guid string, kept across versions), `SortOrder` | |
| `SopStepTexts` | `SopStepId` (FK), `LanguageId`, `Heading`, `Body` (text: plain paragraphs with **bold** and *italic* only), `Origin`, `SourceHash` | |
| `SopStepImages` | `SopStepId` (FK), `Checksum`, `FileName` ("<md5>.<ext>"), `Extension` (png, jpg), `SortOrder` | Stored with `PutFileToStorageSystem`, the same as the PDFs. SVG is refused (script risk in a rendered PDF) |
| `SopRenditions` | `SopVersionId` (FK), `LanguageId`, `Checksum` (the SDK PDF hash) | Unique (`SopVersionId`, `LanguageId`). Written at publish only |
| `ControlFieldSops` | `ControlTemplateFieldId` (FK, unique), `SopId` (FK), `RequireRead` (bool) | The link of a template field to a library SOP. No row means the 4b behaviour |
| `SopReadReceipts` | `SopId`, `SopVersionId`, `SdkSiteId`, `ComplianceId` (null), `AreaRulePlanningId` (null), `SdkFieldId` (null), `ReadAtClient` (datetime), `ReceivedAt` | Unique (`SdkSiteId`, `SopVersionId`, `ComplianceId`). `ComplianceId` null is kept for a later read outside a round (Q3) |

All ids into the SDK (language, site, field, uploaded data) are plain ints with no FK, because the SDK is a separate
database. This is the same pattern as `FileReadTag.SdkTagId`.

## Server

### Library service and publishing

- `SopLibraryService` handles folders, SOPs, the draft (one per SOP), "Kopiér" and the trash.
  - **Kopiér** makes a new SOP whose draft has the source's texts and images. It gets the next number and no link.
  - **Slet** moves a SOP to Skraldespand. It is refused while a live `ControlFieldSops` row points at the SOP; the answer
    names the templates ("Bruges i 2 skabeloner: …").
  - A trashed SOP keeps its versions, renditions and receipts, so history stays readable.
- **Translation.** On save of the draft's Danish text, `TemplateTextTranslator` (the template translator, same failure
  rules) fills each active language's text with `Origin = Machine`. "Markér som tjekket" sets `Checked`. A changed
  Danish text marks the language "Forældet" by `SourceHash` and translates it again. A host without a translation
  service leaves the languages empty, and the PDF falls back to Danish.
- **Udgiv** renders first (step 1), then runs steps 2-4 in one transaction:
  1. Render a PDF per language with text (Danish for an empty language) through the existing Word writer plus
     `soffice`, the path `ComplianceExportWordWriter` uses: title, purpose, numbered steps, images. Store each PDF as
     the 4b SOP does: `PdfUpload` gives the hash, then `PutFileToStorageSystem` and an `UploadedData` row with the
     name "SOP-001 <navn> v<n>.pdf".
  2. Set the draft to Published, set the previous version to Superseded, and set `PublishedVersionId`.
  3. Write `SopRenditions`.
  4. For every linked field: write the matching language's hash into that language's `FieldTranslation.DefaultValue`
     (Danish hash where the language has none). The write goes through `ComplianceTemplateSopService`'s existing
     `WriteHashAsync` logic, extended to a per-language hash.
  - Rendering happens before the transaction. A failed render publishes nothing and keeps the draft. Old objects stay
    in storage, as in 4b.
- **Open and future rounds** read the field live, so they get the new version at once. This matches Skallen ("an open
  task re-reads the current library version"). A completed round keeps its proof: its receipt names the version,
  and a published version never changes.
- **A tenant without S3** cannot publish: 400 "SOP'en kan ikke udgives uden fillager", the same rule as the 4b upload.

### Field link

- `PUT compliance-module/templates/{id}/fields/{fieldId}/sop-link { sopId, requireRead }`:
  - the template must be live and not locked, the field a live ShowPdf field of its form (the 4b checks), and the SOP
    published and not trashed;
  - it writes `ControlFieldSops` and the hashes as in Udgiv step 4;
  - linking a field that has its own uploaded PDF replaces that PDF. The editor asks first ("Den uploadede PDF erstattes af SOP'en fra biblioteket"), and the API needs `replaceUpload: true` in that case, else 409. The uploaded object stays in storage.
- `DELETE .../sop-link` removes the link and clears `DefaultValue`. The field then has no PDF until one is uploaded.
- Uploading a PDF on a linked field (the 4b `POST .../sop`) removes the link first, so a field is either "Upload" or
  "Fra biblioteket", never both.
- A template copy ("Kopiér til egen") copies the link. That differs from 4b, where a copy gets no SOP, because a
  library SOP is shared and not tied to the field.
- Locked templates get no link (as in 4b).

### App wire (capability `sop_library`)

`GetServerInfo` appends `"sop_library"` after `"field_rules"`, only while the module is on (same pattern and same
try/catch as `AdvertisesFieldRulesAsync`). There is no `contract_version` bump. All new proto fields are optional and
take new numbers.

```proto
message FormField {            // 1-16 as today
  // Capability "sop_library": set only on a control field linked to the library, switch on.
  optional int32 sop_version_id = 17;     // the published version the PDF shows
  optional string sop_title = 18;         // "SOP-001 Vask af farestald" in the worker's language
  optional bool sop_read_required = 19;   // the field's "Kræv at SOP'en er læst"
}
message SopReadReceiptWire {
  int32 field_id = 1;
  int32 sop_version_id = 2;
  int64 read_at_unix = 3;
}
message CompleteEventRequest {  // 1-11 as today
  repeated SopReadReceiptWire sop_reads = 12;
}
```

- The enrichment is `EnrichControlFieldsAsync`, which reads `ControlFieldSops` in the same single read per RPC as the
  4b facts.
- With the switch off, nothing from 17 to 19 is sent, and the recordings stay byte for byte.
- **ListChanges must see SOP changes.** Today `RowHashWithRules` (`EventsGrpcService.ControlRules.cs`) folds `ReadRuleStampsAsync` into a control occurrence's row hash; it covers rules, fields and options but not `DefaultValue`, so a publish or a link change would not reach an app on incremental sync, and its receipts would name an old version. The stamp gains, only for forms with a live `ControlFieldSops` row, the link's `UpdatedAt` and the SOP's `PublishedVersionId`. A form without a link hashes exactly as today.
- `FIELD_PDF` is unchanged. A linked field serves the hash of the worker's language, so the app gets the version named
  in `sop_version_id`.
- **In `CompleteEvent`:**
  - receipts are written after the completion, in the same try/catch as the 4b rule hits, so a failure logs to Sentry
    and never fails the completion;
  - a receipt whose version is not a version of the field's linked SOP is dropped and logged;
  - a replay hits the unique key and adds nothing;
  - a required read with no receipt is not refused. Status shows it as "SOP ikke læst". This applies to old apps too,
    which never send receipts.
- `required` (5) is never set for the SOP field, so an older app is never blocked by the new requirement.

### Admin API

All endpoints sit under `api/backend-configuration-pn/compliance-module`, are admin only and use `ComplianceModuleFilter`.

| Route | Purpose |
|-------|---------|
| `GET sop-folders`, `POST`, `PUT {id}`, `DELETE {id}` | Folder tree with counts; delete only when empty |
| `GET sops?folderId&search&trash` | List: Nummer, Navn, Mappe, Trin, Oversat (n of m languages, "Forældet"), Sidst ændret, Udgivet v<n> |
| `POST sops`, `GET sops/{id}` | Create (draft v1); read the draft and the published version |
| `PUT sops/{id}/draft`, `DELETE sops/{id}/draft` | Save the Danish text and steps (translates); discard the draft |
| `POST sops/{id}/draft/images`, `DELETE .../images/{imageId}` | PNG/JPG, at most 10 MB, sniffed by magic bytes |
| `PUT sops/{id}/draft/texts/{languageId}` | Correct a translation; `POST .../checked` marks it checked |
| `POST sops/{id}/publish` | Udgiv |
| `POST sops/{id}/copy`, `POST sops/move` (bulk), `POST sops/{id}/trash`, `POST sops/{id}/restore` | Kopiér, Flyt, Slet, Gendan |
| `GET sops/{id}/versions/{versionId}/pdf?languageId` | The rendered PDF (preview and archive) |
| `GET sops/{id}/usage` | "Hvor bruges den": templates and fields linked, number of live control tasks |
| `GET sops/{id}/receipts?versionId&propertyId&from&to` | "Læst af": worker, property, round date, version, time |
| `PUT`/`DELETE templates/{id}/fields/{fieldId}/sop-link` | Field link |

## Screens (Angular, Compliance (ny))

All copy is Danish, as in Skallen, and the styles reuse the workspace theme (no striped tables).

- **Skabeloner › SOP**: new sub-view of the Skabeloner tab, route `templates/sops`, no new menu row.
  - Folder tree: "Alle SOP'er", "Ny mappe", "Omdøb mappe".
  - Search "Søg i alle mapper", and "Ny SOP".
  - Table: ☐, Nummer, Navn, Mappe, Trin, Oversat, Sidst ændret, plus a "Kladde" chip when an unpublished draft exists.
  - Selection bar: "N valgt", "Flyt", "Kopiér hertil", "Slet", "Ryd valg". "Skraldespand (N)" with "Gendan".
- **SOP editor**: route `templates/sops/:id`.
  - Tabs "Indhold", "Oversættelser", "Hvor bruges den", "Læst af".
  - "Indhold": Titel, Formål og omfang, steps with "Tilføj trin", drag to reorder, and "Indsæt billede". There is a
    live phone preview ("Sådan ser medarbejderen SOP'en"). It saves on blur as in Skallen, into the draft only.
  - Top bar: "Udgivet v3 · 12-12-2026" and "Kladde – ikke udgivet", with "Udgiv" and "Kassér kladde". "Udgiv"
    confirms with "Medarbejderne ser den nye udgave i alle åbne og kommende kontroller (N skabeloner)".
  - "Oversættelser": per language, the chip "Oversat automatisk · ikke tjekket", "Tjekket" or "Forældet · dansk er
    ændret", with "Markér som tjekket" and "Oversæt igen".
  - "Læst af": filter by version and property, and the table Medarbejder, Ejendom, Kontrol (round date), Version,
    Læst.
- **Field editor**: the SOP (PDF) field in the template editor (`components/field-editor`).
  - A switch between "Upload PDF" (today's control, unchanged) and "Fra SOP-biblioteket".
  - The library choice opens Skallen's picker ("Søg SOP-nummer eller navn", folder tree, radio rows) and shows "nr navn ·
    mappe · N trin" with "Rettes under Skabeloner › SOP".
  - Toggle "Kræv at SOP'en er læst".
  - The label defaults to the SOP name when the field label is empty.
  - Only published, untrashed SOPs can be picked.
- **Status**: the round's side panel gains a line per SOP field: "SOP-001 v3 · læst af MLU 07:42" or "SOP ikke læst"
  (red only when required). No new column in the matrix.

## App (flutter-eform, new version, behind `sop_library`)

- `ServerCapabilities.supportsSopLibrary`. Without it, `_SopField` is today's widget.
- Local schema 24 (from 23) adds:
  - nullable `sopVersionId`, `sopTitle` and `sopReadRequired` on `EventFormFields`;
  - a new table `EventSopReads` (`eventId`, `planDayKey`, `complianceId`, `fieldId`, `sopVersionId`, `readAt`).
  Queued outbox rows need no change.
- A linked field shows the SOP title with "Læs", or "✓ Læst HH:MM".
  - "Læs" opens the PDF through the existing `FIELD_PDF` document page.
  - When the worker comes back, a sheet offers "Jeg har læst SOP'en". Confirming writes `EventSopReads` and shows "Du
    har læst SOP'en" and "Tilbage til kontrollen".
  - A read for another `sopVersionId` does not count, so a new version asks again.
- When `sopReadRequired` is set, the field is in `missingRequiredFieldIds` until it is read. "Afslut" stays blocked,
  offline too, with the text "SOP'en skal læses, før kontrollen kan gemmes".
- `CompleteEventOp` sends the reads of the round as `sop_reads`. No new outbox op and no new RPC.
- **Offline:** the app keeps a fetched SOP PDF in its cache by hash, so it can be re-opened offline. While online it
  prefetches the linked SOPs of the day's events. A SOP never fetched cannot be opened offline. The worker sees
  "SOP'en kan ikke hentes uden net", and "Afslut" stays blocked only when the field requires reading.
- Protos are copied byte for byte from the plugin, as in 4b. Releasing the app is René's step. Claude only reports
  that master is ready.

## Read receipt model

- **A receipt is one worker confirming one published version within one round.** The key is (`SdkSiteId`,
  `SopVersionId`, `ComplianceId`). It follows Skallen's per-round "Kræv at SOP'en er læst" (see Q2).
- It is made only by an explicit tap in the app. Opening the PDF alone records nothing, because the OS viewer gives
  no signal.
- It stores both the client time (`ReadAtClient`) and the server time (`ReceivedAt`). Offline completions arrive
  late, so reports show the client time.
- The server checks:
  - the caller's access, which is already done by `CompleteEvent`;
  - that the version belongs to the field's linked SOP.
  It accepts receipts for rounds completed late or overdue, the same as the completion itself.
- Old apps, the office's own registrations and fields without "Kræv at SOP'en er læst" make no receipts. Status shows
  "SOP ikke læst" only on a required field.
- "Læst af" is a read of `SopReadReceipts` joined to the SDK site name and the property, two-step across the two
  databases.

## Tests

The standing rules apply: no DB integration test against localhost:3306, integration and Playwright tests run in CI,
and no existing test is edited.

| Level | What |
|-------|------|
| Base (CI) | Migration up on a tenant with data; tables and unique keys present; nothing else altered |
| Unit (local) | Folder depth; number allocation; one draft per SOP; `SourceHash` marking "Forældet"; receipt validation (wrong version dropped); wire mapping 17-19 |
| Integration (CI, Testcontainers) | Publish writes renditions and per-language hashes on every linked field, Danish fallback; failed render publishes nothing; Slet refused while linked; upload on a linked field unlinks; locked template refused; `FIELD_PDF` of a linked field serves the version's PDF in the worker's language; `CompleteEvent` with `sop_reads` writes receipts, replay adds none, a bad version is dropped, completion never refused |
| Baseline (CI) | Switch off: `GetServerInfo`, `ListEvents`, `GetEvent`, `ListChanges`, `GetAttachment` equal the 4b recordings; switch on with an unlinked ShowPdf field: equal too, row hashes included (eBoard v1 and 4b unaffected); after Udgiv, ListChanges resends a linked form's fields with the new `sop_version_id`; old ShowPdf on an ordinary eForm unchanged |
| Angular unit | Picker, the Upload/Fra biblioteket switch, "Kræv at SOP'en er læst", the editor tabs |
| Playwright (CI, `zn` shard) | Create folder and SOP, publish v1, link to a template field, publish v2, "Læst af" empty; screenshots compared with the Skallen mocks |
| App (CI; Linux desktop against a local server with Garage when run by hand) | Schema 23→24 keeps queued rows; without `sop_library` the field is today's; with it "Læs" → "Jeg har læst SOP'en" → "✓ Læst"; required read blocks "Afslut" offline; `sop_reads` sent once; a new version asks again |

## Release steps

1. Base: the `AddSopLibrary` PR on master, merged on green, then a lightweight tag `vX.Y.Z` (highest + 1 patch) that
   publishes the NuGet. Then the cascade: frontend, debian-service, then the plugin's package bump.
2. Plugin (stable), one PR per part:
   - SOP-a: library service, folders, translation, publish and rendering, admin API and the two pages;
   - SOP-b: field link and picker, wire 17-19, `sop_library`, receipts in `CompleteEvent`, Status line and "Læst af".
   Kanban card #5505 moves to In progress when SOP-a starts and to Resolved after SOP-b and the app.
3. App: the flutter-eform PR on master after SOP-b is merged. René releases it. Until then no app sees anything,
   because only a new app reads `sop_library`.
4. Order in the roadmap: after R17 (P9a). It does not block eBoard: EB3 and EB6 work on the 4b field, and they get the
   library for free once a field is linked.

## Open questions for René (only those that change what gets built)

**Q1. What is a SOP in the library: an authored document or an uploaded PDF?** Skallen draws an authored SOP: title,
numbered steps with text and images, written in Danish and translated automatically. This spec builds that, and the
server renders a PDF per language so the app and eBoard keep the 4b PDF path. The alternative is a library of uploaded
PDFs: one PDF per version, optionally one per language, with no editor, no automatic translation and no rendering. It
is about half the work, but it does not match Skallen. Which one?

**Q2. Is a read receipt per round, or once per worker per version?** Skallen asks in every round ("Kontrollen kan
ikke gemmes, før medarbejderen har åbnet og læst SOP'en"), and this spec follows that. The alternative asks a worker
only once per published version and then counts the SOP as read in every later round, until a new version is
published. That changes the receipt key, the app's blocking rule and "Læst af".

**Q3. Should workers also get a SOP list in the app outside tasks in this phase?** Skallen's `sop/app.html` shows
folders of SOPs a worker can browse. This spec leaves it out: SOPs open only from a task's field. Building it adds a
new RPC (list and read of SOPs by folder), access rules for which SOPs a worker may see, and app screens.
