# Logbook entries: rule notices and free comment + photos (LB-G6, LB-G5)

Decided by René on 1.1.2027 on the decision page (cards LB-G6-notices = B,
LB-G5-comment-photos = B). Roadmap: Compliance (ny), logbooks (after L4,
flutter-eform PR #1062). Admin only, behind the tenant's logbook switch.
SOP (LB-G7) and the leader view (LB-G11) wait: do not build them.

## Why

Skallen's logbook entry (adm/kontroller_skabeloner.html, phone preview for a
checklist of type "Logbog") ends with a folded row "Tilføj kommentar eller
billede" and then "Gem kontrol". The worker must be able to add BOTH a free
comment and free photos that belong to no field. The app's L4 entry page has
neither, and shows no rule notices either.

## LB-G6 – rule notices (app only)

One `RuleNoticesCard` above "Gem" on the logbook entry page, the same card the
task page shows: `firedNotices(_asEvent)` (lib/features/events/presentation/
widgets/control_fields.dart). No server change. Nothing shows when no rule
fires.

## LB-G5 – comment + free photos

### Wire contract (logbook.proto, both copies)

- `UploadEntryPhotoMeta` gets `bool free = 6;`. A free photo is sent with
  `field_id = 0` and `free = true`. `free = true` with `field_id != 0`, or
  `field_id = 0` without `free`, is INVALID_ARGUMENT before anything is stored.
- The comment keeps using `CreateLogbookEntryRequest.comment` (stored in
  `Case.Custom`, SdkCaseEnvelope.EventComment, as today).
- New GetServerInfo capability `"logbook_free_photos"`, listed only when the
  "logbooks" capability is listed. The app sends free photos and shows the
  photo half of the folded row only when the server lists it; without it the
  row offers the comment only.

### Storage (server)

A free photo is stored as an SDK `ExtraFieldValue` row (eform-sdk table
`ExtraFieldValues`, no migration):

- `FieldType = "picture"`, `FieldTypeId` = the SDK FieldType id of Picture,
  `CaseId` = the entry's SDK case id, `CheckListId` = the entry's checklist id,
  `UploadedDataId` = the stored UploadedData, `WorkerId` = the site's worker,
  `DoneAt` and `Date` = the client timestamp (UTC), `Value` empty.
- `DoneAt` MUST be set: the SDK case read casts it and throws on null.
- The plugin writes the row with the SDK DbContext (the SDK has no write API;
  an SDK method is not added in this step).
- The logbook form's CheckList gets `ExtraFieldsEnabled = 1` so the web case
  view shows the extras. Only logbook checklists (ControlTemplates of kind
  logbook) are touched; nothing else changes for any existing customer.
- Same idempotency (request_id in the envelope), entry lock, Open-state check
  and photo cap as field photos. The cap counts field photos AND free photo
  rows together (`LogbookEntrySteps.MaxPhotosPerEntry`).

### Readers that must include free photos

- The rule runner / follow-up copy: where an entry's photos are copied or
  counted as evidence (ControlCaseEvidence and the logbook follow-up path),
  free photos count like control-round free photos.
- Status (logbook entries), the Logbøger list / entry view in the web, and
  the Word report (ComplianceExportDocumentBuilder.Logbooks) show the comment
  and the free photos.
- The SDK web case view and the PDF already show ExtraFieldValues once
  ExtraFieldsEnabled is set.

### App

- Folded row "Tilføj kommentar eller billede" under the last field and above
  the notices card and "Gem", as Skallen: closed by default, opens a comment
  text field and a photo strip with "Tilføj billede" (reuse the control-round
  free-photo widgets, UploadPhotoMeta.free path, where they fit).
- Comment goes in CreateLogbookEntryRequest.comment; free photos go through
  the outbox as UploadEntryPhoto with field_id 0 and free = true, before
  Submit, offline-safe like field photos.
- The photo cap applies to field + free photos together.
- Goldens: entry page closed, open with comment + 2 photos, and with a fired
  notice (da + en).

## Non-goals

SOP on logbooks, leader review, an SDK write API, any change to control
rounds or tasks, any change for customers without the logbook switch.
